# Multi-branch / POS sync architecture

## Answer first: is there an API?
The WPF client has a sync **client** (`PosSyncEngine`): local-first
transactional outbox (`outbound_messages`), stable idempotency key per
checkout, HTTPS push, HMAC signing, exponential backoff, dead-letter,
stale-claim recovery, and crash-gap reconciliation (posted POS
sales/returns missing an outbox row are re-queued before each drain).
There is **no central API server / receiver shipped in this repo** and
no vendor cloud: the company configures its own HTTPS receiver URL
(Options -> POS sync URL) implementing `docs/POS_SYNC_RECEIVER.md`.
With no URL configured nothing is queued and POS is fully local.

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
- Central receiver/API server itself (contract only; main-branch-device-hosted).
- Pull sync: master data, prices, customers down to branches.
- Cross-branch consolidated reporting UI and transfer-in-transit
  receiving workflow between separate company databases.
- Live end-to-end proof against a real receiver and on Windows.
Until those exist, multi-branch is: independent branch databases +
one-way POS sale/return push to a company receiver. Do not sell it as
full multi-branch ERP sync.
