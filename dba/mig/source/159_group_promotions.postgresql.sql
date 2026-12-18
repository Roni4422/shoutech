-- Group-scoped sales promotions. Rules are independent of material card prices.
CREATE TABLE IF NOT EXISTS group_promotion_rules (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    group_id BIGINT NOT NULL,
    title TEXT NOT NULL,
    offer_type TEXT NOT NULL CHECK (offer_type IN ('DISCOUNT','GIFT')),
    discount_pct NUMERIC NOT NULL DEFAULT 0 CHECK (discount_pct >= 0 AND discount_pct <= 100),
    min_qty NUMERIC NOT NULL DEFAULT 0 CHECK (min_qty >= 0),
    gift_material_code TEXT,
    gift_qty NUMERIC NOT NULL DEFAULT 0 CHECK (gift_qty >= 0),
    customer_code TEXT,
    valid_from TEXT,
    valid_to TEXT,
    priority INTEGER NOT NULL DEFAULT 100,
    is_active BOOLEAN NOT NULL DEFAULT FALSE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    CHECK (valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to),
    CHECK ((offer_type = 'DISCOUNT' AND discount_pct > 0 AND gift_qty = 0)
        OR (offer_type = 'GIFT' AND gift_material_code IS NOT NULL AND gift_material_code <> '' AND gift_qty > 0 AND discount_pct = 0))
);
CREATE INDEX IF NOT EXISTS ix_group_promotion_rules_match
    ON group_promotion_rules(company_id, group_id, is_active, is_deleted, priority, valid_from, valid_to);
CREATE INDEX IF NOT EXISTS ix_group_promotion_rules_customer
    ON group_promotion_rules(company_id, customer_code, is_active, is_deleted);

INSERT INTO permissions (permission_code, permission_name, is_active)
VALUES ('SALES.PROMOTION.MANAGE', 'Manage sales promotions', TRUE)
ON CONFLICT (permission_code) DO UPDATE SET permission_name = EXCLUDED.permission_name, is_active = EXCLUDED.is_active;
