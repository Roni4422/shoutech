# Free local AI assistant — 2026-12-09

## Comparison (researched before building)

| Aspect | QuickBooks in Claude (Intuit/Anthropic, Dec 2026) | Microsoft Dynamics Copilot | ShouTech (this phase) |
|---|---|---|---|
| Ask in plain language | Yes, frontier Claude in chat | Yes, embedded Copilot/agents | Yes, deterministic ar/en/fr/tr intent parsing |
| Categorize / reconcile / bills / invoices | Yes, 500+ capabilities, approval before recording | Payables/bank-rec agents propose, human reviews/posts | Proposals for categorize/reconcile/draft invoice/bill; approval required; posting stays in document windows |
| Cash / owed / reports / dashboard | Answers from QuickBooks data | Cash-flow, collections, variance | Cash, receivables, payables, sales, purchases, low stock, overdue, top customers, dashboard with interactive bar chart |
| Cost | Claude/QuickBooks plans, cloud | Copilot Credits / licenses | **Free**: local rules + indexed report queries, no paid API, works offline |
| Data leaves device | Cloud plugin | Cloud | **No**: current-company data only, nothing sent out |
| Audit | Intuit validation + approval | Approval/audit controls | `ai_assistant_audit` (migration 156): question hash, intent, proposal, validation, decision, source reference, user, company |
| Capability limit | Frontier reasoning, open-ended | Frontier + ERP agents | Honest limit: known intents only, no open-ended reasoning; numbers are computed, never invented. Optional lightweight local model may later rephrase only, never decide numbers/postings |

Sources: Intuit investor release and QuickBooks product update on
QuickBooks in Claude (approval of every change, categorize/reconcile/
bills/get paid, cash questions); Microsoft Dynamics 365 Business
Central/Finance Copilot coverage (payables agent drafts for human
review and does not post, bank reconciliation assist, Copilot
Credits). Original ShouTech design; no copied text/code.

## Implemented

- Tools ribbon → AI Assistant (`AiWin`): question box, example chips,
  answer lines, interactive bar dashboard (hover values), source
  reference, Approve/Reject proposal buttons at the bottom, full
  RTL/LTR through central shell context, 4 languages.
- `AiSvc`: fast deterministic parser first; answers reuse the same
  `Rpt` queries as reports (cash position/flow, customer/supplier
  balances, sales/purchase lists, shortages, aging, reconciliation),
  scoped to the current company by those queries.
- Company-data analysis: dashboard intent combines cash,
  receivables, payables, month sales/purchases and shortages with a
  chart; each intent returns chart data for drill-down display.
- No fake AI: unknown questions list supported asks; draft
  invoice/bill and categorize/reconcile are proposals only.
  Approval stamps the audit trace and never posts by itself.
- Migration 156 both dialects: `ai_assistant_audit`.

## Limits / owed

- Windows visual check owed (window, chart, RTL, approval flow).
- Kern.Tests execution owed on Windows CI.
- Live PostgreSQL migration run owed.
- Open-ended frontier reasoning is not claimed; a free local model
  is optional future rephrasing only if fast on the target machine.
