# POS sync receiver contract

ShouTech POS is local-first: a sale posts locally whether or not any
server exists. When the company configures an HTTPS receiver
(Options → POS sync URL), every posted POS sale/return is queued in the
transactional outbox (`outbound_messages`, channel `WEBHOOK`) and
pushed by `PosSyncEngine` until the receiver accepts it. This document
is the contract a receiver must implement; there is no vendor server.

Model (compared 2026-12-11): Dynamics 365 Commerce local-first channel
sync with idempotent operations, ERPNext POS offline queue-then-push,
Odoo POS session orders pushed with retry. ShouTech takes the
outbox + stable idempotency key + per-message outcome shape.

## Request

`POST <configured URL>` over HTTPS only (plain HTTP is refused at
enqueue time). Headers:

| Header | Value |
|---|---|
| `Content-Type` | `application/json; charset=utf-8` |
| `Idempotency-Key` | The checkout attempt key (stable across retries and redeliveries of the same sale) |
| `User-Agent` | `ShouTech-POS-Sync/1` |
| `X-ShouTech-Timestamp` | Unix seconds at send time; present only when signing is configured |
| `X-ShouTech-Signature` | `sha256=<hex HMAC-SHA256>`; present only when signing is configured (see Security) |

Body (schema version 1; unknown fields must be ignored by receivers):

```json
{
  "schemaVersion": 1,
  "eventKind": "POS_SALE",
  "idempotencyKey": "…same value as the header…",
  "company": "COMPANY-CODE",
  "docNo": "POS-000123",
  "docKind": "POS",
  "docDate": "2026-12-11",
  "partyCode": null,
  "currency": "SYP",
  "grandTotal": 125000.00,
  "paidAmount": 125000.00,
  "lines": [
    { "lineNo": 1, "materialCode": "M-1", "qty": 2, "unitPrice": 62500, "taxRate": 0 }
  ]
}
```

`eventKind` is `POS_SALE` or `POS_RETURN`. Amounts are document
currency; `docDate` is the business date, not the send time.

## Receiver duties (idempotency is mandatory)

Delivery is **at-least-once**. The sender claims a message
(`QUEUED → SENDING`), sends, then marks `SENT`. If the sender crashes
after the receiver committed but before marking `SENT`, the stale
claim is reclaimed after 10 minutes and the same message is
redelivered with the same `Idempotency-Key`. A receiver that applies
the payload twice will double-count sales; deduplication is therefore
part of the contract, not an optimization.

The receiver must, in one transaction:

1. Look up `Idempotency-Key` in its dedupe store.
2. If absent: apply the document, store the key with a hash of the
   payload, answer **200** (any 2xx is accepted).
3. If present with the same payload hash: apply nothing, answer
   **409** (reserved for exactly this duplicate case; the sender
   treats 409 as accepted).
4. If present with a different payload hash: apply nothing, answer
   **422** (key reuse with different content is a sender bug; the
   sender dead-letters it for a human instead of retrying).

Minimal dedupe store:

```sql
CREATE TABLE pos_sync_received (
    idempotency_key TEXT PRIMARY KEY,
    payload_sha256  TEXT NOT NULL,
    company         TEXT NOT NULL,
    doc_no          TEXT NOT NULL,
    received_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);
```

## Responses and sender behavior

| Receiver answer | Sender behavior |
|---|---|
| 2xx | `SENT` |
| 409 (duplicate key, same payload) | `SENT` |
| 400, 401, 403, 404, 410, 422 | `FAILED` immediately (retry cannot fix it); manual retry from the POS Sync window after fixing the cause |
| 408, 429, 5xx, timeout (30 s), network error | Retry with exponential backoff 1, 2, 4, … capped at 60 minutes, up to `max_attempts` (default 6), then `FAILED` |
| No answer / sender crash mid-send | Stale `SENDING` claim reclaimed after 10 minutes and redelivered (same key) |

Ordering: messages are drained oldest-first, but a retried message can
arrive after later ones. Receivers must not assume document order;
use `docDate`/`docNo` for business sequencing. A `POS_RETURN` may
therefore arrive before its `POS_SALE` if the sale needed retries —
store it and reconcile, do not reject it as unknown.

## Security

- HTTPS is enforced by the sender; receivers should present a valid
  certificate (the sender uses platform TLS validation).
- Payload signing: when the operator sets the environment variable
  `SHOUTECH_POS_SYNC_SECRET` on the POS machine, every delivery
  carries `X-ShouTech-Timestamp` (Unix seconds) and
  `X-ShouTech-Signature: sha256=<hex>`, where the HMAC-SHA256 is
  keyed by the secret over the exact string
  `<timestamp>.<idempotency-key>.<raw body>`. Binding the timestamp
  and the idempotency key stops replaying a captured body under a
  fresh key or at a later time. The receiver must recompute the
  HMAC over the raw request body (never a re-serialized JSON),
  compare in constant time, and reject timestamps more than
  5 minutes from its clock. Each retry is re-signed with a fresh
  timestamp; the idempotency key and body never change.
- The secret is read from the environment only; it is never stored
  in the company database or Options. When the variable is absent,
  deliveries are sent unsigned so existing receivers keep working —
  in that mode protect the endpoint at the edge (unguessable path
  token, IP allowlist, or a reverse proxy requiring client
  certificates / basic auth) and treat signing as not yet enabled
  for that company, not as a solved control.
- Payloads contain sales totals and material codes; keep receiver
  logs free of full bodies where policy requires.

## What is proven / not proven

Proven by code + unit tests (`PosSyncT`): backoff schedule, accepted
and permanent status sets, producer wiring, HTTPS refusal, claim and
stale-claim reclaim SQL, and the signing vector (HMAC over
timestamp.key.body). Not proven: a live end-to-end run against a
real receiver (none exists yet) and Windows printer/drawer behavior. The first company receiver should be exercised with
the duplicate (409), permanent-failure (422) and crash-redelivery
cases above before go-live.
