# POS layout — screenshot structure in ShouTech identity (2026-12-17)

Owner supplied a Phenix POS screenshot as a **structure reference
only**. ShouTech keeps its own identity: central Win11 Fluent/Mica
styles, blue-gray slate POS brushes, 4 languages, whole-window RTL
in Arabic (the layout mirrors; in Arabic the command panel is on
the right exactly as in the screenshot, in LTR it mirrors to the
left), Western digits. No benchmark branding, colours or text were
copied; labels are ShouTech's localized `POS.*` keys. Owner
reinforced 2026-12-17: not 100% Phenix look — structure/functions
only. Distinctives: slate-ink header band with SHOUTECH wordmark
(not a pale strip), command panel grouped in ShouTech's own order
(Sale / Customer & user / Tools with section headers, not the
reference's uniform rainbow grid), slate/teal surfaces, ink
totals panel, mirrored LTR layout.

## Comparison: screenshot vs PosWin before vs now

| Area | Screenshot | Before | Now |
|---|---|---|---|
| Header | company-POS + invoice number | brand + scan + session | brand, company — POS centred, invoice number (preview, no allocation), session, scan row |
| Table | # / code / material / qty / unit / unit price / total | barcode / product / stock / qty / price / disc% / tax / total (no #, no unit) | # / code / material / qty / **unit** / price / disc% / tax / total; stock moved to price check + info window |
| Side commands | 16 buttons, two columns | none (summary rail tasks only) | all 16 plus class card and protection screen (18), two columns, wired (below) |
| Bottom zone | totals block, keypad, payment buttons, customer prompt + currency/rate, command stack, small icons + close, status bar | summary rail right; no keypad; no tender entry | fixed bottom zone: command stack \| customer+payment \| keypad \| totals; task rail as small-command cluster; status bar user/company/database/date-time/close |
| Totals | total qty, line discount, invoice discount, lines total, big total | subtotal, tax, bill discount, big total + words | total qty, line discount, invoice discount (editable), lines total, tax, big total + words — always visible (fixed row, table shrinks) |
| Payment | cash / credit / credit-card / K-net / Visa-Master / Total F6 | DB methods (cash/Visa/MC/mada/Amex/credit seeded; no K-Net, no generic card) | DB methods + migration 189 seeds **KNET** and **CARD** globally; Total button + **F6**; tendered amount with live change preview, carried into checkout |
| Keypad | 7-9/C, 4-6/CA, 1-3/ENT, 0/00/. | none | same grid; writes into last focused entry (scan/customer/invoice discount/tendered), ENT acts on it, C clears entry, CA cancels invoice (gated+confirmed); feeds `*`/`+` shortcut numbers too |

Benchmarks (ERPNext/Odoo/Al-Ameen/Phenix, docs/POS_FAMILY.md):
totals + pay action always on screen (kept, now as the bottom
zone), session-bound selling, held bills, split tenders and
manager correction (POS.INVOICE.CORRECT) were already ahead and
are unchanged. The screenshot's command density is what was
missing; it is now present without giving up the session/task-rail
configuration (terminal tasks render as the small-command cluster;
hiding a duplicated task is a terminal-configuration choice).

## Command wiring (no dead buttons)

Side: invoice discount (focuses discount entry, keypad-ready),
cancel invoice (manager: POS.INVOICE.DELETE or
POS.INVOICE.CORRECT, confirmed, full reset), sales return
(PosReturnWin), open drawer (**POS.DRAWER.OPEN**, migration 189,
sensitive, admin-seeded, removed from SYS_CASHIER template;
automatic kick after cash sale ungated), add customer (CstCard,
CRM.CUSTOMER.CREATE), print previous invoice (PosSalesWin
preselected to last posted bill; cashier own-bills / manager all),
information window, switch user (standalone: close → logout →
login; shell: confirmed close), price check (resolve + customer
price + tax + stock/service, no cart change), edit quantity
(POS.QUANTITY.OVERRIDE), service screen (service/non-stock
materials only, `PosProduct.IsService` from `materials.is_service`),
advanced material search (contextual material picker → scan path),
close cashbox (POS.SESSION.CLOSE; blocked with a live cart;
PosSessionWin counted close), print barcode (BarWin), material
movement (MatMoveWin), material card (MatCard opened on the
selected line).

Owner video follow-up (same day): protection screen (covers the
till, only the signed-in user's password lifts it via the real
login path, switch-user escape, sale untouched), class card
(CatWin), material partial search shows live stock balance +
retail price, customer partial search shows ledger balance +
loyalty points + price tier, customer balance/points/earn
preview under the customer entry, and invoice discount as a
keypad percent of the invoice value (% button beside the
discount entry converts percent to amount).

Bottom stack: choose customer (contextual party picker), choose
rep (sales-rep picker → `SalesRepName` on the posted document),
switch material (replace selected line, price/tax re-resolved),
print gift invoice (gift receipt: materials+quantities, **no
prices/totals/tenders**, from current cart or last posted bill),
cancel material (POS.ITEM.DELETE).

## Neighbour defects fixed

- F6 region-cycling in BaseWin swallowed the seeded Cash F6
  shortcut and would swallow Total F6: windows can now opt out
  (`RegionCycleKeyEnabled`); PosWin F6 = Total and wins over a
  configured F6 payment shortcut (reassign Cash in payment
  methods if the old meaning is wanted).
- Delete key removed a cart line ungated while the button was
  gated; Esc cleared the sale ungated; Ctrl+/− and `*` changed
  quantity ungated while the qty column was gated. All now share
  the button gates.
- Standalone confinement did not extend to modal children opened
  from the till (their shell-escape chords/Options item/Alt+X
  were live). BaseWin confinement is now inherited through the
  owner chain; Alt+X in a child no longer closes the session.

## Named gaps

- Sales rep is not persisted in the cart draft / held bill (no
  column); a crash-restore or recall loses the rep selection.
- Material movement opens unfiltered (MatMoveWin has no
  preselect-filter API); the cashier filters by material there.
- Currency/rate shows the session currency with rate 1.000 (the
  till sells in the session currency; no FX conversion at POS).
- Print-design binding for the gift receipt follows the POS
  receipt page setup; a separate gift design consumer is the
  recorded POS_FAMILY gap, unchanged.
- Windows visual/RTL/touch check owed (maximized till, Arabic
  mirroring, keypad, drawer/printer hardware).
- The bottom zone's fixed columns need roughly 1024 DIP width;
  the till opens maximized and ignores saved geometry, but a
  manually shrunk window below that clips the zone (the declared
  660x360 minimum is nominal). `tools/verify_screenfit.py` now
  asserts the side panel scrolls and totals are pinned instead
  of the old summary-rail contract.

## POS definition window vs owner video (legible only)

Tabs: point options / tasks / buying & pricing — now real tabs in
PosTermWin (options: identity, warehouse, cash/bank/closing
accounts, drawer, printer + sale/return/gift designs, sales /
returns / exchange invoice bindings, protection screen, entry
password; tasks: task grid + touch; buying & pricing: price
level, currency, customer group).

Already covered before: sales invoice binding (POS/SAL),
cashbox (cash account + drawer), closing account, currency,
customer group, touch, print (printer + designs).
Implemented from the legible fields (migration 190):
returns invoice binding (SRT — the only return kind the posting
engine issues), exchange invoice binding (POS/SAL, consumed by
PosReturnWin for the exchange sale leg, falling back to the
sales binding), protection screen enable + auto-lock minutes
(consumed at the till: command hidden when disabled, idle
auto-raise). Illegible video fields were not inferred.

Second definition video audit: station name + Latin name
(name_ar/name_en), pattern list (terminal grid, now labelled),
tabs, exit (sales) / returns invoice types, cashbox + close
account, currency, customer group and print designs were
already persisted. Implemented (migration 191): touch enable
(strip off = scan/keyboard only), show material groups (group
headings on the touch strip), customize materials (per-point
assortment table; browse strip shows only assigned materials,
typed search still reaches the catalog), POS-fields button
(customer/rep/discount visibility at the till), POS-invoice
design button (opens the invoice designer from the printing
section), explicit Edit beside New/Delete.
