-- 189 - Payment-method fixed commission + K-Net seed (SQLite).
-- Tools -> Payment Methods (owner 2026-12-17): a method charges a fixed
-- commission amount PLUS a percent (e.g. Visa 2.5%); payment_methods
-- already carried commission_pct / commission_cap / shortcut / deposit
-- (gl_account_code) and commission expense (commission_account_code)
-- accounts, but no fixed amount. commission_fixed completes the pair;
-- PosPaymentMethodMath.CommissionFor is fixed + pct, capped by
-- commission_cap when a cap is configured.
-- K-Net joins the shared global seeds (cash / Visa / credit already
-- exist) INACTIVE and not POS-enabled: a company activates it
-- explicitly in the Payment Methods window, which creates its company
-- override row with the deposit + commission accounts filled in.
-- PostgreSQL counterpart: postgresql/189_payment_method_fixed_commission.sql.

-- @if-column-missing payment_methods.commission_fixed
ALTER TABLE payment_methods ADD COLUMN commission_fixed REAL NOT NULL DEFAULT 0
    CHECK (commission_fixed >= 0);

INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, is_active, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', NULL, 'Card', 0, 9, 0, 'seed');
