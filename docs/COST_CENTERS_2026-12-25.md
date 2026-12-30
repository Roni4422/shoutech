# Cost centers — research and design (2026-12-25)

Man: creating a cost center must create/link its accounts (expense
accounts and related accounts) in the account card.

## Comparison

| System | Model | Posting | Allocation | Reports |
|---|---|---|---|---|
| Al-Ameen V10 | Statistical account; normal / grouping / distributive types; tree | Center chosen on journal/invoice line; distributive center splits the line by % | Expense distribution report generates transfer journals (5 bases) | Center balance rolls children into parent |
| Phenix | Center card + tree, account forced to center in account card | Line-level center | Percentage distribution | Center trial / movement |
| Odoo | Analytic plan + analytic accounts (dimension beside GL) | Analytic distribution % per journal line | Distribution models | Analytic P&L |
| ERPNext | Cost Center tree per company, group vs leaf | Mandatory on P&L lines | Cost Center Allocation, dated, totals 100% | Roll-up reports |
| Microsoft Dynamics | Financial dimension in account structure | Dimension per line, mandatory rules per account | Allocation accounts/rules | Dimension statements, budget variance |

Sources: Al-Ameen docs (cost-centers overview; expense distribution),
Odoo analytic accounting docs, ERPNext cost center/allocation docs,
Dynamics financial dimensions.

## ShouTech decision

Best of both: the center stays the analytic dimension on every
journal line (no chart explosion, balances tie to GL), AND creating
a non-group center automatically creates and links two postable
accounts in the chart of accounts — `CCEXP-<code>` (EXPENSE) and
`CCREV-<code>` (REVENUE) — under the matching summary parent,
requiring the center (`cost_center_mode=Required`,
`cost_required`), following the center's name and active state.
Links persist on the center (migration 206), survive renames, and
appear on the card and the cost-center report. Group centers take
no postings and get no accounts. Allocation rules (dated, 100%)
and center report/trial already existed and remain the posting and
reporting path.
