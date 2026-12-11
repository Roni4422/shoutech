# Unified Approval Engine (migration 176)

Closes the MS-review gap "no unified approval engine, no value/role
tiers beyond purchase requisition + optional sales approval, no
approval for purchase invoice / PO / journals / payments / stock, no
amount limits / delegation / escalation / expiry".

## Benchmarks compared

- **Dynamics 365 Business Central approval workflows**: amount limits
  per approver, approver chains, delegation, approval entries.
- **ERPNext workflows**: state/transition rules per document type,
  role-based transitions.
- ShouTech's own design (not a copy): one policy per (company,
  document kind) with sequential amount-tier steps; the purchase
  requisition chain and the optional sales approval keep their native
  workflows and are not rewritten.

## Model

- Kinds: `PUR PO PRQ PRT SAL SO QUO JRN PAY RCV STK`
  (`src/Dom/Entty/Appr.cs`). Amounts judged are **base-currency**.
- Policy (`appr_policies` + `appr_steps`): enabled flag (default
  **OFF** — no policy, disabled policy, or no tier applying means
  posting behaves exactly as before 176), escalation hours, expiry
  hours, sequential steps. A step joins the chain when
  `amount >= min_amount` and `amount <= max_amount` (the approver's
  authority limit; larger amounts escalate past that step). Each step
  names an approver user and/or role and/or permission; every named
  constraint must hold.
- Request (`appr_requests` + `appr_decisions`): applicable steps are
  snapshotted at submit (`steps_json`), so policy edits never rewrite
  an in-flight chain. One decision row per step (unique constraint).
- Segregation of duties: creator and submitter can never decide,
  directly or as delegate. Permission is enforced in the service
  (`ApprSvc.DecideAsync` takes the shell permission check), not by UI.
- Delegation (`appr_delegations`): time-boxed, optionally per kind;
  the delegate must personally hold the decide permission, the
  named-user/role constraints may be satisfied by the delegator, and
  the decision records `on_behalf_of`.
- Escalation: `due_at` from policy hours; `EscalateOverdueAsync`
  flags overdue pending requests. Expiry: deciding after
  `expires_at` marks the request Expired.
- Edit-after-approval invalidates pending/approved requests in the
  edit transaction, and the posting gate re-checks the approved
  amount snapshot, so an approval never covers a changed total.
- Audit: every transition writes `AuditTx` (hash-chained security
  audit) in the caller's transaction, plus `DocEvents` for commercial
  documents (its `doc_side` CHECK admits only SALES/PURCHASE, so
  journal/voucher kinds rely on the security row).
- Errors APR-8701…8708 in the four-language catalog; permissions
  `APPROVAL.VIEW / DECIDE / POLICY.MANAGE / DELEGATE.MANAGE` seeded
  to administrators.

## Wired consumers (proof)

| Consumer | Kind | Seam |
|---|---|---|
| Native purchase invoice post | PUR | `InvRepo.Post` gate; `SaveDraft` edit invalidation |
| Chain purchase invoice (born Posted) | PUR | `OrdDcR.ConvertToInvoiceCoreAsync` gate keyed `NO:<docNo>` before insert |
| Purchase order post | PO | `OrdDcR.PostOrderAsync` gate |
| Manual journal post | JRN | `JournalRepository.PostAsync` gate (JV series) |
| Payment voucher post | PAY | same seam (PAY series) |
| Receipt voucher post | RCV | same seam (RCV series) |
| Journal/voucher draft edit | JRN/PAY/RCV | `JournalRepository.UpdateDraftAsync` invalidation |

UI: `ApprWin` (inbox, policy editor, delegations, submit) opened from
Options → company section, central styles, four languages.

## Honest gaps

- Sales kinds (SAL/SO/QUO) and PRQ keep their native approval flows;
  the engine accepts policies for them but no consumer gate is wired
  yet (double-gating the sales flow needs an owner decision).
- Stock documents (STK) and purchase returns (PRT) have policy kinds
  but no wired gate yet.
- No submit button inside InvoiceWin/JrnWin/CshWin yet; submit is via
  ApprWin's Submit tab (document key = doc id, journal guid, or
  `NO:<docNo>` for chain purchase invoices).
- Escalation flags and audits; it does not notify (no mail/outbox
  hook) and does not auto-reassign.
- Windows visual/RTL check and live PostgreSQL run still owed.
