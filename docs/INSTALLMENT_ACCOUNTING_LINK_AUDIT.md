# Installment Accounting Link Audit

## Current implementation findings

Reviewed on the current quality-gate branch after commit `8433b2c2cc64db442e9c28e019bb8e777420fd68`.

- `InstallmentPlan` stores `PartyCode`, free-text `DocRef`, amount, down payment, currency and schedule metadata. It has no stable source document type, source document ID, or source company identity.
- `DefRp.CreateInstallmentAsync` validates the customer master and schedule arithmetic, but does not resolve `DocRef` to a posted receivable source or validate that the amount equals the source's outstanding balance.
- `InsW` exposes a manually editable down-payment field and passes it directly into schedule generation.
- `CshWin.PrepareInstallmentReceiptAsync` creates a receipt voucher with durable `INS:<schedule-id>` reference. It correctly does not post a journal entry during plan creation or voucher preparation.
- `JrnRp` calls `GlPosting.SyncInstallmentScheduleFromReceipt` inside the posting transaction. That method validates the customer, company, currency, receipt/refund amount and schedule cap, then recalculates schedule status from posted receipt/payment vouchers.
- The installment receipt sync does not create a `payment_allocations` row against the originating sales invoice. Consequently, installment schedule paid amounts and the invoice's `paid_amount` / reconciliation outstanding balance can diverge.
- `ReconciliationRepository.AllocateCoreAsync` already demonstrates the correct atomic allocation pattern: re-read and lock the posted payment and document, validate company/party/currency/open balance, insert the allocation, update `paid_amount`, write a document event, and commit as one transaction.
- `PartyLedger.MirrorForJournalReversal` releases normal payment allocations in the same reversal transaction. This existing logic is suitable for invoice allocations once an installment plan has a verified source-document identity.
- Standalone debt plans are not safely supported yet: a free-text reference is not proof of a posted customer debit. A dedicated source type must resolve to a posted receivable journal/document and be allocated/released with equivalent audit controls.

## Immediate safety correction

Positive manual down payments are now rejected in both `DefinitionService.CreateInstallmentAsync` and the persistence boundary `DefRp.CreateInstallmentAsync`. A typed amount must not reduce the financed balance unless it is backed by an actual posted receipt/settlement. The supported interim flow is to post the receipt first, then create the plan for the verified outstanding balance with zero manual down payment.

This is deliberately fail-closed. It prevents a plan from understating customer debt, but it does not yet implement source-linked down-payment evidence or invoice allocation.

## Additional UI safety correction

The installment editor now disables its plan fields and Create action when an existing plan is selected because there is no supported update/amendment workflow. Selecting an existing plan is therefore review-only; New returns to an editable draft when the current user has manage permission. The down-payment field remains read-only. This avoids presenting unsaved edits as if they could update a persisted plan and avoids accidental duplicate creation from a selected plan's values.

## Required implementation sequence

1. Add immutable source identity to the plan: source kind, source document ID, source company key, and display number. Do not infer identity from `DocRef`.
2. At plan creation, resolve only a posted, non-deleted receivable source for the same company, customer and currency. Compute its current outstanding amount after existing allocations/settlements. Reject an amount mismatch and any second active plan for the same source balance.
3. Support standalone debt only through an approved posted customer-debit source, not arbitrary text or an unposted journal.
4. At receipt posting, atomically update the installment schedule and allocate the same receipt amount to the plan's source. Prevent over-allocation at both source and schedule levels.
5. At approved opposite-voucher refund/reversal, release the exact source allocation and recalculate the schedule in the same transaction. Preserve the original posted voucher and allocation/reversal audit history. Cover partial refunds and multiple receipts.
6. Lock plan amount/source after the first posted collection. Any approved rescheduling must be an explicit audited amendment, never a silent rewrite.
7. Add invoice-window Installments action only after source identity and allocation behavior are complete; open the shared installment window prefilled from the posted invoice.

## Benchmark comparison guiding the design

- Microsoft Dynamics 365 Finance records customer payments and lets the user select invoices for settlement; a payment may remain unsettled and be settled later. Settlement is tied to posted customer transactions, not a free-text note.
- ERPNext Payment Entry / Payment Reconciliation requires submitted payment and invoice references for the same company and party, enforces available/outstanding amounts, supports partial allocation, and preserves the original bank/payment posting when reconciliation changes.
- Odoo supports partial invoice payments and payment matching against receivable journal items; the residual remains open until settled.
- Al Ameen ERP 10 ties customer balances to the customer's account and records receipts through receipt/payment vouchers. Its customer receivable flow generates an accounting voucher and keeps the source customer balance traceable.
- Phenix ERP v10: use the user-provided Phenix CSV/database evidence for schema and behavior comparison. Public documentation was not sufficient to assert exact installment allocation or reversal behavior; no unsupported feature claim is made here.

## Verification boundary

No build or tests were run, in line with the current instruction to defer tests. Changes were reviewed statically only. This audit is not a release acceptance or completion declaration.
