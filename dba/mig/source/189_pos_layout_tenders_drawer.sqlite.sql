-- 189 - POS layout tenders + drawer permission (SQLite).
-- Owner POS screenshot structure (2026-12-17): the till payment
-- cluster offers cash / on account / credit card / K-Net /
-- Visa-Mastercard. CASH, CREDIT, VISA and MC already seed; KNET
-- (Kuwait's debit network) and a generic CARD method were missing,
-- so a configured till could not offer them without manual setup.
-- Both seed as global POS-enabled card methods; a company row with
-- the same code still overrides by code.
-- POS.DRAWER.OPEN: no-sale drawer opening from the till command
-- panel is a sensitive manager right, seeded to
-- ROLE_ADMINISTRATOR only and removed from the SYS_CASHIER
-- template (which sweeps the POS group). The automatic drawer
-- kick after a completed cash sale is not gated by it.
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', 'كي نت', 'Card', 1, 9, 'seed');
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-card', '', 'CARD', 'Credit card', 'بطاقة ائتمان', 'Card', 1, 10, 'seed');
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DRAWER.OPEN','Drawer - Open (No Sale)','POS','DRAWER','OPEN','الدرج - فتح (بدون بيع)','Drawer - Open (No Sale)','Open the cash drawer from the POS command panel without a sale (migration 189)',403,1);
UPDATE permissions SET group_code='POS',feature_code='DRAWER',operation_code='OPEN',name_ar='الدرج - فتح (بدون بيع)',name_en='Drawer - Open (No Sale)',display_order=403,is_sensitive=1 WHERE permission_code='POS.DRAWER.OPEN';
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'POS.DRAWER.OPEN';
DELETE FROM permission_template_grants
WHERE template_id IN (SELECT template_id FROM permission_templates WHERE company_id IS NULL AND template_code = 'SYS_CASHIER')
  AND permission_id IN (SELECT permission_id FROM permissions WHERE permission_code = 'POS.DRAWER.OPEN');
