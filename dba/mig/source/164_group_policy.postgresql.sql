-- Group policy: sales channel scope, quantity mode (line vs mixed group), concurrency.
ALTER TABLE group_promotion_rules ADD COLUMN IF NOT EXISTS channel TEXT NOT NULL DEFAULT 'ALL' CHECK (channel IN ('ALL','INVOICE','POS'));
ALTER TABLE group_promotion_rules ADD COLUMN IF NOT EXISTS qty_mode TEXT NOT NULL DEFAULT 'LINE' CHECK (qty_mode IN ('LINE','GROUP'));
ALTER TABLE group_promotion_rules ADD COLUMN IF NOT EXISTS concurrency TEXT NOT NULL DEFAULT 'BEST' CHECK (concurrency IN ('BEST','EXCLUSIVE'));
