-- 185 - POS shift close posts GL (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BOOLEAN flags, ON CONFLICT seed upserts, deterministic md5
-- account id (migration-059 pattern).

ALTER TABLE pos_sessions ADD COLUMN IF NOT EXISTS journal_ref TEXT;

ALTER TABLE pos_cash_closings ADD COLUMN IF NOT EXISTS session_id TEXT;

ALTER TABLE pos_cash_closings ADD COLUMN IF NOT EXISTS journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':185:' || '306')::uuid,
       c.company_id,
       '306',
       'Other Income',
       'إيرادات أخرى',
       'REVENUE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '301'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':185:' || '518')::uuid,
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;
