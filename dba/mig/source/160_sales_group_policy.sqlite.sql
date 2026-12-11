-- Group promotion policy: scope, quantity basis and discount concurrency.
-- @if-column-missing group_promotion_rules.channel
ALTER TABLE group_promotion_rules ADD COLUMN channel TEXT NOT NULL DEFAULT 'ALL' CHECK (channel IN ('ALL','INVOICE','POS'));
-- @if-column-missing group_promotion_rules.qty_mode
ALTER TABLE group_promotion_rules ADD COLUMN qty_mode TEXT NOT NULL DEFAULT 'LINE' CHECK (qty_mode IN ('LINE','GROUP'));
-- @if-column-missing group_promotion_rules.concurrency
ALTER TABLE group_promotion_rules ADD COLUMN concurrency TEXT NOT NULL DEFAULT 'BEST' CHECK (concurrency IN ('BEST','EXCLUSIVE'));
