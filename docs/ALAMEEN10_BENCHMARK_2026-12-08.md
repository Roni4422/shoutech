# Al-Ameen ERP 10 documentation benchmark (2026-12-08)

Source supplied by Man: https://docs.alameensoft.com/en/amn10/intro/
(intro page, version 10.1.79.764, updated 2026-12-08; 1440 guide
pages). Used as current functional benchmark evidence only. No
text, windows, or structure copied; ShouTech help and design stay
original.

## Module map vs ShouTech

| Al-Ameen 10 intro module | ShouTech coverage |
|---|---|
| Accounting: accounts, entries/vouchers, customers, financial, centers, fixed assets | Covered: chart/account card, journals/vouchers/cheques, customer/supplier cards with contacts/addresses/branches, financial statements, cost centers, fixed assets (Stages 3, 8) |
| Stock and sales: materials, bills, taxes/e-invoicing, orders | Covered: material card with units/equivalents/barcodes, purchase/sales invoices and returns, multi-tax systems, orders/quotations/delivery (Stages 1, 2, 4) |
| Production: manufacturing, job orders | Covered: BOM, work orders, material issue/return, costing (Stage 6) |
| POS and distribution: POS, restaurants, POS Pro, distribution | POS covered (Stage 5) incl. loyalty; sales representatives/commissions covered. **Gaps: restaurants, POS Pro mobile shops, distribution routes/visits/loads are not present** |
| Management and tools: users/permissions, management log/audit, files maintenance backup/restore, year end, task scheduling, messages, branches, systems/custom fields, commissions, archiving, workshops, replication, online stores, import/export | Covered: RBAC, audit/log, backup/restore with validation drill, period close/rollover, branches/cost centers, custom fields, commissions, attachments, import/export. **Gaps: server task scheduling, e-mail/SMS/WhatsApp messaging, workshops/maintenance orders, replication, Shopify/WooCommerce online stores are not present** |
| Working in the program: getting started, main window, common controls (grids/lookups/dates), reports, support, labels/printing, advanced printing, devices | Covered: company/sign-in, native-caption main window, Excel-like schedules with copy/paste/fill-down, report conditions/filters/export, unified print designer + advanced report designer, barcode labels, receipt/thermal printing (Stages 9, 11). In-app support tickets: not present |
| Help: F1 from any window, Ctrl+K full-text search | Covered: F1 opens ShouTech's own comprehensive guide at the window topic (114+ windows mapped), help full-text search, Ctrl+K command palette over ribbon commands |

## Actions from this benchmark

1. Help scope: existing-but-undocumented features (representatives,
   commissions, loyalty, attachments, custom fields, branches) now
   have original guide section 43, and F1 from RepCard/CommWin/
   LoyaltyWin/DefMgW lands on it (RepCard previously landed on an
   unrelated report topic).
2. Interface/database-link audit (`tools/fldcheck.py`,
   docs/FIELD_AUDIT_2026-12-08.md) is the ShouTech answer to the
   common-controls expectation: every field and grid cell is
   bound or functionally wired to database-backed save/query/post
   paths, with zero UI-only suspects.
3. Named product gaps above (restaurants, POS Pro, distribution
   routes, workshops, replication, online stores, messaging,
   server scheduling, in-app support tickets) are future module
   decisions for Man, not claimed as present.
