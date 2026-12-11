-- 175 - Tamper-evident audit hash chain (SQLite).
-- security_audit_log (029) and sau_document_events (103) were plain
-- append-only-by-convention tables: anyone with database write access
-- could edit or delete a historical row and nothing noticed. From this
-- migration every writer (AuditTx, SecurityAuditLog, permission-template
-- audit, DocEvents) stamps each row with a SHA-256 chain: chain_seq
-- (per-stream sequence), prev_hash (previous row's row_hash, or the
-- genesis constant for the first chained row) and row_hash over the
-- canonical row content. audit_chain_head holds the last seq/hash per
-- stream and is updated in the SAME transaction as the audit row, so
-- tail truncation, middle deletion, content edit and forked inserts
-- are all detectable by AuditChain.Verify. Rows written before 175 keep
-- NULL chain columns: they are the legacy segment, reported as such by
-- verification (never silently treated as proven).
-- PostgreSQL counterpart: postgresql/175_audit_hash_chain.sql.

-- @if-column-missing security_audit_log.chain_seq
ALTER TABLE security_audit_log ADD COLUMN chain_seq INTEGER;
-- @if-column-missing security_audit_log.prev_hash
ALTER TABLE security_audit_log ADD COLUMN prev_hash TEXT;
-- @if-column-missing security_audit_log.row_hash
ALTER TABLE security_audit_log ADD COLUMN row_hash TEXT;

-- @if-column-missing sau_document_events.chain_seq
ALTER TABLE sau_document_events ADD COLUMN chain_seq INTEGER;
-- @if-column-missing sau_document_events.prev_hash
ALTER TABLE sau_document_events ADD COLUMN prev_hash TEXT;
-- @if-column-missing sau_document_events.row_hash
ALTER TABLE sau_document_events ADD COLUMN row_hash TEXT;

CREATE TABLE IF NOT EXISTS audit_chain_head (
    stream TEXT NOT NULL PRIMARY KEY CHECK (stream IN ('SEC', 'DOC')),
    last_seq INTEGER NOT NULL DEFAULT 0,
    last_hash TEXT NOT NULL,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
INSERT OR IGNORE INTO audit_chain_head(stream, last_seq, last_hash)
VALUES ('SEC', 0, '0000000000000000000000000000000000000000000000000000000000000000');
INSERT OR IGNORE INTO audit_chain_head(stream, last_seq, last_hash)
VALUES ('DOC', 0, '0000000000000000000000000000000000000000000000000000000000000000');

CREATE UNIQUE INDEX IF NOT EXISTS ux_security_audit_chain_seq
    ON security_audit_log(chain_seq) WHERE chain_seq IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_security_audit_prev_hash
    ON security_audit_log(prev_hash) WHERE prev_hash IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_security_audit_row_hash
    ON security_audit_log(row_hash) WHERE row_hash IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_sau_doc_events_chain_seq
    ON sau_document_events(chain_seq) WHERE chain_seq IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_sau_doc_events_prev_hash
    ON sau_document_events(prev_hash) WHERE prev_hash IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_sau_doc_events_row_hash
    ON sau_document_events(row_hash) WHERE row_hash IS NOT NULL;

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('AUDIT.CHAIN.VERIFY','Audit Chain - Verify','AUDIT','CHAIN','VERIFY','Audit Chain - Verify','Audit Chain - Verify','Verify the tamper-evident audit hash chain (migration 175)',412,1);
UPDATE permissions SET group_code='AUDIT',feature_code='CHAIN',operation_code='VERIFY',name_ar='Audit Chain - Verify',name_en='Audit Chain - Verify',display_order=412,is_sensitive=1 WHERE permission_code='AUDIT.CHAIN.VERIFY';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'AUDIT.CHAIN.VERIFY';
