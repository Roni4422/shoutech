# Customization through settings

Owner rule (2026-12-11): ShouTech must be flexible and allow the
user to customize it through the settings. A setting is only
complete when it is persisted at the right scope and governs a
real consumer; dead toggles are defects.

## Scopes

- **Personal (per user, `UsrPref`)**: language/direction, theme,
  accent, fonts per area, number/date/time formats, warnings,
  confirmations, autocomplete/focus/tooltips, auto-save/auto-lock,
  startup behavior, price basis, card code/barcode increment.
- **Company (`company_options`, per company)**: operations lock,
  per-line requirements, duplicate material names, expiry order,
  invoice grouping, unit-change price behavior, manufacturing
  scrap method (each company follows its country's law/practice),
  and entry defaults for new invoices (warehouse, currency,
  payment kind, due days, sales rep, cost center; blank keeps
  the program/user default).
- **Company policy stores**: numbering series, tax system and
  rules, three-way-match thresholds, sales/return approvals,
  fiscal periods, POS settings and loyalty, print header/printer/
  copies, barcode template, report designer columns/formulas.

## Audit result (2026-12-11)

- `CardBarcodeIncrement` was persisted but had no consumer. It
  now governs MatCard: after a save, the following new card starts
  with the saved numeric barcode + 1 (width preserved) only when
  the user opted in. Default is off, so New still clears the
  previous barcode.
- Print, POS, numbering, tax, approval, fiscal, and barcode
  settings each have a named consumer outside Options.
- Guard: `tests/Kern.Tests/OptCustT.cs` pins the barcode toggle,
  the company entry defaults (Options -> CoOptSvc persistence ->
  InvoiceWin consumer), and migration 162 on both providers.

## Serial navigation group placement (owner 2026-12-11)

One central shape and behavior in `BaseWin`: first, previous 10,
previous, serial number, next, next 10, last, using the central
NavChevron geometries. The whole group sits at the END of the
reading direction — physical right in LTR, physical left in RTL —
pinned by the central `FlowAlign.End` binding in
`CreateRecordNumberBar`/`ApplyRecordNavigationBar`, so it mirrors
live on language switch. Windows whose header form placed the
group in a start-side cell (orders, manufacturing, cheques,
purchase requisitions) now place it in the end-side pairs; XAML
cards (material, account, category, warehouse) place it in the
end column; invoice, cash, and journal strips use the same
central end pin. Typed serial search stays search-only and a new
record opens at last + 1 in every serial window.
