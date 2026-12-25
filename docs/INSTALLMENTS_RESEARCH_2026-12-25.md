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
