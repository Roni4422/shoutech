-- Separate Class identity from material identity across the inventory schema.
-- Material records and every material foreign key use material_id.
-- cls_id is reserved for the Class hierarchy in cls_cat.
ALTER TABLE cls RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_attributes RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_price_list RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_suppliers RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_stock_balances RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_stock_movements RENAME COLUMN cls_id TO material_id;
ALTER TABLE itm_grp_cls RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_cost_layers RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_batches RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_serials RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_reservations RENAME COLUMN cls_id TO material_id;
ALTER TABLE quality_inspections RENAME COLUMN cls_id TO material_id;
ALTER TABLE quality_alerts RENAME COLUMN cls_id TO material_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN cls_id TO material_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN cls_id TO material_id;
ALTER TABLE sales_picking_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE sco_commission_policies RENAME COLUMN cls_id TO material_id;
ALTER TABLE spr_price_overrides RENAME COLUMN cls_id TO material_id;
ALTER TABLE sct_contract_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE swa_warranties RENAME COLUMN cls_id TO material_id;
ALTER TABLE sales_document_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_document_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE manufacturing_order_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_cls_id TO finished_material_id;
ALTER TABLE cls_cat RENAME COLUMN cls_cat_id TO cls_id;
ALTER TABLE cls_cat RENAME COLUMN parent_cls_cat_id TO parent_cls_id;
