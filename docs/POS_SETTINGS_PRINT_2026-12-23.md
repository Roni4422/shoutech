# POS settings & printing — comparison and ledger (2026-12-23)

Owner direction: develop POS settings and printing. Functional
reference only, ShouTech identity kept.

| Area | Phenix / Al-Ameen | Microsoft Dynamics Commerce | Odoo / ERPNext POS | ShouTech now |
|---|---|---|---|---|
| Station definition | Point options, invoice types, cashbox/close accounts, currency, customer group, touch, groups, fields, design button | Register + hardware profile, dedicated payment terminal, prompt for printer/drawer station | Per-till config, payment methods/journals, warehouse, price list | Terminal definition with all of these persisted; every field has a consumer (see ledger) |
| Receipt printer | Designer: printer, copies, collate, separate job, conditional, custom cm, margins, direction, background | Network printer in hardware profile, receipt profile | ePOS 58/80mm, auto-print, gift receipt, header/footer | Designer variables + roll 58/80/custom width per terminal, copies/collate/separate/conditional/margins/direction/background, direct print to the terminal printer with no dialog, dialog fallback if printer missing |
| Cash drawer | Drawer kick via receipt printer | Drawer grouped with printer in hardware station | Link cashdrawer opens on cash payment | Per-terminal drawer printer, open-on-cash setting, permission-gated manual open |
| Customer display | — | Line display in hardware profile | Customer-facing display (second monitor / IoT) | Per-terminal enable + welcome text, live cart lines + total window |
| Barcode | Label designer, print from till | — | Label printers | Barcode printer per terminal preselected from POS Print Barcode |
| Scale label | Item code + weight/price in barcode | — | Electronic scale | Configurable scale-barcode templates (weight and price-embedded, printed total kept) |
| Payment | Split payment, method definition with commission | Dedicated terminal | Methods linked to journals, cash counting | Split payment, commission % + fixed, shortcut, reference required |
| Offline/sync | — | Offline database | Offline orders sync | Outbox sync with HMAC, idempotency, cart draft recovery |

Sources: Microsoft Learn Dynamics 365 Commerce dedicated payment
terminal / hardware station; Odoo POS hardware and settings guides
(receipt printer 58/80, link cashdrawer, customer display, gift
receipt). Phenix/Al-Ameen from owner photos/videos (functional
reference only, nothing copied).

## Ledger — setting → consumer

- Station code/name/warehouse/cash+bank accounts: session, posting.
- Closing account, sales/return/exchange doc kinds: close + documents.
- Currency: sale document currency when no session currency.
- Customer group + default customer: customer scope at the till.
- Price level, permitted users, entry password: pricing/session/entry.
- Touch, groups, fields, customized items, task rail: till surface.
- Protection + auto-lock: protection screen.
- Receipt printer + width + auto/direct print: receipt printing.
- Sale/return/gift design names: named receipt design per document.
- Drawer printer + open-on-cash: drawer kick.
- Barcode printer: Print Barcode from POS preselection.
- Customer display + text: live customer window.
- Payment methods, scale templates, sync: checkout/scan/outbox.

## DatWin sides (owner correction 2026-12-23)

Arabic: check section + preview table on the RIGHT, import/export
controls on the LEFT. English mirrors: table+check LEFT, controls
RIGHT. Columns are assigned explicitly per language because the
shell's native RTL mirroring plus WPF FlowDirection double-mirrored
the XAML order in the owner's live run.

## Gaps (honest)

- No Windows/printer/drawer/customer-display hardware proof yet.
- Network ESC/POS direct protocol (Epson ePOS) not implemented;
  printing goes through installed Windows printer queues.
- Live PostgreSQL run of migration 195 still owed.
