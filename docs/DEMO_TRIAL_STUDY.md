# Demo trial study — 50 issued vouchers (owner decision 2026-12-30)

## Binding owner rule

The demo is **50 issued vouchers total**, with **no time limit**.
The counter is combined across document types, not 50 per type:

- One posted general journal voucher (سند قيد) consumes one.
- One posted invoice (sales or purchase) consumes one. Posting the
  invoice emits its accounting journal voucher; that is the one
  counted for the invoice, not a second count for the same invoice.
- Drafts, opening a window, viewing, printing, and editing an existing
  draft consume nothing.
- Editing an already-issued document does not issue another voucher.
  Posted commercial documents are immutable; corrections follow the
  separate reversal/return workflow. A separately issued reversal or
  journal voucher is a new issued document and counts once.
- The limit is one combined pool across the two document kinds in the
  active company: 50 total, not 50 per kind. At 50, the demo becomes
  view-only and the next issuance is refused. Existing data remains
  available for viewing, printing, export, and backup creation; a valid
  license restores write access.

The implementation uses the signed, device-bound trial record plus the
live posted journal count. The signed counter merges monotonically
(maximum wins), so deleting a document or one local copy does not return
allowance. The live count includes posted and reversed journal entries
(status 1 and 2); drafts (status 0) are excluded. A posted invoice
counts through the accounting journal entry created by its posting
transaction. This avoids maintaining a second, divergent invoice counter.

## Benchmark comparison (compare-first rule)

- **Microsoft Windows desktop patterns:** keep entitlement decisions
  centralized at the application/service boundary and persist local
  security state using Windows-protected storage. ShouTech uses one
  entitlement provider chain and a signed local record protected by
  the installation key/DPAPI on Windows. The trial is offline-first;
  it does not depend on a vendor heartbeat or a local calendar expiry.
- **Al-Ameen ERP v10:** the owner-supplied help text confirms a trial
  version, a hardware protection circuit, and vendor-issued activation
  files. It does not establish a 50-document counter. ShouTech retains
  the familiar vendor-file activation path while defining its own
  explicit, auditable 50-issued-voucher allowance. Al-Ameen disables
  backup in trial; ShouTech deliberately keeps backup creation open
  to protect customer data, while restore remains a write and is gated.
- **Phenix ERP v10:** repository evidence in
  `docs/PHENIX_V10_EVIDENCE.md` does not verify a trial or licensing
  mechanism. No unsupported Phenix behavior is claimed.
- **ERPNext and Odoo:** their hosted/server trial models can use a
  server-controlled lifecycle and are not directly portable to an
  offline Windows desktop installation. ShouTech adopts the useful
  centralized entitlement gate and clear activation path, but uses a
  local signed monotonic counter because the customer's installation
  must continue working without internet access.

## Existing implementation and enforcement

- `TrialStore.DemoDocumentLimit` is the single constant: 50.
- `TrialProvider` is part of the canonical chain
  Dongle → LicenseFile → Online → Trial → DevMode. A real usable
  license outranks the demo.
- The count is derived from the active company's posted accounting
  journal entries and merged into the signed trial payload. Each
  invoice posting emits its accounting journal entry; a manual posted
  journal voucher emits its own entry.
- `WriteGate` enforces the entitlement at the ADO.NET write boundary,
  so repository writes cannot rely only on a window remembering to
  check the license. The trial gate re-evaluates the current posted
  count before business writes.
- At the limit, the entitlement switches to the existing view-only
  demo state. It does not delete or lock the customer's records.
- A valid offline signed license restores write access to the same
  company data. No heartbeat and no time-based trial expiry are used.

## Required regression evidence

1. Fresh demo starts at 0 used / 50 remaining.
2. At 49 issued vouchers, the next issuance is allowed and leaves 0.
3. At 50 issued vouchers, the trial is expired/view-only and the next
   business write is refused.
4. A posted journal voucher and a posted invoice both consume exactly
   one shared unit; issuing 25 of each exhausts the same 50-unit pool.
5. A draft invoice or draft journal entry consumes zero.
6. Editing an existing draft does not consume a unit.
7. Deleting/reversing records cannot restore allowance; reversal entries
   are themselves separately issued accounting records.
8. The 50-document limit is unchanged by elapsed time or an offline
   network connection. The active-company scope must remain explicit;
   do not describe this as an additive total across separate company
   databases unless that aggregation is implemented and tested.

## Honest limit

A desktop application cannot be made uncrackable. The signed,
device-bound, redundant record raises the cost of casual resetting and
makes tampering evident; it cannot prevent a determined attacker with
full control of the machine from patching the executable or erasing
every local trace. The product must not claim otherwise.
