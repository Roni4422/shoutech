# POS sync receiver contract

ShouTech POS is local-first: a sale posts locally whether or not any
server exists. When the company configures an HTTPS receiver
(Options → POS sync URL), every posted POS sale/return is queued in the
transactional outbox (`outbound_messages`, channel `WEBHOOK`) and
pushed by `PosSyncEngine` until the receiver accepts it. This document
is the contract the shipped receiver implements (`svc/SyncApi.cs`, hosted on the
main-branch device); there is no vendor server or cloud requirement.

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
    { "lineNo": 1, "itemCode": "M-1", "qty": 2, "unitPrice": 62500, "taxRate": 0 }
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
  in the company database or Options. Sending is fail-closed
  (stage 5, 2026-12-30): when the variable is absent, or the queued
  endpoint is not an absolute HTTPS URL, nothing is sent — the
  message stays queued with the refusal as its last error until the
  operator configures the secret. Unsigned deliveries are never
  emitted.
- Payloads contain sales totals and item codes; keep receiver
  logs free of full bodies where policy requires.

## What is proven / not proven

Proven by code + unit tests (`PosSyncT`): backoff schedule, accepted
and permanent status sets, producer wiring, HTTPS refusal, claim and
stale-claim reclaim SQL, and the signing vector (HMAC over
timestamp.key.body). Not proven: a live end-to-end run against the
shipped receiver on Windows and printer/drawer behavior. The first company receiver should be exercised with
the duplicate (409), permanent-failure (422) and crash-redelivery
cases above before go-live.
# Multi-branch / POS sync architecture

## Answer first: is there an API?
The WPF client has a sync **client** (`PosSyncEngine`): local-first
transactional outbox (`outbound_messages`), stable idempotency key per
checkout, HTTPS push, HMAC signing, exponential backoff, dead-letter,
stale-claim recovery, and crash-gap reconciliation (posted POS
sales/returns missing an outbox row are re-queued before each drain).
The central receiver **is shipped in this repo** (`svc/SyncApi.cs`, a
hosted service inside the background `svc` on the main-branch device)
and there is no vendor cloud. It starts only when the operator sets
`SHOUTECH_SYNC_LISTEN` (HTTPS address, e.g. `https://0.0.0.0:7443`),
`SHOUTECH_SYNC_CERT_PFX` (+ password) and a
`SHOUTECH_POS_SYNC_SECRET` of at least 32 characters — otherwise it
refuses to start (fail-closed). Branches set Options -> POS sync URL
to `https://<main-branch>:7443/sync/pos` and the same secret in their
environment.

Both routes are supported (Man 2026-12-24): `SHOUTECH_SYNC_ROUTE`
is `vpn`, `public` or `both` (default), and `SHOUTECH_SYNC_LISTEN`
may carry several `;`-separated addresses, e.g. a private VPN/LAN
bind plus a public HTTPS bind. A `vpn` route refuses a public bind.
Opening a public port (wildcard/public IP/public hostname) always
logs a WARNING and the receiver refuses to start until the operator
sets `SHOUTECH_SYNC_PUBLIC_ACK=1`, accepting that the main-branch
device is internet-reachable; private LAN/VPN binds (192.168/10/
172.16/100.64, unique-local IPv6) need no acknowledgement.
Per-branch keys: set `SHOUTECH_SYNC_BRANCH_KEYS=branch1=<32+ chars>;branch2=<32+ chars>`
on the centre; each branch sets `SHOUTECH_POS_SYNC_BRANCH_ID` and its
own `SHOUTECH_POS_SYNC_SECRET`, sent as `X-ShouTech-Branch`. With
branch keys configured the shared secret no longer verifies, and
revoking one branch is removing its pair. Endpoints: `POST /sync/pos` (dedupe in `sync_received`,
migration 204; 409 duplicate, 422 key reuse), `GET /sync/master`
(items with units/prices JSON + customers, signed, cursor-based
down-sync applied by `PosSyncEngine.PullMasterAsync`), and
`GET /sync/report` (consolidated per-branch/day/event totals).
With no URL configured nothing is queued and POS is fully local.

## Branch network security requirements (Man 2026-12-25)

These are setup requirements for any branch deployment, whichever
route (VPN, public HTTPS, or both) is chosen. The receiver logs them
as a startup warning and enforces what it can in code; the rest is
gateway/device configuration the operator must apply and verify.

- **VPN gateway:** MFA/2FA is required — a password alone never opens
  the tunnel. Each branch gets a strong, unique password/key (never
  shared between branches, never reused from another system). Enable
  rate limiting and account lockout on the gateway so stolen-password
  guessing is throttled and locked. Only Windows built-in VPN or the
  router's built-in VPN Server may be used — no downloaded VPN
  applications. PPTP is never used; L2TP is not a default. Prefer
  IKEv2 with certificates or SSTP with SSL. (Windows Incoming
  Connections lacks 2FA and defaults to old protocols, so it is not
  sufficient on its own.)
- **SMB file sharing:** if the main-branch Windows device shares
  files, SMB encryption **and** SMB signing are both required, and
  unauthenticated/guest SMB access is forbidden. Prefer not sharing
  at all: branches talk to the sync API, never to a shared folder or
  a remote database. Keep Windows and the router firmware updated.
- **Sync keys:** per-branch keys (`SHOUTECH_SYNC_BRANCH_KEYS`) are
  each at least 32 characters and unique per branch — the receiver
  refuses to start if two branches share one secret. Revoke a branch
  by removing its pair.
- **Receiver guards in code:** HTTPS only, HMAC signature with a
  5-minute freshness window, per-IP rate limit (240 requests/minute),
  and a failed-authentication lockout (20 bad signatures from one IP
  lock it out for 15 minutes with HTTP 429). Opening a public port
  still warns and refuses to start until `SHOUTECH_SYNC_PUBLIC_ACK=1`.

## Required topology (branches far apart)
- Each branch: local SQLite (small branch) or local PostgreSQL,
  selling offline at full speed; internet loss never stops a cashier.
- Centre: one PostgreSQL behind an HTTPS API/receiver hosted on the
  main-branch device itself (Man's decision: no cloud required; a
  cloud VM is only an alternative if the main branch cannot stay
  reachable). The main-branch device must be always-on with a fixed
  reachable address/DDNS and HTTPS; branches queue offline whenever
  it is unreachable. WPF never connects to a remote
  database over the internet and the PostgreSQL port is never exposed.
- Flow: sale commits locally -> outbox row (dedupe = checkout
  idempotency key) -> background push when online -> receiver applies
  once (409 on duplicate) -> centre consolidates reporting.
- Payload now carries company, branch name, warehouse id/name, device
  id, original document, posted by/at, lines and totals, so the centre
  can attribute every sale to branch/warehouse/device.

## Stock
No real-time shared stock across branches. Each branch/warehouse owns
its stock; movement between branches is a stock-transfer document
(TRN, source/destination warehouses, reversal supported), never a
direct cross-branch deduction. The centre aggregates; it does not
promise the last unit to two offline branches at once.

## Comparison (model adopted)
Dynamics 365 Commerce: local channel database + async sync to HQ.
Odoo POS: session orders pushed with retry, offline queue.
ERPNext POS: offline invoices queued then pushed.
ShouTech follows the same offline-first outbox shape, adapted to its
SQLite/PostgreSQL parity and Arabic RTL desktop POS; no code copied.

## Honest gaps (not built)
- Transfer-in-transit receiving workflow between separate company
  databases (stock transfer documents exist inside one database).
- Live end-to-end proof on Windows with a real certificate, two
  branch machines and the main-branch device; automated tests cover
  signing, dedupe decisions and wiring, not the live network path.
Do not sell it as proven multi-branch ERP sync until that live run
passes.

## 2026-12-31 branch-sync gap closure

Research: offline-first POS sync patterns (transactional outbox,
idempotency keys, cursor/keyset delta pull, periodic background
drain with backoff) compared against Dynamics 365 Commerce,
ERPNext POS and Odoo POS shapes already recorded above. Gaps found
and fixed: (1) the outbox drained only on a new posting or the
manual window — a branch regaining connectivity sent nothing until
the next sale; `PosSyncEngine.StartBackgroundLoop` now drains and
pulls every 2 minutes from the shell (no-op unconfigured, failures
reported). (2) Master down-sync silently truncated at 5000 rows
while advancing the cursor past unpulled rows — the receiver now
keyset-pages (`after`/`custAfter`, `hasMore`) and the branch
advances its cursor only after the last page, storing the first
page's server time. (3) Customers were re-pulled in full every
time; they are now delta-filtered by `updated_at` like items.
Remaining proof owed: live two-branch run (offline sales, reconnect
drain, >5000-item master pull), Windows/printer, certificate/VPN
setup on real routers.

## Branches in two countries: currency, time, date (Man 2026-12-31)

Research/comparison: Dynamics 365 Finance keeps transaction
currency, accounting (base) currency and reporting currency on
every posting, picks the exchange rate by transaction/posting
date, and revalues only open balances at period end as a separate
step; Odoo multi-company likewise stores the document currency
amount with a dated rate into the company currency and a company
time zone for business dates. ShouTech adopts the same shape in
its own identity, without copying either product.

How ShouTech treats it:

- **Three time facts, never conflated.** Every synced document
  carries `postedAtUtc` (the UTC instant, from AppClock),
  `businessDate`/`docDate` (the branch-local calendar date) and
  `branchTimeZone` (IANA id of the branch company). A sale at
  23:30 in Kuwait keeps the Kuwait date at a centre already on
  the next day; the receiver stores all three verbatim and never
  rewrites the business date to centre-local time. Period close
  and daily reports follow the branch business date, so each
  branch closes its day in its own time zone.
- **Currency and frozen rate.** The payload carries document
  `currency` + amounts, company `baseCurrency`, the document's
  dated `exchangeRate` (frozen at posting) and
  `baseGrandTotal`/`basePaidAmount`/`baseTaxAmount`. The rate is
  never revalued on sync; a later rate change affects new
  documents only. The consolidated report groups by document
  currency and sums base amounts for consolidation, so KWD and
  SAR totals are never added together.
- **Country and tax.** `branchCode`, `branchCountry`,
  `taxProgramCode`, `taxCode` and `taxAmount` travel with the
  document; tax was computed under the branch country's rules at
  posting and is not recomputed at the centre. Setup requirement:
  each branch device's company record carries its own country,
  time zone, tax country and base currency, and its branch card
  carries its country — the stamp reads those, never the centre's.
- **Numbering.** `docSeries` (the non-numeric prefix, e.g.
  `KW1-POS-`, `SA1-POS-`) plus branch code keep series distinct
  when counters overlap; idempotency remains the checkout key.
- **Legacy payloads** without these fields are accepted with
  rate 1 and base = document currency/amounts; existing receiver
  databases gain the columns in place at startup.

Proof owed: live two-branch run across time zones/currencies
(offline sale near midnight branch-local, reconnect, centre
report shows branch date and base-currency consolidation),
Windows/printer, certificate/VPN on real routers.
