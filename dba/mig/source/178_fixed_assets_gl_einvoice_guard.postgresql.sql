-- 178 - Fixed-asset acquisition/disposal GL state + ZATCA claim guard (PostgreSQL).
-- Acquisition and disposal now post real journals (AST-ACQ / AST-DISP);
-- the register row names the live journal so a second posting, a cost
-- edit under a posted acquisition, or a delete under posted history is
-- refused, and reversal can clear exactly the state it created.
-- einvoice_submissions gains the claiming user; the partial unique
-- index makes 'submitted' (the in-flight claim status, previously
-- unused) unique per company/document, so two concurrent submissions
-- of the same invoice cannot both reach the authority. Existing
-- cleared/reported duplicates are NOT indexed: a database that already
-- carries them must still upgrade (the atomic claim in EinvSvc blocks
-- any further submission for such a document).
-- SQLite counterpart: sqlite/178_fixed_assets_gl_einvoice_guard.sql.

ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS acquisition_account_code TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS acquisition_journal_id TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS disposal_date TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS disposal_proceeds NUMERIC;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS disposal_account_code TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS disposal_journal_id TEXT;

ALTER TABLE einvoice_submissions ADD COLUMN IF NOT EXISTS submitted_by TEXT NOT NULL DEFAULT '';

CREATE UNIQUE INDEX IF NOT EXISTS ux_einvoice_one_submitted
    ON einvoice_submissions (company_id, doc_kind, doc_id)
    WHERE status = 'submitted';

-- Permissions: posting an asset acquisition/disposal (and reversing
-- either) moves the GL, and submitting an e-invoice to the authority
-- is irreversible outside the program; both are sensitive.
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('AST.ASSET.POST','Fixed Assets - Post Acquisition/Disposal','ASSETS','ASSET','POST','الأصول الثابتة - ترحيل الاقتناء/الاستبعاد','Fixed Assets - Post Acquisition/Disposal','Post and reverse fixed-asset acquisition and disposal journals (migration 178)',664,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.EINVOICE.SUBMIT','E-Invoice - Submit','ACCOUNTING','EINVOICE','SUBMIT','الفاتورة الإلكترونية - إرسال','E-Invoice - Submit','Generate and submit e-invoices to the tax authority (migration 178)',665,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true
  AND p.permission_code IN ('AST.ASSET.POST', 'ACC.EINVOICE.SUBMIT')
ON CONFLICT DO NOTHING;
