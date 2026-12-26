# Opening inventory and rollover to a new database — research and decision

Date: 2026-12-26. Owner rule (Man): opening-invoice items carry a price,
usually cost at rollover; that price must not change item-card prices.
Item cards roll with their full data, prices and units. Account and
customer cards — all cards — roll with their data, except account cards
roll without the amounts due to or from them, because the opening journal
voucher contains every account that has a debit or credit amount and is
saved with the opening goods in the new database.

## Comparison (function only, own ShouTech form)

| Program | Opening stock | Opening accounts | Cards / new file |
|---|---|---|---|
| Al-Ameen ERP 10 | Opening-goods invoices carry quantity and unit price per warehouse; the pattern may or may not generate its own entry, and the opening entry's inventory value must be reviewed against the invoice total. | Rollover writes account balances into an opening entry; final (revenue/expense) accounts marked for balancing are zeroed to profit/loss. | Rollover creates a new file for the next year, transfers cards, settings and open documents, writes opening entry + opening-goods invoices, and leaves the old file unchanged. Negative stock and unposted documents block it. |
| ERPNext | Stock Reconciliation, purpose Opening Stock: item, warehouse, quantity, valuation rate (cost, not selling price), serial/batch where tracked; difference to Temporary Opening. | Opening journal for the remaining ledgers; stock/debtors/creditors already loaded through their tools must not be entered again, so Temporary Opening ends at zero. | Master data is created/imported first; opening balances are loaded once at cutover and checked against trial balance and stock valuation. |
| Odoo | Physical inventory quantity with product cost; stock value must equal the inventory accounts in the opening entry, entered once only. | One opening journal entry with every account balance; receivable/payable totals tie to open items. | Fiscal-year start is the cleanest cutover; only balance-sheet balances carry. |
| Microsoft Dynamics 365 | Inventory opening through item movement journals against an offset, so subledger and GL agree. | Year-end close posts an Opening transaction dated the first day of the new year: balance-sheet accounts carry closing balances, income/expense restart at zero with profit/loss in retained earnings. | Control accounts (receivables, payables, bank, inventory, fixed assets) open through their subledgers, not by direct GL lines alone. |

Sources: Al-Ameen docs, "تدوير الأرصدة إلى سنة جديدة" and "إدخال المخزون
الافتتاحي" (docs.alameensoft.com); ERPNext docs, "Opening Stock"
(docs.frappe.io); Odoo opening-balances guides; Microsoft Learn,
Dynamics 365 Finance year-end close / opening balances.

## Decision for ShouTech

1. The opening-goods invoice is a stock document at cost. It does not
   generate its own journal voucher: the inventory value already sits in
   the opening journal voucher among all other account balances, so a
   second voucher would double-count inventory. (This also answers the
   owner's earlier correction: there is no invented "opening goods
   account" for a voucher to credit.)
2. Its entered/default price is cost (unit cost price, then average
   cost), never sale/purchase price, and posting it never rewrites item
   card prices, units or last-purchase cost.
3. Rollover creates a NEW database (SQLite file copy / PostgreSQL
   template copy), leaving the source database untouched. All cards and
   settings travel by that copy; transactional history does not.
4. In the new database: account cards carry no balances (party opening
   fields cleared); one posted opening journal voucher carries every
   nonzero balance-sheet account balance, with revenue/expense closed
   into retained earnings; opening-goods invoices (one per warehouse)
   carry every stocked quantity at its stock cost, posted to stock.
5. Refuse, never guess: unposted documents/journals, negative stock,
   service items holding stock, an unbalanced source ledger, a missing
   retained-earnings account when profit/loss must close, or an
   existing target database.
6. Report, do not invent: if stock value and the GL inventory balance
   differ (periodic-inventory books), both are preserved exactly and
   the difference is reported for the accountant to review, as in
   Al-Ameen's review step.

Known gap, named: open-item detail (unpaid invoices, cheques,
installments) does not travel as documents; their amounts are inside
the opening journal balances. Al-Ameen/ERPNext/Odoo transfer open
documents; that is a separate stage and must not be claimed here.
