# سجل فرز Phenix P1 الأربع والخمسين على مراحل Ultimate (12.6)

> مصدر الفرز: تقرير مقارنة Phenix CSV بتاريخ 2026-12-30 وملف ربط جداوله (375 جدولاً: 33 مغطى/125 جزئي/48 ناقص/10 داخلي/159 فارغ-غير كافٍ؛ P0 ثلاث وP1 أربع وخمسون). مقارنة فقط: لا استيراد ولا مستورد ولا قيم من الملف الحساس؛ أسماء جداول وحالة وفجوة وظيفية فقط. كل P1 سطر مستقل بمالك ومرحلة وحالة؛ لا إغلاق جماعي، وبوابة بحث 12.1 قبل تنفيذ أي بند، وفارغ لا يُبنى من اسمه وحده.

## عدّ الفرز

- 11 ضرائب (+2): 1
- 2 محاسبة: 4
- 3 أطراف (+6 بطاقات): 2
- 3 فروع (+5 أمان): 3
- 3 مبيعات/POS: 11
- 4 تصنيع: 6
- 4 مخزون: 4
- 5 نظام/تدقيق: 1
- 6 HR: 21
- 6 تقارير/مصممون (+1 واجهة): 1
- المجموع: 54 (يجب أن يساوي 54)

## السجل

| # | جدول Phenix | عائلة مقارنة | حالة | مرحلة Ultimate | مالك | فجوة وظيفية (مختصر المقارنة) | قبول |
|---|---|---|---|---|---|---|---|
| 1 | `acc_account.csv` | A-accounting | partial | 2 محاسبة | 2 محاسبة | Phenix per_level (row-level permission) وacc_maxval مع acc_alertdirc وacc_brid/acc_domain وacc_curlist (قائمة عملات للحساب) لا دليل مقابل لها؛ Acc_IsFreez يقابله is_active فقط دون تجميد منفصل عن الإلغاء | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 2 | `acc_bonds.csv` | A-accounting | partial | 2 محاسبة | 2 محاسبة | Bn_Type/Bond_Type_ID سلوكي في Phenix مقابل سلسلة ترقيم/نوع معرف بلا سلوك (انظر bond_type)؛ per_level وbond_brid وbn_extref1/2 (مرجعان) لا مقابل صريح؛ bn_series جزئي عبر document_number/series | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 3 | `acc_moneymoves.csv` | A-accounting | partial | 2 محاسبة | 2 محاسبة | MM_RAcc_Id (حساب مقابل لكل سطر) وmm_vatper/mm_vatval (ضريبة لكل سطر) وClient_accid لكل سطر وCur_Id/mm_Date لكل سطر وper_level لا مقابل صريح؛ العملة والطرف على مستوى الرأس/الرابط | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 4 | `bond_type.csv` | A-accounting | partial | 2 محاسبة | 2 محاسبة | أكبر فجوة العائلة: Phenix نوع سند سلوكي (bn_defacc/Bntype_Defcc/Bntype_autopost/EnforceCC/EnforceRid/WorkAsGeneral/Daily/BillPayment/ClientPayment/Beginning/MultiPayments+Accs/bn_usevat+bn_vat_Acc+changevatper/bn_startbnid/idformat/SeriPerAcc/RaccList/LoadR… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 5 | `taxes.csv` | A-accounting | partial | 11 ضرائب (+2) | 2 محاسبة | جدول فارغ؛ MEMORY يذكر withholding/TDS ما زال للبناء/الإثبات رغم حقول المخطط، فلا ادعاء اكتمال | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 6 | `bill_addmmdetails.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [invoice] Phenix: many additional account lines per bill each with account+cc+value+effect-on-cost+contra account+currency+note+origin. ShouTech has one extra amount, no per-line account/cc/cost-effect posting from invoice; workaround manual journal loses b… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 7 | `bill_paymentsdet.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [invoice-payment] Split tender covered incl. commission. Gaps: per-leg currency+equivalent, card expiry/owner/serial (store only reference - partly deliberate), payment % and limit fields; Phenix 6951 rows show heavy real use | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 8 | `bill_references.csv` | B-sales-pos | insufficient-empty | 3 مبيعات/POS | 3 مبيعات/POS | [invoice] Empty (name-only): single-origin link covered; many-to-many partial reference loading (bill_type ref rules) unverifiable | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 9 | `delegate.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [delegate] Gaps: rep GL account, address, tel+mobile separate, children/gender (HR data, maybe deliberate), commission type, branch, barcode, currency, credit-bill limit, linked user account, supervisor flag, cost centre. Rep on invoice is name text not FK,… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 10 | `pos.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [pos] Gaps: per-terminal rounding config, gift/discount/return voucher accounts+types+auto-numbering, can-return/can-replace as explicit flags (doc kinds partly), touch by class/group selection depth, exchange-material flag. Price levels stay few per Man | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 11 | `pos_activitylog.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [pos] Phenix logs per POS event: bill uuid, item, old/new value, qty, gift qty, admin, PC name, second bill. ShouTech audits overrides/denials but no dedicated POS activity window/report proving every line edit/delete/gift with old/new values; 3878 rows = h… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 12 | `pos_conditiondiscount.csv` | B-sales-pos | insufficient-empty | 3 مبيعات/POS | 3 مبيعات/POS | [discount-offer] Empty (name-only): conditional discount apparent partly covered; conditions beyond qty (amount/time/payment/customer group/bundle) unverifiable | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 13 | `pos_offers.csv` | B-sales-pos | insufficient-empty | 3 مبيعات/POS | 3 مبيعات/POS | [discount-offer] Empty (name-only): offers apparent partly covered via group promotions; POS-specific offer calendar/stackability unverifiable | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 14 | `pos_voucherdiscount.csv` | B-sales-pos | insufficient-empty | 3 مبيعات/POS | 3 مبيعات/POS | [discount-offer] Empty (name-only): voucher/coupon discount apparent missing (issue/redeem/balance/expiry); loyalty points are not vouchers | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 15 | `pr_detail.csv` | B-sales-pos | partial | 3 مبيعات/POS | 3 مبيعات/POS | [quotation-offer] Line gaps mirror bill_detail: colour/size/source/percent, dimensions+calc unit, Mat_Col1-5 custom columns, second discount. Header-to-order conversion exists | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 16 | `salesdelegate_visits.csv` | B-sales-pos | insufficient-empty | 3 مبيعات/POS | 3 مبيعات/POS | [delegate] Empty (name-only): planned routes apparent covered; actual visit recording (time, outcome, GPS, orders taken) not evident | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 17 | `mat_balancing.csv` | C-items-inventory | partial | 4 مخزون | 4 مخزون/تصنيع | Balance is per warehouse/item (plus batch/bin/serial), not per color/size/source/percent/serial/cost-center/branch dimension, and no stored in/out qty+value totals or statistic flag on the balance row (derivable from movements). Valuation strength exceeds P… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 18 | `mat_discount.csv` | C-items-inventory | partial | 4 مخزون | 4 مخزون/تصنيع | No time-of-day window (discount_start/end_time), no value min/max band, no specific POS terminal (discount_posid; only channel), no branch, no price-type (discount_prtype). Detail table is empty, so item scope of a Phenix discount is unproven. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 19 | `mat_reprice_det.csv` | C-items-inventory | partial | 4 مخزون | 4 مخزون/تصنيع | No bulk reprice document/window: no select items/class/group, add amount or win% (mat_add,mat_winper), preview old->new across sell/buy/half-wholesale/wholesale, apply atomically with user/date/origin and rollback. History is audit-only. mat_disprice/mat_ex… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 20 | `material.csv` | C-items-inventory | partial | 4 مخزون | 4 مخزون/تصنيع | Core exceeds Phenix. Gaps: no force flags for color/size/source/percent (material_force*) nor serial force-in/out distinct from has_serial; no modifier template; no per-item permission level (per_level); no per-item loyalty points (Material_Point/GMaterial_… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 21 | `client.csv` | D-parties-hr | partial | 3 أطراف (+6 بطاقات) | 3 مبيعات/POS | [D-parties-hr/parties-core] Core covered (name ar/en; kind C/S for IsSuplier; group; tax_no for client_taxid; credit_limit for Client_MaxVal/client_CreditLimit; credit_days; price_tier for pr_type; default_currency for Cur_Id; phone/mobile/email/address+cit… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 22 | `client_accs.csv` | D-parties-hr | partial | 3 أطراف (+6 بطاقات) | 3 مبيعات/POS | [D-parties-hr/parties-accounts] Phenix links party to accounts with Client_acc_Type + IsSuplier (typed/multiple rows possible); ShouTech has ONE gl_account_code per party and no party_accounts table, so typed secondary accounts (e.g. discount account) canno… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 23 | `industry_account.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix headers: per-industry account lines with value/discount/calctype/cc_id. ShouTech has no per-BOM account-line set with calc type/discount; GL accounts largely fixed | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 24 | `industry_account_making.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix: account lines snapshotted at making (value/discount/calctype/cc). ShouTech snapshots events/journals, not configurable account lines | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 25 | `industry_cards.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix headers add: input/output storage, designer, input/discount totals, 6 in/out cost/medium accounts, MAKING_PRICE_SYSTEM, currency, branch, GENERATE_BATCH. BOM has none of accounts/currency/designer/discount-total/batch flag | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 26 | `industry_details.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix headers add per line: IN_OR_OUT, ITEM_ISPROCESS, DEVIDE_PERCENT, m_length/width/height/count, CalcUt_id, color/size/source/percent ids, item_ccid, m_sn. BOM lines lack dimensional/variant/allocation-percent/process fields | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 27 | `industry_details_making.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix adds original qty/price, dimensions, color/size/source/percent, expiry, RefId, cc per line; order lines lack these | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 28 | `industry_making.csv` | E-assets-mfg-services | partial | 4 تصنيع | 4 مخزون/تصنيع | [manufacturing] Phenix headers add: client, currency/equal, bill-in/bill-out links, separate in/out dates+notices, 6 accounts, discount total, card snapshot, origin. ShouTech order lacks client/currency/accounts/bill links | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 29 | `comp_branchs.csv` | F-system-reports | partial | 3 فروع (+5 أمان) | 3 مبيعات/POS/فروع | [sync-branch] افتراضيات Phenix أوسع بالاسم: فواتير/سندات/POS/طلبات/أصناف/عملة/مستوى صلاحية لكل فرع — إثبات استهلاكها في النوافذ غير مؤكد | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 30 | `fastrep.csv` | F-system-reports | partial | 6 تقارير/مصممون (+1 واجهة) | 6 HR/خدمات | [reports] 1075 تقريراً سريعاً محفوظاً (اسم/نوع/بارامترات/أيقونة/افتراضي/مستخدم)؛ لا مكتبة تقارير سريعة موحدة بأيقونات وافتراضي لكل مستخدم/جهاز بنفس الشكل | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 31 | `replication_servers.csv` | F-system-reports | insufficient-empty | 3 فروع (+5 أمان) | 3 مبيعات/POS/فروع | [sync-branch] فارغ؛ بالاسم خوادم نسخ متماثل — مزامنة فروع عامة غير POS غير مؤكدة (قرار مان: API آمن لا DB مباشر) | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 32 | `sync.csv` | F-system-reports | insufficient-empty | 3 فروع (+5 أمان) | 3 مبيعات/POS/فروع | [sync-branch] فارغ؛ بالاسم مزامنة عامة — مقابل POS/فروع جزئي الإثبات | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 33 | `transactions_log.csv` | F-system-reports | partial | 5 نظام/تدقيق | 5 قاعدة/أمان | [audit-log] 19881 حركة (أصل/نوع/مستخدم/وقت/نشط)؛ لا سجل معاملات موحد واحد لكل المستندات مع حالة نشط/ملغي في نافذة واحدة | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 34 | `emp_contracts.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [contracts] No employment-contract entity: no contract start/end, probation, notice, renewal, contract type/terms, expiry alert or contract document link. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 35 | `emp_customfields.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [custom-fields] Phenix headers (92 rows) show card name, group, index/order, enum values, unique, subtype, show-in-filter, DB field name, picture folder/in-DB; ShouTech has none of those and no evidence the employee card renders/edits custom values (custom_… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 36 | `emp_dailymovment.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [attendance] One row per day only: no multiple punches/movements, no movement types, no device source, late/early minutes not stored or calculated. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 37 | `emp_dailysystems.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [attendance] No attendance systems/rules: no grace minutes, late/early deduction rules, weekend/holiday calendar, overtime rules per system. Payroll reads status/overtime as entered. empty in Phenix export (0 rows, no headers): name-only evidence, fields no… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 38 | `emp_dailysystems_details.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [attendance] No attendance-system detail rules. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 39 | `emp_employeecards.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [employee-card] No contract/grade/workplace link, branch is free text, bank_iban exists in DB/repository/bank file but has no field on HrEmployeeWin, no photo field on card, no per-employee GL account, custom fields not rendered. empty in Phenix export (0 r… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 40 | `emp_enrolldevices.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [enrollment-devices] No biometric/access device registry, connection or punch import. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 41 | `emp_enrollopers.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [enrollment-devices] No enrollment operations (enroll/remove employee on device). empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 42 | `emp_enrollopers_data.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [enrollment-devices] No enrollment data/templates. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 43 | `emp_eossys.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [eos] One company-wide tier set only: no multiple named EOS systems, no system per contract/group, reason factor is a manual percent on the settlement. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 44 | `emp_financial_movement.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [financial-movements] No standalone employee financial-movement document (one-off/recurring allowance or deduction with approval and posting outside a payroll run). empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 45 | `emp_hoursvactions.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [vacations-leave] No hourly leave (request/approve/balance in hours, payroll effect). empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 46 | `emp_loandelay.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [loans] No loan installment delay/postponement or reschedule. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 47 | `emp_loans_payments.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [loans] No installment schedule table (amount + first date only), no interest, no manual payment, no delay. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 48 | `emp_permissions.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [permissions] No field-level card permissions: HR.EMPLOYEE.VIEW sees salary/bank/ids; no per-field hide/mask per user/version | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 49 | `emp_salaries.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [salaries-payroll] Monthly only: unique (company, year, month) blocks semi-monthly/weekly/daily and off-cycle/bonus runs in same month; run currency inserted as SAR in HrRepository.GenerateRunAsync. empty in Phenix export (0 rows, no headers): name-only evi… | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 50 | `emp_salaries_details.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [salaries-payroll] No per-employee payment status/paid amount/date on the slip; monthly-run limits as emp_salaries. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 51 | `emp_salarycalcdates.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [salaries-payroll] No salary calc-date profiles and no semi-monthly/weekly/daily payroll periods; divisor choice is not a period profile | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 52 | `emp_salarypayments.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [salaries-payroll] No salary-payment document: no per-employee paid/unpaid, partial payment, cash/bank split, payment date/method or reversal link to slips. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 53 | `emp_shifts.csv` | G-hr | missing | 6 HR | 6 HR/خدمات | [shifts] No shifts (definition, assignment, rotation). empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |
| 54 | `emp_vacsys.csv` | G-hr | partial | 6 HR | 6 HR/خدمات | [vacations-leave] No accrual engine: no monthly accrual, hire pro-rata, tenure levels, carry-forward expiry, encashment outside EOS. empty in Phenix export (0 rows, no headers): name-only evidence, fields not inferred. | بحث 12.1 ثم ركائز كاملة واختبار أرقام/ويندوز حيث ينطبق؛ مفتوح |

## حكم

54/54 لها مرحلة ومالك وحالة في هذا السجل، وكلها مفتوحة هنا — الفرز ليس تنفيذاً ولا إغلاقاً. تحديث أي حالة بدليل رأس/اختبار في سجل 12.2، ومجموع حالات 375 يبقى ثابتاً.


## ملحق 2026-12-31 — بطاقة المندوب، إعادة التسعير الجماعي، الأرصدة البعدية، أبعاد الأصول

بحث ومقارنة قبل التنفيذ (وظيفي فقط، هوية ShouTech): ERPNext Sales Person
(docs.frappe.io/erpnext/sales-person) — مندوب/فريق بهرمية، عمولة افتراضية،
أهداف بمجموعة مادة وسنة مالية، مساهمة % على المستند، تعطيل دون حذف التاريخ.
Odoo لا عمولة قياسية؛ تطبيقات السوق تضيف نطاقاً (تصنيف/فريق/عميل) ومعاينة
وهدفاً وتسوية. إعادة التسعير: ERPNext قياسياً تصدير/استيراد Item Price أو
Pricing Rules بلا معاينة جماعية؛ تطبيقات Odoo/ERPNext الناضجة تجمع: نطاق
(تصنيف/قائمة/مواد مختارة)، تغيير %/مبلغ/سعر ثابت/ربح على الكلفة، تقريب
لخطوة، معاينة سطر-بسطر قديم->جديد وهامش، حارس لا-تحت-الكلفة، تاريخ سريان،
موافقة، وسجل/تراجع. Phenix mat_reprice_det: mat_add + mat_winper.

تدقيق حالي وحكم:
- بطاقة المندوب (delegate #9): موجودة RepCard محفوظة (رمز/اسمان/هاتف/عمولة%/
  هدف/مجموعة/نشط) بصلاحيات REP.REPRESENTATIVE.*. ناقص عن Phenix/ERPNext:
  حساب GL للمندوب، عنوان وبريد وجوال منفصل، نوع عمولة، فرع، باركود، عملة،
  حد فواتير آجلة، مستخدم مرتبط، مشرف/هرمية، مركز كلفة، وربط FK على الفاتورة
  بدل نص الاسم. يحتاج ترحيلاً منسقاً (لا يُبنى منفرداً لتفادي تصادم أرقام
  الترحيل بين الوكلاء) ثم حقول بطاقة + استهلاك فاتورة/عمولة/تقارير.
- إعادة التسعير الجماعي (#19): نُفذ محرك BulkReprice النقي في
  src/Dom/ItmRul.cs (Percent/Amount/WinPercentOnCost/Fixed، تقريب خطوة،
  حارس BelowCost/NegativePrice، معاينة Delta) باختبارات أرقام متوقعة في
  CustPriceT. باقي الركائز: نافذة اختيار مواد/صنف/مجموعة ومعاينة، خدمة
  تطبيق ذرية بصلاحية وتدقيق spr_price_history لكل خلية وتراجع، وربط ريبون.
  لا إغلاق للبند حتى تكتمل الركائز وفحص Windows.
- الأرصدة البعدية (mat_balancing #17): الرصيد لكل مستودع/مادة (+دفعة/خانة/
  تسلسلي). أبعاد لون/مقاس/مصدر مرتبطة بقرار مان المعلّق لأبعاد سطر الفاتورة
  (حر أم متغير مستقل المخزون والباركود)؛ لا تنفيذ قبل قراره. مجاميع وارد/صادر
  كمية وقيمة قابلة للاشتقاق من الحركات.
- أبعاد الأصول: fixed_assets فيه class_code وlocation وحالة وحسابات اقتناء/
  استبعاد وجدول إهلاك (179/208). نُفذ 2026-12-31 في AssetService:
  PostDepreciationBulkAsync إهلاك جماعي لكل الأصول النشطة (تضييق اختياري
  بصنف/موقع، تخطي المستبعد، كل أصل بسنده القابل للعكس، إعادة التشغيل لا
  تكرر لأن المستودع يرحّل الزيادة فقط) وGetDimensionSummaryAsync أرصدة
  بعدية (عدد/كلفة/مجمع/قيمة دفترية) بصنف وموقع وحالة، باختبارات أرقام
  متوقعة في Ph3SvT. ناقص: بطاقة صنف أصل بافتراضيات إهلاك/حسابات، نقل
  موقع/مسؤول بسجل، ربط فرع/مركز كلفة، ونافذة إهلاك جماعي/نقل وفحص
  Windows/طباعة — تحتاج ترحيلاً منسقاً.

## تنفيذ 2026-12-31 (تكملة) — ترحيل 224

مسح أرقام الترحيل عبر كل worktrees: 223 مأخوذ بثلاثة ترحيلات مختلفة
(work-close42 journal_line_project، work-gap-inv serial_normalized_unique،
work-gap-mfg project_dimension) — المنسق يعيد الترقيم عند الدمج. اختير
224_phenix_p1_cards (SQLite+PostgreSQL، إضافي فقط): حقول بطاقة المندوب
(حساب GL/عنوان/بريد/جوال/نوع عمولة/فرع/باركود/عملة/حد آجل/مستخدم
مرتبط/مشرف/مركز كلفة)، sales_rep_id على مستندات البيع والشراء مع تعبئة
رجعية من نص الاسم عند المطابقة، جدول asset_classes بافتراضيات، أعمدة
asset_class_id/branch/cost_center/custodian على fixed_assets، سجل
asset_transfers، وجدولا reprice_batches/lines. إثبات SQLite: سلسلة
جديدة كاملة 219 مقطعاً حتى 224 + إعادة تشغيل 224 (idempotent) بمشغّل
بيان-بيان يحترم توجيهات @if-column. ترقية قاعدة مأهولة عند 222 و
PostgreSQL الحي غير مختبرين هنا.

- المندوب: RepCard تعرض/تحفظ كل الحقول (مشرف بالرمز، تحقق حد آجل ≥0
  ونوع عمولة ومشرف موجود غير الذات في المستودع). حفظ الفاتورة/المستند
  في ComDocRepo وOrdDcR يحل sales_rep_id من الرمز/الاسم داخل نفس
  المعاملة مع بقاء لقطة الاسم؛ غير المطابق يبقى نصاً فقط.
- إعادة التسعير: BulkRepriceWin (نطاق صنف/مجموعة أو الكل، حقل سعر
  بيع/جملة/خاص، وضع، قيمة، خطوة تقريب، معاينة قديم/جديد/فرق/محظور)
  بصلاحية INV.PRICELIST.UPDATE وزر ريبون POS.BulkReprice. التطبيق ذري:
  دفعة + سطور + spr_price_history لكل خلية، تحديث متفائل يرفض الدفعة
  كلها عند تغيير متزامن؛ التراجع يعيد الأسعار القديمة ويرفض كلياً إن
  تغيّر سعر يدوياً بعد الدفعة. اختبار مستودع SQLite بأرقام متوقعة.
- الأصول: بطاقة صنف (حفظ من محرر AssetWin، اختيار الصنف يملأ
  الافتراضيات: طريقة/عمر/خردة % من الكلفة/حسابات فارغة فقط)، نقل
  موقع/فرع/مركز كلفة/مسؤول بسجل asset_transfers (يرفض المستبعد
  واللا-تغيير)، أرصدة بعدية موسعة فرع/مركز كلفة/مسؤول.
- مستثنى بقرار مان المعلّق: أبعاد سطر الفاتورة والأرصدة المخزنية
  البعدية المعتمدة عليها. باقي: فحص Windows (RepCard/AssetWin/
  BulkRepriceWin)، PostgreSQL حي لترحيل 224، طباعة.
