-- 175 - Repair COA account types seeded from the code's first digit (SQLite).
-- Company seeding used to derive account_type from the first digit of the
-- account code (1 ASSET, 2 LIABILITY, 3 EQUITY, 5 REVENUE, else EXPENSE),
-- ignoring the COA template's own type. That mistyped every template
-- account whose family does not follow the digit: equity 21/2101-2106 as
-- LIABILITY, revenue 301-308 as EQUITY, expense 5/501-523 as REVENUE, and
-- the closing-accounts group 6 as EXPENSE (contra-asset 1190 already
-- lands on ASSET, so it needs no repair). Summary code 3 is Revenue in
-- the full templates but Net Purchases in the empty template, and code
-- 4 is Net Sales there; the name guard below distinguishes them, so
-- both shapes are repaired without guessing.
-- The repair is deliberately narrow: a row is corrected only when its
-- stored type is exactly the wrong derived type AND its name still
-- matches the template name (English or Arabic) for that code, so a
-- user-created or user-retyped account is never flipped. Seeding and
-- account save/renumber now carry the template/stored type instead of
-- deriving it, so this runs once and stays repaired.
-- It also seeds Retained Earnings (2104, EQUITY, postable) into
-- companies that carry the equity group (21) but not 2104 — the empty
-- template has no 2104 — because party opening balances post against
-- 2104 (the former hard-coded "32" exists in no template).
-- PostgreSQL counterpart: postgresql/177_coa_account_type_repair.sql.

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EQUITY'
  AND (
    (account_code = '301' AND (account_name IN ('Goods Sales') OR name_ar IN ('مبيعات البضاعة')))
    OR     (account_code = '302' AND (account_name IN ('Sales Returns and Allowances') OR name_ar IN ('مردودات ومسموحات المبيعات')))
    OR     (account_code = '303' AND (account_name IN ('Service Revenue') OR name_ar IN ('إيرادات الخدمات')))
    OR     (account_code = '304' AND (account_name IN ('Contract and Project Revenue') OR name_ar IN ('إيرادات العقود والمشاريع')))
    OR     (account_code = '305' AND (account_name IN ('Sales Discounts') OR name_ar IN ('خصومات المبيعات')))
    OR     (account_code = '306' AND (account_name IN ('Other Income') OR name_ar IN ('إيرادات أخرى')))
    OR     (account_code = '307' AND (account_name IN ('Gain on Disposal of Assets') OR name_ar IN ('أرباح بيع الأصول')))
    OR     (account_code = '308' AND (account_name IN ('Inter-centre Revenue') OR name_ar IN ('إيرادات بين المراكز')))
  );

UPDATE chart_of_accounts
SET account_type = 'EQUITY'
WHERE account_type = 'EXPENSE'
  AND (
    (account_code = '6' AND (account_name IN ('Closing Accounts') OR name_ar IN ('الحسابات الختامية')))
  );

UPDATE chart_of_accounts
SET account_type = 'EQUITY'
WHERE account_type = 'LIABILITY'
  AND (
    (account_code = '21' AND (account_name IN ('Equity') OR name_ar IN ('حقوق الملكية')))
    OR     (account_code = '2101' AND (account_name IN ('Share Capital') OR name_ar IN ('رأس المال')))
    OR     (account_code = '2102' AND (account_name IN ('Owner or Partners Current Account') OR name_ar IN ('الحساب الجاري للمالك أو الشركاء')))
    OR     (account_code = '2103' AND (account_name IN ('Reserves') OR name_ar IN ('الاحتياطيات')))
    OR     (account_code = '2104' AND (account_name IN ('Retained Earnings') OR name_ar IN ('الأرباح المحتجزة')))
    OR     (account_code = '2105' AND (account_name IN ('Current Year Profit or Loss') OR name_ar IN ('ربح أو خسارة السنة الحالية')))
    OR     (account_code = '2106' AND (account_name IN ('Dividends Payable') OR name_ar IN ('توزيعات الأرباح المستحقة')))
  );

UPDATE chart_of_accounts
SET account_type = 'EXPENSE'
WHERE account_type = 'REVENUE'
  AND (
    (account_code = '5' AND (account_name IN ('Expenses', 'Operating and Administrative Expenses') OR name_ar IN ('المصروفات', 'المصروفات التشغيلية والإدارية')))
    OR     (account_code = '501' AND (account_name IN ('Salaries and Wages') OR name_ar IN ('الرواتب والأجور')))
    OR     (account_code = '502' AND (account_name IN ('Rent Expense') OR name_ar IN ('مصروف الإيجار')))
    OR     (account_code = '503' AND (account_name IN ('Utilities and Energy') OR name_ar IN ('المرافق والطاقة')))
    OR     (account_code = '504' AND (account_name IN ('Telecommunications and Internet') OR name_ar IN ('الاتصالات والإنترنت')))
    OR     (account_code = '505' AND (account_name IN ('Depreciation and Amortization') OR name_ar IN ('الإهلاك والاستهلاك')))
    OR     (account_code = '506' AND (account_name IN ('General and Administrative Expenses') OR name_ar IN ('المصروفات العامة والإدارية')))
    OR     (account_code = '507' AND (account_name IN ('Marketing and Advertising') OR name_ar IN ('التسويق والإعلان')))
    OR     (account_code = '508' AND (account_name IN ('Bank Charges') OR name_ar IN ('المصروفات البنكية')))
    OR     (account_code = '509' AND (account_name IN ('Foreign Exchange Losses') OR name_ar IN ('خسائر فروق العملات الأجنبية')))
    OR     (account_code = '510' AND (account_name IN ('Repairs and Maintenance') OR name_ar IN ('الإصلاح والصيانة')))
    OR     (account_code = '511' AND (account_name IN ('Professional and Consulting Fees') OR name_ar IN ('الأتعاب المهنية والاستشارية')))
    OR     (account_code = '512' AND (account_name IN ('Travel and Transportation') OR name_ar IN ('السفر والنقل')))
    OR     (account_code = '513' AND (account_name IN ('Insurance Expense') OR name_ar IN ('مصروف التأمين')))
    OR     (account_code = '514' AND (account_name IN ('Credit Losses and Bad Debts') OR name_ar IN ('خسائر الائتمان والديون المعدومة')))
    OR     (account_code = '515' AND (account_name IN ('Finance Costs and Interest') OR name_ar IN ('تكاليف التمويل والفوائد')))
    OR     (account_code = '516' AND (account_name IN ('Income Tax Expense') OR name_ar IN ('مصروف ضريبة الدخل')))
    OR     (account_code = '517' AND (account_name IN ('Income Tax Expense', 'Taxes and Duties Expense', 'Zakat Expense', 'Zakat or Income Tax Expense') OR name_ar IN ('مصروف الزكاة', 'مصروف الزكاة أو ضريبة الدخل', 'مصروف الضرائب والرسوم', 'مصروف ضريبة الدخل')))
    OR     (account_code = '518' AND (account_name IN ('Miscellaneous Expenses') OR name_ar IN ('مصروفات متنوعة')))
    OR     (account_code = '519' AND (account_name IN ('Costs Allocated to Profit Centres') OR name_ar IN ('التكاليف المحملة على مراكز الربحية')))
    OR     (account_code = '520' AND (account_name IN ('Factory Machinery Maintenance') OR name_ar IN ('صيانة آلات المصنع')))
    OR     (account_code = '521' AND (account_name IN ('Factory Supervisory Labor') OR name_ar IN ('عمالة الإشراف بالمصنع')))
    OR     (account_code = '522' AND (account_name IN ('Factory Utilities and Energy') OR name_ar IN ('مرافق وطاقة المصنع')))
    OR     (account_code = '523' AND (account_name IN ('Manufacturing Equipment Depreciation') OR name_ar IN ('إهلاك معدات التصنيع')))
  );

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EQUITY'
  AND account_code = '3'
  AND (account_name IN ('Revenue') OR name_ar IN ('الإيرادات'));

UPDATE chart_of_accounts
SET account_type = 'EXPENSE'
WHERE account_type = 'EQUITY'
  AND account_code = '3'
  AND (account_name IN ('Net Purchases') OR name_ar IN ('صافي المشتريات'));

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EXPENSE'
  AND account_code = '4'
  AND (account_name IN ('Net Sales') OR name_ar IN ('صافي المبيعات'));

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '2104',
       'Retained Earnings',
       'الأرباح المحتجزة',
       'EQUITY',
       (SELECT p.account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '21'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '21')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '2104');
