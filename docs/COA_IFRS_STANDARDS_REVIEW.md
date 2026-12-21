# ShouTech Chart of Accounts — IFRS and ERP Benchmark Review

Status: implementation review for branch `v3`.

## Design decisions

1. Preserve ShouTech's six protected, non-posting roots:
   - Assets
   - Liabilities
   - Net Revenues
   - Net Purchases
   - General Expenses
   - Closing Accounts
2. Do not treat account numbers as international standards. Keep existing numbers where possible; local and industry templates may use their own codes.
3. Keep three separate concepts:
   - Ledger hierarchy and posting eligibility.
   - Operational account roles (cash, bank, receivable, payable, control accounts, etc.).
   - Financial-statement, cash-flow, and closing classifications.
4. Keep the simplified chart compact and populated. It is not a blank chart and retains the six roots and essential classifications. Users may remove unused detail accounts and customize it.
5. Provide country and industry templates for additional depth; the simple chart must not be bloated with every specialist account.
6. Keep mappings company-scoped and editable without changing ledger account numbers.

## Standards coverage in full templates

| Reference | Required account concepts | Template coverage |
|---|---|---|
| IAS 1 / IFRS 18 | Current/non-current assets and liabilities, equity, P&L presentation categories and subtotals | Existing classification groups and independent statement mappings; full IFRS 18 statement subtotals remain a report-layer task |
| IAS 2 | Raw materials, work in progress, finished goods, inventory valuation | General inventory accounts; raw materials, WIP and finished goods in industrial and job-order templates |
| IAS 16 | Land, buildings, equipment, accumulated depreciation, depreciation expense, disposals | Existing fixed-asset hierarchy and contra-asset accumulated depreciation |
| IFRS 15 | Contract assets and contract liabilities, revenue | Contract asset/liability accounts added to full commercial and industrial templates; revenue accounts retained |
| IFRS 9 | Cash, banks, receivables, expected-credit-loss allowance and impairment expense | Allowance for expected credit losses added to full templates; receivable control accounts remain separate from party subledgers |
| IFRS 16 | Right-of-use assets and lease liabilities | Existing accounts retained in full templates |
| IAS 12 | Current and deferred tax assets/liabilities and tax expense | Deferred tax assets, liabilities and expense added to full templates; local Zakat/tax accounts retained where applicable |
| IAS 7 | Operating, investing and financing cash flows | Independent cash-flow map per account; defaults distinguish financing costs and investment income; tax and employee-benefit balances default to operating |
| IAS 19 | Employee benefit obligations | Employee-benefit obligation account added to full templates |

### Template policy

- Full commercial and industrial templates receive the specialist accounts above.
- Where account 5218 duplicated current income-tax expense, it is now the deferred income-tax expense account; where 5218 is already a local Zakat or other-tax account, that local meaning is retained and deferred tax expense uses 5290.
- Industrial and job-order inventory codes are preserved. Contract assets use a free code rather than replacing an existing WIP or finished-goods account.
- The minimal `simple` and `simple-french` templates remain minimal; the management-accounting `profit-centers` template remains separate.
- Existing IDs and account codes are not renumbered. New account IDs are unique within each template and parent references are validated.

## Financial classification behavior

The account classification editor is opened from the account-card header. It maintains separate mappings for:

- Statement of financial position (SFP).
- Profit or loss (PL), including revenue, cost of sales, operating, investing, financing, income tax and discontinued operations categories.
- Changes in equity (SOCE).
- Cash-flow activity (operating, investing, financing).
- Closing role (revenue, expense, retained earnings, owner distributions).

The editor limits choices by account type. For example, an asset cannot be mapped to an equity line, and an expense cannot be mapped to a revenue line. Cash/bank accounts are not assigned as cash-flow counterpart accounts.

Company-creation defaults use account hierarchy, account type and account name:
- Direct cost-of-sales accounts map to COST_OF_SALES; accounts under Net Purchases map to a separate PURCHASES line. Net purchases are never assumed to equal cost of sales.
- Finance costs and interest expense map to financing.
- Investment income and dividend income map to investing.
- Current/deferred income tax maps to INCOME_TAX. Zakat is a local tax expense, not automatically an IAS 12 income-tax line, so it defaults to OPERATING unless the company changes its classification.
- Gains and losses on disposal of property, plant and equipment use dedicated disposal accounts and are never mapped to the sales-revenue line. Under IFRS 18, disposal gains/losses on assets used in operations may be presented in the operating category; that category is not synonymous with revenue. Disposal of investment assets is classified according to the investing category. IAS 16.68 explicitly prohibits classifying a PPE derecognition gain as revenue.
- Short-term investments and loan receivables default to investing cash flow; short-term borrowings and current lease liabilities default to financing. Deferred-tax and employee-benefit balances default to operating rather than being misclassified solely because they are non-current.

The balance-sheet, profit-or-loss, cash-flow and closing report data sources now expose their mapped line/activity/closing role. The classified trial balance is available as `GL.CLASSIFIED_TRIAL_BALANCE` and flags missing mappings. The current cash-flow report path is direct-method; the editor does not offer an indirect-method choice until the indirect calculation is implemented.

## ERP benchmark comparison

| Product | Documented design | ShouTech decision |
|---|---|---|
| Al Ameen ERP 10 | Financial-statement classification is distinct from the account tree; a final-account setting determines the statement, an account classification determines the line, and cash-flow classification is separate. Parent classification can be copied to a child and optionally propagated to descendants. A classified trial balance exposes accounts that have not been mapped. | ShouTech now separates mappings from ledger roles and account numbers. Parent propagation and a classified trial-balance audit are still required to reach parity. |
| Phenix 10 (United Systems public product material) | Describes ordinary posting accounts, aggregate non-posting accounts and closing accounts; country-specific ready charts and a blank-chart option are advertised. | ShouTech preserves posting/group/closing separation but retains the user's decision to ship a populated simple chart rather than a blank option. |
| ERPNext | Group accounts organize the tree and cannot receive GL entries; ledger accounts are posting leaves. Account types influence transaction behavior; dimensions are preferred for analysis by branch, department, project or cost center. | ShouTech keeps the same group-vs-posting rule and must keep operational dimensions separate from the ledger tree. |
| Odoo 18/19 | Country selection installs a fiscal-localization package containing a standard chart; account types affect legal reports, year-end closing and opening entries. Reports support drill-down and period comparisons. | ShouTech keeps company-specific local templates and editable mappings; report drill-down and comparison periods remain improvement targets. |
| Microsoft Dynamics 365 Finance | Main accounts are combined with financial dimensions through account structures and advanced rules; dimensions can be fixed, defaulted or required. | Do not encode department, branch, project or cost center into account numbers. Keep them as separate dimensions and validation rules. |
| SAP S/4HANA | Separates operating, group and alternative/local charts of accounts; financial statement versions map accounts for local and group reporting. | The current template set covers local/industry starting points. Group-chart and multi-company consolidation mapping are future enterprise capabilities, not a reason to change the six roots. |

## v3 implementation update (2026-12-15)

- The profit-or-loss line catalog now seeds `PURCHASES` separately from
  `COST_OF_SALES`. The line uses the existing localized
  `FinancialStatements.Purchases` label and is added through the
  idempotent company-default seeding path, so existing companies receive
  it when defaults are ensured.
- `IncomeStatementTotals` now exposes `NetPurchases` separately. The
  calculation nets debit/credit balances assigned to `PURCHASES` and
  does not add them to cost of sales or gross profit. Periodic-inventory
  cost of sales still requires the separate opening/closing inventory
  calculation; it is not inferred from net purchases alone.
- Account classification now resolves the nearest applicable ancestor
  mapping when the selected account has no direct mapping. The editor
  therefore displays the same inherited classification that the
  classified reports already apply, while a direct child mapping still
  takes precedence. The existing include-descendants option controls
  whether an ancestor mapping is inherited.

- A separate report source `GL.PROFIT_OR_LOSS_SUMMARY` is now registered
  in the system report catalog. It exposes the IFRS 18 subtotal rows
  (gross profit, operating profit, profit before financing and income
  taxes, profit before tax, and profit for the period), plus net
  purchases and unmapped revenue/expense balances. The existing
  `GL.PROFIT_OR_LOSS` source remains the account-level detail report.

## Inventory accounting boundary confirmed in source (2026-12-15)

The source audit confirms that ShouTech already has a perpetual stock-valuation path:

- `StockValuationEngine` is the shared movement writer and records the applied valuation rate, signed movement cost, quantity/value after movement, and valuation-method snapshot in `cls_stock_movements`.
- `ValuationMath` currently supports five material-level cost methods: `WeightedAvg`, `FIFO`, `LIFO`, `Standard`, and `LastPurchase`. These select how a stock issue is valued; they do not select periodic versus perpetual inventory accounting.
- The engine updates stock balances and cost layers as part of the posting transaction. Landed-cost adjustments split the allocation between inventory still on hand and stock already consumed, with reversal data retained for exact unwind.
- No company-level periodic/perpetual accounting-mode setting was found in the inspected company setup model or the valuation-method contract. The current engine is therefore evidence of perpetual movement valuation, not evidence that a selectable periodic accounting mode exists.

Implementation rule: do not calculate periodic cost of sales by merely renaming a cost method or by adding net purchases to the existing perpetual COGS. A true periodic mode needs a company accounting-policy setting, period-boundary inventory valuation (including opening and closing stock), a controlled period-end adjustment/posting, and reconciliation against the stock subledger. It must be implemented consistently for SQLite and PostgreSQL and must not double-count COGS already posted by perpetual movements.

## Remaining acceptance work

These are explicit gaps; the presence of mapping tables alone is not enough to call the financial statements IFRS-ready:

1. The IFRS 18 subtotal report source is now registered and exposes the required main subtotals. Remaining work is presentation grouping, entity-specific category overrides for entities whose main business is investing or providing finance, and full report reconciliation against real period data.
2. Complete periodic-inventory accounting as a distinct company policy and period-end workflow. The existing perpetual engine is confirmed in source; its five valuation methods are material-level cost methods, not periodic/perpetual switches. A periodic workflow must calculate opening inventory + net purchases + eligible direct costs - closing inventory, post a controlled adjustment, and reconcile against the inventory subledger without double-counting perpetual COGS. The NET_PURCHASES line must not be folded into COST_OF_SALES before that workflow is implemented.
3. The report resolver and account editor now support nearest-ancestor defaulting, with direct child mappings taking precedence and the parent include-descendants flag controlling inheritance. A separate materialized copy-to-descendants action is not required for reporting and remains unimplemented; if added later, it must be permission-checked and must preview/confirm any descendant mappings it would replace.
4. Implement and test the indirect cash-flow method before offering it in the UI.
5. Add report drill-down and comparative-period support.
6. Validate country-specific statutory forms and tax treatment separately; IFRS account coverage is not a substitute for local tax compliance.

## Primary references

- IFRS Foundation — IFRS 18: https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/
- ERPNext — Chart of Accounts: https://docs.frappe.io/erpnext/chart-of-accounts
- Odoo 18 — Chart of Accounts: https://www.odoo.com/documentation/18.0/applications/finance/accounting/get_started/chart_of_accounts.html
- Odoo 18 — Fiscal localizations: https://www.odoo.com/documentation/18.0/applications/finance/fiscal_localizations.html
- Microsoft Learn — Plan your chart of accounts: https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/plan-chart-of-accounts
- Microsoft Learn — Financial dimensions and posting: https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/default-dimensions
- SAP Help — Chart of Accounts: https://help.sap.com/docs/SAP_S4HANA_CLOUD/0fa84c9d9c634132b7c4abb9ffdd8f06/cb9b75f01584475fa04952c11a67f9fc.html
- SAP Help — Chart of Accounts: Different Types: https://help.sap.com/docs/SAP_S4HANA_CLOUD/0fa84c9d9c634132b7c4abb9ffdd8f06/32ed3c6435ea46afb4dbab6839fabe8e.html
- Al Ameen ERP 10 — Financial statements overview: https://docs.alameensoft.com/amn10/financial/financial-statements-overview/
- United Systems — Phenix 10 accounting management overview: https://unitedsys.net/blogs/phenix-10-erp/accounting-management-system

Note: the Phenix comparison is based on United Systems' public product article; detailed behavior not documented there is not inferred. The Al Ameen comparison uses the current ERP 10 documentation, not older-generation help files.


## Operational posting roles

The ledger code is company-configurable; document posting must not assume one universal account number. New templates seed unique operational account-role values for sales revenue/returns/discounts, purchases/returns/discounts, cost of goods sold, purchase-price variance, other income, foreign-exchange losses, depreciation, supplier advances, and manufacturing accounts. Posting resolves the role first. A legacy numeric code is accepted only when its account type and account name still match, preventing a code such as 1215 (stock delivered but not billed in current templates) from being mistaken for supplier advances.

The simplified chart includes the standard posting roles needed by ordinary sales, purchases, settlement discounts, other income, foreign-exchange losses, and depreciation. It is simplified in detail, not missing operational defaults. Its French account names are stored in the same template; the duplicate French-only template has been consolidated.

Al-Ameen's ready continuous-inventory chart is a useful benchmark because its ready chart is pre-classified (the product help describes 34 classification details); ShouTech keeps that separation but stores classifications and operational roles independently of the ledger hierarchy. ERPNext and Odoo likewise distinguish group accounts from ledger accounts and use account types for report behavior; Dynamics separates main accounts from financial dimensions. Phenix's public v10 material confirms the staged setup of chart accounts, activity accounts, opening balances, and item-account links, but its detailed field-level behavior remains unverified.

## Primary standards references

- [IAS 1 — Presentation of Financial Statements](https://www.ifrs.org/issued-standards/list-of-standards/ias-1-presentation-of-financial-statements/)
- [IFRS 18 — Presentation and Disclosure in Financial Statements](https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/)
- [IAS 2 — Inventories](https://www.ifrs.org/issued-standards/list-of-standards/ias-2-inventories/)
- [IAS 16 — Property, Plant and Equipment](https://www.ifrs.org/issued-standards/list-of-standards/ias-16-property-plant-and-equipment/)
- [IFRS 15 — Revenue from Contracts with Customers](https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/)
- [IFRS 9 — Financial Instruments](https://www.ifrs.org/issued-standards/list-of-standards/ifrs-9-financial-instruments/)
- [IFRS 16 — Leases](https://www.ifrs.org/issued-standards/list-of-standards/ifrs-16-leases/)
- [IAS 12 — Income Taxes](https://www.ifrs.org/issued-standards/list-of-standards/ias-12-income-taxes/)
- [IAS 7 — Statement of Cash Flows](https://www.ifrs.org/issued-standards/list-of-standards/ias-7-statement-of-cash-flows/)
- [IAS 19 — Employee Benefits](https://www.ifrs.org/issued-standards/list-of-standards/ias-19-employee-benefits/)


## Inventory reconciliation correction (2026-12-16)

- The `GL.INVENTORY_RECONCILIATION` query now binds its as-of date using the `$asOfText` parameter referenced by the movement query. This removes a runtime missing-parameter failure.
- The stock-subledger total now sums the signed `cls_stock_movements.cost_amount` written by `StockValuationEngine`. This is the authoritative movement value used by the stock-balance invariant; quantity multiplied by unit cost remains only as a compatibility fallback for legacy rows where `cost_amount` is null.
- The PostgreSQL soft-delete predicate now rewrites the correct `m` alias.
- This fixes the reconciliation query only. It does not add periodic inventory accounting or prove that the GL control-account set is correctly mapped for every customized chart. Those remain separate acceptance items.


## Periodic/perpetual posting-path audit (2026-12-16)

The source review shows why a company-level mode cannot safely be implemented as a setting alone:

- Commercial posting in `InvRepo` writes stock movements through `StkPost` and the shared valuation engine in the same transaction as the GL entry. Sales invoices and POS sales then call `AddCogs` using the signed movement `cost_amount`; sales returns reverse the corresponding cost leg. POS deliberately shares this path rather than maintaining a separate COGS implementation.
- The `PurchaseInvoice` GL branch debits each material's purchase account (or the configured purchase default), while `StkPost` also writes the stock-subledger receipt. Receipt/invoice matching adds GRNI and purchase-price-variance clearing. A switch must therefore define direct invoices, matched receipts, invoice matching, returns, and reversals together; changing only sales COGS would create a hybrid P&L.
- Manufacturing is a separate integrated flow: `MfgOdR` records raw-material consumption and finished-goods movements through `StockValuationEngine`, while posting WIP, inventory, applied overhead, and variance journals through `GlPosting`. Periodic-mode behavior must preserve WIP and finished-goods accounting and cannot be implemented by bypassing the shared stock engine.
- Delivery notes, stock returns, landed-cost allocations, opening stock, counts, transfers, and reversals also affect either the inventory subledger or control accounts and must be included in the same policy matrix.

Implementation gate: first define and enforce one company-scoped posting policy for every document family on both SQLite and PostgreSQL, including the exact purchase/GRNI and manufacturing treatment. Only then add the period-end COGS calculation and idempotent adjustment. Until that matrix exists, the existing movement valuation and the P&L posting path must not be relabelled as a selectable periodic/perpetual mode.


## Inventory control-account classification correction (2026-12-16)

The reconciliation report must not query `chart_of_accounts.card_type`: neither provider migration defines that column. The canonical company-creation path persists the template's `systemRole` into `chart_of_accounts.system_role`; templates place `SYSTEM_CLASS_INVENTORY` on the inventory grouping account. The report therefore expands that role recursively to all descendants, with explicit inventory-related `account_role` values as a fallback for customized charts. This avoids fixed account codes and does not sweep unrelated assets into the reconciliation. The query ensures the role columns exist before reading them. SQLite/PostgreSQL runtime verification and customized-chart acceptance tests remain open.


## Inventory chart-role resolution (2026-12-16)

Template inspection confirmed that the chart templates do not persist a `card_type` column. They persist `SYSTEM_CLASS_INVENTORY` on the inventory grouping account (for example, the inventory class node), while descendant posting accounts may have no `account_role` at all. The company-creation path copies `systemRole` from the selected template into `chart_of_accounts.system_role`.

The reconciliation query now recursively expands the company-scoped `SYSTEM_CLASS_INVENTORY` node to its descendant accounts. It also accepts explicit inventory-related `account_role` values for custom charts whose inventory accounts are outside that hierarchy. This supports simple, perpetual, industrial, and job-order template structures without fixed account codes. It deliberately does not use the generic `ASSET` role, which would incorrectly include cash, receivables, and other assets.

Runtime validation is still required on SQLite and PostgreSQL, including a custom chart with explicitly tagged inventory accounts and a chart with nested inventory subgroups.


## Periodic/perpetual accounting policy matrix (2026-12-16)

This matrix separates current source behavior from the behavior a true company-level accounting mode must enforce. The valuation engine's perpetual movement costing is not itself proof of perpetual GL accounting.

| Business event | Current source behavior | Perpetual GL policy | Periodic GL policy / required change |
|---|---|---|---|
| Sales invoice and POS sale | InvPostingPolicy enables GL, party ledger, stock and settlement. Stock issue is valued by StockValuationEngine; AddCogs posts signed movement cost. POS uses the same InvRepo.Post path. | Keep movement-based Dr COGS / Cr inventory in the same transaction. | Suppress sale-time COGS while retaining quantity and valuation movements. Recognize COGS once through the period adjustment. |
| Sales return and POS refund | Stock is re-entered and COGS is reversed through the same movement-cost path; POS returns use SalesReturn. | Reverse original cost effect at returned item's accepted valuation, with existing damaged/returned disposition rules. | Do not reverse COGS that was not posted at sale. Revenue, tax, refund and stock-return effects remain; closing valuation includes accepted returned stock. |
| Direct purchase invoice | Generic posting records stock receipt and debits each material's acc_purchase or the configured Purchases default; payable/settlement and tax are posted. | Debit inventory control (or a documented clearing account) for stockable goods, not a purchases P&L account. Non-stock goods remain purchases/expense. | Stockable goods debit net-purchases/eligible-cost accounts; supplier liability, tax, discounts and non-stock expense remain separate. |
| PO receipt before invoice | OrderDocumentRepository records stock and posts Dr Inventory / Cr GRNI for stockable lines; non-stock lines use Purchases. | Keep inventory/GRNI accrual. Invoice matching clears GRNI and records purchase-price variance. | Debit purchases/eligible-cost clearing and credit GRNI at receipt; invoice clears GRNI and allocates variance to purchases/variance, never inventory asset by default. |
| Purchase invoice matching | Match repository maintains receipt/invoice allocation and GRNI/PPV clearing; coordinate with direct invoices. | Receipt accrual is cleared once; inventory and PPV reconcile to valued receipt. | GRNI clears once; net purchases and eligible direct costs accumulate for period COGS. |
| Purchase return / receipt return | Generic purchase returns use purchase-return contra accounts or mirror original invoice reversals; receipt returns unwind stock, GRNI and PPV in matched-receipt path. | Reverse inventory/GRNI and original PPV allocation at source valuation. | Reduce purchases/returns and GRNI consistently; do not credit inventory asset for a purchase expensed to purchases. |
| Delivery note | Commercial chain issues stock before invoice; linked invoice avoids a second stock issue. Cost recognition needs an explicit policy row. | Recognize COGS once at stock-issue event; linked invoice must not repeat it. | No COGS at delivery; linked invoice remains revenue/receivable only. Period adjustment recognizes COGS once. |
| Opening stock | OpeningStock is stock-only in InvPostingPolicy; writes movements but no GL through generic invoice builder. | Require opening inventory journal/balance import matching opening movement value. | Require opening inventory balance and period opening-stock bridge; never infer opening balance from purchases. |
| StockIn / StockOut | Stock-only movement; no generic GL. | Valuation changes affecting inventory control need a matching adjustment journal or explicit non-financial movement classification. | Track quantity changes in subledger; financial write-offs/surpluses feed periodic count/closing adjustment. |
| Transfer | Dedicated two-sided value-conserving stock engine; no GL. | No net GL effect when warehouses share the same inventory control account; otherwise inter-warehouse mapping is required. | No net P&L effect; location movement remains in subledger. |
| Inventory count | Dedicated delta-only stock engine; no GL through generic path. | Count variance must post to inventory and an approved gain/loss/variance account. | Count establishes closing quantities/valuation; approved write-offs/shrinkage enter closing adjustment or a controlled loss journal, never both. |
| Landed cost | Valuation engine splits allocation between stock on hand and consumed stock; GL counterpart and reversal data exist. | Capitalize on-hand share to inventory; expense consumed share to COGS/variance. | Accumulate eligible landed costs into net purchases/eligible costs; closing inventory allocation reduces COGS. Reverse the original split exactly. |
| Manufacturing issue, WIP, completion, scrap and reversal | MfgOdR uses stock valuation movements and separate GL postings for WIP, inventory, overhead and variance. | Preserve WIP/finished-goods cost flow; sales COGS is recognized when finished goods leave stock. | A global periodic switch cannot suppress all manufacturing postings. Raw materials, WIP and finished goods remain costed and reconciled; periodic treatment must be scoped to saleable finished goods/COGS or manufacturing companies must remain perpetual. |
| Year-end close | ClsSrv creates the income-statement closing journal; it does not create or require periodic inventory/COGS adjustment. | Reconcile inventory control to valued subledger before closing revenue/expense accounts. | Post and approve periodic COGS/closing-stock adjustment before ClsSrv; reject missing, stale, duplicate or unreconciled adjustment. |

### Decisions required before adding the mode switch

1. Default the company setting to the currently supported posting policy; make it effective-dated and immutable for a period after the first stock/GL posting. A mode change is an approved accounting-policy event, not a cosmetic preference.
2. Direct purchase-invoice posting and receipt/invoice matching must share one policy service. The current direct invoice's Purchases debit cannot be assumed to be an inventory asset debit.
3. Distinguish stockable from non-stock/service lines and preserve material account overrides, currency conversion, tax, discounts, GRNI, PPV and reversals.
4. Manufacturing needs a scoped policy decision. A blanket periodic switch that suppresses raw-material/WIP/finished-goods accounting is not acceptable.
5. Make reconciliation mode-aware: in periodic mode, subledger and GL may differ between adjustments; show the pending periodic bridge rather than a false mismatch.
6. Make period-end adjustment idempotent by company + fiscal period + policy version + valuation snapshot. Recalculation requires controlled reversal/replacement, approval, audit and period lock.
7. Enforce close sequence in ClsSrv: freeze/validate stock movements -> take closing valuation snapshot -> post periodic adjustment -> reconcile stock/GL -> close income statement -> carry forward balance-sheet accounts.

Status: source audit and policy requirements are documented; the periodic/perpetual setting, posting branches, period-end adjustment, close guard, provider migrations and automated tests are not implemented. Do not mark this phase complete.


## Fixed-asset disposal accounting correction (2026-12-21)

- IAS 16.67-71 requires derecognition of the carrying amount on disposal and recognition in profit or loss of the difference between net disposal proceeds and carrying amount. IAS 16.68 expressly prohibits classifying the gain as revenue. The narrow IAS 16.68A exception applies to entities that routinely sell former rental PPE in their ordinary activities: those assets are transferred to inventory and the subsequent sale is revenue under IFRS 15.
- Do not conflate the profit-or-loss category with the revenue line. Under IFRS 18.B60, a gain or loss on disposal of property, plant and equipment is classified in the operating category for an ordinary non-financial entity; it is still a disposal gain/loss, not sales revenue or operating revenue. Entities whose main business is investing or financing require the IFRS 18 category analysis rather than a universal default.
- IAS 7.14-16 classifies cash receipts from sales of PPE as investing cash flows. The cash-flow engine now seeds investing mappings for postable fixed-asset descendants and the disposal gain/loss roles; the indirect cash-flow reconciliation still needs an explicit adjustment that removes the gain/loss from operating profit and reports gross proceeds as investing receipts. The receivable recognition date and the cash collection date must not be conflated.
- The Gulf template places other income and capital gains in a separate non-sales branch, gives the fixed-asset disposal gain account the explicit `ASSET_DISPOSAL_GAIN` operational role, and adds a separate `ASSET_DISPOSAL_LOSS` posting account.
- These roles are distinct from `SALES_REVENUE` and `OTHER_INCOME`; the GL posting constants resolve them independently. Company financial-statement defaults map both disposal roles to the IFRS 18 `OPERATING` category, never the `REVENUE` line, and preserve explicit user mappings.
- The asset card and application service reject direct transitions to `Disposed`; repository-level lifecycle checks now also reject edits to a disposed asset and depreciation postings after disposal. The depreciation journal now uses the company's configured base currency rather than a hard-coded currency.
- The disposal calculator now keeps gross sale proceeds and disposal costs as separate journal legs: debit the proceeds settlement account, credit the costs settlement account, then derecognize cost and accumulated depreciation and recognize the net gain/loss. The same settlement account may be used for both legs when costs are paid from sale proceeds; this prevents a gross receipt from being silently replaced with a net amount.
- The disposal calculator exists, but a complete posted disposal transaction is not yet implemented. Do not treat the disposal workflow as complete until its persistence, balanced GL posting, reversal, cash/receivable integration, audit, and SQLite/PostgreSQL tests are present.

## Primary references for fixed-asset disposal

- IFRS Foundation, IAS 16 paragraphs 67-72: https://www.ifrs.org/content/dam/ifrs/publications/pdf-standards/english/2021/issued/part-a/ias-16-property-plant-and-equipment.pdf
- IFRS 18.B60 disposal gains/losses category guidance: https://www.faronline.se/dokument/ifrs-english/ifrs/ifrs0018_eng/
- IFRS Foundation, IAS 7 cash-flow classification: https://www.ifrs.org/issued-standards/list-of-standards/ias-7-statement-of-cash-flows.html


## Other income, interest and foreign-exchange gains (2026-12-21)

The revenue ledger must distinguish revenue from the entity's ordinary sales activity from other income. The Gulf chart retains account role `OTHER_INCOME` for incidental or ancillary income (for example, selling flowers grown on the entity's premises when the entity's main business is vehicle trading). This balance is not added to the sales-revenue account or sales-volume KPIs.

The Gulf template now provides separate posting accounts for:

- `OTHER_INCOME` — incidental/ancillary income, defaulted to the IFRS 18 operating category, never the sales-revenue line.
- `INTEREST_INCOME` — interest income, defaulted to the investing category for an ordinary non-financial entity. An entity whose main business is investing or providing finance may require a different IFRS 18 presentation.
- `FOREIGN_EXCHANGE_GAINS` — a dedicated ledger account for exchange gains. Its final statement category must follow the underlying monetary item/transaction (for example, trade receivables/payables versus financing balances); the account role alone must not be treated as proof that every FX gain belongs to one universal category.
- `ASSET_DISPOSAL_GAIN` / `ASSET_DISPOSAL_LOSS` — disposal gains/losses remain separate from both sales and ordinary other income.

The account-level default mappings are inserted only when no mapping already exists, preserving company-specific classifications. The foreign-exchange gain account is intentionally not assigned a universal PL category by this default seeding path: companies must map it according to the source of the exchange difference, or use separate source-specific accounts where a single account would conceal materially different presentation categories.

Operational boundary: buying or selling fixed assets stays in the fixed-asset/investing workflow, never in inventory purchases or material sales. Interest receipts and proceeds from disposal of PPE also require their own cash-flow treatment; profit-or-loss mapping must not be reused as a cash-flow classification.

Acceptance checks:
1. Other income does not increase sales revenue, sales quantity, sales margin, or customer sales analysis.
2. Interest income is not sales revenue and is separately visible in the profit-or-loss detail.
3. Foreign-exchange gains are separately identifiable and can be classified by source without forcing all FX differences into one category.
4. Asset-disposal gains remain outside sales and ordinary other income.
5. Existing company mappings are not overwritten when defaults are ensured.
