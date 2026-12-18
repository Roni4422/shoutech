-- Rename inventory concepts to the approved compact identifiers.
-- Development schema reset is accepted; these renames establish the canonical schema.
ALTER TABLE materials RENAME TO cls;
ALTER TABLE material_attributes RENAME TO cls_attributes;
ALTER TABLE material_extra_barcodes RENAME TO cls_extra_barcodes;
ALTER TABLE material_price_list RENAME TO cls_price_list;
ALTER TABLE material_suppliers RENAME TO cls_suppliers;
ALTER TABLE material_stock_balances RENAME TO cls_stock_balances;
ALTER TABLE material_stock_movements RENAME TO cls_stock_movements;
ALTER TABLE material_groups RENAME TO itm_grp;
ALTER TABLE material_group_sequences RENAME TO itm_grp_sequences;
ALTER TABLE material_group_items RENAME TO itm_grp_cls;
DO $migration$
BEGIN
    IF to_regclass('group_promotion_rules') IS NOT NULL THEN
        IF to_regclass('itm_grp_promo_rule') IS NULL THEN
            ALTER TABLE group_promotion_rules RENAME TO itm_grp_promo_rule;
        ELSE
            INSERT INTO itm_grp_promo_rule
                (id, company_id, itm_grp_id, title, offer_type, discount_pct, min_qty,
                 gift_cls_code, gift_qty, customer_code, valid_from, valid_to, priority,
                 is_active, is_deleted, created_by, created_at, updated_by, updated_at)
            SELECT id, company_id, group_id, title, offer_type, discount_pct, min_qty,
                   gift_material_code, gift_qty, customer_code,
                   normalized.normalized_from,
                   CASE WHEN normalized.normalized_to > normalized.normalized_from
                        THEN normalized.normalized_to ELSE '9999-12-31T23:59:59' END,
                   priority, is_active, is_deleted, created_by, created_at, updated_by, updated_at
            FROM (
                SELECT legacy.*,
                       CASE
                           WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}'
                               THEN left(valid_from, 19)
                           WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}
ALTER TABLE product_categories RENAME TO cls_cat;

ALTER TABLE cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE cls_attributes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_price_list RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_suppliers RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_balances RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_movements RENAME COLUMN material_id TO cls_id;

ALTER TABLE itm_grp RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE itm_grp_cls RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_cls RENAME COLUMN material_id TO cls_id;
DO $migration$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'itm_grp_promo_rule' AND column_name = 'group_id') THEN
        ALTER TABLE itm_grp_promo_rule RENAME COLUMN group_id TO itm_grp_id;
    END IF;
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'itm_grp_promo_rule' AND column_name = 'gift_material_code') THEN
        ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_material_code TO gift_cls_code;
    END IF;
END
$migration$;
ALTER TABLE cls_cat RENAME COLUMN category_id TO cls_cat_id;
ALTER TABLE cls_cat RENAME COLUMN parent_category_id TO parent_cls_cat_id;
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
ALTER TABLE customer_prices RENAME COLUMN material_code TO cls_code;

ALTER TABLE stock_cost_layers RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_batches RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_serials RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_reservations RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_inspections RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_alerts RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN material_id TO cls_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_picking_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE sco_commission_policies RENAME COLUMN material_id TO cls_id;
ALTER TABLE spr_price_overrides RENAME COLUMN material_id TO cls_id;
ALTER TABLE sct_contract_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE swa_warranties RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_id TO finished_cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_code TO finished_cls_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_name TO finished_cls_name;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_id TO cls_id;

ALTER TABLE stock_reservations RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_name TO cls_name;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_picking_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE sco_commission_policies RENAME COLUMN material_group_code TO itm_grp_code;
ALTER TABLE spr_price_overrides RENAME COLUMN material_code TO cls_code;
ALTER TABLE sct_contract_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE swa_warranties RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE purchase_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_name TO cls_name;

DO $migration$
BEGIN
    IF to_regclass('ux_material_groups_id_company') IS NOT NULL AND to_regclass('ux_itm_grp_id_company') IS NULL THEN
        ALTER INDEX ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
    END IF;
    IF to_regclass('ux_materials_id_company') IS NOT NULL AND to_regclass('ux_cls_id_company') IS NULL THEN
        ALTER INDEX ux_materials_id_company RENAME TO ux_cls_id_company;
    END IF;
END
$migration$;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;

                               THEN valid_from || 'T00:00:00'
                           ELSE '0001-01-01T00:00:00'
                       END AS normalized_from,
                       CASE
                           WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}'
                               THEN left(valid_to, 19)
                           WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}
ALTER TABLE product_categories RENAME TO cls_cat;

ALTER TABLE cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE cls_attributes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_price_list RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_suppliers RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_balances RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_movements RENAME COLUMN material_id TO cls_id;

ALTER TABLE itm_grp RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE itm_grp_cls RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_material_code TO gift_cls_code;
ALTER TABLE cls_cat RENAME COLUMN category_id TO cls_cat_id;
ALTER TABLE cls_cat RENAME COLUMN parent_category_id TO parent_cls_cat_id;
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
ALTER TABLE customer_prices RENAME COLUMN material_code TO cls_code;

ALTER TABLE stock_cost_layers RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_batches RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_serials RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_reservations RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_inspections RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_alerts RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN material_id TO cls_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_picking_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE sco_commission_policies RENAME COLUMN material_id TO cls_id;
ALTER TABLE spr_price_overrides RENAME COLUMN material_id TO cls_id;
ALTER TABLE sct_contract_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE swa_warranties RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_id TO finished_cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_code TO finished_cls_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_name TO finished_cls_name;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_id TO cls_id;

ALTER TABLE stock_reservations RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_name TO cls_name;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_picking_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE sco_commission_policies RENAME COLUMN material_group_code TO itm_grp_code;
ALTER TABLE spr_price_overrides RENAME COLUMN material_code TO cls_code;
ALTER TABLE sct_contract_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE swa_warranties RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE purchase_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_name TO cls_name;

ALTER INDEX IF EXISTS ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
ALTER INDEX IF EXISTS ux_materials_id_company RENAME TO ux_cls_id_company;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;

                               THEN valid_to || 'T23:59:59'
                           ELSE '9999-12-31T23:59:59'
                       END AS normalized_to
                FROM group_promotion_rules legacy
            ) normalized
            ON CONFLICT (id) DO NOTHING;
            DROP TABLE group_promotion_rules;
        END IF;
    END IF;
END
$migration$;
ALTER TABLE product_categories RENAME TO cls_cat;

ALTER TABLE cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE cls_attributes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_price_list RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_suppliers RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_balances RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_movements RENAME COLUMN material_id TO cls_id;

ALTER TABLE itm_grp RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE itm_grp_cls RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_material_code TO gift_cls_code;
ALTER TABLE cls_cat RENAME COLUMN category_id TO cls_cat_id;
ALTER TABLE cls_cat RENAME COLUMN parent_category_id TO parent_cls_cat_id;
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
ALTER TABLE customer_prices RENAME COLUMN material_code TO cls_code;

ALTER TABLE stock_cost_layers RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_batches RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_serials RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_reservations RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_inspections RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_alerts RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN material_id TO cls_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_picking_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE sco_commission_policies RENAME COLUMN material_id TO cls_id;
ALTER TABLE spr_price_overrides RENAME COLUMN material_id TO cls_id;
ALTER TABLE sct_contract_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE swa_warranties RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_id TO finished_cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_code TO finished_cls_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_name TO finished_cls_name;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_id TO cls_id;

ALTER TABLE stock_reservations RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_name TO cls_name;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_picking_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE sco_commission_policies RENAME COLUMN material_group_code TO itm_grp_code;
ALTER TABLE spr_price_overrides RENAME COLUMN material_code TO cls_code;
ALTER TABLE sct_contract_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE swa_warranties RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE purchase_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_name TO cls_name;

ALTER INDEX IF EXISTS ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
ALTER INDEX IF EXISTS ux_materials_id_company RENAME TO ux_cls_id_company;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;
