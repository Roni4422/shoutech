-- 176 - Unified approval engine (PostgreSQL).
-- One policy per (company, document kind) with sequential amount-tier
-- steps replaces the fragmented approval gates (purchase requisition
-- chains and optional sales approval keep their native workflows).
-- Design compared with Dynamics 365 Business Central approval
-- workflows (amount limits, approver chains, delegation) and ERPNext
-- workflows, adapted as ShouTech's own: policies are OFF until an
-- administrator enables one, so posting behaviour is unchanged on
-- upgrade. A step joins the chain when the base-currency amount
-- reaches min_amount and does not exceed max_amount (the approver's
-- authority limit; larger amounts escalate past that step). Requests
-- carry the approved amount snapshot: editing a document invalidates
-- its pending/approved requests and the posting gate re-checks the
-- amount, so an approval can never cover different content.
-- Delegations are time-boxed; requests may carry an escalation due
-- time and an expiry. Every transition is audited in the caller's
-- transaction (AuditTx hash chain, plus DocEvents for commercial
-- documents). company_key is the company CODE (guid keys resolve to
-- it, the sau_* convention). Timestamps are UTC ISO text on both
-- providers so ordering/comparison is identical after a provider move.
-- See the SQLite companion for the design note. Dialect differences
-- only: boolean flags and ON CONFLICT seed upserts.

CREATE TABLE IF NOT EXISTS appr_policies (
    policy_id TEXT NOT NULL PRIMARY KEY,
    company_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT false,
    escalation_hours INTEGER NOT NULL DEFAULT 0 CHECK (escalation_hours >= 0),
    expiry_hours INTEGER NOT NULL DEFAULT 0 CHECK (expiry_hours >= 0),
    created_by TEXT,
    updated_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT,
    UNIQUE (company_key, doc_kind)
);

CREATE TABLE IF NOT EXISTS appr_steps (
    step_id TEXT NOT NULL PRIMARY KEY,
    policy_id TEXT NOT NULL REFERENCES appr_policies(policy_id) ON DELETE CASCADE,
    step_no INTEGER NOT NULL CHECK (step_no >= 1),
    min_amount NUMERIC NOT NULL DEFAULT 0 CHECK (min_amount >= 0),
    max_amount NUMERIC CHECK (max_amount IS NULL OR max_amount > min_amount),
    approver_user TEXT,
    role_code TEXT,
    permission_code TEXT,
    UNIQUE (policy_id, step_no)
);
CREATE INDEX IF NOT EXISTS ix_appr_steps_policy ON appr_steps(policy_id, step_no);

CREATE TABLE IF NOT EXISTS appr_requests (
    request_id TEXT NOT NULL PRIMARY KEY,
    company_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL,
    doc_key TEXT NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    amount NUMERIC NOT NULL CHECK (amount >= 0),
    currency_code TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Approved', 'Rejected', 'Invalidated', 'Expired', 'Cancelled')),
    current_step INTEGER NOT NULL DEFAULT 1,
    total_steps INTEGER NOT NULL DEFAULT 1,
    submitter TEXT NOT NULL,
    creator TEXT NOT NULL DEFAULT '',
    submitted_at TEXT NOT NULL,
    due_at TEXT,
    expires_at TEXT,
    escalated BOOLEAN NOT NULL DEFAULT false,
    decided_at TEXT,
    decided_by TEXT,
    reason TEXT,
    policy_id TEXT,
    -- Snapshot of the applicable steps at submit time: editing the
    -- policy afterwards never rewrites an in-flight chain.
    steps_json TEXT NOT NULL DEFAULT '[]'
);
CREATE INDEX IF NOT EXISTS ix_appr_requests_doc
    ON appr_requests(company_key, doc_kind, doc_key, status);
CREATE INDEX IF NOT EXISTS ix_appr_requests_inbox
    ON appr_requests(company_key, status, due_at);

CREATE TABLE IF NOT EXISTS appr_decisions (
    decision_id TEXT NOT NULL PRIMARY KEY,
    request_id TEXT NOT NULL REFERENCES appr_requests(request_id) ON DELETE CASCADE,
    step_no INTEGER NOT NULL,
    actor TEXT NOT NULL,
    on_behalf_of TEXT,
    action TEXT NOT NULL CHECK (action IN ('Approved', 'Rejected')),
    reason TEXT,
    created_at TEXT NOT NULL,
    UNIQUE (request_id, step_no)
);

CREATE TABLE IF NOT EXISTS appr_delegations (
    delegation_id TEXT NOT NULL PRIMARY KEY,
    company_key TEXT NOT NULL,
    delegator TEXT NOT NULL,
    delegate_user TEXT NOT NULL,
    doc_kind TEXT,
    valid_from TEXT NOT NULL,
    valid_to TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK (valid_to > valid_from)
);
CREATE INDEX IF NOT EXISTS ix_appr_delegations_delegate
    ON appr_delegations(company_key, delegate_user, is_active);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('APPROVAL.VIEW','Approval - View','APPROVAL','INBOX','VIEW','Approval - View','Approval - View','View approval policies, requests and delegations (migration 176)',413,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('APPROVAL.DECIDE','Approval - Decide','APPROVAL','INBOX','DECIDE','Approval - Decide','Approval - Decide','Approve or reject approval requests assigned by policy steps (migration 176)',414,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('APPROVAL.POLICY.MANAGE','Approval - Manage Policies','APPROVAL','POLICY','MANAGE','Approval - Manage Policies','Approval - Manage Policies','Create and edit unified approval policies and amount tiers (migration 176)',415,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('APPROVAL.DELEGATE.MANAGE','Approval - Manage Delegations','APPROVAL','DELEGATION','MANAGE','Approval - Manage Delegations','Approval - Manage Delegations','Create and revoke approval delegations for other users (migration 176)',416,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true
  AND p.permission_code IN ('APPROVAL.VIEW','APPROVAL.DECIDE','APPROVAL.POLICY.MANAGE','APPROVAL.DELEGATE.MANAGE') ON CONFLICT DO NOTHING;
