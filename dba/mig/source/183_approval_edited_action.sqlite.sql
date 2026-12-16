-- 183 - Approval history: allow the EditedAfterApproval action (SQLite).
-- Editing a Pending/Approved sales draft voids the approval and records
-- action 'EditedAfterApproval' (SalesApprovalAction, OrdDcR/InvRepo),
-- but migration 098's CHECK only allowed Submitted/Approved/Rejected/
-- Amended, so every such edit failed with a CHECK constraint error and
-- rolled back. Widen the CHECK by rebuilding the table (SQLite cannot
-- alter a CHECK in place); history rows and the doc index carry over.
-- PostgreSQL counterpart: postgresql/183_approval_edited_action.sql.

CREATE TABLE IF NOT EXISTS sau_approval_history (
    history_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_id INTEGER NOT NULL,
    doc_kind TEXT NOT NULL,
    action TEXT NOT NULL CHECK (action IN ('Submitted', 'Approved', 'Rejected', 'Amended', 'EditedAfterApproval')),
    from_state TEXT NOT NULL,
    to_state TEXT NOT NULL,
    actor TEXT NOT NULL,
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE sau_approval_history_183 (
    history_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_id INTEGER NOT NULL,
    doc_kind TEXT NOT NULL,
    action TEXT NOT NULL CHECK (action IN ('Submitted', 'Approved', 'Rejected', 'Amended', 'EditedAfterApproval')),
    from_state TEXT NOT NULL,
    to_state TEXT NOT NULL,
    actor TEXT NOT NULL,
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

INSERT INTO sau_approval_history_183
    (history_id, company_id, doc_id, doc_kind, action, from_state, to_state, actor, reason, created_at)
SELECT history_id, company_id, doc_id, doc_kind, action, from_state, to_state, actor, reason, created_at
FROM sau_approval_history;

DROP TABLE sau_approval_history;
ALTER TABLE sau_approval_history_183 RENAME TO sau_approval_history;

CREATE INDEX IF NOT EXISTS ix_sau_approval_history_doc
    ON sau_approval_history(company_id, doc_id, created_at);
