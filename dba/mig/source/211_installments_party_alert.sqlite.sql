-- 211 - Man 2026-12-25: the Installments window installments an
-- amount belonging to an account: a customer, a supplier, an
-- employee who took a large advance, or any chart account. The
-- plan carries the party type, the account name shown in alerts,
-- the GL contra account, currency, frequency, and the alert lead
-- the user enters (same day, 1 day, 2 days, a week). The schedule
-- remembers the last day its due alert was shown so the alert
-- never repeats within the same day.

-- @if-column-missing installments.party_type
ALTER TABLE installments ADD COLUMN party_type TEXT NOT NULL DEFAULT 'Customer';

-- @if-column-missing installments.party_name
ALTER TABLE installments ADD COLUMN party_name TEXT;

-- @if-column-missing installments.account_code
ALTER TABLE installments ADD COLUMN account_code TEXT;

-- @if-column-missing installments.currency_code
ALTER TABLE installments ADD COLUMN currency_code TEXT;

-- @if-column-missing installments.frequency
ALTER TABLE installments ADD COLUMN frequency TEXT NOT NULL DEFAULT 'Monthly';

-- @if-column-missing installments.alert_days_before
ALTER TABLE installments ADD COLUMN alert_days_before INTEGER NOT NULL DEFAULT 1;

-- @if-column-missing installment_schedule.last_alert_date
ALTER TABLE installment_schedule ADD COLUMN last_alert_date TEXT;

CREATE INDEX IF NOT EXISTS ix_installment_schedule_due
    ON installment_schedule(company_id, due_date, status);
