-- 189 - Payment-method fixed commission + K-Net seed (PostgreSQL).
-- See the SQLite companion for the design note.

ALTER TABLE payment_methods ADD COLUMN IF NOT EXISTS commission_fixed NUMERIC NOT NULL DEFAULT 0
    CHECK (commission_fixed >= 0);

INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, is_active, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', NULL, 'Card', FALSE, 9, FALSE, 'seed')
ON CONFLICT (id) DO NOTHING;
