-- 178 - Fixed-asset acquisition/disposal GL state + ZATCA claim guard (SQLite).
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
-- PostgreSQL counterpart: postgresql/179_fixed_assets_gl_einvoice_guard.sql.

-- @if-column-missing fixed_assets.acquisition_account_code
ALTER TABLE fixed_assets ADD COLUMN acquisition_account_code TEXT;
-- @if-column-missing fixed_assets.acquisition_journal_id
ALTER TABLE fixed_assets ADD COLUMN acquisition_journal_id TEXT;
-- @if-column-missing fixed_assets.disposal_date
ALTER TABLE fixed_assets ADD COLUMN disposal_date TEXT;
-- @if-column-missing fixed_assets.disposal_proceeds
ALTER TABLE fixed_assets ADD COLUMN disposal_proceeds NUMERIC;
-- @if-column-missing fixed_assets.disposal_account_code
ALTER TABLE fixed_assets ADD COLUMN disposal_account_code TEXT;
-- @if-column-missing fixed_assets.disposal_journal_id
ALTER TABLE fixed_assets ADD COLUMN disposal_journal_id TEXT;

-- @if-column-missing einvoice_submissions.submitted_by
ALTER TABLE einvoice_submissions ADD COLUMN submitted_by TEXT NOT NULL DEFAULT '';

CREATE UNIQUE INDEX IF NOT EXISTS ux_einvoice_one_submitted
    ON einvoice_submissions (company_id, doc_kind, doc_id)
    WHERE status = 'submitted';

-- Permissions: posting an asset acquisition/disposal (and reversing
-- either) moves the GL, and submitting an e-invoice to the authority
-- is irreversible outside the program; both are sensitive.
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('AST.ASSET.POST','Fixed Assets - Post Acquisition/Disposal','ASSETS','ASSET','POST','الأصول الثابتة - ترحيل الاقتناء/الاستبعاد','Fixed Assets - Post Acquisition/Disposal','Post and reverse fixed-asset acquisition and disposal journals (migration 178)',664,1);
UPDATE permissions SET group_code='ASSETS',feature_code='ASSET',operation_code='POST',name_ar='الأصول الثابتة - ترحيل الاقتناء/الاستبعاد',name_en='Fixed Assets - Post Acquisition/Disposal',display_order=664,is_sensitive=1 WHERE permission_code='AST.ASSET.POST';

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.EINVOICE.SUBMIT','E-Invoice - Submit','ACCOUNTING','EINVOICE','SUBMIT','الفاتورة الإلكترونية - إرسال','E-Invoice - Submit','Generate and submit e-invoices to the tax authority (migration 178)',665,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='EINVOICE',operation_code='SUBMIT',name_ar='الفاتورة الإلكترونية - إرسال',name_en='E-Invoice - Submit',display_order=665,is_sensitive=1 WHERE permission_code='ACC.EINVOICE.SUBMIT';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code IN ('AST.ASSET.POST', 'ACC.EINVOICE.SUBMIT');
