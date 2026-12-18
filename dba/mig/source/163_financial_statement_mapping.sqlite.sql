-- Financial statement classification, account mapping, cash-flow and closing catalogs.
-- Report identifiers are catalog identifiers, never general-ledger account numbers.
CREATE TABLE IF NOT EXISTS financial_statement_lines (
 company_id TEXT NOT NULL, statement_code TEXT NOT NULL CHECK(statement_code IN ('SFP','PL','CF','SOCE')),
 line_code TEXT NOT NULL, parent_line_code TEXT NULL, label_key TEXT NOT NULL, standard_reference TEXT NOT NULL DEFAULT '',
 sort_order INTEGER NOT NULL DEFAULT 0, normal_balance TEXT NOT NULL DEFAULT 'MIXED' CHECK(normal_balance IN ('DEBIT','CREDIT','MIXED')),
 is_total INTEGER NOT NULL DEFAULT 0 CHECK(is_total IN (0,1)), is_system INTEGER NOT NULL DEFAULT 1 CHECK(is_system IN (0,1)),
 is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)), PRIMARY KEY(company_id,statement_code,line_code),
 FOREIGN KEY(company_id) REFERENCES companies(company_id)
);
CREATE TABLE IF NOT EXISTS financial_statement_account_map (
 company_id TEXT NOT NULL, account_id TEXT NOT NULL, statement_code TEXT NOT NULL, line_code TEXT NOT NULL,
 sign_multiplier REAL NOT NULL DEFAULT 1 CHECK(sign_multiplier IN (-1,1)),
 include_descendants INTEGER NOT NULL DEFAULT 1 CHECK(include_descendants IN (0,1)),
 is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)),
 PRIMARY KEY(company_id,account_id,statement_code), FOREIGN KEY(company_id) REFERENCES companies(company_id),
 FOREIGN KEY(account_id) REFERENCES chart_of_accounts(account_id),
 FOREIGN KEY(company_id,statement_code,line_code) REFERENCES financial_statement_lines(company_id,statement_code,line_code)
);
CREATE TABLE IF NOT EXISTS cash_flow_account_map (
 company_id TEXT NOT NULL, account_id TEXT NOT NULL, statement_code TEXT NOT NULL DEFAULT 'CF' CHECK(statement_code='CF'),
 activity_code TEXT NOT NULL CHECK(activity_code IN ('OPERATING','INVESTING','FINANCING')), line_code TEXT NOT NULL,
 method_code TEXT NOT NULL DEFAULT 'INDIRECT' CHECK(method_code IN ('DIRECT','INDIRECT')),
 sign_multiplier REAL NOT NULL DEFAULT 1 CHECK(sign_multiplier IN (-1,1)), is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)),
 PRIMARY KEY(company_id,account_id), FOREIGN KEY(company_id) REFERENCES companies(company_id),
 FOREIGN KEY(account_id) REFERENCES chart_of_accounts(account_id),
 FOREIGN KEY(company_id,statement_code,line_code) REFERENCES financial_statement_lines(company_id,statement_code,line_code)
);
CREATE TABLE IF NOT EXISTS closing_account_map (
 company_id TEXT NOT NULL, account_id TEXT NOT NULL,
 closing_role TEXT NOT NULL CHECK(closing_role IN ('REVENUE','EXPENSE','INCOME_SUMMARY','RETAINED_EARNINGS','OWNER_DISTRIBUTION')),
 is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)), PRIMARY KEY(company_id,account_id),
 FOREIGN KEY(company_id) REFERENCES companies(company_id), FOREIGN KEY(account_id) REFERENCES chart_of_accounts(account_id)
);
CREATE TABLE IF NOT EXISTS system_report_catalog (
 company_id TEXT NOT NULL, report_code TEXT NOT NULL, report_key TEXT NOT NULL, title_key TEXT NOT NULL,
 standard_reference TEXT NOT NULL DEFAULT '', data_source_key TEXT NOT NULL, is_system INTEGER NOT NULL DEFAULT 1 CHECK(is_system IN (0,1)),
 is_postable INTEGER NOT NULL DEFAULT 0 CHECK(is_postable=0), is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)),
 PRIMARY KEY(company_id,report_code), UNIQUE(company_id,report_key), FOREIGN KEY(company_id) REFERENCES companies(company_id)
);
CREATE INDEX IF NOT EXISTS ix_fin_stmt_map_account ON financial_statement_account_map(company_id,account_id,statement_code,is_active);
CREATE INDEX IF NOT EXISTS ix_cash_flow_map_activity ON cash_flow_account_map(company_id,activity_code,line_code,is_active);
CREATE INDEX IF NOT EXISTS ix_closing_map_role ON closing_account_map(company_id,closing_role,is_active);
CREATE INDEX IF NOT EXISTS ix_system_report_catalog_active ON system_report_catalog(company_id,is_active,report_code);
INSERT OR IGNORE INTO financial_statement_lines
(company_id,statement_code,line_code,parent_line_code,label_key,standard_reference,sort_order,normal_balance,is_total,is_system)
SELECT c.company_id,v.statement_code,v.line_code,v.parent_line_code,v.label_key,v.standard_reference,v.sort_order,v.normal_balance,v.is_total,1
FROM companies c CROSS JOIN (
 SELECT 'SFP' AS statement_code,'ASSETS' AS line_code,NULL AS parent_line_code,'FinancialStatements.Assets' AS label_key,'IAS 1' AS standard_reference,'10' AS sort_order,'DEBIT' AS normal_balance,'1' AS is_total
    UNION ALL SELECT 'SFP','CURRENT_ASSETS','ASSETS','FinancialStatements.CurrentAssets','IAS 1','20','DEBIT','0'
    UNION ALL SELECT 'SFP','NONCURRENT_ASSETS','ASSETS','FinancialStatements.NonCurrentAssets','IAS 1','30','DEBIT','0'
    UNION ALL SELECT 'SFP','LIABILITIES',NULL,'FinancialStatements.Liabilities','IAS 1','40','CREDIT','1'
    UNION ALL SELECT 'SFP','CURRENT_LIABILITIES','LIABILITIES','FinancialStatements.CurrentLiabilities','IAS 1','50','CREDIT','0'
    UNION ALL SELECT 'SFP','NONCURRENT_LIABILITIES','LIABILITIES','FinancialStatements.NonCurrentLiabilities','IAS 1','60','CREDIT','0'
    UNION ALL SELECT 'SFP','EQUITY',NULL,'FinancialStatements.Equity','IAS 1','70','CREDIT','1'
    UNION ALL SELECT 'PL','REVENUE',NULL,'FinancialStatements.Revenue','IFRS 18','10','CREDIT','0'
    UNION ALL SELECT 'PL','COST_OF_SALES',NULL,'FinancialStatements.CostOfSales','IAS 1 / IFRS 18','20','DEBIT','0'
    UNION ALL SELECT 'PL','GROSS_PROFIT',NULL,'FinancialStatements.GrossProfit','IFRS 18','30','MIXED','1'
    UNION ALL SELECT 'PL','OPERATING',NULL,'FinancialStatements.OperatingCategory','IFRS 18','40','MIXED','1'
    UNION ALL SELECT 'PL','INVESTING',NULL,'FinancialStatements.InvestingCategory','IFRS 18','50','MIXED','1'
    UNION ALL SELECT 'PL','FINANCING',NULL,'FinancialStatements.FinancingCategory','IFRS 18','60','MIXED','1'
    UNION ALL SELECT 'PL','INCOME_TAX',NULL,'FinancialStatements.IncomeTax','IAS 12 / IFRS 18','70','DEBIT','0'
    UNION ALL SELECT 'PL','DISCONTINUED_OPERATIONS',NULL,'FinancialStatements.DiscontinuedOperations','IFRS 18','80','MIXED','0'
    UNION ALL SELECT 'PL','PROFIT',NULL,'FinancialStatements.ProfitForPeriod','IAS 1 / IFRS 18','90','MIXED','1'
    UNION ALL SELECT 'CF','OPERATING',NULL,'FinancialStatements.CashOperating','IAS 7','10','MIXED','1'
    UNION ALL SELECT 'CF','INVESTING',NULL,'FinancialStatements.CashInvesting','IAS 7','20','MIXED','1'
    UNION ALL SELECT 'CF','FINANCING',NULL,'FinancialStatements.CashFinancing','IAS 7','30','MIXED','1'
    UNION ALL SELECT 'CF','NET_CHANGE',NULL,'FinancialStatements.NetChangeInCash','IAS 7','40','MIXED','1'
    UNION ALL SELECT 'CF','OPENING_CASH',NULL,'FinancialStatements.OpeningCash','IAS 7','50','DEBIT','0'
    UNION ALL SELECT 'CF','CLOSING_CASH',NULL,'FinancialStatements.ClosingCash','IAS 7','60','DEBIT','1'
    UNION ALL SELECT 'SOCE','OPENING_EQUITY',NULL,'FinancialStatements.OpeningEquity','IAS 1','10','CREDIT','0'
    UNION ALL SELECT 'SOCE','PROFIT_LOSS',NULL,'FinancialStatements.ProfitLossForPeriod','IAS 1','20','CREDIT','0'
    UNION ALL SELECT 'SOCE','OTHER_COMPREHENSIVE_INCOME',NULL,'FinancialStatements.OtherComprehensiveIncome','IAS 1','30','MIXED','0'
    UNION ALL SELECT 'SOCE','OWNER_CONTRIBUTIONS',NULL,'FinancialStatements.OwnerContributions','IAS 1','40','CREDIT','0'
    UNION ALL SELECT 'SOCE','DISTRIBUTIONS',NULL,'FinancialStatements.Distributions','IAS 1','50','DEBIT','0'
    UNION ALL SELECT 'SOCE','OTHER_CHANGES',NULL,'FinancialStatements.OtherChangesInEquity','IAS 1','60','MIXED','0'
    UNION ALL SELECT 'SOCE','CLOSING_EQUITY',NULL,'FinancialStatements.ClosingEquity','IAS 1','70','CREDIT','1'
) v;
INSERT OR IGNORE INTO system_report_catalog
(company_id,report_code,report_key,title_key,standard_reference,data_source_key,is_system,is_postable,is_active)
SELECT company_id, '9001','Accounts.TrialBalance','Accounts.TrialBalance','General Ledger','GL.TRIAL_BALANCE', 1, 0, 1 FROM companies
UNION ALL SELECT company_id, '9002','Accounts.StatementOfFinancialPosition','Accounts.BalanceSheet','IAS 1','GL.STATEMENT_OF_FINANCIAL_POSITION', 1, 0, 1 FROM companies
UNION ALL SELECT company_id, '9003','Accounts.ProfitOrLoss','Accounts.IncomeStatement','IAS 1 / IFRS 18','GL.PROFIT_OR_LOSS', 1, 0, 1 FROM companies
UNION ALL SELECT company_id, '9004','Accounts.CashFlow','Accounts.CashFlowStatement','IAS 7','GL.CASH_FLOW', 1, 0, 1 FROM companies
UNION ALL SELECT company_id, '9005','Accounts.ChangesInEquity','Accounts.ChangesInEquity','IAS 1','GL.CHANGES_IN_EQUITY', 1, 0, 1 FROM companies
UNION ALL SELECT company_id, '9006','Accounts.FiscalClosing','Accounts.ClosingAccounts','IAS 1 / Local requirements','GL.FISCAL_CLOSING', 1, 0, 1 FROM companies;
