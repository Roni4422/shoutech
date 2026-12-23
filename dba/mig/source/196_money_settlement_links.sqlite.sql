-- 195 - Money settlement links (SQLite).
-- Cheques gain a real party link (kind + stable parties.ledger_id +
-- code snapshot) so a received/issued cheque settles that party's
-- subledger and invoices instead of only moving GL control accounts.
-- endorsed_party_* records the supplier an incoming cheque was
-- endorsed to, when the user identifies one. Existing cheques keep
-- NULL party columns and keep working exactly as before.
-- installment_collections gives every installment collection its own
-- identity (cash/bank account, currency, party-ledger row, journal
-- entry) so a collection can be reversed exactly and audited; the
-- schedule row alone only carried cumulative paid_amount.

-- @if-column-missing cheques.party_kind
ALTER TABLE cheques ADD COLUMN party_kind TEXT;
-- @if-column-missing cheques.party_id
ALTER TABLE cheques ADD COLUMN party_id INTEGER;
-- @if-column-missing cheques.party_code
ALTER TABLE cheques ADD COLUMN party_code TEXT;
-- @if-column-missing cheques.endorsed_party_id
ALTER TABLE cheques ADD COLUMN endorsed_party_id INTEGER;
-- @if-column-missing cheques.endorsed_party_code
ALTER TABLE cheques ADD COLUMN endorsed_party_code TEXT;

CREATE INDEX IF NOT EXISTS ix_cheques_company_party
    ON cheques(company_id, party_kind, party_id);

CREATE TABLE IF NOT EXISTS installment_collections (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    installment_id TEXT NOT NULL,
    schedule_id TEXT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    paid_date TEXT NOT NULL,
    cash_account_code TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    exchange_rate NUMERIC NOT NULL DEFAULT 1 CHECK (exchange_rate > 0),
    party_ledger_id INTEGER,
    journal_entry_id TEXT,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    reversed_by TEXT,
    reversed_at TEXT,
    reversal_reason TEXT
);

CREATE INDEX IF NOT EXISTS ix_installment_collections_schedule
    ON installment_collections(company_id, schedule_id, status);
CREATE INDEX IF NOT EXISTS ix_installment_collections_journal
    ON installment_collections(journal_entry_id);
