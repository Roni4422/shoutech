# Manufacturing operations upgrade study — compare first, then choose the best

Directive (Man, 2026-12-02): "Upgrade app to be better" — upgrade means better
in all sections and parts (code, tests, UI, operations, all windows); compare
first, then choose the best; formula = POWER like Al-Ameen (simple strong
windows), COMPLETE like Phenix (more options/tools/fields), FLEXIBLE like
Sahli Soft (report/output flexibility). Branch `feat/upgrade-next` from
`reduce` `070f483b`. Scope boundary: InvoiceWin, OptWin/ToolsWin,
`dev/LicenseCreator.exe`, and the pending branches (print dialog, invoice second
schedule, password-identifies-user, financial charts, trial message) are not
touched.

## Candidate ranking (from docs/FORMULA_UPGRADE_STUDY.md tranche 2)

| Candidate | Value | Buildable complete now | Verdict |
|---|---|---|---|
| Manufacturing operations / work centers / job cards / time tracking | Largest completeness gap; manufacturing is a headline module | Yes — staged order engine, WIP/GL costing and BOMs already exist to attach to | **Chosen** |
| HR formula engine + tax slabs + bank file | High | Partially — statutory packs need per-country sourced rules; a formula engine without packs risks fake depth | Next tranche |
| Cutting invoice (فاتورة قص) | High | No — needs InvoiceWin coordination, which is owned by the pending invoice-second-schedule branch | Deferred until that lands |
| Ledger report options depth | Medium | Yes, but report-only; no posting/persistence pillar gain | Later |
| Voucher attachments | Medium | Yes | Later; smaller than manufacturing |
| CRM opportunity items | Medium | Yes | Later |
| Audited account-move tools | Medium | Design-sensitive (immutable posted snapshots) | Later |

## Comparison (evidence on file)

Sources: `~/workspace/your_files/window-comparison-mfg-hr-pos-crm.md`
(Odoo 20 / ERPNext v16 manufacturing comparison, 2026-11-24), Al-Ameen help
text `~/workspace/research/al-ameen-help-utf8.txt` (manufacturing invoices /
assembly cards), repo Phenix evidence `docs/PHENIX_V10_EVIDENCE.md`.

| Aspect | Al-Ameen (power/form) | ERPNext v16 | Odoo 20 | Phenix v10 | ShouTech before | Chosen pattern |
|---|---|---|---|---|---|---|
| Recipe | Assembly card (بطاقة تصنيع): inputs + outputs + other costs; manufacturing in/out invoices; multi-stage via invoice patterns | BOM with operations table (workstation, hourly rate, operation time, batch size); scrap % per item | BoM with Operations tab (operation, work center, cost based on, duration), components consumed in operation | Not documented in repo evidence — unverified, nothing invented | Versioned BOM, multi-level explosion, scrap %, standard cost snapshots; **no operations** | BOM gains an operations schedule (step, work center, setup + run minutes) — ERPNext/Odoo completeness in ShouTech's own compact schedule form |
| Work centers | None in classic evidence (assembly settings only) | Workstation with hourly rate | Work center with cost/hour, capacity, alternative work centers | Unverified | None | Work center card: code, name, hourly rate — one simple card window (Al-Ameen form) |
| Execution | Manufacturing in/out invoices per stage | Job Cards per operation: start/complete, time logs, completed qty, sequence | Work orders per operation: start/pause/done, duration, tablet view | Unverified | Staged order: Confirm → Issue → Finish → Close with WIP GL; **no per-operation execution or time** | Job cards generated at Confirm from BOM operations; start → record time → complete, sequence-enforced; time cost posts Dr WIP / Cr Applied Overhead into the order (same GL pattern as service-line issues) |
| Costing | Reprice to actual (FIFO note) | Operation cost = time × workstation rate into work order cost | Duration × work-center cost into manufacturing order cost | Unverified | Item + lump overhead + COST lines; variance reports | Actual recorded minutes × work-center rate accumulate into order WIP and finished unit cost at Finish; planned minutes (setup + run × qty) kept for variance |
| Reports | Manufacturing reports group | Job card / work order reports | Work order analysis | Unverified | Variance + costs + feasibility | Operations report: per job card planned vs actual minutes/cost, totals by order and work center (Sahli flexibility via central report base: filters, totals, print/export) |

Form rules applied (Man): compact central fields, schedule dominant,
bottom buttons ≤6 + More where needed, full Arabic mirroring via central
files, four languages with English default, Windows 11 styling via central
files only. Function/scope from benchmark evidence; window form is
ShouTech's own (IP rule).

## Build record

Migration **147_mfg_operations** (both dialects; merge-time renumbering:
invoice second schedule is expected to take 146, so 147 is the safe number;
if merge order changes, renumber this migration and its bundle marker):

- `mfg_work_centers` — code (unique per company), name, hourly rate.
- `mfg_bom_operations` — routing steps on the BOM (step, work center,
  operation name, setup minutes, run minutes per unit).
- `mfg_job_cards` — one card per operation step per order (planned qty,
  completed/scrap qty, planned/actual minutes, operation cost, status
  Pending → InProgress → Completed, Cancelled with the order).
- `mfg_job_time` — time entries (employee name, minutes, cost at the
  work-center rate snapshot).
- Permissions seeded: `MFG.WORKCENTER.VIEW/MANAGE`, `MFG.JOBCARD.VIEW/EXECUTE`.

Behavior:
- Confirming an order whose BOM carries operations generates its job cards
  in the same transaction (planned minutes = setup + run × order qty).
- A step starts only when the previous step is Completed (MFG-1008).
- Recording time requires an InProgress card; cost posts Dr WIP /
  Cr Applied Manufacturing Overhead, accumulates into the order's
  accumulated cost and WIP balance, and writes a production event — so
  Finish values finished goods including real operation cost.
- Completing a card records completed + scrap quantities (validated
  against planned qty, MFG-1009); cancelling an order cancels its open
  cards. Closed/Posted orders refuse job-card actions (MFG-1003 stage
  discipline).
- BOM standard cost now includes planned operation cost per unit
  (setup spread over the batch + run minutes × rate), so standard
  variance compares like with like.

Windows: work-center card window, BOM operations schedule (in BomWin),
job-card window (order picker + cards schedule + time entry), operations
report (RptBase). Ribbon: Manufacturing tab gains Work Centers, Job Cards,
and Operations Report entries.

Gates recorded in the branch report: build 0/0, Kern.Tests builds,
MfgOpsHarness, migrations fresh + idempotent + upgrade from a
through-145 database, audits.
