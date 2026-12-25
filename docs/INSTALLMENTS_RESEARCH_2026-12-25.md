# Installments research — 2026-12-25

Man's definition governs: the Installments window installments an
amount belonging to an account — a customer, a supplier, or an
employee who took a large advance and wants to repay it in
installments. The account name field comes first. A due alert
warns the user when an installment falls due; the user enters the
alert lead (same day, 1 day, 2 days, a week), and an alert window
names each account, its installment amount and its due date
(e.g. the employee's advance installment due that day).

## Benchmarks (function only, ShouTech's own form)

- **Al-Ameen ERP 10**: due-date reminder a user-set number of days
  before a payment's due date, checked once daily, message carries
  customer name, current balance and due data.
  https://docs.alameensoft.com/amn10/notifications/screens/order-messages/
- **ERPNext**: payment schedule per document, each row amount +
  due date, schedule sums exactly to the total, payments allocated
  to the schedule row itself.
- **Odoo**: installment plan with down payment, count and period,
  reminder before each due date by a configurable number of days
  without repetition, overdue marking, partial/full payment linked
  to the journal entry.
- **Dynamics 365 Business Central**: native payment terms carry a
  due-date formula (e.g. `14D`, `CM+10D`) and optional payment
  discount on customer/vendor cards; true multi-installment
  splitting is an extension pattern (percentage rows summing to
  100%, date formulas per row). ShouTech takes the exact-sum and
  per-row due-date discipline, not the formula language: count +
  frequency + first due date is simpler for the local user.
  https://learn.microsoft.com/en-us/training/modules/cash-management-dynamics-365-business-central/2-setup/
- **Phenix / local programs**: no authoritative public Phenix
  installment page was found in the 2026-12-26 check, so no
  Phenix-specific claim is made. Local installment programs
  consistently show: oldest-unpaid row proposed first, partial
  payment keeps the row open/overdue until complete, contract
  closes when every row is paid, receipt printed per collection.
  ShouTech matches those behaviours (partial status, plan
  completion, collect amount prefilled with the row remainder).

## Issue 37 completion (2026-12-26)

- Foreign-currency plans collect at the dated master rate on or
  before the paid date; a future rate never values a past
  collection and a missing dated rate fails closed.
- Duplicate/concurrency: caller idempotency key per collection
  (migration 214 unique index, SQLite + PostgreSQL), replay
  returns the original, same key with a different amount is a
  conflict, optimistic schedule update + PostgreSQL row lock
  make concurrent collects post exactly once. Reversing a
  collection frees its key so re-collection posts anew.
- Partial payment, fiscal-period lock on collect and reversal,
  schedule cent-exactness (sub-cent totals refused, remainder on
  the last row, month-end anchor without drift), employee
  advance and supplier directions, due alerts with user lead.
- Tests: `DefSvT` now also runs in the DatabaseOnly parity job;
  its PostgreSQL cycle test is env-gated exactly like the
  operations test and executes in db-parity CI where migrations
  are applied to a real PostgreSQL first. Party-ledger vs GL
  cash tie-out asserted on both engines.

## ShouTech implementation

- Plan header: account type (customer / supplier / employee
  advance / any chart account), account name self-search on Enter
  (multi-part, any order, Arabic-Indic digits converted) filling
  code and GL account, total, down payment, count, frequency
  (weekly / monthly / quarterly), first due date, currency, alert
  lead in days (0 same day, 1, 2, 7 a week, or any entered value),
  notes. Schedule sums exactly to total − down payment, remainder
  on the last row.
- Posting to the general journal: customer and employee-advance
  installments collect in (Dr cash/bank, Cr receivable / advance
  account); supplier installments pay out (Dr payable, Cr
  cash/bank); an account plan posts against its named GL account.
  Party ledger + FIFO allocation for customers and suppliers;
  reversal by compensating journal from this window only.
- Alert: on main-window load, rows whose alert day (due date −
  lead) has arrived and still owe money appear in the day
  information and in one warning window, one line per account
  (employee advances named as such). Rows are stamped
  `last_alert_date` so the alert never repeats the same day;
  overdue rows alert again on later days until paid.
- Migration 211 (SQLite + PostgreSQL): party_type, party_name,
  account_code, currency_code, frequency, alert_days_before on
  installments; last_alert_date on installment_schedule.
- Buttons: New, Edit, Delete, Cancel, Close, plus Collect/Pay and
  Reverse Collection. No More.
