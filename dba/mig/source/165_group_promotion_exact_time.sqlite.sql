-- Exact-time group promotion rules. Base material prices are never modified.
CREATE TABLE IF NOT EXISTS itm_grp_promo_rule (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    itm_grp_id INTEGER NOT NULL,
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
    is_active INTEGER NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    CHECK (valid_from GLOB '????-??-??T??:??:??'),
    CHECK (valid_to GLOB '????-??-??T??:??:??'),
    CHECK (valid_to > valid_from),
    CHECK ((offer_type = 'DISCOUNT' AND discount_pct > 0 AND gift_qty = 0)
        OR (offer_type = 'GIFT' AND gift_cls_code IS NOT NULL AND gift_cls_code <> '' AND gift_qty > 0 AND discount_pct = 0))
);
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match
    ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer
    ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);

