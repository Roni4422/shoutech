-- 185 - POS shift close posts GL (SQLite).
-- A shift close was a reconciliation record only: counted cash,
-- expected cash and the over/short variance were stored, but the
-- Cash account never reflected the shortage/overage, and counted
-- cash never transferred to the terminal's cashbox-closing account.
-- PosRepository now posts, in the closing transaction (source PCL):
--   closing account defined: Dr closing counted / Cr Cash expected,
--     shortage Dr Miscellaneous Expenses (518), overage Cr Other
--     Income (306) for the variance;
--   no closing account: only the variance journals against Cash
--     (131) and the counted cash stays as the next float.
-- Reopening a closed session (POS.SESSION.REOPEN) reverses that
-- journal and restores the session in one transaction; the generic
-- journal reversal refuses PCL entries so the two cannot desync.
-- This migration stamps the close journal on the session and on the
-- closings register (with the session link the reversal marks),
-- and seeds Other Income (306) / Miscellaneous Expenses (518) into
-- existing companies that carry Cash (131) but lack them (the
-- simple/profit-centers COA templates gain both for new companies).
-- PostgreSQL counterpart: postgresql/185_pos_shift_close_gl.sql.

-- @if-column-missing pos_sessions.journal_ref
ALTER TABLE pos_sessions ADD COLUMN journal_ref TEXT;

-- @if-column-missing pos_cash_closings.session_id
ALTER TABLE pos_cash_closings ADD COLUMN session_id TEXT;

-- @if-column-missing pos_cash_closings.journal_ref
ALTER TABLE pos_cash_closings ADD COLUMN journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '306',
       'Other Income',
       'إيرادات أخرى',
       'REVENUE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '301'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '306');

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
