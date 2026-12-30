# Installment Accounting Link Audit

## Source-link implementation — 2026-12-30

The installment workflow is being moved from free-text references to stable, company-scoped receivable sources.

Implemented on `work/quality-gate-37-42`:

- Migration 176 adds `source_doc_table`, `source_doc_id`, `source_doc_kind`, and `source_doc_no` to installment plans in both SQLite and PostgreSQL. A company-scoped unique partial index prevents a second non-cancelled plan from claiming the same source invoice.
- Migration 176 adds `released_amount` to `payment_allocations` and an append-only `installment_allocation_refunds` audit table so partial refunds can release the invoice balance without making the original receipt available for reuse.
- `DefinitionService` and `DefRp.CreateInstallmentAsync` now require a source invoice. The repository re-reads and locks a posted, non-deleted SAL/POS document in the active company, verifies customer identity and currency, and requires the plan total to equal the document's current open balance. It rejects a duplicate source plan and a matching legacy free-text reference.
- The sales invoice window now exposes an Installments action for posted customer invoices. It opens the shared installment window with the source identity and invoice fields prefilled; source/customer/reference/currency/amount are locked while schedule count, start date, and notes remain editable.
- Unlinked legacy plans remain viewable, but the UI blocks new collection/refund actions for them. The source-link audit deliberately does not infer identity from `DocRef`.
- During receipt posting, `GlPosting.SyncInstallmentScheduleFromReceipt` now invokes the existing `ReconciliationRepository.AllocateCoreAsync` path inside the same posting transaction. The receipt therefore updates the schedule, creates `payment_allocations`, updates invoice `paid_amount`, and writes the document event atomically.
- During an approved installment refund voucher, the same posting transaction increases the allocation's `released_amount`, decreases the source invoice's `paid_amount`, and inserts a refund audit row. The net allocated amount shown on open-document reconciliation is reduced; the original receipt remains consumed and cannot be reallocated.
- General reconciliation now rejects payments against an invoice with an active installment plan, and an installment receipt can only be allocated to the invoice named by its schedule.
- Plan deletion is blocked when any schedule has receipt/refund journal history, even if net paid amount returns to zero. Posted receipt/payment vouchers are not directly reversed or deleted.

## Remaining #37 gaps

- A dedicated standalone source for separately approved customer receivables is not implemented yet. The standalone form no longer permits free-text plan creation; only posted SAL/POS invoices are currently supported.
- Existing legacy plans with posted collections are not automatically backfilled to source invoices. They remain viewable but cannot collect/refund until a controlled source-link and allocation reconciliation path is implemented. The application prevents creating a duplicate when the legacy `DocRef` exactly matches the invoice number and customer.
- A posted installment refund can now be cancelled only by a separate opposite customer receipt voucher using the reference `INS-RETURN-CANCEL:<schedule-id>:<refund-voucher-no>`. The full original refund amount is required. Posting restores `payment_allocations.released_amount`, increases invoice `paid_amount`, marks the refund audit row with the opposite voucher journal ID, and recalculates the schedule in the same transaction. Direct reversal remains blocked. A second-order correction of the refund-cancellation voucher itself is not yet supported by a dedicated opposite-payment path.
- A governed rescheduling/amendment workflow after posted collections is still required. Existing plans remain review-only; no silent rewrite is allowed.
- A dedicated standalone source for separately approved customer receivables is not implemented yet. Existing legacy plans with posted collections are not automatically backfilled.
- Refund cancellation currently requires the full amount of one posted refund voucher; partial cancellation and a second-order correction of the cancellation voucher are not supported yet.
- A governed rescheduling/amendment workflow after posted collections is still required. Due-today/tomorrow alerts, company timezone/language behavior, and Windows UI acceptance remain to be evidenced.

## Prior audit findings retained

- Plan creation does not create or post a GL journal entry.
- Manual positive down payments remain rejected. A real down payment must be posted through a receipt/settlement first; the plan is then created for the verified remaining invoice balance.
- The source invoice and schedule must reconcile after every collection/refund, not merely show matching display totals.

## Benchmark comparison guiding the design

- Microsoft Dynamics 365 Finance ties customer settlement to posted customer transactions and invoice selection, not to a free-text reference.
- ERPNext Payment Entry / Payment Reconciliation requires submitted payment and invoice references for the same company and party, enforces available/outstanding amounts, supports partial allocation, and preserves the original bank/payment posting when reconciliation changes.
- Odoo supports partial invoice payments and payment matching against receivable journal items; the residual remains open until settled.
- Al Ameen ERP 10 ties customer balances to the customer's account and records receipts through receipt/payment vouchers. Its customer receivable flow generates an accounting voucher and keeps the source customer balance traceable.
- Phenix ERP v10: use the user-provided Phenix CSV/database evidence for schema and behavior comparison. Public documentation was not sufficient to assert exact installment allocation or reversal behavior; no unsupported feature claim is made here.

## Verification boundary

No build or tests were run, in line with the current instruction to defer tests. The code and migration changes were reviewed statically only. PostgreSQL and SQLite execution, Windows UI behavior, refund-cancellation behavior, and legacy-plan backfill remain unverified. Issue #37 remains open.
