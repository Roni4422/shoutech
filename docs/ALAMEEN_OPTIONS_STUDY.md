# Al-Ameen Options vs ShouTech OptWin — comparison study

Date: 2026-12-02. Branch: feat/alameen-options (from reduce a2aec9f8).
Evidence: Man's 15 Al-Ameen photos (2026-12-02 07:25–07:26), transcribed in
`~/workspace/research/al-ameen-options-photos-2026-12-02.md`.

## Benchmark hierarchy (Man, 2026-12-02 07:27)

Phenix v10's tools and options are far richer than Al-Ameen's, and
**Phenix remains the governing benchmark for OptWin/ToolsWin** — Man's
Phenix screenshots and the per-setting defaults rule stand. The
Al-Ameen Options photos are **supplementary evidence only**: an
Al-Ameen setting is built only where it adds governed behavior that
Phenix-modeled ShouTech genuinely lacks. No Phenix-modeled section is
shrunk, renamed, or re-defaulted toward Al-Ameen's smaller set.
Phenix first; Al-Ameen fills gaps.

Man's product formula (2026-12-02 07:28–07:44): ShouTech = **power
like Al-Ameen** (simple, strong windows), **complete like Phenix**
(more options, tools, fields), **flexible like Sahli Soft**
(reports/outputs). Applied here: completeness is measured against
Phenix first; new settings live in OptWin and never clutter entry
windows; Al-Ameen settings Phenix lacks still count as gap-fillers.

Photo checkbox states are the photographed company's current values —
recorded as **observed states**, never silently as factory defaults.
Where a new ShouTech setting needs a default, the photo state is used
and marked observed, except where Man's own rules govern (Enter moves
horizontally; Segoe UI/Win11 styling; four languages, English
default; button-minimum; compact fields; ConfirmOnExit default from
the 2026-11-24 defaults ruling).

Legend: **G** exists and governs (consumer named) · **B** built in
this branch (setting + consumer) · **X** program gap recorded (no
dead toggle).

## Tools menu (أدوات)

| Al-Ameen item | ShouTech | Verdict |
|---|---|---|
| تكرار F2 (repeat) | No repeat-last-entry behavior | X — gap recorded |
| الحاسبة (calculator) | CalculatorWin, ToolsWin card + ribbon Tools.Calculator | G |
| مولد التقارير (report generator) | Report Designer (Reports.CustomizeReports) | G |
| أدوات خارجية (external tools) | No external-tools launcher | X — gap recorded |
| فروع (branches) | No branch entity (warehouses/companies only) | X — gap recorded |
| إدارة (management) | ToolsWin security cards (permissions, activity log, users) | G |
| اللغة (language) | Options language + shell language (4 languages) | G |
| خيارات Shift+F3 | OptWin exists; shortcut added in this branch | B |

## تحذيرات (warnings)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| عند إنهاء البرنامج ✓ | ConfirmOnExit governs shell exit (RibbonNav) | G (default stays per 2026-11-24 ruling) |
| تحذير عند إخفاء جزء من القائمة ☐ | No menu-overflow warning behavior | X |
| عند التخزين ✓ | No save confirm | B — WarnConfirmSave, InvoiceWin/JrnWin save paths |
| عند التعديل ✓ | No edit confirm | B — WarnConfirmEdit |
| عند إلغاء الأمر ✓ | Dirty-close guard exists without toggle | B — WarnConfirmCancel governs it |
| التاريخ سابق لتاريخ اليوم ☐ | No past-date warning | B — WarnDateBeforeToday |
| رقم السجل موجود سيتم استبداله بشكل آلي ☐ | SequenceAllocator allocates collision-free numbers | G (behavior: no collision occurs) |
| الدفعة أكبر من قيمة الدين ☐ | Allocation capped silently | B — WarnPaymentExceedsDebt (PayRecWin/CshWin) |
| المادة نقصت عن الحد الأدنى ☐ | min_qty stored, no invoice warning | B — WarnStockBelowMin |
| المادة زادت عن الحد الأعلى ☐ | max_qty stored, no warning | B — WarnStockAboveMax |
| المادة نقصت عن حد الطلب ☐ | reorder_qty stored, no warning | B — WarnStockBelowReorder |
| المستودع خالي من المادة ✓ | No empty-warehouse warning | B — WarnWarehouseEmpty |
| كمية المادة أصبحت سالبة ✓ | StkPost blocks negative when allow_negative off; no warn when allowed | B — WarnNegativeStock |
| عند تكرار المادة في الفاتورة ☐ | No duplicate-line warning | B — WarnDuplicateItem |
| السؤال عن تحويل أجزاء الهدايا إلى حسم ☐ | bonus_qty stored; no gift-to-discount conversion flow | X |
| طلب إدخال المبلغ المدفوع في غير الفواتير المختصرة ☐ | Payment entry via Collect/payment methods; no such prompt mode | X |
| الحساب تجاوز رصيده الأعظمي ☐ | Party credit limit is a hard guard (ACC-5006); no GL-account max-balance field | X (party limit already hard-governed) |
| الحساب بدون شرح مقابل ☐ | Journal lines may lack narration silently | B — WarnAccountNoNarration (JrnWin) |
| التحذير عند عدم توازن مركز الكلفة ☐ | JE balance enforced overall; per-cost-center not checked | B — WarnCostCenterImbalance |
| عند تكرار الحساب في السند ☐ | No duplicate-account warning | B — WarnDuplicateAccount |
| التأكد من سعر التعادل عند تغيير تاريخ السند ☐ | Rate re-resolves silently on date change | B — WarnEquivRateOnDateChange |

## عرض (display)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| إظهار تلميحات الشاشة ✓ | ShowToolTips governs BaseWin ToolTipService | G |
| إظهار نافذة مؤشر التقدم ✓ | Progress bars exist (BkpWin/DatWin/LogWin) without a toggle | B — ShowProgressWindow governs their visibility |
| إظهار نوافذ مختصرة ☐ | No abbreviated-window mode | X |
| استخدام خط Tahoma ✓ | Font family setting governs (VisuId); Segoe UI default per Man's Win11 rule | G (font choice exists; Tahoma selectable) |
| أسماء الأشهر الغربية ✓ | Numeric date patterns only | X |
| التاريخ الهجري هو التاريخ الأساسي ☐ | Setup calendar type exists; display is Gregorian | X (primary-Hijri display not built) |
| البحث باستخدام أوائل الكلمات ☐ | Contains-match (Man's item-entry rule) | B — SearchByWordBeginnings, default off (contains) |
| إظهار شريط الأدوات ✓ | ShowToolBar governs shell command bar | G |
| إظهار نافذة سلة المهملات ✓ | Recycle Bin window + shell entry exist | G |
| إظهار شعار الأمين ✓ | Company logo governs print headers | G |
| إظهار التاريخ الهجري ✓ | No Hijri date shown | B — ShowHijriDate, MWin status date |
| رسم نافذة التقويم بنفس اللون ☐ | No calendar window | X |
| استخدام الخط الغامق (الجداول) ☐ | Grid typography central, no bold toggle | X |
| Enter ينقل لبداية السطر التالي ☐ | Man's rule: Enter moves horizontally | G (Man's rule governs; not re-defaulted) |
| نقل المؤشر للأسفل عند التكرار ✓ | No repeat-entry behavior | X |
| عرض شبكة الخطوط في المعاينة ✓ | Report preview exists without gridline toggle | X |
| تاريخ النهاية كتاريخ آخر عملية ☐ | Report periods show chosen range | X |
| إظهار اسم الملف في المعاينة ☐ | Preview does not label the file | X |
| تمييز حسابات الزبائن ✓ | CoaWin tree without party distinction | B — DistinguishCustomerAccounts |
| إظهار الحسابات الختامية ☐ | ClosingAccountsWin exists; CoaWin shows all | B — ShowClosingAccounts filter in CoaWin |
| محي بيان الفاتورة بعد الحفظ ☐ | Statement persists into next entry | B — ClearStatementAfterSave |
| اعتبار آخر مبيع للزبون صفر أول مرة ☐ | Price resolver falls back to list/card | X |
| عرض كمية المادة غير المرحلة في المعلومات ☐ | InfoWin item props | X |
| إظهار أرقام البطاقات ☐ | Card navigator shows position | X |
| زيادة الرمز بعد الإضافة ✓ | MatCard PreviewCode always increments | B — CardCodeIncrement governs it |
| زيادة الاسم بعد الإضافة ☐ | No name auto-increment | X |
| زيادة الاسم اللاتيني بعد الإضافة ☐ | No Latin-name increment | X |
| زيادة رمز الباركود بعد الإضافة ✓ | Barcode typed manually | B — CardBarcodeIncrement (numeric barcodes) |
| نظام التحديد الموسع ☐ | Schedules have range selection centrally | G |
| مستوى القوائم: متقدم | Ribbon shows all permitted entries | G |

## قيم افتراضية (default values)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| العملة الافتراضية دينار كويتي | UsrPref.CurrencyCode governs display currency; company base currency in DB | G (KWD added to supported codes) |
| تاريخ أول/آخر المدة 2026 | Fiscal section governs fiscal_years bounds | G |
| معامل قسمة أرقام الفواتير 0 | Numbering section governs series | G |
| السعر الافتراضي: الوسطى | Purchase default = card price | B — DefaultPriceBasis (Max/Middle/LastPurchase) |
| تاريخ تثبيت العمليات + قبل 0 يوم | Period close locks closed periods only | B — company ops lock date + grace days (GlPosting choke) |

## أرقام (numbers)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| التقريب: الدقة بدون، إلى الأقرب | RoundDisplay governs round-vs-truncate | G |
| استخدام فاصلة الألف ✓ + الحرف "," | GroupThousands governs; char fixed "," | B — ThousandsChar choice |
| طباعة الصفر كرقم / كرمز | Zeros always numeric | B — ZeroAsSymbol + ZeroSymbol |
| الكمية 3، الأسعار 3 | Qty/Price decimals govern NumFmt | G |
| سعر التعادل 5 | Rates formatted with price digits | B — EquivDecimals (5) + FormatRate |
| صيغة التاريخ 1-5-2005 | DateFormat governs (d/M/yyyy supported) | G |

## اللغة (language)

| Setting (observed) | ShouTech | Verdict |
|---|---|---|
| رمز المادة لاتيني | Item codes are free text; Latin codes standard | G |
| واجهة البرنامج عربي | 4 languages, English default (Man's rule) | G |

## خيارات الملف (file options)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| تجميع الفواتير في القائمة حسب نوعها ☐ | Invoice list ungrouped | B — company option groups the invoice list |
| فرض تاريخ التثبيت على المدير ✓ | — | B — lock bypass rule (manager bypass only when off) |
| البحث في الأرقام التسلسلية عند الإدخال ☐ | Batch/serial capture at posting | X |
| أسعار مختلفة للوحدات ✓ | Per-unit prices resolve (ResolveExplicitPrice) | G |
| استعادة السعر الافتراضي عند تغيير الوحدة ✓ | Price kept on unit change | B — RestorePriceOnUnitChange |
| عامل التحويل لحساب السعر عند تغيير الوحدة ☐ | — | B — ScalePriceByFactorOnUnitChange |
| طلب المستودع/الصلاحية/الفئة/مركز الكلفة لكل عنصر ☐ | Warehouse header-level; expiry via capture; cost center on GL lines | B — Require*PerLine company options (invoice validation) |
| تخزين أوراق مالية في الفواتير ☐ | Collect + cheques exist outside invoice lines | X |
| حساب الكمية من الأبعاد ✓ | Item dimensions stored; no dimension entry on lines | X |
| حقل التدقيق مشترك ☐ | Audit trail is per-user by design | X |

## اختصارات (shortcuts)

Al-Ameen: Alt+X exit; F11 journal voucher; Ctrl+F11 account card;
F5 customer/supplier card; F7 item card; Shift+F7 warehouse
card; Shift+F5 group card; customizable grid (add/edit/delete/
restore/save/load/restore-default).

ShouTech established keys (preserved): **F1 help, F3 invoice quick
search, F9 information window**. No conflict with Al-Ameen's set.
Built in this branch (fixed bindings): Shift+F3 Options, Alt+X exit
(ConfirmOnExit governs), F11 new journal voucher, Ctrl+F11 account
card, F5 party card, F7 item card, Shift+F7 warehouse card,
Shift+F5 item-group card. Shortcut customization grid: X —
recorded gap (bindings are fixed in this branch).

## الحفظ (file-manager options)

| Setting (observed) | ShouTech before | Verdict |
|---|---|---|
| السماح بتكرار اسم المادة ✓ | Duplicate names allowed silently | B — AllowDuplicateItemName (off = cataloged rejection) |
| نسبة الحسم هي نسبة تقسيم ☐ | Discount % is percent of line | X |
| إعدادات الطباعة مشتركة ☐ | print_settings already company-shared | G |
| استخدام ملف التسجيل ✓ | log.log/errors.log always written (Man's rule) | G |
| إظهار عناصر القوائم المحجوبة ☐ | Ribbon hides unpermitted entries | X |
| نظام صلاحيات متحفظ ✓ | RBAC deny-by-default | G |
| استخدام شروط الدفع ✓ | Payment terms stored on orders/contracts | G |
| تفعيل نظام الفروع ☐ | No branch entity | X |
| الصلاحية FIFO ☐ | FEFO/FIFO per item strategy (BatchSerial) | B — company ExpiryFifo default strategy |
| إظهار رسائل عدم تطابق الرصيد ✓ | Balance mismatches surface as cataloged errors | G |

## Implementation notes (this branch)

- Warnings evaluate through the pure WarnEval core; entry windows
  show one confirm dialog (BaseWin). InvoiceWin wires save/edit
  confirm, date, duplicate item, stock warnings and the
  per-line requirements; JrnWin/CshWin wire duplicate account,
  narration, cost-center imbalance and date; PayRecWin wires
  payment-exceeds-debt (its open amounts are the debt facts);
  CshWin carries no party-debt fact, so that warning lives at the
  allocation surface only.
- Account-exceeds-max-balance stays X: chart_of_accounts has no
  max-balance field; the party credit limit remains the hard
  guard (ACC-5006). The evaluator gains the fact only when the
  field exists.
- ConfirmOnExit existed but governed nothing at shell close; this
  branch wires it (MWin.OnClosing) — verdict (b) fixed.
- company_options is keyed by company code (the CoOptSvc
  convention); GlPosting resolves the code from the posting
  company id before reading the lock.

## Scope mapping

Al-Ameen scopes (الحاسب/الملف/المستخدم) map to ShouTech scopes:
warnings/display/numbers/defaults-personal → UsrPref (personal);
lock date, require-per-line, duplicate-name, FIFO, invoice grouping
→ company_options (migration 144, company scope, manager-gated in
OptWin like other company sections).
