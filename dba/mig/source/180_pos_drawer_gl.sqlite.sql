-- 180 - POS drawer movements post GL (SQLite).
-- A drawer paid-out / paid-in was a Z-report reconciliation record
-- only: cash left or entered the drawer with no journal entry, so
-- the Cash account never reflected till expenses or float top-ups.
-- PosRepository now posts, in the recording transaction:
--   OUT (paid-out): Dr Miscellaneous Expenses (518) / Cr Cash (131)
--   IN  (paid-in):  Dr Cash (131) / Cr POS Drawer Clearing (1217)
-- and stamps the journal document number on the movement row.
-- This migration adds that stamp column and seeds both accounts
-- into existing companies that carry Cash (131) but lack them
-- (new companies receive them from the COA templates).
-- PostgreSQL counterpart: postgresql/180_pos_drawer_gl.sql.

-- @if-column-missing pos_session_expenses.journal_ref
ALTER TABLE pos_session_expenses ADD COLUMN journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '1217',
       'POS Drawer Clearing',
       'حساب تسوية درج نقاط البيع',
       'ASSET',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '1216'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '1217');

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '518');
