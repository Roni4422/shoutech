-- @shoutech-migration 012_commercial_documents.sql 9169240E61EB2E5DB8C5A638CF14792F351B8884E32CFEDD7C7AB2942D69B326 95A9F484D231CC409A4C406F370A24CED69FA7FEB4E269999EB951960196B1D2 95A9F484D231CC409A4C406F370A24CED69FA7FEB4E269999EB951960196B1D2 95A9F484D231CC409A4C406F370A24CED69FA7FEB4E269999EB951960196B1D2
-- Owns commercial document and reversal schema. Runtime services must not create tables.
        CREATE TABLE IF NOT EXISTS sales_documents (
            doc_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL,
            doc_kind TEXT NOT NULL DEFAULT 'SAL',
            doc_no TEXT NOT NULL,
            doc_date TEXT NOT NULL,
            party_id BIGINT,
            party_name TEXT,
            warehouse_id INT,
            currency_code TEXT NOT NULL DEFAULT 'SAR',
            exchange_rate NUMERIC NOT NULL DEFAULT 1,
            subtotal NUMERIC NOT NULL DEFAULT 0,
            discount_amount NUMERIC NOT NULL DEFAULT 0,
            tax_amount NUMERIC NOT NULL DEFAULT 0,
            grand_total NUMERIC NOT NULL DEFAULT 0,
            paid_amount NUMERIC NOT NULL DEFAULT 0,
            status TEXT NOT NULL DEFAULT 'Draft',
            tax_code TEXT,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            notes TEXT,
            created_by TEXT,
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            posted_by TEXT,
            posted_at TIMESTAMPTZ,
            is_deleted INT NOT NULL DEFAULT 0,
            UNIQUE (company_id, doc_kind, doc_no)
        );
        CREATE TABLE IF NOT EXISTS sales_document_lines (
            line_id BIGSERIAL PRIMARY KEY,
            doc_id BIGINT NOT NULL REFERENCES sales_documents(doc_id) ON DELETE CASCADE,
            line_no INT NOT NULL,
            item_id BIGINT,
            item_code TEXT,
            description TEXT NOT NULL,
            unit TEXT,
            qty NUMERIC NOT NULL DEFAULT 0,
            unit_price NUMERIC NOT NULL DEFAULT 0,
            discount_pct NUMERIC NOT NULL DEFAULT 0,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            line_subtotal NUMERIC NOT NULL DEFAULT 0,
            line_tax NUMERIC NOT NULL DEFAULT 0,
            line_total NUMERIC NOT NULL DEFAULT 0,
            warehouse_id INT,
            UNIQUE (doc_id, line_no)
        );
        CREATE TABLE IF NOT EXISTS purchase_documents (
            doc_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL,
            doc_kind TEXT NOT NULL DEFAULT 'PUR',
            doc_no TEXT NOT NULL,
            doc_date TEXT NOT NULL,
            party_id BIGINT,
            party_name TEXT,
            warehouse_id INT,
            currency_code TEXT NOT NULL DEFAULT 'SAR',
            exchange_rate NUMERIC NOT NULL DEFAULT 1,
            subtotal NUMERIC NOT NULL DEFAULT 0,
            discount_amount NUMERIC NOT NULL DEFAULT 0,
            tax_amount NUMERIC NOT NULL DEFAULT 0,
            grand_total NUMERIC NOT NULL DEFAULT 0,
            paid_amount NUMERIC NOT NULL DEFAULT 0,
            status TEXT NOT NULL DEFAULT 'Draft',
            tax_code TEXT,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            notes TEXT,
            created_by TEXT,
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            posted_by TEXT,
            posted_at TIMESTAMPTZ,
            is_deleted INT NOT NULL DEFAULT 0,
            UNIQUE (company_id, doc_kind, doc_no)
        );
        CREATE TABLE IF NOT EXISTS purchase_document_lines (
            line_id BIGSERIAL PRIMARY KEY,
            doc_id BIGINT NOT NULL REFERENCES purchase_documents(doc_id) ON DELETE CASCADE,
            line_no INT NOT NULL,
            item_id BIGINT,
            item_code TEXT,
            description TEXT NOT NULL,
            unit TEXT,
            qty NUMERIC NOT NULL DEFAULT 0,
            unit_price NUMERIC NOT NULL DEFAULT 0,
            discount_pct NUMERIC NOT NULL DEFAULT 0,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            line_subtotal NUMERIC NOT NULL DEFAULT 0,
            line_tax NUMERIC NOT NULL DEFAULT 0,
            line_total NUMERIC NOT NULL DEFAULT 0,
            warehouse_id INT,
            UNIQUE (doc_id, line_no)
        );
        CREATE TABLE IF NOT EXISTS party_ledger (
            ledger_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL,
            party_kind TEXT NOT NULL CHECK (party_kind IN ('C','S')),
            party_id BIGINT NOT NULL,
            doc_kind TEXT,
            doc_id BIGINT,
            doc_no TEXT,
            entry_date TEXT NOT NULL,
            debit NUMERIC NOT NULL DEFAULT 0,
            credit NUMERIC NOT NULL DEFAULT 0,
            currency_code TEXT NOT NULL DEFAULT 'SAR',
            note TEXT,
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS ix_party_ledger_party
            ON party_ledger(company_id, party_kind, party_id);
        CREATE TABLE IF NOT EXISTS stock_movements (
            stock_movement_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL,
            warehouse_id INT,
            product_id BIGINT,
            movement_date TEXT NOT NULL,
            movement_type TEXT NOT NULL,
            document_no TEXT,
            qty_in NUMERIC NOT NULL DEFAULT 0,
            qty_out NUMERIC NOT NULL DEFAULT 0,
            unit_cost NUMERIC NOT NULL DEFAULT 0,
            note TEXT
        );
CREATE TABLE IF NOT EXISTS document_reversals (
    reversal_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    original_doc_kind TEXT NOT NULL,
    original_doc_id BIGINT NOT NULL,
    reversal_doc_kind TEXT NOT NULL,
    reversal_doc_id BIGINT,
    reason TEXT NOT NULL,
    actor TEXT NOT NULL,
    created_at TEXT NOT NULL,
    status TEXT NOT NULL,
    UNIQUE (company_id, original_doc_kind, original_doc_id)
);
-- @shoutech-migration 023_invoice_header_fields_postgresql.sql D6777D5D7433E1039A1418C8555A46A14F795EDA14945DC21BA97C246D3C9CFD 3776208EBDABA935FB4EC883B5BE6D3C700F09BA81033612767FBB2484513253 3776208EBDABA935FB4EC883B5BE6D3C700F09BA81033612767FBB2484513253 3776208EBDABA935FB4EC883B5BE6D3C700F09BA81033612767FBB2484513253
-- Migration 023 (PostgreSQL): expand commercial invoice headers for Phenix-parity fields.

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS payment_method TEXT NOT NULL DEFAULT 'Cash';
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS receipt_no TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS reference_no TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS branch_name TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS sales_rep_name TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS cost_center TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS party_account_name TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS goods_account_name TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS warehouse_name TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS extra_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS party_code TEXT;

ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS payment_method TEXT NOT NULL DEFAULT 'Cash';
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS receipt_no TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS reference_no TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS branch_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS sales_rep_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS cost_center TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS party_account_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS goods_account_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS warehouse_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS extra_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS party_code TEXT;

ALTER TABLE sales_document_lines ADD COLUMN IF NOT EXISTS warehouse_name TEXT;
ALTER TABLE purchase_document_lines ADD COLUMN IF NOT EXISTS warehouse_name TEXT;

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS original_doc_id BIGINT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS original_doc_kind TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS original_doc_no TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS journal_doc_no TEXT;

ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS original_doc_id BIGINT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS original_doc_kind TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS original_doc_no TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS journal_doc_no TEXT;
-- @shoutech-migration 024_document_links.sql 91E08C5848DD8529444156C073DC8BD2F98B63A8059E6370014CE4F2F26CEDDC C90326DBC5D3DF2CDE7E6B1E7F704C4DB6FC6CB8F444D501E9A30F033455CA00 C90326DBC5D3DF2CDE7E6B1E7F704C4DB6FC6CB8F444D501E9A30F033455CA00 C90326DBC5D3DF2CDE7E6B1E7F704C4DB6FC6CB8F444D501E9A30F033455CA00
-- Owns cross-document chain links (Quotation -> Sales Order -> Delivery Note -> Invoice,
-- and RFQ -> Purchase Order -> Receipt -> Purchase Invoice).
-- A link records that the target document was created from the source document.
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS document_links (
    link_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    company_id TEXT NOT NULL,
    source_doc_kind TEXT NOT NULL,
    source_doc_id BIGINT NOT NULL,
    target_doc_kind TEXT NOT NULL,
    target_doc_id BIGINT NOT NULL,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_document_links UNIQUE (company_id, source_doc_kind, source_doc_id, target_doc_kind, target_doc_id)
);

CREATE INDEX IF NOT EXISTS ix_document_links_source
    ON document_links(company_id, source_doc_kind, source_doc_id);

CREATE INDEX IF NOT EXISTS ix_document_links_target
    ON document_links(company_id, target_doc_kind, target_doc_id);
-- @shoutech-migration 025_payment_allocations.sql B8410F6CF22A54014AD342508811EE4968B7BE9B8E1C88D619C59CA79360476D 8925B5764FA5D7B9C154F7899367C34FAE951E2CED3BDFF9338E2BE85FF202D7 8925B5764FA5D7B9C154F7899367C34FAE951E2CED3BDFF9338E2BE85FF202D7 8925B5764FA5D7B9C154F7899367C34FAE951E2CED3BDFF9338E2BE85FF202D7
-- PostgreSQL counterpart of sqlite/025_payment_allocations.sql.
-- Owns payment-to-document allocations for the Payment Reconciliation window.

CREATE TABLE IF NOT EXISTS payment_allocations (
    allocation_id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_kind TEXT NOT NULL CHECK (party_kind IN ('C','S')),
    party_id BIGINT NOT NULL,
    payment_ledger_id BIGINT NOT NULL,
    doc_table TEXT NOT NULL CHECK (doc_table IN ('SALES','PURCHASE')),
    doc_id BIGINT NOT NULL,
    doc_no TEXT,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    allocated_by TEXT,
    allocated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    note TEXT
);

CREATE INDEX IF NOT EXISTS ix_payment_allocations_payment
    ON payment_allocations(company_id, payment_ledger_id);

CREATE INDEX IF NOT EXISTS ix_payment_allocations_doc
    ON payment_allocations(company_id, doc_table, doc_id);
-- @shoutech-migration 032_document_order_fields.sql AE561AD825F4FBA70F4C88195B1BEA0852204A76377A70C3F99B4A45B34DC8AD 65228B3A43DEC6927FF7DB2D6E74AF50C50282132BDC74C8B27F713D9B14C7E5 65228B3A43DEC6927FF7DB2D6E74AF50C50282132BDC74C8B27F713D9B14C7E5 65228B3A43DEC6927FF7DB2D6E74AF50C50282132BDC74C8B27F713D9B14C7E5
-- Migration 032 (PostgreSQL): order/quotation scheduling fields for the
-- commercial document engine (ribbon completion, RS-5/RS-6).
-- delivery_date: promised delivery (sales) / required-by (purchase) date.
-- valid_till: quotation validity deadline (ERPNext Quotation pattern);
-- conversion of an expired quotation is blocked in the service layer.
-- Runtime services must not create tables.

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS delivery_date TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS valid_till TEXT;

ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS delivery_date TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS valid_till TEXT;

CREATE INDEX IF NOT EXISTS ix_sales_documents_kind_status
    ON sales_documents (company_id, doc_kind, status, doc_date);

CREATE INDEX IF NOT EXISTS ix_purchase_documents_kind_status
    ON purchase_documents (company_id, doc_kind, status, doc_date);
-- @shoutech-migration 033_cheques.sql 327C8DE01525B8A82B02D0387FE9D39B5370691946AD253731D98600872C6146 0AD7654AEE8C28FB4B20EF4CEE3DF953E4BEDF82D2EB5F40F06FB20C15D6B849 0AD7654AEE8C28FB4B20EF4CEE3DF953E4BEDF82D2EB5F40F06FB20C15D6B849 0AD7654AEE8C28FB4B20EF4CEE3DF953E4BEDF82D2EB5F40F06FB20C15D6B849
-- PostgreSQL counterpart of sqlite/033_cheques.sql (Cheques portfolio, RS-4).
-- Money uses NUMERIC (never float) on PostgreSQL; ids are uuid per 026 style.

CREATE TABLE IF NOT EXISTS cheques (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    direction TEXT NOT NULL CHECK (direction IN ('IN','OUT')),
    cheque_no TEXT NOT NULL,
    bank_name TEXT NOT NULL,
    branch_name TEXT,
    drawer_name TEXT,
    party_account_code TEXT,
    party_name TEXT,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    exchange_rate NUMERIC NOT NULL DEFAULT 1 CHECK (exchange_rate > 0),
    issue_date TEXT,
    due_date TEXT,
    status TEXT NOT NULL DEFAULT 'InPortfolio'
        CHECK (status IN ('InPortfolio','Issued','Deposited','Cleared','Bounced','Endorsed','Cancelled')),
    portfolio_account_code TEXT,
    deposit_bank_account_code TEXT,
    deposit_date TEXT,
    clearance_date TEXT,
    endorsed_to_account_code TEXT,
    bounce_date TEXT,
    bounce_reason TEXT,
    fees_amount NUMERIC NOT NULL DEFAULT 0 CHECK (fees_amount >= 0),
    journal_entry_id TEXT,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_cheques_company_bank_drawer_no
    ON cheques(company_id, bank_name, drawer_name, cheque_no) WHERE is_deleted = FALSE;

CREATE INDEX IF NOT EXISTS ix_cheques_company_status_due
    ON cheques(company_id, status, due_date);
-- @shoutech-migration 035_bank_reconciliation.sql 2FE9B1CF594D5D2ED9CCA7B9DBA62FA470115EEDBC71F971333804EEDCB4CCBD E8F2E8CB6194940CCB02CBF11F7E119275762FA06D0B8028EA7F8132C89BB12C E8F2E8CB6194940CCB02CBF11F7E119275762FA06D0B8028EA7F8132C89BB12C E8F2E8CB6194940CCB02CBF11F7E119275762FA06D0B8028EA7F8132C89BB12C
-- Migration 035 (PostgreSQL): bank reconciliation marks (ribbon completion RS-9).
-- Counterpart of sqlite/035_bank_reconciliation.sql.
--
-- journal_line_key choice: journal_entry_lines HAS a stable surrogate key,
-- journal_entry_line_id (bigint identity on PostgreSQL, INTEGER PRIMARY KEY
-- AUTOINCREMENT on SQLite), unique per line. The mark stores
-- CAST(journal_entry_line_id AS TEXT) as journal_line_key -- no composite
-- fallback is needed.

CREATE TABLE IF NOT EXISTS bank_reconciliation_marks (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    journal_line_key TEXT NOT NULL,
    account_code TEXT NOT NULL,
    statement_date TEXT NOT NULL,
    statement_ref TEXT,
    cleared_amount DOUBLE PRECISION NOT NULL DEFAULT 0,
    is_cleared INTEGER NOT NULL DEFAULT 1 CHECK (is_cleared IN (0, 1)),
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    UNIQUE (company_id, journal_line_key)
);

CREATE INDEX IF NOT EXISTS ix_bank_rec_marks_account
    ON bank_reconciliation_marks(company_id, account_code, statement_date);
-- @shoutech-migration 063_cheques_bankrec.sql C36A905AC3CFDCBA0ABFBCE4CE7A207EF7F0B93EF9567B34C950AD25F825455F BC67B248E7956BCD6DE084B77A51D6B3E9B536B238EC9D061DA1FBC885ACCCD3 BC67B248E7956BCD6DE084B77A51D6B3E9B536B238EC9D061DA1FBC885ACCCD3 BC67B248E7956BCD6DE084B77A51D6B3E9B536B238EC9D061DA1FBC885ACCCD3
-- ============================================================================
-- 063 - Cheques per-cheque GL link + real bank-statement model (PostgreSQL)
-- PostgreSQL counterpart of sqlite/063_cheques_bankrec.sql (Fix Phase
-- Step 8, sweep cheques-bankrec.md). See the SQLite file for the full
-- design notes: cheques.batch_doc_no / cancel_reason, the
-- bank_statements + bank_statement_lines statement side that makes
-- BankRecWin's Difference a real quantity, marks linked to statement
-- lines, and the one-time copy of legacy bank_accounts rows into the
-- canonical `banks` store (BNKC-01).
-- Idempotent: ADD COLUMN IF NOT EXISTS, CREATE ... IF NOT EXISTS, and
-- the banks copy only inserts codes not already present.
-- ============================================================================

ALTER TABLE cheques ADD COLUMN IF NOT EXISTS batch_doc_no TEXT;
ALTER TABLE cheques ADD COLUMN IF NOT EXISTS cancel_reason TEXT;

CREATE TABLE IF NOT EXISTS bank_statements (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    account_code TEXT NOT NULL,
    statement_date TEXT NOT NULL,
    statement_ref TEXT,
    period_from TEXT,
    period_to TEXT,
    opening_balance NUMERIC NOT NULL DEFAULT 0,
    closing_balance NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Open' CHECK (status IN ('Open','Closed')),
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_bank_statements_company_account
    ON bank_statements(company_id, account_code, statement_date);

CREATE TABLE IF NOT EXISTS bank_statement_lines (
    id TEXT PRIMARY KEY,
    statement_id TEXT NOT NULL,
    company_id TEXT NOT NULL,
    account_code TEXT NOT NULL,
    line_date TEXT NOT NULL,
    reference TEXT,
    description TEXT,
    amount NUMERIC NOT NULL DEFAULT 0,
    matched_journal_line_key TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_bank_statement_lines_statement
    ON bank_statement_lines(statement_id, line_date);

CREATE INDEX IF NOT EXISTS ix_bank_statement_lines_matched
    ON bank_statement_lines(company_id, matched_journal_line_key);

ALTER TABLE bank_reconciliation_marks ADD COLUMN IF NOT EXISTS statement_id TEXT;
ALTER TABLE bank_reconciliation_marks ADD COLUMN IF NOT EXISTS statement_line_id TEXT;

-- Canonical banks: copy any legacy bank_accounts rows into banks.
-- banks.id is uuid on PostgreSQL: derive a stable uuid from the legacy
-- row identity (md5 hex with hyphens inserted).
INSERT INTO banks (id, company_id, code, name_en, branch_name, account_no, iban,
                   currency_code, gl_account_code, is_active)
SELECT (substr(m, 1, 8) || '-' || substr(m, 9, 4) || '-' || substr(m, 13, 4) || '-' ||
        substr(m, 17, 4) || '-' || substr(m, 21, 12))::uuid,
       ba.company_id, ba.bank_code, ba.bank_name,
       NULLIF(ba.branch, ''), NULLIF(ba.account_no, ''), NULLIF(ba.iban, ''),
       ba.currency_code, NULLIF(ba.gl_account_code, ''),
       (ba.is_active <> 0)
FROM bank_accounts ba,
     LATERAL (SELECT md5(ba.company_id || ':' || ba.bank_id::text || ':' || ba.bank_code) AS m) x
WHERE ba.is_deleted = 0
  AND NOT EXISTS (
      SELECT 1 FROM banks b
      WHERE b.company_id = ba.company_id AND b.code = ba.bank_code AND b.is_deleted = false);
-- @shoutech-migration 075_document_number_sequences.sql 27D3B71F67971BCC51D725080BDD234F6E98575F6E7AE45A02DF92E193E04262 8770855A95EA28B4B8A7629C1EBF30456A8EF14CBDB51836D1FA8019DCADAFA1 8770855A95EA28B4B8A7629C1EBF30456A8EF14CBDB51836D1FA8019DCADAFA1 8770855A95EA28B4B8A7629C1EBF30456A8EF14CBDB51836D1FA8019DCADAFA1
-- Atomic, company-scoped document number allocation.
CREATE TABLE IF NOT EXISTS document_number_sequences (
    company_id TEXT NOT NULL,
    doc_kind TEXT NOT NULL,
    doc_year INTEGER NOT NULL,
    last_value BIGINT NOT NULL CHECK (last_value >= 0),
    PRIMARY KEY (company_id, doc_kind, doc_year)
);
-- @shoutech-migration 077_payment_allocation_company_scope.sql D5F1E99415CAC722301F65C1D8B561C1E67CBDCCF82FFEB84D6A59D9C5AC4208 FF62126A67AB0A8E6480ABCC85680C99D98AD0BB59961F87A969AB55DE6A07ED FF62126A67AB0A8E6480ABCC85680C99D98AD0BB59961F87A969AB55DE6A07ED FF62126A67AB0A8E6480ABCC85680C99D98AD0BB59961F87A969AB55DE6A07ED
-- PostgreSQL counterpart of sqlite/077_payment_allocation_company_scope.sql.
-- Preserve the company-code key for party_ledger and the document's own key.
ALTER TABLE payment_allocations
    ADD COLUMN IF NOT EXISTS document_company_id TEXT;

UPDATE payment_allocations
SET document_company_id = CASE
    WHEN doc_table = 'SALES' THEN
        (SELECT d.company_id::text FROM sales_documents d WHERE d.doc_id = payment_allocations.doc_id)
    WHEN doc_table = 'PURCHASE' THEN
        (SELECT d.company_id::text FROM purchase_documents d WHERE d.doc_id = payment_allocations.doc_id)
    ELSE NULL
END
WHERE document_company_id IS NULL;

CREATE INDEX IF NOT EXISTS ix_payment_allocations_document_company
    ON payment_allocations(document_company_id, doc_table, doc_id);
-- @shoutech-migration 079_payment_allocation_reversal_audit.sql F5CC9B408F11A80FB9FED3C4492B46298E826BCBE30D42E0DA0D62E9DB7193ED 28C2ACE0F9978216FF1B256D1AEB96D529728B3F090744BCF8219037630A953A 28C2ACE0F9978216FF1B256D1AEB96D529728B3F090744BCF8219037630A953A 28C2ACE0F9978216FF1B256D1AEB96D529728B3F090744BCF8219037630A953A
-- PostgreSQL counterpart of sqlite/079_payment_allocation_reversal_audit.sql.
CREATE TABLE IF NOT EXISTS payment_allocation_reversal_audit (
    audit_id UUID PRIMARY KEY,
    company_id TEXT NOT NULL,
    allocation_id UUID NOT NULL,
    payment_ledger_id BIGINT NOT NULL,
    doc_table TEXT NOT NULL CHECK (doc_table IN ('SALES', 'PURCHASE')),
    doc_id BIGINT NOT NULL,
    document_company_id TEXT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    allocated_by TEXT,
    note TEXT,
    released_by TEXT NOT NULL,
    reversal_journal_id UUID NOT NULL,
    released_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (company_id, allocation_id)
);

CREATE INDEX IF NOT EXISTS ix_payment_allocation_reversal_audit_payment
    ON payment_allocation_reversal_audit(company_id, payment_ledger_id);
CREATE INDEX IF NOT EXISTS ix_payment_allocation_reversal_audit_document
    ON payment_allocation_reversal_audit(company_id, doc_table, doc_id);
-- @shoutech-migration 103_sre_receipts_audit_recon.sql 9172492DB592E8133882C0C17A10E8D16D6AD7733FB990C4DCD7B9484302D248 C5EE2EA283F4EF6FD27A19F4C67A4D6969F665A2C62B256AEA290D61ACA3423F C5EE2EA283F4EF6FD27A19F4C67A4D6969F665A2C62B256AEA290D61ACA3423F C5EE2EA283F4EF6FD27A19F4C67A4D6969F665A2C62B256AEA290D61ACA3423F
-- ============================================================================
-- 103 - Receipts completion (PostgreSQL twin of
-- dba/mig/sqlite/103_sre_receipts_audit_recon.sql — see that file for the
-- full design notes: settlement discounts on payment_allocations gated by
-- SALES.SETTLEMENT.DISCOUNT, cross-currency allocation amounts doc_amount /
-- fx_amount with realized FX posted to the EXISTING template accounts 509
-- Foreign Exchange Losses (loss) and 306 Other Income (gain), settlement
-- discount to 305 Sales Discounts / 405 Purchase Discounts, the unified
-- sau_document_events log including AccessDenied rows, and the sensitive
-- permission seed at display_order 401). Dialect differences only:
-- ADD COLUMN IF NOT EXISTS, ON CONFLICT seed upserts, BOOLEAN flags.
-- ============================================================================

-- ---- Allocation: settlement discount + cross-currency amounts --------------
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS discount_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS doc_amount NUMERIC;
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS fx_amount NUMERIC NOT NULL DEFAULT 0;

-- ---- Unified document events (sau) ------------------------------------------
CREATE TABLE IF NOT EXISTS sau_document_events (
    event_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_side TEXT NOT NULL DEFAULT 'SALES' CHECK (doc_side IN ('SALES','PURCHASE')),
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_id BIGINT NOT NULL DEFAULT 0,
    doc_no TEXT,
    event_type TEXT NOT NULL CHECK (event_type IN ('Created','Modified','Submitted','Approved','Rejected','Posted','Reversed','Cancelled','Allocated','AccessDenied')),
    actor TEXT NOT NULL DEFAULT '',
    details TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_sau_document_events_doc
    ON sau_document_events(company_id, doc_side, doc_kind, doc_id, created_at);
CREATE INDEX IF NOT EXISTS ix_sau_document_events_company_type
    ON sau_document_events(company_id, event_type, created_at);

-- ---- Permission: SALES.SETTLEMENT.DISCOUNT (sensitive) -----------------------
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SALES.SETTLEMENT.DISCOUNT','Sales Settlement - Discount','SALES','SETTLEMENT','DISCOUNT','تسوية المبيعات - خصم تسوية','Sales Settlement - Discount','Grant a settlement (early-payment) discount while allocating a receipt or payment (sales spec section 7, migration 103)',401,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('SALES.SETTLEMENT.DISCOUNT') ON CONFLICT DO NOTHING;
-- @shoutech-migration 110_supplier_advances.sql C2B0C80DF80EE1615B2B021CF1A9DF78824305BEFF471BFC3A0B4F646BABF82F 5D189B0A9CB5DF3083FF98840AB7777035A8C0B8BE6FB8C94F4138C92E1F8804 5D189B0A9CB5DF3083FF98840AB7777035A8C0B8BE6FB8C94F4138C92E1F8804 5D189B0A9CB5DF3083FF98840AB7777035A8C0B8BE6FB8C94F4138C92E1F8804
-- 110 - Supplier advances (PostgreSQL): a PAY- cash voucher may be
-- flagged as an advance against one purchase order; the advance posts
-- to the new Advances to Suppliers account (1215) instead of AP control
-- (2201), and PayRecWin allocation consumes it (Dr AP 2201 / Cr
-- Advances 1215) only against invoices of that same PO.
-- SQLite counterpart: sqlite/110_supplier_advances.sql.

-- Advance marking on the voucher's party link (migration 061 table).
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS po_doc_id BIGINT;
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS is_advance BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS ix_voucher_party_links_po
    ON voucher_party_links(company_id, po_doc_id) WHERE is_advance;

-- Allocation provenance: source_kind 'PAYMENT' (historical default) or
-- 'ADVANCE' (consumption of a PO advance; advance_po_doc_id = the PO,
-- clearing_journal_id = the allocation transaction's Dr AP / Cr
-- Advances journal entry, reversed exactly on unallocation).
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS source_kind TEXT NOT NULL DEFAULT 'PAYMENT';
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS advance_po_doc_id BIGINT;
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS clearing_journal_id TEXT;

CREATE INDEX IF NOT EXISTS ix_payment_allocations_advance_po
    ON payment_allocations(company_id, advance_po_doc_id) WHERE source_kind = 'ADVANCE';

-- Advances to Suppliers account (1215) for every company carrying the
-- purchase group (account 402), under the same parent as Inventory
-- (1203) in the 12xx current-asset block. New companies receive it from
-- the COA templates (cod/app/src/Resources/COA/*.shc). Deterministic
-- account id follows the migration-059 md5 pattern.
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':110:' || '1215')::uuid,
       c.company_id,
       '1215',
       'Advances to Suppliers',
       'Advances to Suppliers',
       'ASSET',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '1203'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '402')
ON CONFLICT (company_id, account_code) DO NOTHING;
-- @shoutech-migration 116_doc_designs.sql BA94BB6186D84D7A4D7972C603983A26DC47B63889075C70C6FDEFB0C5367756 3B774F13289825218223981140B35202D4984155D46AFC5AC5F3F22355E203BA 3B774F13289825218223981140B35202D4984155D46AFC5AC5F3F22355E203BA 3B774F13289825218223981140B35202D4984155D46AFC5AC5F3F22355E203BA
-- 116 - Invoice Designer store (services phase B3).
-- See the SQLite companion for the design note. Flag columns are
-- INTEGER (0/1): the app filters IsDeleted = 0 / IsDefault = 1 on
-- both providers.

CREATE TABLE IF NOT EXISTS doc_designs (
    DesignID INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    CompanyID TEXT NOT NULL,
    DocKind TEXT NOT NULL,
    DesignName TEXT NOT NULL,
    IsDefault INTEGER NOT NULL DEFAULT 0,
    PayloadJson TEXT NOT NULL,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    CreatedBy TEXT,
    UpdatedBy TEXT,
    CreatedAt TIMESTAMP NOT NULL DEFAULT NOW(),
    UpdatedAt TIMESTAMP,
    DeletedAt TIMESTAMP,
    DeletedBy TEXT
);

CREATE INDEX IF NOT EXISTS ix_doc_designs_company_kind
    ON doc_designs(CompanyID, DocKind, IsDeleted);
-- @shoutech-migration 120_invoice_line_notes.sql D26EDA2AC23B3213CA26A9E452E02658B7BE7A8A50B81209C0775517413CF987 AA4DA638D908987C1171C114E436438617AA2157A98E44388E8261442CCFE134 AA4DA638D908987C1171C114E436438617AA2157A98E44388E8261442CCFE134 AA4DA638D908987C1171C114E436438617AA2157A98E44388E8261442CCFE134
-- 120 - Per-line notes on commercial documents (invoice family
-- batch INV1, owner reference 2026-11-24 16:06: the Phenix invoice
-- grid carries a line-notes column). One design for all invoice
-- types: the notes ride on both line tables and surface in
-- InvoiceWin as an optional column (column chooser, per-user).

-- @if-column-missing sales_document_lines.notes
ALTER TABLE sales_document_lines ADD COLUMN notes TEXT;
-- @if-column-missing purchase_document_lines.notes
ALTER TABLE purchase_document_lines ADD COLUMN notes TEXT;
-- @shoutech-migration 123_number_series_config.sql 62F00EF7CC7D64E1F7126D5ADB685B64B6AC321E15351899F19B0C4D6E4C3EF9 F5A26D1D8A75E9408A308283A27E36C615F8DC7AF6D08BCDA1FC5CD8F566CFC5 F5A26D1D8A75E9408A308283A27E36C615F8DC7AF6D08BCDA1FC5CD8F566CFC5 F5A26D1D8A75E9408A308283A27E36C615F8DC7AF6D08BCDA1FC5CD8F566CFC5
-- 123: per-series numbering configuration (NUMBERING_STUDY §3.4).
-- One row per (company, series): printed prefix, digit padding, yearly
-- segmentation and the start floor. No row = built-in defaults. The
-- counters themselves stay in document_number_sequences (migration 075);
-- configuration never renumbers history and never moves a counter back.
CREATE TABLE IF NOT EXISTS number_series_config (
    company_id     TEXT    NOT NULL,
    series_key     TEXT    NOT NULL,
    prefix         TEXT    NULL,
    padding        INTEGER NULL,
    yearly_segment INTEGER NOT NULL DEFAULT 1,
    start_value    BIGINT  NOT NULL DEFAULT 1,
    updated_by     TEXT    NULL,
    updated_at     TEXT    NULL,
    PRIMARY KEY (company_id, series_key)
);
-- @shoutech-migration 125_print_settings_logo.sql 4BF70C21DB80C587C7233E50B448964F0B68A9A8056143370E50A56F5F7527F0 521F8945EEBC8FF36B9B0C273627CCA93F45C5E2B7EB2B5AD1941CC280010F54 521F8945EEBC8FF36B9B0C273627CCA93F45C5E2B7EB2B5AD1941CC280010F54 521F8945EEBC8FF36B9B0C273627CCA93F45C5E2B7EB2B5AD1941CC280010F54
-- 125 - Print settings + company logo (docs/OPTWIN_SECTIONS.md §3.3,
-- Landing 2). One row per company: which company-profile fields the
-- print header block carries, the free-text print header, the
-- balance/user lines on printed invoices, and the default printer.
-- The company logo itself lives on the companies row (BYTEA) so it
-- travels with the company database on both providers.
CREATE TABLE IF NOT EXISTS print_settings (
    company_id            TEXT    NOT NULL PRIMARY KEY,
    header_name           INTEGER NOT NULL DEFAULT 1,
    header_address        INTEGER NOT NULL DEFAULT 1,
    header_phone          INTEGER NOT NULL DEFAULT 0,
    header_mobile         INTEGER NOT NULL DEFAULT 0,
    header_email          INTEGER NOT NULL DEFAULT 0,
    header_website        INTEGER NOT NULL DEFAULT 0,
    header_license        INTEGER NOT NULL DEFAULT 0,
    header_tax_number     INTEGER NOT NULL DEFAULT 0,
    header_text           TEXT    NULL,
    print_previous_balance INTEGER NOT NULL DEFAULT 0,
    print_current_balance  INTEGER NOT NULL DEFAULT 0,
    print_user_on_invoice  INTEGER NOT NULL DEFAULT 0,
    default_printer       TEXT    NULL,
    updated_by            TEXT    NULL,
    updated_at            TEXT    NULL
);

-- @if-column-missing companies.logo_data
ALTER TABLE companies ADD COLUMN logo_data BYTEA;
-- @if-column-missing companies.logo_media_type
ALTER TABLE companies ADD COLUMN logo_media_type VARCHAR(100);
-- @shoutech-migration 131_journal_line_invoice_ref.sql F23F20F9CEA7D03BF1D6FB43F24E25D1A5CBBEC158D5AA54945969D96190C964 1099A80D62E357405C5FA9BBBDB16B78E4CDEE8E8ACF4CFE59F7097DB466A891 1099A80D62E357405C5FA9BBBDB16B78E4CDEE8E8ACF4CFE59F7097DB466A891 1099A80D62E357405C5FA9BBBDB16B78E4CDEE8E8ACF4CFE59F7097DB466A891
-- Cash voucher lines carry the invoice reference the user typed
-- (CshWin InvoiceRef column); previously UI-only and lost on save.
ALTER TABLE journal_entry_lines ADD COLUMN invoice_ref TEXT;
-- @shoutech-migration 141_bank_statement_import.sql AC09DE24AD95A1B796499311E320B602DE3A0115A01627BD1BB11F0C14705C1C ECABD0DEE6D6F95D2C57AB95D9321E961F8CE626D9AD7222F8CC936AA4C8FCDB ECABD0DEE6D6F95D2C57AB95D9321E961F8CE626D9AD7222F8CC936AA4C8FCDB ECABD0DEE6D6F95D2C57AB95D9321E961F8CE626D9AD7222F8CC936AA4C8FCDB
-- ============================================================================
-- 141 - Bank statement import provenance + duplicate guard (PostgreSQL)
-- PostgreSQL counterpart of the SQLite 141 migration: import
-- provenance columns on bank_statement_lines, the
-- bank_statement_imports batch table, and the partial unique index
-- that backs the duplicate rule. See docs/BANK_IMPORT_STUDY.md.
-- Idempotent: ADD COLUMN IF NOT EXISTS, CREATE ... IF NOT EXISTS.
-- ============================================================================

ALTER TABLE bank_statement_lines ADD COLUMN IF NOT EXISTS import_key TEXT;
ALTER TABLE bank_statement_lines ADD COLUMN IF NOT EXISTS external_id TEXT;
ALTER TABLE bank_statement_lines ADD COLUMN IF NOT EXISTS import_batch_id TEXT;

CREATE TABLE IF NOT EXISTS bank_statement_imports (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    account_code TEXT NOT NULL,
    statement_id TEXT NOT NULL,
    file_name TEXT,
    file_hash TEXT,
    format TEXT,
    total_lines INTEGER NOT NULL DEFAULT 0,
    imported_lines INTEGER NOT NULL DEFAULT 0,
    duplicate_lines INTEGER NOT NULL DEFAULT 0,
    rejected_lines INTEGER NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_bank_statement_imports_statement
    ON bank_statement_imports(company_id, statement_id, created_at);

CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_statement_lines_import_key
    ON bank_statement_lines(company_id, account_code, import_key)
    WHERE import_key IS NOT NULL AND is_deleted = 0;
-- @shoutech-migration 165_customer_advances.sql 8723C52D49A49AE914DFFE290482CFF17C9B6B32DCB12CC967ED307C5A0791B9 51243FE3DC62F6B723C5B412726E7CD2F88C8DCF8E9BD7B99045F22B94B2DF4D 51243FE3DC62F6B723C5B412726E7CD2F88C8DCF8E9BD7B99045F22B94B2DF4D 51243FE3DC62F6B723C5B412726E7CD2F88C8DCF8E9BD7B99045F22B94B2DF4D
-- 165 - Customer advances as an independent liability (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BOOLEAN flags, ON CONFLICT seed upserts, deterministic md5
-- account id (migration-059 pattern).

CREATE TABLE IF NOT EXISTS customer_advance_refunds (
    refund_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id BIGINT NOT NULL,
    advance_ledger_id BIGINT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL,
    cash_account_code TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    note TEXT,
    refunded_by TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    reversed_by TEXT,
    reversed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_advance
    ON customer_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_journal
    ON customer_advance_refunds(journal_entry_id);

ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS allocation_journal_id TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':165:' || '2206')::uuid,
       c.company_id,
       '2206',
       'Customer Advances',
       'Customer Advances',
       'LIABILITY',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '2205'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '301')
ON CONFLICT (company_id, account_code) DO NOTHING;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_ADVANCE','Payment Reconciliation - Refund Customer Advance','ACCOUNTING','PAYREC','REFUND_ADVANCE','تسوية المدفوعات - استرداد دفعة زبون مقدمة','Payment Reconciliation - Refund Customer Advance','Refund the unapplied remainder of a customer advance to cash/bank (migration 165)',302,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('ACC.PAYREC.REFUND_ADVANCE') ON CONFLICT DO NOTHING;
-- @shoutech-migration 182_supplier_advances_refund.sql 29C0E411BEF1C612F3581D8CEF1B8C49C05E49B62A6EB7BAEFD007DD1C827CB4 178CA4C021313F226FF187E5D318DD740FB83E68FFE3F6D5D50186B9D24827B3 178CA4C021313F226FF187E5D318DD740FB83E68FFE3F6D5D50186B9D24827B3 178CA4C021313F226FF187E5D318DD740FB83E68FFE3F6D5D50186B9D24827B3
-- 182 - P1 purchase/manufacturing/HR integrity (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGINT ids, TIMESTAMPTZ, IF NOT EXISTS column adds,
-- ON CONFLICT seed upserts.

CREATE TABLE IF NOT EXISTS supplier_advance_refunds (
    refund_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id BIGINT NOT NULL,
    advance_ledger_id BIGINT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL,
    cash_account_code TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    note TEXT,
    refunded_by TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    reversed_by TEXT,
    reversed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_advance
    ON supplier_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_journal
    ON supplier_advance_refunds(journal_entry_id);

ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS credited_amount NUMERIC NOT NULL DEFAULT 0;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS replacement_serial_no TEXT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS replacement_warehouse_id BIGINT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS journal_entry_id TEXT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS repair_cost NUMERIC NOT NULL DEFAULT 0;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE','Payment Reconciliation - Refund Supplier Advance','ACCOUNTING','PAYREC','REFUND_SUPPLIER_ADVANCE','تسوية المدفوعات - استرداد دفعة مورد مقدمة','Payment Reconciliation - Refund Supplier Advance','Refund the unapplied remainder of a supplier advance from cash/bank (migration 182)',303,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE') ON CONFLICT DO NOTHING;
-- @shoutech-migration 189_invoice_payment_allocations.sql A81E94539AD71991590395BF1AE8ED03444D99383658F5D1EAEFD07ED1D049A3 9B11B5BCB164D5AB95665F69DC534F87009ACD2857575A853AF757549628E424 9B11B5BCB164D5AB95665F69DC534F87009ACD2857575A853AF757549628E424 9B11B5BCB164D5AB95665F69DC534F87009ACD2857575A853AF757549628E424
-- 189 - Invoice payment-method allocations (PostgreSQL).
-- One row per payment method settling part of a commercial invoice
-- (sales/purchase invoice or return): cash / K-Net / Visa / cheque /
-- bank transfer / CREDIT on-account remainder. A document's rows,
-- when present, settle its grand_total exactly and the collected
-- (non-CREDIT) sum is the header paid_amount. gl_account_code and
-- commission snapshots stamp at posting from payment_methods so a
-- later method edit never rewrites posted settlement legs. The
-- global K-Net method is seeded once by 189_pos_split_knet.

CREATE TABLE IF NOT EXISTS invoice_payment_allocations (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_id BIGINT NOT NULL,
    doc_kind TEXT NOT NULL CHECK (doc_kind IN ('SAL','SRT','PUR','PRT')),
    line_no INTEGER NOT NULL DEFAULT 1,
    method_code TEXT NOT NULL,
    method_kind TEXT NOT NULL DEFAULT '',
    amount NUMERIC NOT NULL CHECK (amount > 0),
    reference TEXT,
    gl_account_code TEXT,
    commission_amount NUMERIC NOT NULL DEFAULT 0 CHECK (commission_amount >= 0),
    commission_account_code TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE INDEX IF NOT EXISTS ix_inv_pay_alloc_doc
    ON invoice_payment_allocations(company_id, doc_kind, doc_id) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_inv_pay_alloc_method
    ON invoice_payment_allocations(company_id, method_code) WHERE is_deleted = FALSE;

-- @shoutech-migration 196_money_settlement_links.sql ECA471B5864280101A9DDFC4ECA05BDD89A859C3C8F163A5B2923F13D182AFAB 74D9F0ECE68E9C0ADF4DB0C167CB2BD03A031824DE414B1ECDCAF5C1BC035666 74D9F0ECE68E9C0ADF4DB0C167CB2BD03A031824DE414B1ECDCAF5C1BC035666 74D9F0ECE68E9C0ADF4DB0C167CB2BD03A031824DE414B1ECDCAF5C1BC035666
-- 195 - Money settlement links (PostgreSQL).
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

ALTER TABLE cheques ADD COLUMN IF NOT EXISTS party_kind TEXT;
ALTER TABLE cheques ADD COLUMN IF NOT EXISTS party_id BIGINT;
ALTER TABLE cheques ADD COLUMN IF NOT EXISTS party_code TEXT;
ALTER TABLE cheques ADD COLUMN IF NOT EXISTS endorsed_party_id BIGINT;
ALTER TABLE cheques ADD COLUMN IF NOT EXISTS endorsed_party_code TEXT;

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
    party_ledger_id BIGINT,
    journal_entry_id TEXT,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    reversed_by TEXT,
    reversed_at TIMESTAMPTZ,
    reversal_reason TEXT
);

CREATE INDEX IF NOT EXISTS ix_installment_collections_schedule
    ON installment_collections(company_id, schedule_id, status);
CREATE INDEX IF NOT EXISTS ix_installment_collections_journal
    ON installment_collections(journal_entry_id);
-- @shoutech-migration 210_voucher_types_seed.sql 70C3FC150844667259FE679BD21CA964E47AA56F1CAD7787EA181D3AD908879C 7F6EA0B929C07098BA3192B969892AA22FC6E8D998E7F92D3E8521090A7F2F09 7F6EA0B929C07098BA3192B969892AA22FC6E8D998E7F92D3E8521090A7F2F09 7F6EA0B929C07098BA3192B969892AA22FC6E8D998E7F92D3E8521090A7F2F09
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
-- @shoutech-migration 211_installments_party_alert.sql 4950D78AA52004A499FC1E29B928F7AC7E19B6A4AB025E48E178478406DBC2AF FF3A257A8BFBD2897520989D6362F70E566ED1A11CBF6C020C4324F1FC4F9FE4 FF3A257A8BFBD2897520989D6362F70E566ED1A11CBF6C020C4324F1FC4F9FE4 FF3A257A8BFBD2897520989D6362F70E566ED1A11CBF6C020C4324F1FC4F9FE4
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
-- @shoutech-migration 212_payment_types_seed.sql FE314AFE0F1788E23FFEB326B097399B38BA38B7BFA7AD4522C1500DB903C6AA 22812E258A7E88DBFECDF3F8397A21E424905C3B6FA46BD3162F6AF0A560A8FF 1BAFE5E0CE1B8064D21D0E43079EBCEDBD3AFDA76348BEDB14218903BD243BDA C29BAAD9D0C1189B11113B495B389AF0710D848F175DEF2B103A486A8EF7BA96 22812E258A7E88DBFECDF3F8397A21E424905C3B6FA46BD3162F6AF0A560A8FF
-- 212 - Man 2026-12-25: payment types are predefined in the
-- program by default. Cash, bank transfer, cheque, Visa,
-- Mastercard, mada, Amex, K-Net, card and on-account already
-- seed as global payment_methods rows; add offset (set-off
-- against another balance) and fill the Arabic names the early
-- seeds left NULL so the one Payment Types window opens showing
-- every type in Arabic too. Company override rows are untouched.
-- PostgreSQL correction: is_pos_enabled is BOOLEAN here, so the
-- seed uses FALSE (SQLite variant keeps 0). The pre-correction
-- checksums stay accepted in the marker for any database that
-- recorded this migration where the old seed could apply.
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-offset', '', 'OFFSET', 'Offset', 'مقاصة', 'Other', FALSE, 11, 'seed')
ON CONFLICT (id) DO NOTHING;
UPDATE payment_methods SET name_ar = 'نقدي' WHERE company_id = '' AND code = 'CASH' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'تحويل بنكي' WHERE company_id = '' AND code = 'BANK' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'شيك' WHERE company_id = '' AND code = 'CHEQUE' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'فيزا' WHERE company_id = '' AND code = 'VISA' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'ماستركارد' WHERE company_id = '' AND code = 'MC' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'مدى' WHERE company_id = '' AND code = 'MADA' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'أمريكان إكسبريس' WHERE company_id = '' AND code = 'AMEX' AND (name_ar IS NULL OR name_ar = '');
UPDATE payment_methods SET name_ar = 'آجل على الحساب' WHERE company_id = '' AND code = 'CREDIT' AND (name_ar IS NULL OR name_ar = '');
-- @shoutech-migration 214_installment_collection_idempotency.sql F842AE5AF1F5096A3BAFB32BAFC22FA6D378A51E120A7BD0543AA3F5C1588856 33D42B4CEB8326C1E60E9263525C8E81593BF1B555565E06095D817E94014DE5 33D42B4CEB8326C1E60E9263525C8E81593BF1B555565E06095D817E94014DE5 33D42B4CEB8326C1E60E9263525C8E81593BF1B555565E06095D817E94014DE5
-- 214 - Issue 37: installment collection duplicate guard. Every
-- collection may carry a caller idempotency key; at most one
-- collection per company may post under a key, so a double click,
-- a retry after a lost response, or two terminals racing the same
-- payment can never double-post GL / party-ledger money. NULL keys
-- (legacy rows, keyless callers) stay unrestricted.
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS idempotency_key TEXT;

CREATE UNIQUE INDEX IF NOT EXISTS ux_installment_collections_idempotency
    ON installment_collections(company_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;
-- @shoutech-migration 217_installment_source_modes.sql 4AF1D7F3ECB2AEACEBB78263389871F6DB6ED6C7379DF1C17DFCDC36569E52F2 C1B9E1874CD398B52689198D58CB2AC08C76CC6B40AB9AEF3B34BFBA4BA45707 C1B9E1874CD398B52689198D58CB2AC08C76CC6B40AB9AEF3B34BFBA4BA45707 C1B9E1874CD398B52689198D58CB2AC08C76CC6B40AB9AEF3B34BFBA4BA45707
-- 217 - Source-linked installments (PostgreSQL), Man 2026-12-30.
-- PostgreSQL counterpart of the SQLite migration: Independent
-- tracking vs Advanced source-linked plans, optional manual down
-- payment (zero allowed), stable source identity, voucher source
-- links, and released amounts subtracted by every total.

ALTER TABLE installments ADD COLUMN IF NOT EXISTS mode TEXT NOT NULL DEFAULT 'Independent'
    CHECK (mode IN ('Independent', 'Advanced'));
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_doc_table TEXT
    CHECK (source_doc_table IS NULL OR source_doc_table IN ('SALES', 'PURCHASE'));
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_doc_kind TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_doc_id BIGINT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_doc_no TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_party_id BIGINT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_total_amount NUMERIC;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_paid_at_creation NUMERIC;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS source_due_date TEXT;
ALTER TABLE installments ADD COLUMN IF NOT EXISTS down_payment_covered BOOLEAN NOT NULL DEFAULT TRUE;

CREATE UNIQUE INDEX IF NOT EXISTS ux_installments_active_source
    ON installments(company_id, source_doc_table, source_doc_id)
    WHERE mode = 'Advanced' AND status = 'Active' AND is_deleted = FALSE
      AND source_doc_table IS NOT NULL AND source_doc_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_installments_source
    ON installments(company_id, source_doc_table, source_doc_id, status);

ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS collection_kind TEXT NOT NULL DEFAULT 'Legacy'
    CHECK (collection_kind IN ('Tracking', 'AdvancedVoucher', 'ExternalVoucher', 'Legacy'));
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS allocation_target TEXT NOT NULL DEFAULT 'Schedule'
    CHECK (allocation_target IN ('Schedule', 'DownPayment'));
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS source_doc_table TEXT
    CHECK (source_doc_table IS NULL OR source_doc_table IN ('SALES', 'PURCHASE'));
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS source_doc_id BIGINT;
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS source_doc_no TEXT;
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS payment_allocation_id TEXT;
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS voucher_doc_kind TEXT;
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS voucher_doc_no TEXT;
ALTER TABLE installment_collections ADD COLUMN IF NOT EXISTS released_amount NUMERIC NOT NULL DEFAULT 0
    CHECK (released_amount >= 0);

CREATE INDEX IF NOT EXISTS ix_installment_collections_allocation
    ON installment_collections(company_id, payment_allocation_id, status);
CREATE INDEX IF NOT EXISTS ix_installment_collections_source
    ON installment_collections(company_id, source_doc_table, source_doc_id, status);

ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS source_doc_table TEXT
    CHECK (source_doc_table IS NULL OR source_doc_table IN ('SALES', 'PURCHASE'));
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS source_doc_kind TEXT;
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS source_doc_id BIGINT;
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS source_doc_no TEXT;
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS installment_plan_id TEXT;
ALTER TABLE voucher_party_links ADD COLUMN IF NOT EXISTS installment_schedule_id TEXT;

CREATE INDEX IF NOT EXISTS ix_voucher_party_links_source
    ON voucher_party_links(company_id, source_doc_table, source_doc_id);

ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS installment_plan_id TEXT;
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS installment_schedule_id TEXT;
ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS installment_collection_id TEXT;

CREATE INDEX IF NOT EXISTS ix_payment_allocations_installment
    ON payment_allocations(company_id, installment_plan_id);
-- @shoutech-migration 222_invoice_header_homes.sql 3C1E647FEE78C41B240D0B23A65FBD844CC14876FF33AED4F3190D5A2680BA93 0014BC042B0D7F041039648108011D8F5AA59455C4D780D9BB5653CC8ED7D50A 0014BC042B0D7F041039648108011D8F5AA59455C4D780D9BB5653CC8ED7D50A 0014BC042B0D7F041039648108011D8F5AA59455C4D780D9BB5653CC8ED7D50A
-- 222 - P0-3 homeless invoice header facts homed (2026-12-30):
-- insurance charged on the document, real print counter, stable
-- document UUID. Both header tables, both engines.
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS insurance_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS print_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS doc_uuid TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS insurance_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS print_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS doc_uuid TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_documents_doc_uuid ON sales_documents (doc_uuid) WHERE doc_uuid IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_purchase_documents_doc_uuid ON purchase_documents (doc_uuid) WHERE doc_uuid IS NOT NULL;
