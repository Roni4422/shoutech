# Customer price model + price-type trim (Man 2026-12-24)

## The model

Customer price is **not** a manually entered unit column (deleted in
migration 199) and **not** a manually maintained master (the ribbon
"Customer prices" definitions window is removed). It is recorded
from the invoice: when a customer buys an item on a posted sales
invoice / POS sale at an effective unit price (net of line discount)
different from the item/unit sale price, the posting transaction
writes an append-only `cust_price_hist` row (migration 200: customer,
item, unit, price, sale price compared with, qty, invoice ref, date)
and mirrors the latest recorded price into `customer_prices`, so the
existing resolver level (b) and the invoice "Customer price" option
offer it on the next sale to the same customer. A line sold exactly
at the sale price records nothing. Sales returns write a
compensating `Return` row; a chain reversal writes `Reversal` rows
and refreshes/deactivates the mirror from the remaining posted
sales. History rows are never edited or deleted.

## Price types (Man 2026-12-24, revised same day)

Stored/basic set: 1. Sale 2. Purchase 3. Cost
(weighted-average) 4. Half-wholesale 5. Wholesale 6. Special.
History-derived, never typed: 7. **Average sale price**
(quantity-weighted posted sale lines — there is **no average
purchase price**) 8. **Last sale to customer** (latest posted
SAL/POS line, party-scoped when known) 9. **Last purchase from
supplier** (latest posted purchase line, party-scoped when
known; stored `last_purchase_cost` fallback).
Distributor and supplier prices were deleted later the same
day (migration 203) and replaced by 8 and 9.

Deleted everywhere — UI, dropdowns, columns, export and
**database** (migration 200 drops the columns, removes the
units_json keys, deletes their price-list rows and maps stored
party tiers): retail, work, export, online, minimum, approved.
The minimum-price guard rule is deleted with its type; the
margin-target and discount-limit guards remain.

Item-card units table default columns only (Man 2026-12-24):
unit, equivalent, sale (consumer), half-wholesale, wholesale,
barcode. All other unit columns (purchase, special, cost, line number) appear only when checked in
Table Properties (خصائص الجدول); the choice persists per
user/company/window.

## Information window (comprehensive, Man 2026-12-24)

One sheet per kind, properties checkable per kind and persisted:
item (identity, class, items group, barcodes, every unit with
equivalent/barcode/essential prices, stock per warehouse, reserved/
available, stock value, the prices above, last/average customer
price, buy/sell history with dates, month and all-time movement
totals, limits, tax, flags), customer/supplier (identity, group,
balance with side, debit/credit totals, movements, credit, open
amount/oldest, month amount, documents count, last transaction,
recent movements, tier/tax/registration/account/contacts/address),
account (identity, parent/children, debit/credit/balance, month
totals, recent movements, budget/side/currency/reconciliation),
plus warehouse, sales-rep and document sheets as before.

## Benchmark comparison — price types (functional reference, original implementation)

Our set: sale, purchase, cost, half-wholesale, wholesale,
special, **average sale** (no average purchase), **last sale to
customer**, **last purchase from supplier**.

| Price concept | Al-Ameen | Phenix | Sahli Soft | Microsoft Dynamics | Odoo | ERPNext | ShouTech (ours) |
|---|---|---|---|---|---|---|---|
| Sale / list | Sale price on item card | Sale price levels | Sale price | Sales price / trade agreement | Sales price + pricelists | Standard selling / price list | **Sale** |
| Purchase | Purchase price | Purchase price | Purchase price | Purchase price / trade agreement | Cost on product, vendor pricelist | Buying price list | **Purchase** |
| Cost | Cost (average) | Cost | Cost | Cost price / inventory value | Cost (AVCO/FIFO/standard) | Valuation rate | **Cost** (weighted avg) |
| Half-wholesale | Half-wholesale level | Half-wholesale | Wholesale tiers | Price groups (configurable) | Pricelist rules | Price lists (configurable) | **Half-wholesale** |
| Wholesale | Wholesale level | Wholesale | Wholesale | Price groups | Pricelist rules | Price lists | **Wholesale** |
| Special | Special/customer level | Special price | Special offers | Trade agreements | Pricelist rules/promotions | Pricing rules | **Special** |
| Distributor | Distributor level | Distributor price | Agent prices | Customer price groups | Partner pricelists | Party price lists | **Deleted** — replaced by last sale to customer |
| Supplier | Supplier price / last supplier | Supplier price | Supplier price | Vendor trade agreements | Vendor pricelist | Supplier price list | **Deleted** — replaced by last purchase from supplier |
| Average | Average cost/price inquiry | Average price in info | Averages in reports | Average cost | AVCO | Moving average | **Average sale only** (derived); no average purchase |
| Last purchase | Last purchase shown | Last purchase in info | Last purchase | Last purchase price | Last vendor price | Last purchase rate | **Last purchase** (stored basic) |
| Last sale / customer price | Last price per customer | Last sale + customer price in info | Last customer price | Customer trade agreement/history | Partner sales history | Party last rate | Derived in Info + recorded cust_price_hist |
| Retail / export / online / work / minimum / approved | Some exist as extra levels | Several extra levels | Extra levels | Configurable extra types | Configurable pricelists | Configurable lists | **Deleted** (Man 2026-12-24) |

Verdict: no basic price is missing against the six references —
every basic concept they carry (sale, purchase, cost, wholesale
tiers, special, average sale, last purchase,
last/customer price) is present; what they add beyond this is
configurable extra levels, which Man explicitly deleted. No
re-expansion. The one deliberate difference: customer price is
recorded automatically from posted invoices instead of maintained
as a manual price list/agreement, and average/last-sale/customer
figures are derived from history rather than typed.

Gap kept deliberately: no contract/pricelist-rule engine expansion
here (existing contracts/discount rules unchanged); the recorded
price is per item (unit carried in history), the mirror is per
customer+item like the resolver already expects.
