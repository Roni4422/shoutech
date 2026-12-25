-- 212 - Man 2026-12-25: payment types are predefined in the
-- program by default. Cash, bank transfer, cheque, Visa,
-- Mastercard, mada, Amex, K-Net, card and on-account already
-- seed as global payment_methods rows; add offset (set-off
-- against another balance) and fill the Arabic names the early
-- seeds left NULL so the one Payment Types window opens showing
-- every type in Arabic too. Company override rows are untouched.
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-offset', '', 'OFFSET', 'Offset', 'مقاصة', 'Other', 0, 11, 'seed')
ON CONFLICT (id) DO NOTHING;
UPDATE payment_methods SET name_ar = 'نقدي' WHERE company_id = '' AND code = 'CASH' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'تحويل بنكي' WHERE company_id = '' AND code = 'BANK' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'شيك' WHERE company_id = '' AND code = 'CHEQUE' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'فيزا' WHERE company_id = '' AND code = 'VISA' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'ماستركارد' WHERE company_id = '' AND code = 'MC' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'مدى' WHERE company_id = '' AND code = 'MADA' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'أمريكان إكسبريس' WHERE company_id = '' AND code = 'AMEX' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'آجل على الحساب' WHERE company_id = '' AND code = 'CREDIT' AND (name_ar IS NULL OR name_ar = '');
