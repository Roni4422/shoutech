# Chart of accounts, semantic roles, and IFRS — research and chosen model

Date: 2026-12-16. Base: `reduce-latest-2026-12-04`. Compared: v3 selective
picks, Microsoft Dynamics 365 Business Central, SAP S/4HANA account
determination, ERPNext/Odoo mapping practice, IFRS 18 / IAS 7 / IAS 1.

## What the standards require

- **IFRS 18** (issued April 2024, effective for annual periods beginning
  on or after 1 January 2027, early application permitted, retrospective
  with restated comparatives) replaces IAS 1 presentation. Profit or loss
  is classified into five categories — operating (residual), investing,
  financing, income taxes, discontinued operations — with two defined
  subtotals: operating profit, and profit before financing and income
  taxes. Classification follows the nature of the asset/liability or
  transaction, not the account number. Management-defined performance
  measures are disclosed in a single note; aggregation/disaggregation
  guidance is enhanced. Sources: Deloitte practical guide, Grant Thornton
  summary, World Bank CFRR session (URLs in the work log).
- **IAS 7**: cash flows by operating/investing/financing; the indirect
  method and comparative periods are presentation-layer concerns.
- Consequence for ShouTech: statement classification must be data
  (mapping), never derived from the first digit or the code prefix —
  the exact defect class fixed by migration 177 (type from template).

## What strong ERPs do

- **SAP S/4HANA**: operating chart for daily posting, optional alternative
  (country legal) chart linked account-by-account, group chart gathering
  accounts under financial-statement items. Automatic account
  determination resolves GL accounts from rules (chart, transaction key,
  valuation class, account modifier), not from hard-coded numbers in
  posting code.
- **Business Central**: hierarchy may live in codes, but account type and
  posting groups carry meaning; consolidation maps each posting account
  to a consolidation account with a translation method; dimensions are
  preferred over proliferating accounts.
- **Mapping practice generally**: map by what actually posts to an
  account (type, normal balance, statement placement, policy), record
  cardinality and ambiguity, and prove by reconciling balances by
  statement line before/after. Names/numbers alone lose meaning.

## v3 picks assessed (selective, no full merge)

v3 separates ledger hierarchy, operational roles (`account_role`), and
statement classification (`financial_statement_account_map`, cash-flow and
closing maps, IFRS 18 categories, classified trial balance). That is the
right shape and matches the standards above. Its migration numbers
159–163 collide with this branch (163–182 already applied), so every
ported migration is renumbered from 183, both providers, idempotent,
checksums regenerated, tests ported with the code.

## Chosen ShouTech model (staged)

1. **183 — roles foundation**: `system_role` + `account_role` columns on
   `chart_of_accounts` (SQLite + PostgreSQL), backfilled for existing
   companies by code+type match only (1215 delivered-not-billed can never
   be mistaken for 1216 supplier advances), unique operational role per
   company enforced in the resolver (duplicate = hard error).
2. **Resolver**: `GlPosting` resolves operational accounts role-first
   with legacy numeric fallback only when type still matches; posting
   parents rejected, operational leaves accepted.
3. **184 — statement mapping**: financial-statement lines + account map
   (nearest-ancestor inheritance, include-descendants), cash-flow map,
   closing map; classification editor from the account card; four
   languages.
4. **IFRS 18 summary + classified trial balance**; net purchases reported
   separately from COGS. Honest gaps carried as gaps: presentation
   grouping, indirect cash-flow method, comparative periods.
5. **Neighbours re-verified each stage**: invoice/POS/purchase/GRNI
   posting, reversal, inventory–GL reconciliation (role-based control
   accounts, keeping delivered-not-billed separation), year close
   (closing map with retained-earnings 2104 fallback; inactive P&L
   balances cannot escape — fixed 2026-12-16).

Rules preserved throughout: class (صنف) ≠ itemsGroup (مجموعات المواد),
password 4 characters any mix, Western digits, central RTL, service
material never stock, stock entry/exit documents have no GL entry,
cash/credit invoice total must be > 0. Windows visual proof and live
PostgreSQL remain owed and are never claimed from a Linux build.
