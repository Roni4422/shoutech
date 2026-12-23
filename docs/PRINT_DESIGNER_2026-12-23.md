# Print designer comparison and decisions (2026-12-23)

Owner directive: replace More with Print in most windows; Print opens a
small Print / Design / Close window; Print choice opens the preview
window to prepare printing; Design opens the design window. A saved
design belongs to its window only, carries a special 3-letter
extension, is exported encrypted so no other program opens it, and
ShouTech opens it on any device. Table properties only adds/removes
columns.

## Comparison

| Aspect | Phenix (owner videos) | Al-Ameen | Microsoft Report Builder | ShouTech choice |
|---|---|---|---|---|
| Entry | POS definition design button; print design per document | Report/form designers per document | Ribbon + panes, design surface centre | Print button in most windows -> small Print/Design/Close window; Design bound to that window type |
| Fields | Printer, copies, collate, separate job, conditional, page type, custom cm size, margins, page name, direction, roll, background | Page setup + fields per form | Page Setup dialog: paper, orientation, margins, columns | Same field set, tidy two label+field pairs per row on the shared grid, grouped, compact 24 Arabic / 22 other |
| Variables | Tree: table info / variables; system, user, company, invoice | Dataset fields | Report Data pane, built-in fields, drag to surface | Variables tree per window dataset, double-click adds element |
| Preview | Receipt preview with company/items/summary/terms | Preview before print | Run tab: print layout, page setup, export, page navigation | Preview tab in designer; Print choice opens preview window (own Preview or central Office-like) to prepare printing |
| File | Own design files per document | Own forms | .rdl definition (plain XML) | Encrypted AES-256-GCM, program-bound key (not device, not version), exactly 3-letter extension special to the window type, embedded target key refuses another window even renamed |

Sources: owner Phenix POS videos (2026-12-17); Microsoft Learn,
Report Builder design view / pagination / variables pages (accessed
2026-12-23). Functional reference only; no copied windows or text.

## Extension codes (exactly 3 letters, unique per named type)

Sales invoice `.ssi`, purchase `.psi`, sales return `.ssr`, purchase
return `.psr`, stock entry `.sen`, stock exit `.sxt`, journal `.jrn`,
cash voucher `.csh`, cheque `.chq`, POS receipt `.por`, POS invoice
`.pos`, barcode label `.lbl`, item card `.itm`, customer `.cus`,
supplier `.sup`, account `.acc`, warehouse `.whc`, class `.cls`,
items group `.grp`, receipt voucher `.rcv`, payment voucher `.pay`,
sales order `.sor`, purchase order `.puo`, quotation `.quo`, delivery
`.dlv`, goods receipt `.grn`, manufacturing `.mfg`, stock transfer
`.stt`, stocktaking `.stk`, statements `.cst`/`.sst`/`.stm`, trial
balance `.trb`, balance sheet `.bls`, income `.inc`, tax `.tax`,
payslip `.psl`, price list `.prl`, custom report `.crp`, and the rest
in `PrnTgts.All`. Derived report/window targets encode their key hash
in 3 letters; the encrypted envelope's embedded target key is the
authority, so a renamed or colliding file is still refused by the
wrong window.

Note: extensions changed from the earlier 4-5 letter codes on owner
instruction; design files exported before 2026-12-23 carry the old
extension and must be re-exported (the encrypted payload format and
program key are unchanged, so re-export from the designer is enough).
