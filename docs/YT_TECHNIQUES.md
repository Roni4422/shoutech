# YouTube techniques review — ERP / WPF Win11 UX / POS speed

Research date: 2026-12-16. Method: web search for YouTube programs and
techniques (video titles/descriptions/chapters as indexed), compared
against the current ShouTech code. No video content, code, or text was
copied; only the widely-used interaction technique was adapted to
ShouTech's own central entry path.

## Sources found

WPF / Windows 11 UX:

- "Empowering WPF Developers - WPF in .NET 9" (YouTube) —
  https://www.youtube.com/watch?v=4cHurZiAcSg — Fluent theme bringing
  the Windows 11 look (light/dark, system accent) to WPF.
- "WPF Tutorial in C# for Beginners (2026) — Build a Real App"
  (YouTube) — https://www.youtube.com/watch?v=lB-GKNCHekU — XAML
  layout, resource styling with one accent, MVVM commands.

POS / invoice speed (the recurring pattern in every video):

- "POS quick-add, shortcut keys and a customer display" (GridX,
  YouTube) — https://www.youtube.com/watch?v=OjGGvba46ng — F2/F4/F8/
  F10/F12, arrows, +/-, Del, star; a visible shortcut list.
- "How to Use #POSBilling Feature on myBillBook | A 2026 Demo"
  (YouTube) — https://www.youtube.com/watch?v=reYNdG-OBvY — barcode
  billing, item-first entry, keyboard shortcuts, split payments.
- "How to Make First Invoice in PharNix | Fast Pharmacy POS Billing &
  Keyboard Shortcuts" (YouTube) —
  https://www.youtube.com/watch?v=hwZyApALKxg — auto-cursor focus so
  billing never needs the mouse, Enter walks the fields.
- Arabic POS/ERP video pages found by search describe the same
  keyboard mode: cursor always in the entry box, scan adds the line,
  partial-name suggestions with arrows + Enter, and quantity typed
  before the barcode as `3*barcode` (DirectERP videos page
  https://directerp.net/videos/ ; HADAB POS https://hadabpos.com/home.html
  — "3* before the barcode = 3 pieces", Ctrl+K quick search).

ERP accounting workflow:

- "How to Create a POS Invoice in Numbers ERP" (YouTube) —
  https://www.youtube.com/watch?v=-pYPKALMGjM — defaults prefilled,
  live grand total while lines are added.
- "How to Book Purchase Bills & Adjust Debit Notes in ERP"
  (Shivaizer, YouTube) — https://www.youtube.com/watch?v=x820DNO6mWo —
  bill entry prefilled from GRN/PO, no rekeying, ageing follow-up.
- "ERPNext GitHub Tutorial: Set Up a Local Bakery Workflow"
  (YouTube) — https://www.youtube.com/watch?v=tanxhNXrJdw — linked
  documents order-to-payment, stock/ledger/receivables moving
  together.

## Audit of ShouTech against those techniques

Already present (verified in code, not re-built):

- Windows 11 Fluent/Mica styling through the central theme files,
  blue-gray accent, light/dark/high-contrast.
- Ctrl+K command palette in the main window (search windows,
  reports, settings, help; favorites/recents).
- POS keyboard flow: F2 focuses the scan box, F12 checkout, `/`
  unit chooser, `*number` set quantity, `+number` set price,
  Delete removes the line, Esc clears the sale, hold/recall,
  split tenders, auto-focus back to the scan box after each add,
  merge-by-material+unit on re-scan, live totals + amount in words.
- Invoice grid: type code/barcode/partial name, unique match fills
  in place and moves to quantity; composite scale-label barcodes
  fill the embedded weight (`TaxSvc.ParseScan`).
- Prefill/no-rekey and drill-through across the sales/purchase
  cycles (document links, GRNI, three-way match).

Gap found (present in the videos, missing in ShouTech):

1. **Quantity-prefix entry `3*barcode`** — every keyboard-mode till
   in the sources lets the cashier type the quantity, `*`, then
   scan/type the item, adding N units with one Enter. ShouTech
   required scanning N times or editing the line afterwards.
2. **The POS hotkey handler stole the `*` key** (and `/`, `+`,
   Delete, Esc) while typing in the scan box whenever a cart line
   was selected, so a quantity prefix could not even be typed, and
   Delete/Esc acted on the sale instead of the typed text.
3. **Shortcut discoverability** — the POS hint bar showed only
   "F2 Scan · F12 Checkout"; the videos all show the shortcut set
   on screen.

## Implemented (this branch)

- `TaxSvc.TryParseQuantityPrefix` + `TaxSvc.ParseScan` (central):
  `3*code`, `2.5*name`, `3×code`, Arabic-Indic digits, `,` decimal
  separator; strict validation (positive, sane ceiling, something
  after the asterisk) so ordinary codes/names are untouched.
  Because both consumers already call `ParseScan`, the POS scan
  box **and** the invoice grid/quick-search gain it with no
  per-window logic. `2*<scale label>` multiplies the embedded
  weight. Existing posting/stock/tax paths are unchanged — only
  the line quantity they already accept is filled.
- `PosWin.HandleHotkeys`: while text is being typed, Delete/Esc/
  `/`/`+`/`*` belong to the text (Esc clears the typed text first);
  with the field empty they keep their till meanings.
- Discoverability: POS hint bar, shortcut list, and scan tooltip
  now teach `3*code`, localized in en/ar/fr/tr.

## Verification

- New unit tests `tests/Kern.Tests/ScnQtyT.cs` pin the parser
  (integer/decimal/localized prefixes, and the untouched cases).
- Build and test evidence is recorded in the commit/report for
  this branch; the Windows visual/keyboard check remains Man's.
