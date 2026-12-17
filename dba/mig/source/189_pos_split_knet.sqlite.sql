-- 189 - Payment-method fixed commission + POS split payment K-Net seed.
-- Integrated from the payment-methods definition slice (fixed +
-- percent commission, Tools -> Payment Methods) and the POS split-
-- payment slice: ONE migration adds commission_fixed and seeds
-- K-Net POS-enabled for the till; historical checksums of both
-- pre-integration variants are accepted in the marker above.
-- The POS payment window allocates one bill across cash / K-Net /
-- Visa / credit; K-Net was missing from the seeded methods, so a
-- Kuwait till could not tender it (or configure its commission rate
-- per method in Options / payment methods). Seeded POS-enabled
-- between Cash and Visa; commission_pct stays 0 until the company
-- sets its acquirer rate. Card commission debits the method's
-- commission account, else the BANK_CHARGES role account (Bank
-- Charges 508, backfilled here by code+type like migration 183) —
-- a selling expense; revenue stays gross. commission_fixed is
-- the fixed amount charged per payment, added to the % part.
-- @if-column-missing payment_methods.commission_fixed
ALTER TABLE payment_methods ADD COLUMN commission_fixed REAL NOT NULL DEFAULT 0 CHECK (commission_fixed >= 0);
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, shortcut, is_active, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', 'كي نت', 'Card', 1, 2, 'Ctrl+6', 1, 'seed');
UPDATE payment_methods SET pos_sort_order = 3
WHERE company_id = '' AND code = 'VISA' AND pos_sort_order = 4;
UPDATE chart_of_accounts SET account_role = 'BANK_CHARGES'
WHERE account_role IS NULL AND account_code = '508' AND account_type = 'EXPENSE';
-- F6 is the till Total key (opens/completes split payment) and F7
-- the program material-card key, so the seeded Cash F6 / Visa F7
-- shortcuts move to Ctrl+5 / Ctrl+7 (K-Net Ctrl+6 between them,
-- credit keeps F8); only the exact seeded values move, a company
-- shortcut choice is untouched.
UPDATE payment_methods SET shortcut = 'Ctrl+5'
WHERE company_id = '' AND code = 'CASH' AND shortcut = 'F6';
UPDATE payment_methods SET shortcut = 'Ctrl+7'
WHERE company_id = '' AND code = 'VISA' AND shortcut = 'F7';
