-- 178 - Bank/cheque integrity (PostgreSQL).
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

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('BANK.RECONCILIATION.REOPEN','Bank Reconciliation - Reopen Statement','BANKING','RECONCILIATION','REOPEN','Bank Reconciliation - Reopen Statement','Bank Reconciliation - Reopen Statement','Reopen a closed bank statement with a recorded reason (migration 178)',558,true)
ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true
  AND p.permission_code = 'BANK.RECONCILIATION.REOPEN'
ON CONFLICT DO NOTHING;
