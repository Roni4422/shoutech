# Barcode designer — research and template contract (2026-12-26)

Owner requirement: the barcode design is a **template**. It must carry
company name, barcode number, prices, company data and item data; the
barcode size/shape must be controllable. At print time the user writes
the item name in Print Barcode, changes the unit when the item has
several units, enters the copy count in the next column, may queue many
items, and the program applies the template to each item for its copy
count and sends the labels to the printer.

## What the comparison showed

- **Al-Ameen ERP 10** (official docs, labels printing): paper design and
  label design are separate; a label field can be the item barcode
  (symbology choice, show text under the bars, drag to place/size), a
  data field reading an item value such as the consumer price for a
  chosen unit/currency with tax and decimals options, or a fixed-value
  barcode. Printing takes a source (item/group/customer/invoice), labels
  per item, start position on a partly used sheet, direction, preview,
  then the Windows print dialog.
  Sources: https://docs.alameensoft.com/amn10/labels-printing/print-labels/
  and https://docs.alameensoft.com/amn10/labels-printing/add-barcode-to-label/
- **Odoo label-designer apps** (apps store): drag-and-drop at exact
  millimetres with a real product preview; product fields (name,
  reference, barcode, sale/cost/wholesale price, class, unit, weight),
  free/dynamic text, Code 128 / EAN-13 / EAN-8 / UPC / Code 39 / QR,
  company logo/watermark, roll and A4/Letter sheet presets with columns,
  gaps and margins, reusable templates, quantity per product at print.
- **ZebraDesigner / professional label tools**: template with static
  elements (logo, text, borders) and variable placeholders bound to a
  database field; symbology, module size and data source per barcode
  object; quantity from a field or entered at print time; alignment,
  snap-to-grid, layers.

Function taken, appearance not copied: ShouTech keeps its own window
arrangement and identity.

## Gaps found in ShouTech and fixed

1. The designer offered company/item/price fields, but Print Barcode
   filled only nine values, so company address/phone/tax number/email/
   website, currency, wholesale price, description and dates designed
   on the template printed **blank**. Print Barcode now fills every
   designer variable from the company record, the item card and the
   chosen unit's own prices (sale, half-wholesale, wholesale, purchase,
   cost, special), plus color/size/model/class/items group/brand/unit/
   tax rate/print date.
2. Only sale and wholesale prices existed as variables. Added
   half-wholesale, purchase, cost and special prices (the owner's price
   set), and color/size/model item fields, in the designer, starter
   layout, sample preview and all four languages.
3. Designer fields were one flat wrap of checkboxes. They are now three
   named groups — Company data / Item data / Prices — with a template
   hint stating the drag/resize and per-item-per-copy contract.
4. Symbologies were Code 128 and Code 39 only. Added a real EAN-13
   (GS1) encoder/renderer: 12 digits gain the standard check digit,
   13 digits must carry a valid one, anything else is refused with the
   invalid-data message instead of printing an unscannable symbol.
   Barcode size/shape control remains: label stock presets and custom
   millimetre size, X-dimension (module width), bar height, quiet zone,
   measurement unit (mm/in/mil), drag to move, corner-grip resize, and
   exact X/Y/width/height properties per element.

## Print contract (already present, verified in code)

Print Barcode schedule columns are item name (search-and-insert),
unit, copy count, color, size, price, barcode. Changing the unit
refreshes that unit's barcode and sale price. Many items queue in the
schedule; printing expands each row by its copy count (clamped 1–500)
through the chosen/default design template and sends one print job.

## Honest limits

- No QR/DataMatrix symbology yet; Code 128, Code 39 and EAN-13 only.
- Expiry/production dates have no per-item date source in the print
  schedule, so those variables print blank unless a future batch/lot
  source supplies them; print date is real.
- Windows visual check and a real label-printer run remain owed; Linux
  cannot render WPF or print.

## Serial normalized uniqueness (2026-12-31, gap 4.6)

Comparison: ERPNext enforces strict serial uniqueness per item and blocks
double-inward of the same serial (Serial and Batch Bundle validation);
Odoo serial/lot identity is likewise per product with status lifecycle.
ShouTech lookup already normalized (`UPPER(TRIM(serial_no))` in
BatchSerial.FindSerial) but the database unique key was raw
`(company_id, item_id, serial_no)`, so concurrent receipts of `abc` and
`ABC` could both pass the lookup and create two live rows for one
physical unit. Migration 223 adds a partial unique index on
`(company_id, item_id, UPPER(TRIM(serial_no)))` for non-deleted rows in
SQLite and PostgreSQL, closing the race at the database. If a legacy
database already holds normalized duplicates, index creation fails the
migration loudly instead of silently deleting serials; duplicates must
be resolved by the operator first (no real companies exist yet).
Remaining serial gaps: Reserved/InTransit/Used statuses, trade-in
reactivation, stocktake scan, quick transfer picker — Windows proof owed.
