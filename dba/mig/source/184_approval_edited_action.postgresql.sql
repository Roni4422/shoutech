-- 183 - Approval history: allow the EditedAfterApproval action (PostgreSQL).
-- See the SQLite companion for the design note. The 098 CHECK constraint
-- name is not pinned, so drop every CHECK on the action column by
-- introspection, then add the widened constraint under a fixed name.

CREATE TABLE IF NOT EXISTS sau_approval_history (
    history_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_id BIGINT NOT NULL,
    doc_kind TEXT NOT NULL,
    action TEXT NOT NULL CHECK (action IN ('Submitted', 'Approved', 'Rejected', 'Amended', 'EditedAfterApproval')),
    from_state TEXT NOT NULL,
    to_state TEXT NOT NULL,
    actor TEXT NOT NULL,
    reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

DO $$
DECLARE
    constraint_name TEXT;
BEGIN
    FOR constraint_name IN
        SELECT con.conname
        FROM pg_constraint con
        JOIN pg_class rel ON rel.oid = con.conrelid
        JOIN pg_namespace nsp ON nsp.oid = rel.relnamespace
        WHERE rel.relname = 'sau_approval_history'
          AND nsp.nspname = current_schema()
          AND con.contype = 'c'
          AND pg_get_constraintdef(con.oid) LIKE '%action%'
    LOOP
        EXECUTE format('ALTER TABLE sau_approval_history DROP CONSTRAINT %I', constraint_name);
    END LOOP;
END $$;

ALTER TABLE sau_approval_history
    ADD CONSTRAINT sau_approval_history_action_check
    CHECK (action IN ('Submitted', 'Approved', 'Rejected', 'Amended', 'EditedAfterApproval'));

CREATE INDEX IF NOT EXISTS ix_sau_approval_history_doc
    ON sau_approval_history(company_id, doc_id, created_at);
