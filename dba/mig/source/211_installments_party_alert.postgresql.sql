-- 211 - Man 2026-12-25: the Installments window installments an
-- amount belonging to an account: a customer, a supplier, an
-- employee who took a large advance, or any chart account. The
-- plan carries the party type, the account name shown in alerts,
-- the GL contra account, currency, frequency, and the alert lead
-- the user enters (same day, 1 day, 2 days, a week). The schedule
-- remembers the last day its due alert was shown so the alert
-- never repeats within the same day.

ALTER TABLE installments ADD COLUMN IF NOT EXISTS party_type TEXT NOT NULL DEFAULT 'Customer';
ALTER TABLE installments ADD COLUMN IF NOT EXISTS party_name TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS account_code TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS currency_code TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS frequency TEXT NOT NULL DEFAULT 'Monthly';
ALTER TABLE installments ADD COLUMN IF NOT EXISTS alert_days_before INTEGER NOT NULL DEFAULT 1;
ALTER TABLE installment_schedule ADD COLUMN IF NOT EXISTS last_alert_date TEXT;

CREATE INDEX IF NOT EXISTS ix_installment_schedule_due
    ON installment_schedule(company_id, due_date, status);
