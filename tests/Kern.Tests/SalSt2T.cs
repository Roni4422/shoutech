using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests
{
    /// <summary>
    /// Stage 2 sales critical slice: delivery-linked invoice posting
    /// parity with the native path (paid amount / payment method /
    /// header accounts, RCV settlement + preallocation, journal_doc_no),
    /// the per-customer settlement account (parties.gl_account_code,
    /// SAL-7031 when configured but not postable) across chain post,
    /// direct order conversion and allocation discount legs, and the
    /// RBAC predicate seam on OrderService chain post/convert entries.
    /// Fixture: ChainTests (company CHAIN-GL, material 42, standard
    /// draft 10 x 25 = 250, party ledger id 7).
    /// </summary>
    public class SalesStage2Tests
    {
        private const string Actor = "stage2-test";
        private const string CompanyCode = "CHAIN-GL";
        private const string CustomAccount = "1209";

        [Fact]
        public async Task DeliveryLinkedInvoice_CashPaid_SplitsGlSettlesAndStampsJournal()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                SeedCustomer(connectionString, companyId, CustomAccount);
                SeedAccount(connectionString, companyId, "309", "Header Goods Revenue", "REVENUE");
                var invoiceId = await DeliveryInvoiceDraftAsync(service, companyId, "ST2-CASH");
                Exec(connectionString, $"""
                    UPDATE sales_documents
                    SET paid_amount = 100, payment_method = 'Cash',
                        party_account_name = '131 - Cash on Hand',
                        goods_account_name = '309'
                    WHERE doc_id = {invoiceId};
                    """);

                await repository.PostSalesAsync(invoiceId, Actor);

                using var connection = Open(connectionString);
                // GL split: collected part to the header cash account,
                // remainder to the customer's own account, revenue to
                // the header goods account; control account untouched.
                Assert.Equal(100m, GlSum(connection, companyId, "SAL", invoiceId, "131", debit: true));
                Assert.Equal(150m, GlSum(connection, companyId, "SAL", invoiceId, CustomAccount, debit: true));
                Assert.Equal(0m, GlSum(connection, companyId, "SAL", invoiceId, "1201", debit: true));
                Assert.Equal(250m, GlSum(connection, companyId, "SAL", invoiceId, "309", debit: false));
                // Party ledger: full debit + RCV settlement credit,
                // pre-allocated to the invoice.
                Assert.Equal(250m, Scalar(connection,
                    $"SELECT debit FROM party_ledger WHERE doc_kind = 'SAL' AND doc_id = {invoiceId} AND party_id = 7"));
                Assert.Equal(100m, Scalar(connection,
                    $"SELECT credit FROM party_ledger WHERE doc_kind = 'RCV' AND doc_id = {invoiceId} AND party_id = 7"));
                Assert.Equal(100m, Scalar(connection,
                    $"SELECT amount FROM payment_allocations WHERE doc_table = 'SALES' AND doc_id = {invoiceId} AND party_id = 7"));
                // journal_doc_no carries the real journal number.
                var journalDocNo = Text(connection,
                    $"SELECT journal_doc_no FROM sales_documents WHERE doc_id = {invoiceId}");
                Assert.False(string.IsNullOrWhiteSpace(journalDocNo));
                Assert.Equal(journalDocNo, Text(connection, $"""
                    SELECT document_number FROM journal_entries
                    WHERE source_doc_type = 'SAL' AND source_doc_id = '{invoiceId}'
                      AND reversal_of_entry_id IS NULL
                    """));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task CreditInvoice_CustomCustomerAccount_DebitsCustomNotControl()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                SeedCustomer(connectionString, companyId, CustomAccount);
                var invoiceId = await DeliveryInvoiceDraftAsync(service, companyId, "ST2-CREDIT");
                // Credit documents carry the party name in the
                // party-account field; it must not resolve as an account.
                Exec(connectionString, $"""
                    UPDATE sales_documents
                    SET paid_amount = 0, payment_method = 'Credit',
                        party_account_name = 'Posting Test Customer'
                    WHERE doc_id = {invoiceId};
                    """);

                await repository.PostSalesAsync(invoiceId, Actor);

                using var connection = Open(connectionString);
                Assert.Equal(250m, GlSum(connection, companyId, "SAL", invoiceId, CustomAccount, debit: true));
                Assert.Equal(0m, GlSum(connection, companyId, "SAL", invoiceId, "1201", debit: true));
                Assert.Equal(0m, Scalar(connection,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'RCV' AND doc_id = {invoiceId}"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task DirectConversion_CustomCustomerAccount_DebitsCustomNotControl()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                SeedCustomer(connectionString, companyId, CustomAccount);
                // Direct conversion validates the warehouse under the
                // company CODE key (OrdDcR), unlike the chain fixture's
                // Guid key.
                Exec(connectionString,
                    $"UPDATE warehouses SET company_id = '{CompanyCode}' WHERE warehouse_id = 1;");
                var quotationId = await service.CreateQuotationAsync(Draft(companyId, "QT-ST2-CONV"), Actor);
                var orderId = await service.CreateFromSourceAsync(
                    quotationId, "SO-ST2-CONV", new DateOnly(2026, 10, 20), Actor);
                await service.PostAsync(orderId, Actor);

                var orders = new OrderService(
                    new OrderDocumentRepository("SQLite", connectionString), repository);
                var (invoiceId, _) = await orders.ConvertToInvoiceAsync(
                    CommercialDocSide.Sales, orderId, new DateOnly(2026, 10, 22), Actor, _ => true);

                using var connection = Open(connectionString);
                Assert.Equal(250m, GlSum(connection, companyId, "SAL", invoiceId, CustomAccount, debit: true));
                Assert.Equal(0m, GlSum(connection, companyId, "SAL", invoiceId, "1201", debit: true));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task AllocationDiscount_CustomCustomerAccount_CreditsCustomNotControl()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                SeedCustomer(connectionString, companyId, CustomAccount);
                SeedAccount(connectionString, companyId, "305", "Sales Discounts", "REVENUE");
                var invoiceId = await DeliveryInvoiceDraftAsync(service, companyId, "ST2-ALLOC");
                Exec(connectionString, $"""
                    UPDATE sales_documents SET payment_method = 'Credit' WHERE doc_id = {invoiceId};
                    """);
                await repository.PostSalesAsync(invoiceId, Actor);

                // A 200 receipt plus a 50 settlement discount settles
                // the 250 invoice; the discount leg must credit the
                // customer's account, not the 1201 control.
                Exec(connectionString, """
                    INSERT INTO party_ledger
                        (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                         debit, credit, currency_code, note, base_debit, base_credit, exchange_rate)
                    VALUES
                        ('CHAIN-GL', 'C', 7, 'RCV', 'RCV-ST2', '2026-10-23',
                         0, 200, 'SAR', 'Receipt', 0, 200, 1);
                    """);
                long paymentLedgerId;
                using (var connection = Open(connectionString))
                    paymentLedgerId = (long)Scalar(connection,
                        "SELECT ledger_id FROM party_ledger WHERE doc_kind = 'RCV' AND doc_no = 'RCV-ST2'");

                var reconciliation = new ReconciliationRepository("SQLite", connectionString);
                var allocationId = await reconciliation.AllocateAsync(
                    CompanyCode, "C", paymentLedgerId, "SALES", invoiceId, 200m, Actor,
                    note: null, discountAmount: 50m);

                using var verify = Open(connectionString);
                Assert.Equal(50m, GlSum(verify, companyId, "ALLOC", allocationId.ToString("D"), "305", debit: true));
                Assert.Equal(50m, GlSum(verify, companyId, "ALLOC", allocationId.ToString("D"), CustomAccount, debit: false));
                Assert.Equal(0m, GlSum(verify, companyId, "ALLOC", allocationId.ToString("D"), "1201", debit: false));
                Assert.Equal(250m, Scalar(verify,
                    $"SELECT paid_amount FROM sales_documents WHERE doc_id = {invoiceId}"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task UnresolvedCustomerAccount_RefusesWithSal7031AndWritesNothing()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                // Configured account with no chart row behind it.
                SeedCustomer(connectionString, companyId, "9999", seedAccount: false);
                var invoiceId = await DeliveryInvoiceDraftAsync(service, companyId, "ST2-BADACC");
                Exec(connectionString, $"""
                    UPDATE sales_documents SET payment_method = 'Credit' WHERE doc_id = {invoiceId};
                    """);

                var error = await Assert.ThrowsAsync<AppError>(
                    () => repository.PostSalesAsync(invoiceId, Actor));
                Assert.Equal(ErrorCodes.CustomerSettlementAccountInvalid, error.Code);

                using var connection = Open(connectionString);
                Assert.Equal(CommercialDocumentStatus.Draft, Text(connection,
                    $"SELECT status FROM sales_documents WHERE doc_id = {invoiceId}"));
                Assert.Equal(0m, Scalar(connection,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {invoiceId}"));
                Assert.Equal(0m, Scalar(connection, $"""
                    SELECT COUNT(*) FROM journal_entries
                    WHERE source_doc_type = 'SAL' AND source_doc_id = '{invoiceId}'
                    """));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PermissionDenied_ChainPostAndConvert_WriteNothing()
        {
            var (service, repository, companyId, connectionString, cleanup) = await ChainTests.CreateAsync();
            try
            {
                var invoiceId = await DeliveryInvoiceDraftAsync(service, companyId, "ST2-RBAC");
                var orders = new OrderService(
                    new OrderDocumentRepository("SQLite", connectionString), repository);

                var postError = await Assert.ThrowsAsync<AppError>(() =>
                    orders.PostSalesChainDocumentAsync(invoiceId, Actor, _ => false));
                Assert.Equal(ErrorCodes.PermissionDenied, postError.Code);

                long deliveryId;
                using (var connection = Open(connectionString))
                {
                    Assert.Equal(CommercialDocumentStatus.Draft, Text(connection,
                        $"SELECT status FROM sales_documents WHERE doc_id = {invoiceId}"));
                    Assert.Equal(0m, Scalar(connection,
                        $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {invoiceId}"));
                    deliveryId = (long)Scalar(connection,
                        "SELECT doc_id FROM sales_documents WHERE doc_no = 'DLV-ST2-RBAC'");
                }

                var convertError = await Assert.ThrowsAsync<AppError>(() =>
                    orders.CreateSalesInvoiceFromDeliveryAsync(
                        deliveryId, new DateOnly(2026, 10, 23), Actor, _ => false));
                Assert.Equal(ErrorCodes.PermissionDenied, convertError.Code);
                using var verify = Open(connectionString);
                Assert.Equal(1m, Scalar(verify,
                    "SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SAL'"));
            }
            finally
            {
                cleanup();
            }
        }

        // ---------------------------------------------------------- helpers

        private static async Task<long> DeliveryInvoiceDraftAsync(
            SalesChainService service, Guid companyId, string suffix)
        {
            var quotationId = await service.CreateQuotationAsync(Draft(companyId, $"QT-{suffix}"), Actor);
            var orderId = await service.CreateFromSourceAsync(
                quotationId, $"SO-{suffix}", new DateOnly(2026, 10, 20), Actor);
            await service.PostAsync(orderId, Actor);
            var deliveryId = await service.CreateFromSourceAsync(
                orderId, $"DLV-{suffix}", new DateOnly(2026, 10, 21), Actor);
            await service.PostAsync(deliveryId, Actor);
            return await service.CreateFromSourceAsync(
                deliveryId, $"SAL-{suffix}", new DateOnly(2026, 10, 22), Actor);
        }

        private static CommercialDocumentDraft Draft(Guid companyId, string docNo) => new(
            companyId,
            CommercialDocKinds.SalesQuotation,
            docNo,
            new DateOnly(2026, 10, 16),
            PartyId: 7,
            PartyName: "Posting Test Customer",
            WarehouseId: 1,
            CurrencyCode: "SAR",
            ExchangeRate: 1m,
            Notes: null,
            Lines: new[]
            {
                new CommercialLineDraft(42, "MAT-42", "Posting test item", "PCS", 10m, 25m)
            },
            PartyCode: "CUST-ST2");

        private static void SeedCustomer(
            string connectionString, Guid companyId, string glAccountCode, bool seedAccount = true)
        {
            if (seedAccount)
                SeedAccount(connectionString, companyId, glAccountCode, "Customer Settlement", "ASSET");
            Exec(connectionString, $"""
                INSERT INTO parties
                    (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted,
                     created_by, ledger_id, gl_account_code)
                VALUES
                    ('{Guid.NewGuid():D}', '{CompanyCode}', 'C', 'CUST-ST2', 'Posting Test Customer',
                     100000, 1, 0, '{Actor}', 7, '{glAccountCode}');
                """);
        }

        private static void SeedAccount(
            string connectionString, Guid companyId, string code, string name, string type)
        {
            Exec(connectionString, $"""
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, account_type,
                     is_postable, is_active, is_deleted)
                VALUES
                    ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);
                """);
        }

        private static SqliteConnection Open(string connectionString)
        {
            var connection = new SqliteConnection(connectionString);
            connection.Open();
            return connection;
        }

        private static void Exec(string connectionString, string sql)
        {
            using var connection = Open(connectionString);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        private static decimal Scalar(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToDecimal(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        private static string Text(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static decimal GlSum(
            SqliteConnection connection, Guid companyId, string sourceKind,
            object sourceDocId, string accountCode, bool debit)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT COALESCE(SUM(l.{(debit ? "debit" : "credit")}), 0)
                FROM journal_entries e
                JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id = l.account_id
                WHERE e.company_id = $company AND e.source_doc_type = $kind
                  AND e.source_doc_id = $source AND e.reversal_of_entry_id IS NULL
                  AND a.company_id = $company AND a.account_code = $account
                """;
            command.Parameters.AddWithValue("$company", companyId.ToString("D"));
            command.Parameters.AddWithValue("$kind", sourceKind);
            command.Parameters.AddWithValue("$source",
                Convert.ToString(sourceDocId, CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$account", accountCode);
            return Convert.ToDecimal(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }
}
