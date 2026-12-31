# Unified Print Designer — comparison study and chosen pattern

Scope (owner directives 2026-12-04): one professional Print Designer
window for every printable window/document kind — each invoice type
separately, vouchers/forms, reports, labels/barcodes and the POS
family (receipts, POS reports, session outputs). Every window owns
its design file extension; importing a design for a window accepts
only that window's file and refuses another window's file. Paper
covers A4/A5/A3/Letter/Legal/custom sheet, thermal rolls and
adhesive label rolls.

## Evidence compared

### Phenix v10

- Owner-supplied video reference (2026-12-04):
  https://www.youtube.com/watch?v=3XNXL8nbPwU — "Phenix accounting
  and warehouses program — designing an invoice with the advanced
  printing system". The fetched description states the video
  explains activating the advanced printing system (FastReport),
  its basic options, and designing an invoice with that system.
  Evidence limit: only the title/description were fetched, so the
  patterns below are limited to what that description establishes.
  Functional patterns extracted (no protected windows or code
  copied):
  1. Advanced printing is an explicit mode the user activates —
     design capability is a deliberate, discoverable feature, not
     a hidden preference.
  2. The designer presents basic options first (the entry-level
     settings a user needs before detailed layout work).
  3. Invoice design is a dedicated workflow per invoice design,
     separate from day-to-day invoice entry.
- Repository Phenix evidence notes (owner photos transcribed
  under `~/workspace/research/phenix-*-2026-12-02.md`) additionally
  establish Phenix's completeness bar for options/tools depth:
  every option governs real behavior, and print designs are bound
  per document point rather than one global template.

### Al-Ameen

- Al-Ameen help text (`~/workspace/research/al-ameen-help-utf8.txt`)
  and the transcribed invoice photos establish: per-invoice-type
  print presentation, invoice print-design options, label
  printing, and paper-design references. The governing lesson is
  simplicity and strength: one obvious place to design, strong
  defaults, minimal ceremony (the product formula's POWER side).

### ERPNext

- Print Formats are tied to a DocType; the Print Format Builder
  arranges fields/columns by drag-and-drop, with custom Jinja for
  pixel-level control. Print Settings carry paper size (including
  custom millimetre sizes), repeated header/footer and letterhead;
  raw thermal printing is a first-class path. Lesson: bind the
  design to the document type, and treat thermal output as a
  designed path, not an afterthought.

### Odoo

- QWeb reports combine a report action, a template and a Paper
  Format record. Paper formats are predefined (A/B series, Legal,
  Letter, Tabloid) or custom, with margins in millimetres, page
  width/height, orientation and header spacing. Lesson: page setup
  is a reusable, explicit record separate from the layout content.

## Chosen ShouTech pattern (original form)

ShouTech's own synthesis — POWER/simple like Al-Ameen, COMPLETE
like Phenix, FLEXIBLE like Sahli Soft:

1. **One activation/entry point** (Phenix pattern 1): the ribbon
   "Print Designer" entry opens `PrnDesWin`, the unified designer.
   Basic options come first (Phenix pattern 2): target window,
   paper, size, margins, orientation, scale, copies, repeat
   header/footer, page numbers, thermal cut, label columns/gap.
   The detailed surface (Phenix pattern 3) opens from there:
   invoice bands/columns (`InvDesWin`), report columns/formulas
   (`CustomReportsWin`), barcode label elements (`BcdDesWin`),
   and the POS preview/print windows for POS targets.
2. **Target-bound designs** (ERPNext DocType lesson): every
   printable window/document kind is a `PrnTgt` with its own
   proprietary extension. Export writes that extension; the
   encrypted envelope (AES-256-GCM, integrity tag) embeds the
   target key. Import validates extension + family + embedded
   target and refuses another window's file with DSG-8102 —
   renaming a foreign file does not smuggle it in.
3. **Explicit page setup record** (Odoo Paper Format lesson):
   `PageSetup` carries paper key (A4/A5/A3/Letter/Legal/custom,
   Thermal58/80, LabelRoll), width/height mm, four margins,
   landscape, scale, copies, repeat header/footer, page numbers,
   thermal cut, label columns/gap. It persists per company:
   inside the invoice kind's default `DocDesign`, as a
   `doc_designs` page-setup row for vouchers/forms and POS
   targets, inside the default `LabelDesign` for labels, and per
   report definition for custom reports.
4. **Real print paths consume the design**: invoice print/PDF
   (`InvPrn`) sizes pages and tickets from the design; voucher
   prints apply the target setup to the print dialog; POS
   receipts use the POS receipt setup (thermal width/margins/
   copies) over the historic Options receipt settings; POS
   reports resolve their target setup into the effective report
   style in `XptServ` for print and PDF; label sheets use the
   design's roll columns/gap/cut.
5. **Governance**: designer view/manage permissions gate the
   window and saves/imports; saves and imports write a
   `PRINT_DESIGN_SAVED` security-audit entry; failures report
   through the central error catalog.

## Per-window design extensions

| Window / document kind | Extension | Stored design |
| --- | --- | --- |
| Sales invoice | `.stsi` | DocDesign (default per kind) |
| Purchase invoice | `.stpi` | DocDesign |
| Sales return | `.stsr` | DocDesign |
| Purchase return | `.stpr` | DocDesign |
| Stock entry | `.sten` | DocDesign |
| Stock exit | `.stex` | DocDesign |
| Journal voucher | `.stjv` | PageSetup row |
| Cash voucher | `.stcv` | PageSetup row |
| Cheque form | `.stch` | PageSetup row |
| POS receipt | `.stpor` | PageSetup row (thermal default 80 mm) |
| POS cash report | `.stpcr` | PageSetup row |
| POS performance report | `.stppf` | PageSetup row |
| POS session (Z) report | `.stpss` | PageSetup row |
| Custom report (per report key) | `.st` + report code | ReportDefinition |
| Barcode label | `.stld` | LabelDesign |

Legacy family files (`.stid`/`.strd` v1 envelopes without an
embedded target) still import through the legacy family path
where it remains, but target import refuses them: a window
accepts only files that prove they belong to it.

## Honest gaps

- Thermal output uses a long single page with the roll width and
  a ticket media size; true continuous pagination and physical
  cut behavior need Windows printer proof.
- QR placement remains absent (the repository has no QR encoder);
  barcode (document number) placement exists on invoices/labels.
- Report page setup is edited in the report design surface
  (per report definition), not in the unified window's form; the
  unified window routes there.
- The POS session X summary remains an on-screen summary; the
  designed session output is the Z report print/PDF path.
- POS receipt header/footer text remains governed by Options
  receipt settings; the designer governs paper/margins/copies.
- Windows visual and printer proof (Arabic + English, thermal
  and label printers) remains owed; builds and tests here do not
  prove printed output.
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

## General field-cube designer (owner 2026-12-30)

Owner correction: the barcode designer was still primitive because
adding data meant ticking checkboxes or choosing from a field list.
The designer must be general (barcode, invoices, other documents)
with a section of unified small cubes beside field names; dragging
a cube (company name, item name, item barcode) onto the canvas
creates a bound field that prints the live value.

Comparison checked 2026-12-30: FastReport data tree drags DB fields
onto bands/workspace and creates bound text components; Microsoft
Report Builder's Report Data pane drags fields to the design
surface/data regions; ZebraDesigner object toolbox objects are
clicked and dragged to the label surface with variable data sources.
ShouTech choice, own identity: one `LabelDesignSurface` palette of
searchable grouped field cubes (company/item/prices/objects for
labels; company/document/party/totals for invoices), drag-and-drop
at the drop point or double-click to add, bound FIELD/BARCODE
elements in millimetres, properties pane, real print resolution in
label renderer and invoice `InvPrn`. Checkbox field lists and the
field-picker combo are removed from the barcode designer.

Owner Phenix print-editor photos 2026-12-30 (functional reference,
own identity): element tree on canvas; Variables tab grouped
File/User, Computer, Company information (name, owner, activity,
phones, mobile, fax, P.O. box, email, website, tax number, address,
commercial/industrial register, user), Customer information (number,
barcode, name, nickname, follow-up, company, phones, fax, website,
email, region, street, city, country, address details, dealing
system, account code/name, representative), System variables;
Table Information tab lists every line field with visibility check,
reorder up/down, apply/cancel, default, always-use-default-fields,
auto-size to page, report ordering; page setup: printer (Zebra
ZD220 203dpi shown), copies, collate, separate job per copy,
conditional printing; label page type, labels across/down or by
table; page margins; custom size in cm portrait/landscape; margins
in cm; page name, page direction, roll printing, large design
height. ShouTech already had page setup/copies/collate/separate/
conditional/roll/direction/table columns; gaps closed now: label
dataset expanded from five fields to the full company/item/price
cube set, and File/Computer/Customer/company website/register
variables added with real resolvers. Customer/company fields with
no stored source are not faked as cubes.
Menus in the photos: File (new report, new page, Save Ctrl+S,
Save as, export template, import template, repair template,
Preview Ctrl+P, templates, Exit Alt+X), Edit (Undo Ctrl+Z, Redo,
Cut Ctrl+X, Copy Ctrl+C, Paste Ctrl+V, Delete, Delete page,
Select all Ctrl+A, Group, Ungroup, Edit..., Find Ctrl+F,
Replace Ctrl+R, Find next F3, Bring to front, Send to back,
Shapes...), View (toolbars, Ruler checked, Marks/guides checked,
Delete marks). ShouTech surface now has Undo/Redo/Copy/Paste
toolbar plus Ctrl+Z/Y/C/X/V/D with element snapshots and
clipboard elements; File save/export/import/preview already live
in the designer windows. Group/ungroup, find/replace in design,
rulers/guides toggles and template repair remain named gaps, not
faked.

## Designer gaps closed 2026-12-31 (group/find/guides/repair/multi-select)

Research/comparison first: FastReport designer manual — Shift+click
toggles object selection, Ctrl+drag frames a selection, Ctrl+A
select all, Group/Ungroup toolbar, rulers drag out blue guidelines
objects snap to; AccuZIP label designer — drag selection box or
Shift+click multi-select, Group joins objects to move/cut/paste as
one, snap-to-grid; label-template validation practice (Cleverence
validate_design, ZPL label lint) — clamp out-of-bounds elements,
report what was fixed vs unfixable, never silently invent data.
Functional reference only, ShouTech own identity.

Implemented centrally in `LabelDesignSurface` (serves barcode and
invoice designers) + `LabelDesign` model:
- Multi-select: Shift+click toggle, empty-canvas drag frame,
  Ctrl+A; drag/arrows/delete/copy/cut/duplicate act on the whole
  selection clamped as one body; clipboard carries the selection
  with fresh ids and remapped groups (legacy single-element
  clipboard still pastes).
- Group/ungroup: toolbar + Ctrl+G / Ctrl+Shift+G; `GroupId`
  persisted per element; clicking a grouped object selects the
  group; duplicate/paste keep a new group identity.
- Find/replace: toolbar find/replace boxes, Find next (F3),
  Ctrl+F/Ctrl+R focus, Replace current, Replace all over fixed
  text and bound field keys (keys rewritten upper-case), honest
  not-found/replaced count status.
- Rulers/guides: ruler + guides toggles; click top/left ruler to
  drop a dashed guide, guides persist in the design
  (`GuidesXmm/Ymm`, design-time only, never printed), drag snaps
  the object origin to a guide within 1 mm, Clear guides.
- Template repair: `LabelDesign.Repair()` drops null/unbound/
  broken-image elements and exact duplicates, re-ids duplicate
  ids, restores the BARCODE key, clears orphan one-member groups,
  drops out-of-range guides, clamps elements inside the label;
  toolbar button reports the fix count and is undoable.

Proof: local Release build 0/0 and new `BcdT` tests (group/guides
JSON round-trip, replace text+key, repair expected fixes, surface
guard). Tests not executed on Linux/WPF; Windows run + real
printer proof still owed. Remaining designer gaps: table-information
defaults/auto-size/order, stored-source customer/company fields,
shapes beyond text/barcode/image/line/rectangle, invoice
header/footer repeat placement.
