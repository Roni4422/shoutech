-- 175 - Tamper-evident audit hash chain (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: ADD COLUMN IF NOT EXISTS, partial unique indexes, ON CONFLICT
-- seed upserts. Chain hashes are lowercase hex SHA-256 text on both
-- providers so a chain verifies identically after a provider move.

ALTER TABLE security_audit_log ADD COLUMN IF NOT EXISTS chain_seq BIGINT;
ALTER TABLE security_audit_log ADD COLUMN IF NOT EXISTS prev_hash TEXT;
ALTER TABLE security_audit_log ADD COLUMN IF NOT EXISTS row_hash TEXT;

ALTER TABLE sau_document_events ADD COLUMN IF NOT EXISTS chain_seq BIGINT;
ALTER TABLE sau_document_events ADD COLUMN IF NOT EXISTS prev_hash TEXT;
ALTER TABLE sau_document_events ADD COLUMN IF NOT EXISTS row_hash TEXT;

CREATE TABLE IF NOT EXISTS audit_chain_head (
    stream TEXT NOT NULL PRIMARY KEY CHECK (stream IN ('SEC', 'DOC')),
    last_seq BIGINT NOT NULL DEFAULT 0,
    last_hash TEXT NOT NULL,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
INSERT INTO audit_chain_head(stream, last_seq, last_hash)
VALUES ('SEC', 0, '0000000000000000000000000000000000000000000000000000000000000000')
ON CONFLICT(stream) DO NOTHING;
INSERT INTO audit_chain_head(stream, last_seq, last_hash)
VALUES ('DOC', 0, '0000000000000000000000000000000000000000000000000000000000000000')
ON CONFLICT(stream) DO NOTHING;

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

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('AUDIT.CHAIN.VERIFY','Audit Chain - Verify','AUDIT','CHAIN','VERIFY','Audit Chain - Verify','Audit Chain - Verify','Verify the tamper-evident audit hash chain (migration 175)',412,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code = 'AUDIT.CHAIN.VERIFY' ON CONFLICT DO NOTHING;
