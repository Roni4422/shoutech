-- Group policy: sales channel scope, quantity mode (line vs mixed group), concurrency.
ALTER TABLE group_promotion_rules ADD COLUMN channel TEXT NOT NULL DEFAULT 'ALL' CHECK (channel IN ('ALL','INVOICE','POS'));
ALTER TABLE group_promotion_rules ADD COLUMN qty_mode TEXT NOT NULL DEFAULT 'LINE' CHECK (qty_mode IN ('LINE','GROUP'));
ALTER TABLE group_promotion_rules ADD COLUMN concurrency TEXT NOT NULL DEFAULT 'BEST' CHECK (concurrency IN ('BEST','EXCLUSIVE'));
