# Ultimate Stage 6 research and comparison (2026-12-30)

Scope: HR/CRM/messages/designers/print/export/languages/help
(plan items 6.1-6.12). Research recorded before any code in this
stage, per Man's explicit confirmation 2026-12-30 11:27
Asia/Kuwait. Benchmarks are functional reference only; no layout,
text, or code is copied.

## Sources consulted

### Microsoft Dynamics 365 Human Resources
- Leave and absence plans: accrual frequency (daily..annually),
  accrual period basis (plan start vs employee-specific seniority /
  hire date), seniority tiers by months of service, maximum
  carry-forward, minimum balance, bank transactions (a movement
  ledger, not a bare balance).
  https://learn.microsoft.com/en-us/dynamics365/human-resources/hr-leave-and-absence-plans
- Accrual runs for one/many employees, accrual audit, transaction
  detail behind a balance, prorated rounding on enroll/unenroll.
  https://docs.microsoft.com/en-us/dynamics365/human-resources/hr-leave-and-absence-accrue
- Parameters: leave unit hours or days, half-day definition,
  carry-forward expiration job, balance as of today vs period.
  https://learn.microsoft.com/en-us/dynamics365/human-resources/hr-leave-and-absence-parameters

### Odoo (Time Off)
- Accrual plans with milestones: rate per frequency, start delay
  (seniority), carry-over none/all/maximum with validity expiry,
  caps; request unit day / half day / hours; negative balance cap;
  allocation validity window; balance = allocations minus requests
  in chronological order.
  https://odotify.com/blog/odoo-time-off/
  https://heapdev.com/blog/odoo-20-time-off-accrual-plans

### ERPNext / Frappe HR
- Employee Checkin (raw punch: employee, time, IN/OUT, device id)
  converted by Shift Type rules (grace periods, half-day/absent
  thresholds, check-in windows, midnight-crossing shifts) into
  Attendance; approved leave reconciles instead of marking absent;
  attendance feeds payroll. Device enrolment id maps to employee;
  unmapped punches are exceptions, never silent drops; raw punches
  are kept, corrections are approved requests, not edits.
  https://academy.codewithkarani.com/blog/biometric-checkin-auto-attendance-erpnext
  https://erpnext.finstein.ai/integrations/biometric-attendance
- Leave Type/Policy/Allocation/Application/Leave Ledger (movement
  log), compensatory leave, encashment.
  https://www.clefincode.com/blog/global-digital-vibes/en/erpnext-v15-hr-module-detailed-overview-and-deep-dive
- Data Import/Export: template download, header-mapped columns,
  validation warnings before import, import log per record,
  insert vs update-by-id, export file re-importable (round trip).
  https://docs.frappe.io/erpnext/data-import

### Al-Ameen (local benchmark)
- HR: employee file, contracts/documents, shifts (morning/evening/
  overlapping), fingerprint link with late/absence detection,
  leave balances, payroll (basic + allowances + overtime),
  loans/advances scheduled deduction, end-of-service, WPS export,
  social insurance shares, residency/visa expiry alerts.
  https://alameensoft.com/sa/%d8%a8%d8%b1%d9%86%d8%a7%d9%85%d8%ac-%d8%a5%d8%af%d8%a7%d8%b1%d8%a9-%d8%b4%d8%a4%d9%88%d9%86-%d8%a7%d9%84%d9%85%d9%88%d8%b8%d9%81%d9%8a%d9%86/
  https://alameensoft-eg.com/%d8%a8%d8%b1%d9%86%d8%a7%d9%85%d8%ac-%d8%a5%d8%af%d8%a7%d8%b1%d8%a9-%d8%b4%d8%a4%d9%88%d9%86-%d8%a7%d9%84%d9%85%d9%88%d8%b8%d9%81%d9%8a%d9%86/

### Phenix (local benchmark)
- HR/payroll in one place, org structure, employee file with
  contract sequence, salary structure, time-attendance device
  integration, shifts (fixed/variable/unlimited hours), overtime/
  delay/absence/bonus processing, leave by day or hour, advances,
  end-of-service; HR app with geofenced check-in, leave requests,
  salary/advance reports.
  https://phenixsoft.com/en/service/hr
  https://phenixsoft.com/ar/blog/hr-management
  https://phenixsoft.com/ar/blog/features-phenix-humanresource

### WPF print preview (Microsoft platform pattern)
- FixedDocument + DocumentViewer gives paginated Office-like
  preview (page navigation, zoom, fit) and the same paginator
  feeds PrintDialog.PrintDocument; a custom DocumentPaginator
  must report a true PageCount and build each page on demand;
  page-range selection is the app's job to honor.
  https://www.cosmiclearn.com/wpf/fixed-documents.php
  https://www.thomasclaudiushuber.com/2009/11/24/wpf-printing-how-to-print-a-pagerange-with-wpfs-printdialog-that-means-the-user-can-select-specific-pages-and-only-these-pages-are-printed/

## Comparison against ShouTech at a536e10a8 (honest state)

| Area | Benchmark bar | ShouTech today | Gap |
|---|---|---|---|
| Leave 6.2 | plan + seniority tiers + hourly/half-day + carry-over cap/expiry + movement ledger + approval writes attendance | HrLeaveWin exists; plan/ledger depth not proven complete | open |
| Fingerprint 6.3 | raw idempotent punches, shift/grace/overtime derivation, payroll link, real device proof | not proven with a real device | open, external proof owed |
| Contracts/shifts 6.1 | contract sequence, shift patterns incl. overnight, assignment | HR windows exist (HrEmW/HrOrgWins/HrStW); completeness unproven | open |
| Payroll 6.4 | locked system lines, atomic GL, symmetric reversal, period lock, payslip/bank file | HrPayrollWin exists; GL tie-out is issue 39 territory | open |
| Print 6.9 | multi-page numbered preview/print/PDF, repeated header, totals on last page | Reports paginate (RptPaginator/XptServ). Invoice print/PDF is a single fixed-height page (InvDocumentPaginator PageCount=1): a long invoice's lines overflow/clip instead of flowing to page 2+. Generic window preview snapshots one page ("1 / 1") | **invoice pagination defect — fixable now, independent** |
| Export 6.10 | English headers, header-matched any order/subset, pre-insert validation, row/column error report, round trip | export/import exists; full HR/CRM round trip unproven | open |
| HR combos | entity pickers are searchable fields, never table combos (Man) | HrEmW/HrLeaveWin/HrLoanWin/HrEosWin/HrOrgWins/HrStW still use ComboBox for employee/department/designation/structure pickers | open, family-wide |
| Messages 6.7 | real provider, templates, opt-in/out, webhook | queue/adapters exist; no real provider without Man's keys | blocked on keys, by design |

## Decision for this stage slice

Highest independent item that completes fully here: **6.9 invoice
multi-page pagination** — print, PDF, and designer preview share
one page builder, so fixing the builder/paginator fixes all three
paths at once. It needs no keys, no device, no schema change, and
is testable with exact page-split numbers. HR combo removal is a
wide family change across six windows and is not rushed into the
same slice; it stays named as the next S6 item.

Design taken from the comparison (adapted, not copied):
- True PageCount paginator; each page built on demand.
- Column header repeats on every page; company/doc header repeats
  when the design's RepeatHeader is on; party/meta on page 1 only.
- Totals/words/notes/barcode/signatures/installments/posted-by
  only on the last page, with at least one line kept with them.
- Page number "n / total" in Western digits when ShowPageNumbers.
- PDF writes every page, same split as print.
- Roll/thermal designs keep single continuous page behavior
  (receipts are not sheet-paginated).
