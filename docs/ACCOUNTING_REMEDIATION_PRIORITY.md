# Accounting Audit and Remediation Priority

**Reviewed branch:** `work/quality-gate-37-42`  
**Review baseline:** `aba9306ad98bb3f8ac05ffa0306811730826c931`  
**Review date:** 2026-12-29  
**Scope:** accounting posting, customer installments, GL/subledger linkage, financial statements, period close, and financial-analysis ratios.

This is a source-level audit snapshot, not a declaration that accounting is complete or release-ready. No build, test suite, live PostgreSQL operation, or Windows UI verification was run for this review.

## Priority order

### P0 — Protect accounting integrity

1. **Installment receipt lifecycle — code is present; external proof remains open.**
   - Installment plans are customer receivables only.
   - A due schedule row opens a prefilled customer receipt voucher. Plan creation itself does not post a journal.
   - Receipt posting updates the GL, customer party ledger, and installment schedule in the same journal transaction.
   - Partial collections, over-collection refusal, concurrent posting protection, dated FX, and refund-by-opposite-payment-voucher are represented in the current code and focused SQLite test cases.
   - Direct reversal of an installment receipt/refund is blocked. The correction is a separate opposite voucher that references the original receipt; the original posted voucher remains in history.
   - **Still not proven:** live PostgreSQL collect/refund execution, Windows WPF collect/refund/edit workflow in Arabic RTL, and a green Windows CI run that executes the focused tests.

2. **GL-to-subledger reconciliation.**
   - Require reproducible tie-outs for customer receivables to customer party ledgers, supplier payables to supplier party ledgers, stock valuation to inventory control accounts, tax summaries to posted tax-account lines, and cash/bank balances to their movement records.
   - A balanced journal alone does not prove that the correct party, invoice, stock item, tax account, or cash/bank account was affected.
   - Keep source-document identity, company scope, currency, and posting date in every reconciliation.

3. **Database/provider safety for accounting changes.**
   - Do not add installment/accounting columns outside the coordinated SQLite and PostgreSQL migration path.
   - Preserve company isolation, immutable migration identities/checksums, transaction atomicity, and existing customer data.
   - PostgreSQL backup/restore, full SQLite-to-PostgreSQL conversion cutover, and clean Windows install/upgrade/restore remain outstanding evidence.

### P1 — Correct balances and financial statements

1. **Financial Analysis liabilities/equity ratio — corrected in this pass.**
   - The previous calculation summed only Trial Balance accounts whose type was EQUITY. That omitted unclosed current-period earnings, which the Balance Sheet represents as a separate current-earnings row.
   - The ratio now reads liabilities and total equity from `RptQuery.BalanceSheetAsync(to)`, so current earnings are included. The ratio is shown as `n/a` when total equity is zero or negative, or net liabilities are negative.
   - This is a source correction only; no build or tests are claimed.

2. **Installment plan source and down-payment integrity — confirmed gap.**
   - `BuildSchedule` calculates the financed schedule as `total_amount - down_payment`.
   - Plan creation stores the plan and schedule but does not create or verify a receipt for the down payment.
   - The window's document reference is free text; the current plan repository does not persist a foreign-key link to a source sales invoice or another approved receivable.
   - **Customer master validation has now been added at the repository transaction boundary:** the selected party must be an active, non-deleted customer in the same company. The repository also rechecks plan bounds, schedule count, positive unique sequence values, and that schedule total equals the financed balance. A focused regression test was added for an unknown customer; it has not been executed.
   - Still open: source-document linkage, outstanding-balance validation, and proof that the down payment is backed by a posted receipt or documented settlement.
   - Before changing this, define whether plans must always originate from a posted sales invoice, or whether approved opening/other customer receivables may also be scheduled. In either case, a down payment must be evidenced by a posted receipt or a verifiable source-document settlement; it must not reduce the scheduled receivable merely because a number was typed.

3. **Installment plan editing — UI/service mismatch.**
   - The current `InstallmentsWin` exposes New/Create/Delete/Collect/Refund; no Edit/Save action is present.
   - `DefinitionService` and `DefinitionRepository` expose create/list/delete paths in the reviewed source; no update method was found.
   - A prior progress note describing plan edit/save is therefore not sufficient evidence that the current branch offers this workflow. Add it only with a transactional rule: plans with posted collections remain frozen unless the edit is a controlled, audited amendment that preserves posted history.

4. **Financial statement acceptance remains open.**
   - The current query layer uses posted and reversed-original journal statuses, base amounts, company scoping, opening/movement/closing trial-balance values, mapped statement lines, and a current-earnings balance-sheet row.
   - Still required across the full report family: formula-to-account mapping review, cash-flow reconciliation to opening/closing cash, AR/AP aging to control accounts, tax-to-GL tie-out, inventory valuation-to-GL tie-out, exact source drill-down, read-only enforcement, and filtered export totals.
   - Unmapped classifications must remain visible as exceptions; never silently assign them to a convenient statement category.

5. **Year-end close controls.**
   - Preserve the separation between read-only final-account reports and the posting/locking workflow.
   - Validate all periods, unposted items, closing mappings, balanced closing journal, retained earnings, period locks, next-year openings, and rerun/idempotency behavior.
   - Add a close checklist with reconciliation evidence before allowing the final close. A closing journal by itself does not prevent backdated posting.

### P2 — Operational hardening and commercial evidence

- Complete provider parity and supported upgrade/restore rehearsals without using customer databases for destructive tests.
- Verify audit events for posting, opposite-voucher corrections, permissions, exports, backup/restore, and period reopen.
- Verify role/permission enforcement at service boundaries, not only button visibility.
- Verify backup encryption, key custody, retention, and a tested restore.
- Verify Windows packaging, installer upgrade, signing, printer/PDF output, and offline operation.

## Benchmark rules used

- **Microsoft Dynamics 365 Finance:** reconcile the general ledger with AP, AR, tax, and bank subledgers; perform a mock period close and review module postings, FX revaluation, settlements, adjustments, and financial statements before locking a period.
- **ERPNext:** routine receipts/payments use Payment Entry with party, account, currency, references, and allocations; Journal Entry is for adjustments. Payment Reconciliation allocates an existing payment without creating another bank movement.
- **Odoo:** year-end review checks bank reconciliation, posted invoices/bills/payments, tax, receivables/payables, fixed assets, and lock dates. Its current-year-earnings presentation demonstrates why equity analysis must include unclosed earnings.
- **Al-Ameen ERP 10:** the available product documentation supports ledger review with opening balance and drill-through to the originating voucher, plus explicit posting/period workflows.
- **Phenix:** the evidence currently available to this review supports period/branch closing controls, but does not establish enough public detail to claim full parity for the accounting reports or posting engine. Do not invent a feature comparison.

## Next implementation sequence

1. Complete installment source-document linkage and down-payment settlement evidence; customer-master and schedule-integrity validation are now implemented.
2. Implement the approved source linkage and transactional plan amendments, coordinated with both provider migrations.
3. Build GL/subledger reconciliation checks and exception reports.
4. Complete the financial statement and cash-flow tie-out review.
5. Complete period/year-close checklist and provider-specific operational proof.
6. Run the user-requested comprehensive tests only after the accounting fixes are integrated.

## Evidence references

- GitHub issues #37–#42 remain open; issue comments record focused SQLite evidence and the remaining Windows/PostgreSQL/database/release proof.
- `docs/COMMERCIAL_QUALITY_GATE_37-42.md`
- `docs/FINANCIAL_REPORTS_STUDY.md`
- `docs/FINAL_ACCOUNTS_AND_YEAR_END_CLOSE_AUDIT.md`
- `docs/SOURCE_AWARE_ACCOUNTING_CLASSIFICATION.md`
- `docs/VOUCHER_STANDARDS.md`


## Owner decision and newly confirmed installment accounting gap — 2026-12-29

The owner approved two customer-receivable sources for installment plans:

1. A posted sales invoice. The invoice window must expose an **Installments** action beside the paid/payment area in the footer. It opens the shared installment window with the invoice number, date, customer, currency, invoice total, already-paid amount, and current open balance populated automatically. The plan is created only for the remaining receivable; source identity is a stable company-scoped document ID, not a free-text reference.
2. A separately approved customer receivable. This must be selected from a real posted customer-debit source (for example, an approved opening receivable), not entered as an arbitrary description. It needs a stable source identity, outstanding-balance validation, and an authorization/audit trail.

**New P0 defect confirmed by tracing the current code:** `ReconciliationRepository.GetOpenDocumentsAsync` computes an invoice's open amount using `sales_documents.grand_total - paid_amount - payment_allocations`. The installment receipt path currently calls `GlPosting.SyncInstallmentScheduleFromReceipt` to update the schedule, but that path does not create the corresponding `payment_allocations` row against the source invoice. Consequently, a customer can pay an installment while the invoice remains open in payment reconciliation, creating a duplicate-collection risk.

Required correction, in one transaction:
- Resolve and validate the source invoice as Posted, same company/customer/currency, not deleted, and still open.
- Create the installment plan for the verified open balance and persist its source document ID/kind/number.
- On successful receipt posting, insert the matching payment allocation against that invoice and update the installment schedule atomically. The same receipt must not remain available as an unallocated payment.
- On an approved opposite-voucher refund or reversal, release/reverse the allocation and recompute the installment schedule atomically; retain the original posted voucher.
- Prevent a second active plan from claiming the same invoice balance. Do not silently mutate an existing plan after posted collections.
- For separately approved receivables, extend the open-item reconciliation model before exposing the option. Do not simulate this with a free-text `doc_ref`.

UI placement selected: add the button next to the **Total paid** footer field, with shared language/direction styling. It is enabled only when the document is a posted sales invoice with an outstanding balance and the user has the installment-manage permission. The standalone installment screen remains the route for separately approved customer receivables.

Benchmark basis: ERPNext and Odoo attach payment schedules to invoices; Microsoft Dynamics 365 applies payment terms to sales documents; Al-Ameen 10 links receipts to the source debt and shows paid/open amounts. ShouTech should combine invoice-context convenience with durable source identity and voucher-first settlement. Phenix-specific feature parity remains unclaimed where source evidence is insufficient.

No code implementation, build, or tests are claimed by this audit note.


## Installment source-link enforcement

Migration 176 adds stable invoice source identity and refund-allocation tracking. The application now requires a posted SAL/POS invoice for new plans, validates company/customer/currency/open balance at the repository boundary, and allocates installment receipts to the invoice in the same transaction as schedule updates. Existing free-text plans are not automatically backfilled; a controlled legacy-link workflow is still required.
