-- 178 - Bank/cheque integrity (SQLite).
-- P1: (1) a book line can be matched to at most ONE live statement
-- line per company — partial unique index, the database second line
-- behind the repository match-stealing guard; (2) reopening a closed
-- bank statement is its own sensitive permission
-- BANK.RECONCILIATION.REOPEN, seeded to administrators only (closing
-- must be a control, not a reversible toggle for every executor).
-- Existing duplicate matches (the defect this fixes) make index
-- creation fail loudly instead of silently unlinking a statement:
-- unmatch the duplicates, then re-run the migrator.

CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_statement_lines_matched_key
    ON bank_statement_lines(company_id, matched_journal_line_key)
    WHERE matched_journal_line_key IS NOT NULL AND is_deleted = 0;

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('BANK.RECONCILIATION.REOPEN','Bank Reconciliation - Reopen Statement','BANKING','RECONCILIATION','REOPEN','Bank Reconciliation - Reopen Statement','Bank Reconciliation - Reopen Statement','Reopen a closed bank statement with a recorded reason (migration 178)',558,1);
UPDATE permissions SET group_code='BANKING',feature_code='RECONCILIATION',operation_code='REOPEN',name_ar='Bank Reconciliation - Reopen Statement',name_en='Bank Reconciliation - Reopen Statement',display_order=558,is_sensitive=1 WHERE permission_code='BANK.RECONCILIATION.REOPEN';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code = 'BANK.RECONCILIATION.REOPEN';
