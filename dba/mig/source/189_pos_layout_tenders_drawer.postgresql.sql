-- 189 - POS layout tenders + drawer permission (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', 'كي نت', 'Card', TRUE, 9, 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-card', '', 'CARD', 'Credit card', 'بطاقة ائتمان', 'Card', TRUE, 10, 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DRAWER.OPEN','Drawer - Open (No Sale)','POS','DRAWER','OPEN','الدرج - فتح (بدون بيع)','Drawer - Open (No Sale)','Open the cash drawer from the POS command panel without a sale (migration 189)',403,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'POS.DRAWER.OPEN'
ON CONFLICT DO NOTHING;
DELETE FROM permission_template_grants
WHERE template_id IN (SELECT template_id FROM permission_templates WHERE company_id IS NULL AND template_code = 'SYS_CASHIER')
  AND permission_id IN (SELECT permission_id FROM permissions WHERE permission_code = 'POS.DRAWER.OPEN');
