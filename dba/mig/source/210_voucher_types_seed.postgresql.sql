-- 210 - Man 2026-12-25: the Voucher Types window opened empty.
-- Seed every built-in voucher family the program posts as shared
-- global rows (company_id ''), like the payment-method seeds, so
-- the window lists all voucher types; a company may add its own
-- types and delete them only while they have no movements.
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-jv', '', 'VOUCHER', 'JV', 'General Journal Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-djv', '', 'VOUCHER', 'DJV', 'Daily Journal Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-rcv', '', 'VOUCHER', 'RCV', 'Receipt Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-pay', '', 'VOUCHER', 'PAY', 'Payment Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-chq', '', 'VOUCHER', 'CHQ', 'Cheque Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-csh', '', 'VOUCHER', 'CSH', 'Cash Journal Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO doc_type_definitions (id, company_id, set_kind, code, name_en, created_by)
VALUES ('seed-vch-astdep', '', 'VOUCHER', 'AST-DEP', 'Depreciation Voucher', 'seed')
ON CONFLICT (id) DO NOTHING;
