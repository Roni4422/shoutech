-- Exact-time group promotion rules. Base material prices are never modified.
CREATE TABLE IF NOT EXISTS itm_grp_promo_rule (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    itm_grp_id BIGINT NOT NULL,
    title TEXT NOT NULL,
    offer_type TEXT NOT NULL CHECK (offer_type IN ('DISCOUNT','GIFT')),
    discount_pct NUMERIC NOT NULL DEFAULT 0 CHECK (discount_pct >= 0 AND discount_pct <= 100),
    min_qty NUMERIC NOT NULL DEFAULT 0 CHECK (min_qty >= 0),
    gift_cls_code TEXT,
    gift_qty NUMERIC NOT NULL DEFAULT 0 CHECK (gift_qty >= 0),
    customer_code TEXT,
    valid_from TEXT NOT NULL,
    valid_to TEXT NOT NULL,
    priority INTEGER NOT NULL DEFAULT 100,
    is_active BOOLEAN NOT NULL DEFAULT FALSE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    CHECK (valid_from ~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$'),
    CHECK (valid_to ~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$'),
    CHECK (valid_to > valid_from),
    CHECK ((offer_type = 'DISCOUNT' AND discount_pct > 0 AND gift_qty = 0)
        OR (offer_type = 'GIFT' AND gift_cls_code IS NOT NULL AND gift_cls_code <> '' AND gift_qty > 0 AND discount_pct = 0))
);
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match
    ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer
    ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);

INSERT INTO itm_grp_promo_rule
    (id, company_id, itm_grp_id, title, offer_type, discount_pct, min_qty,
     gift_cls_code, gift_qty, customer_code, valid_from, valid_to,
     priority, is_active, is_deleted, created_by, created_at, updated_by, updated_at)
SELECT id, company_id, group_id, title, offer_type, discount_pct, min_qty,
       gift_material_code, gift_qty, customer_code,
       CASE WHEN valid_from IS NULL OR valid_from = '' THEN '2000-01-01T00:00:00' ELSE substring(valid_from from 1 for 10) || 'T00:00:00' END,
       CASE WHEN valid_to IS NULL OR valid_to = '' THEN '2099-12-31T23:59:59' ELSE substring(valid_to from 1 for 10) || 'T23:59:59' END,
       priority, is_active, is_deleted, created_by, created_at, updated_by, updated_at
FROM group_promotion_rules
ON CONFLICT (id) DO NOTHING;
