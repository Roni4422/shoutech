using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Ribbon completion F1 coverage: generic definition-set CRUD against a real
/// migrated SQLite database (two sets + uniqueness guard + global payment
/// method seeds), installment schedule math, installment collection posting
/// a party_ledger credit, and loyalty earn/redeem/insufficient-balance.
/// </summary>
public class DefinitionServiceTests
{
    private const string Company = "TESTCO";

    // ------------------------------------------------------------- registry

    [Fact]
    public void Registry_ContainsAllF1Sets()
    {
        Assert.Equal(21, DefSets.All.Count);
        Assert.Equal("payment_methods", DefSets.Get(DefSets.PaymentMethods).Table);
        Assert.Equal("units_of_measure", DefSets.Get(DefSets.UnitsOfMeasure).Table);
        Assert.Equal("item_attributes", DefSets.Get(DefSets.ItemSpecs).Table);
        Assert.Equal("VOUCHER", DefSets.Get(DefSets.VoucherTypes).FixedValues["set_kind"]);
        Assert.Equal("REP", DefSets.Get(DefSets.RepTargets).FixedValues["owner_kind"]);
        Assert.Equal("POS", DefSets.Get(DefSets.PosDiscounts).FixedValues["scope"]);
        Assert.Throws<ArgumentException>(() => DefSets.Get("NoSuchSet"));
    }

    // ------------------------------------------------------- schedule math

    [Fact]
    public void Schedule_EvenSplit_SumsToFinancedAmount()
    {
        var rows = DefinitionService.BuildSchedule(1000m, 100m, 3, new DateOnly(2026, 1, 15));
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(300m, r.Amount));
        Assert.Equal(900m, rows.Sum(r => r.Amount));
        Assert.Equal(new DateOnly(2026, 1, 15), rows[0].DueDate);
        Assert.Equal(new DateOnly(2026, 3, 15), rows[2].DueDate);
    }

    [Fact]
    public void Schedule_RemainderGoesToLastRow_SumsExactly()
    {
        var rows = DefinitionService.BuildSchedule(100m, 0m, 3, new DateOnly(2026, 1, 1));
        Assert.Equal(33.33m, rows[0].Amount);
        Assert.Equal(33.33m, rows[1].Amount);
        Assert.Equal(33.34m, rows[2].Amount);
        Assert.Equal(100m, rows.Sum(r => r.Amount));
    }

    [Fact]
    public void Schedule_RejectsInvalidInputs()
    {
        Assert.Throws<InvalidOperationException>(() => DefinitionService.BuildSchedule(0m, 0m, 3, DateOnly.MinValue));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.BuildSchedule(100m, 100m, 3, DateOnly.MinValue));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.BuildSchedule(100m, 0m, 0, DateOnly.MinValue));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.BuildSchedule(100m, -1m, 3, DateOnly.MinValue));
    }

    // ------------------------------------------------------------ generic CRUD

    [Fact]
    public async Task GenericCrud_TwoSets_UniquenessGuard_AndSoftDelete()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            // Set 1: drivers
            var driverId = await service.SaveAsync(DefSets.Drivers, Company, null,
                Values(("code", "DRV-1"), ("name_en", "First Driver"), ("phone", "555")), "tester");
            Assert.False(string.IsNullOrWhiteSpace(driverId));
            var drivers = await service.ListAsync(DefSets.Drivers, Company);
            var driver = Assert.Single(drivers);
            Assert.Equal("DRV-1", driver.Values["code"]);
            Assert.True(driver.IsActive);

            // Update in place
            await service.SaveAsync(DefSets.Drivers, Company, driverId,
                Values(("code", "DRV-1"), ("name_en", "First Driver Updated"), ("vehicle_no", "ABC-123")), "tester");
            drivers = await service.ListAsync(DefSets.Drivers, Company);
            Assert.Equal("First Driver Updated", Assert.Single(drivers).Values["name_en"]);

            // Uniqueness guard: same code, different row
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.Drivers, Company, null, Values(("code", "DRV-1"), ("name_en", "Duplicate")), "tester"));

            // Activate/deactivate round trip
            await service.SetActiveAsync(DefSets.Drivers, Company, driverId, false, "tester");
            Assert.False((await service.ListAsync(DefSets.Drivers, Company)).Single().IsActive);
            await service.SetActiveAsync(DefSets.Drivers, Company, driverId, true, "tester");

            // Set 2: customer prices (composite unique key)
            var priceId = await service.SaveAsync(DefSets.CustomerPrices, Company, null,
                Values(("party_code", "501"), ("item_code", "MAT-1"), ("price", 42.5m)), "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.CustomerPrices, Company, null,
                Values(("party_code", "501"), ("item_code", "MAT-1"), ("price", 1m)), "tester"));
            // Same item for another party is fine.
            await service.SaveAsync(DefSets.CustomerPrices, Company, null,
                Values(("party_code", "502"), ("item_code", "MAT-1"), ("price", 43m)), "tester");
            Assert.Equal(2, (await service.ListAsync(DefSets.CustomerPrices, Company)).Count);

            // Soft delete removes the row from the list; the other set is untouched.
            await service.SoftDeleteAsync(DefSets.CustomerPrices, Company, priceId, "tester");
            var prices = await service.ListAsync(DefSets.CustomerPrices, Company);
            Assert.Single(prices);
            Assert.Equal("502", prices[0].Values["party_code"]);
            Assert.Single(await service.ListAsync(DefSets.Drivers, Company));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task ItemSpecs_UnknownItem_IsRejected()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            // item_id is a lookup column: an id that matches no
            // item of the company must be refused, not stored.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.ItemSpecs, Company, null,
                Values(("item_id", 999999L), ("attr_key", "weight"), ("attr_value", "10")), "tester"));
            Assert.Empty(await service.ListAsync(DefSets.ItemSpecs, Company));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task VoucherTypes_BuiltInsSeeded_CustomAddDeleteGuardedByMovements()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Man 2026-12-25: opening Voucher Types lists every
            // built-in voucher family, not an empty table.
            var types = await service.ListAsync(DefSets.VoucherTypes, Company);
            var codes = types.Select(t => t.Values["code"] as string).ToList();
            foreach (var builtIn in DefSets.BuiltInVoucherTypes)
                Assert.Contains(builtIn.Code, codes);
            Assert.All(types, t => Assert.Equal(0L, t.Values["movements"]));

            // Add a custom type with an Arabic name only; code is
            // stored upper-case as a series prefix.
            var customId = await service.SaveAsync(DefSets.VoucherTypes, Company, null,
                Values(("code", "xyz"), ("name_ar", "Custom voucher")), "tester");
            types = await service.ListAsync(DefSets.VoucherTypes, Company);
            Assert.Contains(types, t => (t.Values["code"] as string) == "XYZ");

            // No movements yet: deletable.
            await service.SoftDeleteAsync(DefSets.VoucherTypes, Company, customId, "tester");
            Assert.DoesNotContain(await service.ListAsync(DefSets.VoucherTypes, Company),
                t => (t.Values["code"] as string) == "XYZ");

            // Recreate, record a movement under its series (draft:
            // the journal trigger refuses direct posted inserts, and
            // a movement in any status blocks delete/rename), and both
            // delete and code rename are refused.
            customId = await service.SaveAsync(DefSets.VoucherTypes, Company, null,
                Values(("code", "XYZ"), ("name_en", "Custom voucher")), "tester");
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT INTO journal_entries
                        (journal_entry_id, company_id, entry_date, description, status, created_by, document_number)
                    SELECT $id, company_id, '2026-01-15', 'custom voucher movement', 0, 'tester', 'XYZ-1'
                    FROM companies WHERE company_code = $company;
                    """;
                insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                insert.Parameters.AddWithValue("$company", Company);
                await insert.ExecuteNonQueryAsync();
            }
            types = await service.ListAsync(DefSets.VoucherTypes, Company);
            Assert.Equal(1L, types.Single(t => (t.Values["code"] as string) == "XYZ").Values["movements"]);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SoftDeleteAsync(DefSets.VoucherTypes, Company, customId, "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.VoucherTypes, Company, customId,
                Values(("code", "ABC"), ("name_en", "Renamed")), "tester"));

            // A built-in type is never deleted, movements or not:
            // saving it creates a company override, and deleting
            // that override is still refused as a core type.
            var jv = types.Single(t => (t.Values["code"] as string) == "JV");
            var overrideId = await service.SaveAsync(DefSets.VoucherTypes, Company, jv.Id,
                Values(("code", "JV"), ("name_en", "General Journal Voucher")), "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SoftDeleteAsync(DefSets.VoucherTypes, Company, overrideId, "tester"));
            // The override shadows the seed: JV still appears once.
            Assert.Single(await service.ListAsync(DefSets.VoucherTypes, Company),
                t => (t.Values["code"] as string) == "JV");
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task GenericCrud_Validation_RejectsBadValuesBeforePersistence()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            // Missing required field
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.Drivers, Company, null, Values(("name_en", "No Code")), "tester"));
            // Discount percentage out of range
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PosDiscounts, Company, null, Values(("target_code", "X"), ("discount_pct", 150m)), "tester"));
            // Kind outside the allowed list
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "BTC"), ("name_en", "Bitcoin"), ("kind", "Crypto")), "tester"));
            // Unknown column
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.Drivers, Company, null, Values(("code", "D9"), ("name_en", "X"), ("evil_column", "1")), "tester"));
            Assert.Empty(await service.ListAsync(DefSets.Drivers, Company));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task PaymentMethods_GlobalSeedsVisible_AndCompanyOverrideDoesNotMutateSeed()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var methods = await service.ListAsync(DefSets.PaymentMethods, Company);
            var codes = methods.Select(m => Convert.ToString(m.Values["code"])).ToList();
            Assert.Contains("CASH", codes);
            Assert.Contains("VISA", codes);
            Assert.Contains("MADA", codes);
            Assert.Contains("AMEX", codes);
            var visa = methods.Single(m => Convert.ToString(m.Values["code"]) == "VISA");
            Assert.Equal(string.Empty, visa.CompanyId); // shared global seed row
            Assert.Equal(true, visa.Values["is_pos_enabled"]);

            // Saving the seed creates a company override; the seed stays global.
            var overrideId = await service.SaveAsync(DefSets.PaymentMethods, Company, visa.Id,
                Values(("code", "VISA"), ("name_en", "Visa (company)"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_pct", 1.75m), ("is_pos_enabled", true)), "tester");
            Assert.NotEqual(visa.Id, overrideId);
            var after = await service.ListAsync(DefSets.PaymentMethods, Company);
            Assert.Equal(2, after.Count(m => Convert.ToString(m.Values["code"]) == "VISA"));
            Assert.Contains(after, m => m.CompanyId == Company && Convert.ToDecimal(m.Values["commission_pct"]) == 1.75m);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task PaymentMethods_FixedCommission_AccountRules_ShortcutUnique_KnetSeedPosEnabled()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            // K-Net seed is active + POS-enabled (migration 189 union:
            // the POS split-payment till tenders it; the company fills
            // deposit/commission accounts via its override row).
            var methods = await service.ListAsync(DefSets.PaymentMethods, Company);
            var knet = methods.Single(m => Convert.ToString(m.Values["code"]) == "KNET");
            Assert.Equal(string.Empty, knet.CompanyId);
            Assert.True(knet.IsActive);
            Assert.Equal(true, knet.Values["is_pos_enabled"]);

            // Bank method without a deposit account is refused.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY1"), ("name_en", "Pay One"), ("kind", "Card")), "tester"));
            // Commission without a commission expense account is refused.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY1"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_pct", 2.5m)), "tester"));
            // Percent outside 0-100 and a negative fixed amount are refused.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY1"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_pct", 101m)), "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY1"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_fixed", -1m)), "tester"));
            // An account code that is not a postable chart account is refused.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY1"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "9999"), ("commission_account_code", "635")), "tester"));

            // Fixed + percent persist; the code is stored upper-case.
            // Ctrl+4 is free: the till seeds claim Ctrl+5 (CASH),
            // Ctrl+6 (KNET), Ctrl+7 (VISA), Ctrl+8 (MC), Ctrl+9
            // (MADA) and Ctrl+0 (AMEX) since migration 189.
            var id = await service.SaveAsync(DefSets.PaymentMethods, Company, null,
                Values(("code", "pay1"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_fixed", 0.25m), ("commission_pct", 2.5m),
                    ("shortcut", "Ctrl + 4"), ("is_pos_enabled", true)), "tester");
            var saved = (await service.ListAsync(DefSets.PaymentMethods, Company))
                .Single(m => m.Id == id);
            Assert.Equal("PAY1", saved.Values["code"]);
            Assert.Equal(0.25m, Convert.ToDecimal(saved.Values["commission_fixed"]));
            Assert.Equal(2.5m, Convert.ToDecimal(saved.Values["commission_pct"]));
            Assert.Equal("Ctrl+4", saved.Values["shortcut"]);

            // The same shortcut on a different method is refused,
            // including a global seed's shortcut (CASH = Ctrl+5,
            // VISA = Ctrl+7 since migration 189).
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY2"), ("name_en", "Pay Two"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("shortcut", "ctrl+4")), "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY2"), ("name_en", "Pay Two"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("shortcut", "Ctrl+5")), "tester"));

            // Saving K-Net creates the company override shadowing the
            // active global seed (seed row itself unchanged).
            var knetOverrideId = await service.SaveAsync(DefSets.PaymentMethods, Company, knet.Id,
                Values(("code", "KNET"), ("name_en", "K-Net"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_pct", 1m), ("is_pos_enabled", true), ("is_active", true)), "tester");
            Assert.NotEqual(knet.Id, knetOverrideId);
            var after = await service.ListAsync(DefSets.PaymentMethods, Company);
            Assert.Contains(after, m => m.Id == knetOverrideId && m.IsActive
                && Equals(m.Values["is_pos_enabled"], true));
            var seedRow = after.Single(m => m.Id == knet.Id);
            Assert.Equal(string.Empty, seedRow.CompanyId);
            Assert.Equal(Company, after.Single(m => m.Id == knetOverrideId).CompanyId);

            // Renaming a method's code while keeping its shortcut is
            // not a clash with itself.
            await service.SaveAsync(DefSets.PaymentMethods, Company, id,
                Values(("code", "PAY9"), ("name_en", "Pay One"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_fixed", 0.25m), ("commission_pct", 2.5m),
                    ("shortcut", "Ctrl+4"), ("is_pos_enabled", true)), "tester");

            // An inactive chart account cannot be a deposit account.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY3"), ("name_en", "Pay Three"), ("kind", "Card"),
                    ("gl_account_code", "998"), ("commission_account_code", "635")), "tester"));

            // Shadowing the VISA seed with a different shortcut frees
            // the seed's Ctrl+7 for another method (effective set only).
            var visa = methods.Single(m => Convert.ToString(m.Values["code"]) == "VISA");
            await service.SaveAsync(DefSets.PaymentMethods, Company, visa.Id,
                Values(("code", "VISA"), ("name_en", "Visa"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("commission_pct", 2.5m), ("shortcut", "Ctrl+3"),
                    ("is_pos_enabled", true)), "tester");
            var freedId = await service.SaveAsync(DefSets.PaymentMethods, Company, null,
                Values(("code", "PAY4"), ("name_en", "Pay Four"), ("kind", "Card"),
                    ("gl_account_code", "132"), ("commission_account_code", "635"),
                    ("shortcut", "Ctrl+7")), "tester");
            Assert.False(string.IsNullOrWhiteSpace(freedId));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task UnitsOfMeasure_LegacyTable_RoundTrips()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // The public API receives the company code; the repository maps
            // the legacy UOM foreign key to the canonical company_id.
            var id = await service.SaveAsync(DefSets.UnitsOfMeasure, Company, null,
                Values(("uom_code", "PCS"), ("name_en", "Piece")), "tester");
            Assert.False(string.IsNullOrWhiteSpace(id));
            var rows = await service.ListAsync(DefSets.UnitsOfMeasure, Company);
            Assert.Contains(rows, r => Convert.ToString(r.Values["uom_code"]) == "PCS");
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.UnitsOfMeasure, Company, null,
                Values(("uom_code", "PCS"), ("name_en", "Piece")), "tester"));
        }
        finally
        {
            cleanup();
        }
    }

    // ------------------------------------------------------------ installments

    [Fact]
    public async Task Installment_IndependentTracking_MarksWithoutPosting_AndCompletesPlan()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var plan = new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-900",
                TotalAmount = 1000m,
                DownPayment = 100m,
                InstallmentCount = 3,
                StartDate = new DateOnly(2026, 2, 1)
            };
            var planId = await service.CreateInstallmentAsync(Company, plan, "tester");

            var schedule = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(3, schedule.Count);
            Assert.Equal(900m, schedule.Sum(r => r.Amount));

            // Collect the first row in full.
            var collected = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 1), "131", "tester");
            Assert.Equal(ScheduleStatuses.Paid, collected.Row.Status);
            Assert.Equal(300m, collected.Row.PaidAmount);
            // Independent tracking (Man 2026-12-30): a mark, never a
            // journal, party-ledger entry or invoice allocation.
            Assert.Equal(Guid.Empty, collected.JournalEntryId);
            Assert.Null(collected.PartyLedgerId);
            Assert.Equal(0m, collected.AllocatedAmount);
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*), COALESCE(SUM(credit),0), COALESCE(SUM(debit),0) FROM party_ledger WHERE company_id = $company AND party_kind = 'C' AND party_id = 501 AND doc_kind = 'INS'";
                command.Parameters.AddWithValue("$company", Company);
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(0L, reader.GetInt64(0));
                Assert.Equal(0m, reader.GetDecimal(1));
                Assert.Equal(0m, reader.GetDecimal(2));
            }

            // Overpayment and double-collection are rejected.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CollectInstallmentAsync(Company, schedule[1].Id, 301m, new DateOnly(2026, 3, 1), "131", "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CollectInstallmentAsync(Company, schedule[0].Id, 1m, new DateOnly(2026, 3, 1), "131", "tester"));

            // Partial then completing collections close the plan.
            var partial = await service.CollectInstallmentAsync(
                Company, schedule[1].Id, 100m, new DateOnly(2026, 3, 1), "131", "tester");
            Assert.Equal(ScheduleStatuses.Partial, partial.Row.Status);
            await service.CollectInstallmentAsync(Company, schedule[1].Id, 200m, new DateOnly(2026, 3, 5), "131", "tester");
            await service.CollectInstallmentAsync(Company, schedule[2].Id, 300m, new DateOnly(2026, 4, 1), "131", "tester");

            var plans = await service.ListInstallmentsAsync(Company, "501", null);
            var stored = Assert.Single(plans);
            Assert.Equal(InstallmentStatuses.Completed, stored.Status);
            Assert.Equal(900m, stored.PaidTotal);
            Assert.Equal(0m, stored.Remaining);

            // Search mode: filter by status / party.
            Assert.Single(await service.ListInstallmentsAsync(Company, null, InstallmentStatuses.Completed));
            Assert.Empty(await service.ListInstallmentsAsync(Company, "999", null));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_DueAlert_LeadDays_NoRepeatSameDay_AndPartyTypes()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Customer plan, alert 2 days before the 2026-02-01 due date.
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyType = InstallmentPartyTypes.Customer,
                PartyCode = "501",
                PartyName = "Installment customer",
                TotalAmount = 600m,
                InstallmentCount = 2,
                Frequency = InstallmentFrequencies.Monthly,
                AlertDaysBefore = 2,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");

            Assert.Empty(await service.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 1, 29)));
            var alerts = await service.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 1, 30));
            var alert = Assert.Single(alerts);
            Assert.Equal("Installment customer", alert.PartyName);
            Assert.Equal(300m, alert.Remaining);
            Assert.Equal(new DateOnly(2026, 2, 1), alert.DueDate);
            Assert.False(alert.Overdue);

            // Shown today: never repeats the same day, returns tomorrow.
            await service.MarkInstallmentAlertsShownAsync(
                Company, new[] { alert.ScheduleId }, new DateOnly(2026, 1, 30));
            Assert.Empty(await service.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 1, 30)));
            Assert.Single(await service.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 1, 31)));
            var overdue = await service.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 2, 3));
            Assert.Contains(overdue, a => a.Overdue && a.PlanId == planId);

            // Account-name search resolves the customer by name parts.
            var matches = await service.SearchInstallmentPartiesAsync(
                Company, InstallmentPartyTypes.Customer, "customer installment");
            Assert.Contains(matches, m => m.PartyCode == "501");

            // Employee advance: weekly schedule, collected against the
            // advance GL account, no party ledger.
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var seed = connection.CreateCommand();
                seed.CommandText = """
                    INSERT INTO hr_employees (id, company_id, employee_code, first_name, last_name, hire_date)
                    VALUES ($id, $company, 'E-7', 'Advance', 'Employee', '2025-01-01');
                    INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id)
                    VALUES ($sid, $company, 'S', '601', 'Installment supplier', 601);
                    INSERT INTO chart_of_accounts
                        (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                    SELECT $aid, company_id, '2201', 'Payables', 'LIABILITY', 1, 1, 0 FROM companies WHERE company_code = $company;
                    """;
                seed.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                seed.Parameters.AddWithValue("$sid", Guid.NewGuid().ToString("D"));
                seed.Parameters.AddWithValue("$aid", Guid.NewGuid().ToString("D"));
                seed.Parameters.AddWithValue("$company", Company);
                await seed.ExecuteNonQueryAsync();
            }
            var empMatches = await service.SearchInstallmentPartiesAsync(
                Company, InstallmentPartyTypes.Employee, "employee advance");
            Assert.Contains(empMatches, m => m.PartyCode == "E-7");

            var empPlanId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyType = InstallmentPartyTypes.Employee,
                PartyCode = "E-7",
                PartyName = "Advance Employee",
                AccountCode = "1201",
                TotalAmount = 400m,
                InstallmentCount = 2,
                Frequency = InstallmentFrequencies.Weekly,
                AlertDaysBefore = 0,
                StartDate = new DateOnly(2026, 2, 2)
            }, "tester");
            var empSchedule = await service.ListScheduleAsync(Company, empPlanId);
            Assert.Equal(new DateOnly(2026, 2, 9), empSchedule[1].DueDate);
            var empCollected = await service.CollectInstallmentAsync(
                Company, empSchedule[0].Id, 200m, new DateOnly(2026, 2, 2), "131", "tester");
            Assert.Null(empCollected.PartyLedgerId);
            Assert.Equal(Guid.Empty, empCollected.JournalEntryId);

            // Supplier independent plan: tracking mark only, no
            // payment voucher, ledger or GL money.
            var supPlanId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyType = InstallmentPartyTypes.Supplier,
                PartyCode = "601",
                PartyName = "Installment supplier",
                TotalAmount = 500m,
                InstallmentCount = 1,
                AlertDaysBefore = 7,
                StartDate = new DateOnly(2026, 2, 10)
            }, "tester");
            var supSchedule = await service.ListScheduleAsync(Company, supPlanId);
            var supPaid = await service.CollectInstallmentAsync(
                Company, supSchedule[0].Id, 500m, new DateOnly(2026, 2, 10), "131", "tester");
            Assert.Equal(ScheduleStatuses.Paid, supPaid.Row.Status);
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT COALESCE(SUM(debit),0), COALESCE(SUM(credit),0) FROM party_ledger WHERE company_id = $company AND party_kind = 'S' AND party_id = 601 AND doc_kind = 'INS'";
                command.Parameters.AddWithValue("$company", Company);
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(0m, reader.GetDecimal(0));
                Assert.Equal(0m, reader.GetDecimal(1));
            }
        }
        finally
        {
            cleanup();
        }
    }


    // Issue 37 acceptance: foreign currency at the dated rate,
    // duplicate/concurrent prevention, GL-account plans, reversal,
    // period lock, and GL / party-ledger / allocation tie-out.

    [Fact]
    public async Task Installment_IndependentForeignCurrency_TrackingNeedsNoRateAndPostsNothing()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Independent tracking denominates the schedule in USD
            // but moves no money, so no dated rate is required and
            // nothing reaches GL or the party ledger.
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyType = InstallmentPartyTypes.Customer,
                PartyCode = "501",
                CurrencyCode = "USD",
                TotalAmount = 200m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            var marked = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 100m, new DateOnly(2026, 2, 1), "", "tester");
            Assert.Equal(Guid.Empty, marked.JournalEntryId);
            var collection = Assert.Single(
                await service.ListInstallmentCollectionsAsync(Company, planId));
            Assert.Equal("USD", collection.CurrencyCode);
            Assert.Equal(InstallmentCollectionKinds.Tracking, collection.CollectionKind);
            Assert.Null(collection.JournalEntryId);
            Assert.Null(collection.PartyLedgerId);
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{Company}'"));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_DuplicateKey_ReplaysOriginal_ConflictRejected()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                TotalAmount = 300m,
                InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);

            var first = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 120m, new DateOnly(2026, 2, 1), "131", "tester",
                idempotencyKey: "collect-0001");
            // Retry with the same key (double click / lost response):
            // the ORIGINAL collection returns, nothing posts again.
            var replay = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 120m, new DateOnly(2026, 2, 1), "131", "tester",
                idempotencyKey: "collect-0001");
            Assert.Equal(first.CollectionId, replay.CollectionId);
            Assert.Equal(first.JournalEntryId, replay.JournalEntryId);
            Assert.Equal(120m, replay.Row.PaidAmount);
            Assert.Single(await service.ListInstallmentCollectionsAsync(Company, planId));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{Company}' AND doc_kind = 'INS'"));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));

            // Same key, different amount: a conflict, never a posting.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CollectInstallmentAsync(Company, schedule[0].Id, 121m,
                    new DateOnly(2026, 2, 1), "131", "tester", idempotencyKey: "collect-0001"));
            Assert.Single(await service.ListInstallmentCollectionsAsync(Company, planId));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_ConcurrentCollects_OnlyOnePosts()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                TotalAmount = 300m,
                InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);

            // Two terminals collect the full row at the same time with
            // different keys: exactly one may post.
            var other = new DefinitionService(
                new DefinitionRepository("SQLite", connectionString), _ => true);
            var attempts = await Task.WhenAll(
                AttemptAsync(() => service.CollectInstallmentAsync(
                    Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 1), "131", "tester",
                    idempotencyKey: "terminal-a")),
                AttemptAsync(() => other.CollectInstallmentAsync(
                    Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 1), "131", "tester",
                    idempotencyKey: "terminal-b")));
            Assert.Equal(1, attempts.Count(a => a is not null));
            var row = Assert.Single(await service.ListScheduleAsync(Company, planId));
            Assert.Equal(300m, row.PaidAmount);
            Assert.Equal(ScheduleStatuses.Paid, row.Status);
            Assert.Single(await service.ListInstallmentCollectionsAsync(Company, planId));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{Company}' AND doc_kind = 'INS'"));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_AccountPlan_TrackingMarkPostsNothing()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyType = InstallmentPartyTypes.Account,
                PartyCode = "1201",
                PartyName = "Receivables",
                AccountCode = "1201",
                TotalAmount = 250m,
                InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            var marked = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 250m, new DateOnly(2026, 2, 1), "", "tester");
            Assert.Null(marked.PartyLedgerId);
            Assert.Equal(Guid.Empty, marked.JournalEntryId);
            Assert.Equal(InstallmentStatuses.Completed,
                Assert.Single(await service.ListInstallmentsAsync(Company, "1201", null)).Status);
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_TrackingReversal_RestoresScheduleAndPlanWithoutTouchingInvoice()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // An invoice named only as free reference text: the
            // independent plan must never allocate to it.
            await ExecAsync(connectionString, $"""
                INSERT INTO sales_documents
                    (doc_id, company_id, doc_kind, doc_no, doc_date, party_id,
                     party_code, currency_code, exchange_rate, grand_total,
                     paid_amount, status, is_deleted)
                VALUES (9101, '{Company}', 'SAL', 'INV-910', '2026-01-20', 501,
                        '501', 'KWD', 1, 900, 0, 'Posted', 0);
                """);
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-910",
                TotalAmount = 900m,
                InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            var marked = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 900m, new DateOnly(2026, 2, 1), "", "tester");
            Assert.Equal(0m, marked.AllocatedAmount);
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM sales_documents WHERE doc_id = 9101"));
            Assert.Equal(InstallmentStatuses.Completed,
                Assert.Single(await service.ListInstallmentsAsync(Company, "501", null)).Status);

            await service.ReverseInstallmentCollectionAsync(
                Company, marked.CollectionId, new DateOnly(2026, 2, 5),
                "Marked by mistake", "tester");

            var row = Assert.Single(await service.ListScheduleAsync(Company, planId));
            Assert.Equal(0m, row.PaidAmount);
            Assert.Equal(ScheduleStatuses.Due, row.Status);
            Assert.Equal(InstallmentStatuses.Active,
                Assert.Single(await service.ListInstallmentsAsync(Company, "501", null)).Status);
            var collection = Assert.Single(
                await service.ListInstallmentCollectionsAsync(Company, planId));
            Assert.Equal("Reversed", collection.Status);
            Assert.Equal(900m, collection.ReleasedAmount);
            Assert.Equal(0m, collection.NetAmount);
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{Company}'"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReverseInstallmentCollectionAsync(
                    Company, marked.CollectionId, new DateOnly(2026, 2, 6),
                    "Again", "tester"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_TrackingMark_ClosedPeriodDoesNotBlockNonAccountingMark()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                TotalAmount = 600m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            await ExecAsync(connectionString,
                "UPDATE fiscal_periods SET status = 'CLOSED' WHERE period_name = '2026-02'");
            // Tracking posts no journal, so a closed accounting
            // period does not block the mark; advanced voucher
            // posting into a closed period is refused by the journal
            // engine (covered in the advanced cycle test).
            var marked = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 10), "", "tester");
            Assert.Equal(ScheduleStatuses.Paid, marked.Row.Status);
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_Edit_UncollectedPlanOnly()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                TotalAmount = 600m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");

            // Edit before any collection: header + schedule replaced.
            await service.UpdateInstallmentAsync(Company, new InstallmentPlan
            {
                Id = planId,
                PartyCode = "501",
                TotalAmount = 900m,
                DownPayment = 100m,
                InstallmentCount = 4,
                AlertDaysBefore = 7,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            var stored = Assert.Single(await service.ListInstallmentsAsync(Company, "501", null));
            Assert.Equal(900m, stored.TotalAmount);
            Assert.Equal(7, stored.AlertDaysBefore);
            var schedule = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(4, schedule.Count);
            Assert.Equal(800m, schedule.Sum(r => r.Amount));

            // After a collection the plan is frozen accounting history.
            await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 200m, new DateOnly(2026, 3, 1), "131", "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.UpdateInstallmentAsync(Company, new InstallmentPlan
                {
                    Id = planId,
                    PartyCode = "501",
                    TotalAmount = 1000m,
                    InstallmentCount = 4,
                    StartDate = new DateOnly(2026, 3, 1)
                }, "tester"));
            Assert.Equal(900m,
                Assert.Single(await service.ListInstallmentsAsync(Company, "501", null)).TotalAmount);
        }
        finally
        {
            cleanup();
        }
    }

    private static async Task<InstallmentCollectionResult?> AttemptAsync(
        Func<Task<InstallmentCollectionResult>> attempt)
    {
        try
        {
            return await attempt();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task ExecAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<decimal> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull
            ? 0m
            : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
    }


    [Fact]
    public void Schedule_MonthEndAnchor_AndCentExactness()
    {
        // Month-end anchor never drifts: Jan 31 -> Feb 28 -> Mar 31
        // (each date advances from the start, not from the prior row).
        var rows = DefinitionService.BuildSchedule(300m, 0m, 3, new DateOnly(2026, 1, 31));
        Assert.Equal(new DateOnly(2026, 1, 31), rows[0].DueDate);
        Assert.Equal(new DateOnly(2026, 2, 28), rows[1].DueDate);
        Assert.Equal(new DateOnly(2026, 3, 31), rows[2].DueDate);
        // Sub-cent money is refused, never silently rounded.
        Assert.Throws<InvalidOperationException>(() =>
            DefinitionService.BuildSchedule(100.005m, 0m, 3, new DateOnly(2026, 1, 1)));
        Assert.Throws<InvalidOperationException>(() =>
            DefinitionService.BuildSchedule(100m, 0.001m, 3, new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public async Task Installment_ReversalFreesIdempotencyKey_RecollectPostsAnew()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501", TotalAmount = 200m, InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            var first = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 200m, new DateOnly(2026, 2, 1), "131", "tester", "key-rev-1");
            await service.ReverseInstallmentCollectionAsync(
                Company, first.CollectionId, new DateOnly(2026, 2, 2), "wrong account", "tester");
            // Same caller key after reversal: a NEW posting, not a
            // replay of the reversed collection and no unique clash.
            var second = await service.CollectInstallmentAsync(
                Company, schedule[0].Id, 200m, new DateOnly(2026, 2, 3), "131", "tester", "key-rev-1");
            Assert.NotEqual(first.CollectionId, second.CollectionId);
            var collections = await service.ListInstallmentCollectionsAsync(Company, planId);
            Assert.Equal(2, collections.Count);
            Assert.Single(collections, c => c.Status == "Posted");
            // Tracking tie-out: exactly one posted mark of 200 and
            // no party-ledger or GL money at any point.
            Assert.Equal(200m, collections.Where(c => c.Status == "Posted").Sum(c => c.NetAmount));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{Company}'"));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        }
        finally { cleanup(); }
    }

    // Issue 37 PostgreSQL cycle: executed by the db-parity workflow
    // (migrations applied first, SHOUTECH_TEST_POSTGRES set), the
    // same env gate as OperationsServiceTests. Unique company code
    // per run so the shared parity database stays collision-free.
    [Fact]
    public async Task Installment_PostgreSql_PartialDuplicateAndTieOut()
    {
        var provider = Environment.GetEnvironmentVariable("SHOUTECH_DB_PROVIDER");
        if (!string.Equals(provider, "postgresql", StringComparison.OrdinalIgnoreCase))
            return;
        var connectionString = Environment.GetEnvironmentVariable("SHOUTECH_TEST_POSTGRES");
        Assert.False(string.IsNullOrWhiteSpace(connectionString),
            "SHOUTECH_TEST_POSTGRES must be set when PostgreSQL provider tests are enabled.");
        var company = "I37" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var companyId = Guid.NewGuid().ToString("D");
        var ledgerId = Random.Shared.Next(100000, 900000);
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var seed = connection.CreateCommand();
            seed.CommandText = $"""
                INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code)
                VALUES ('{companyId}', '{company}', 'Issue 37 PG', 'Issue 37 PG', 'KWD');
                INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id)
                VALUES ('{Guid.NewGuid():D}', '{company}', 'C', '501', 'PG installment customer', {ledgerId});
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                VALUES ('{Guid.NewGuid():D}', '{companyId}', '131', 'Cash', 'ASSET', TRUE, TRUE, FALSE),
                       ('{Guid.NewGuid():D}', '{companyId}', '1201', 'Receivables', 'ASSET', TRUE, TRUE, FALSE);
                INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                VALUES ('{companyId}', 2026, '', '2026-01-01', '2026-12-31', TRUE, FALSE);
                INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                SELECT gen_random_uuid(), fy.company_id, fy.fiscal_year_id, m,
                       '2026-' || lpad(m::text, 2, '0'),
                       make_date(2026, m, 1), (make_date(2026, m, 1) + interval '1 month - 1 day')::date, 'OPEN'
                FROM fiscal_years fy CROSS JOIN generate_series(1, 12) m
                WHERE fy.company_id = '{companyId}' AND fy.fiscal_year = 2026;
                """;
            await seed.ExecuteNonQueryAsync();
        }
        var service = new DefinitionService(
            new DefinitionRepository("PostgreSQL", connectionString!), _ => true);
        var planId = await service.CreateInstallmentAsync(company, new InstallmentPlan
        {
            PartyCode = "501", TotalAmount = 600m, InstallmentCount = 2,
            StartDate = new DateOnly(2026, 2, 1)
        }, "tester");
        var schedule = await service.ListScheduleAsync(company, planId);
        Assert.Equal(600m, schedule.Sum(r => r.Amount));
        var partial = await service.CollectInstallmentAsync(
            company, schedule[0].Id, 100m, new DateOnly(2026, 2, 1), "131", "tester", "pg-key-1");
        Assert.Equal(ScheduleStatuses.Partial, partial.Row.Status);
        var replay = await service.CollectInstallmentAsync(
            company, schedule[0].Id, 100m, new DateOnly(2026, 2, 1), "131", "tester", "pg-key-1");
        Assert.Equal(partial.CollectionId, replay.CollectionId);
        await service.CollectInstallmentAsync(
            company, schedule[0].Id, 200m, new DateOnly(2026, 2, 5), "131", "tester");
        await service.CollectInstallmentAsync(
            company, schedule[1].Id, 300m, new DateOnly(2026, 3, 1), "131", "tester");
        Assert.Equal(InstallmentStatuses.Completed,
            Assert.Single(await service.ListInstallmentsAsync(company, "501", null)).Status);
        // Independent tracking on PostgreSQL: schedule completes,
        // collections net to the plan total, and no INS ledger/GL
        // money exists.
        var pgCollections = await service.ListInstallmentCollectionsAsync(company, planId);
        Assert.Equal(600m, pgCollections.Where(c => c.Status == "Posted").Sum(c => c.NetAmount));
        Assert.All(pgCollections, c =>
            Assert.Equal(InstallmentCollectionKinds.Tracking, c.CollectionKind));
        await using var verify = new NpgsqlConnection(connectionString);
        await verify.OpenAsync();
        await using var tie = verify.CreateCommand();
        tie.CommandText = $"""
            SELECT (SELECT COUNT(*) FROM party_ledger
                    WHERE company_id = '{company}' AND doc_kind = 'INS'),
                   (SELECT COUNT(*) FROM journal_entries
                    WHERE source_doc_type = 'INS' AND company_id = '{companyId}')
            """;
        await using var reader = await tie.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0L, reader.GetInt64(0));
        Assert.Equal(0L, reader.GetInt64(1));
    }

    // ------------------------------------------------- advanced (217)
    // Man 2026-12-30: independent tracking above; advanced plans bind
    // to a posted source invoice and settle only through the
    // receipt/payment voucher cycle. Down payment optional (zero =
    // fully credit invoice installment­ed whole); no plan is created
    // merely because an invoice is credit.

    private static async Task SeedSalesInvoiceAsync(
        string connectionString, long docId, string docNo, decimal total,
        decimal paid = 0m, string status = "Posted", string currency = "KWD",
        long partyId = 501, string partyCode = "501")
        => await ExecAsync(connectionString, $"""
            INSERT INTO sales_documents
                (doc_id, company_id, doc_kind, doc_no, doc_date, due_date, party_id,
                 party_code, currency_code, exchange_rate, grand_total,
                 paid_amount, status, is_deleted)
            VALUES ({docId}, '{Company}', 'SAL', '{docNo}', '2026-01-20', '2026-03-01', {partyId},
                    '{partyCode}', '{currency}', 1, {total.ToString(System.Globalization.CultureInfo.InvariantCulture)},
                    {paid.ToString(System.Globalization.CultureInfo.InvariantCulture)}, '{status}', 0);
            """);

    private static async Task<Guid> PostPartyVoucherAsync(
        string connectionString, string docKind, decimal amount, DateOnly date,
        string partyKind, long partyId, string partyCode,
        string? sourceTable = null, string? sourceKind = null, long? sourceId = null,
        string? sourceNo = null, string? planId = null, string? scheduleId = null,
        string currency = "KWD")
    {
        Guid companyId, cashId, controlId;
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT (SELECT company_id FROM companies WHERE company_code = '{Company}'),
                       (SELECT account_id FROM chart_of_accounts WHERE account_code = '131'),
                       (SELECT account_id FROM chart_of_accounts WHERE account_code = '{(partyKind == "C" ? "1201" : "2201")}')
                """;
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            companyId = Guid.Parse(reader.GetString(0));
            cashId = Guid.Parse(reader.GetString(1));
            controlId = Guid.Parse(reader.GetString(2));
        }
        var store = new JournalRepository("SQLite", connectionString);
        var entry = new JournalEntry(date,
            docKind == "RCV" ? "Receipt voucher" : "Payment voucher",
            currencyCode: currency, exchangeRate: 1m);
        if (docKind == "RCV")
        {
            entry.AddLine(cashId, amount, 0m, invoiceRef: sourceNo);
            entry.AddLine(controlId, 0m, amount, invoiceRef: sourceNo);
        }
        else
        {
            entry.AddLine(controlId, amount, 0m, invoiceRef: sourceNo);
            entry.AddLine(cashId, 0m, amount, invoiceRef: sourceNo);
        }
        var link = new VoucherPartyLinkRequest(
            Company, partyKind, partyId, partyCode, docKind, string.Empty,
            amount, currency,
            SourceDocTable: sourceTable, SourceDocKind: sourceKind,
            SourceDocId: sourceId, SourceDocNo: sourceNo,
            InstallmentPlanId: planId, InstallmentScheduleId: scheduleId);
        await store.SaveDraftAsync(companyId, entry, "tester",
            partyLink: link, sourceSeries: docKind);
        await store.PostAsync(entry.Id, "tester");
        return entry.Id;
    }

    [Fact]
    public async Task Installment_Advanced_FullyCreditZeroDown_OneActivePlan_DirectMarkRefused()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            await SeedSalesInvoiceAsync(connectionString, 9201, "SAL-9201", 1000m);
            // Opening/querying creates nothing by itself.
            var source = await service.GetInstallmentSourceAsync(Company, "SALES", 9201);
            Assert.NotNull(source);
            Assert.Equal(1000m, source!.RemainingAmount);
            Assert.Equal("501", source.PartyCode);
            Assert.Null(source.ActivePlanId);
            Assert.Empty(await service.ListInstallmentsAsync(Company, null, null));

            // Fully credit, zero down payment: schedule = whole amount.
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                Mode = InstallmentModes.Advanced,
                SourceDocTable = "SALES",
                SourceDocId = 9201,
                PartyCode = "501",
                TotalAmount = 1000m,
                DownPayment = 0m,
                InstallmentCount = 4,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(1000m, schedule.Sum(r => r.Amount));
            var stored = Assert.Single(await service.ListInstallmentsAsync(Company, "501", null));
            Assert.True(stored.IsAdvanced);
            Assert.Equal(9201, stored.SourceDocId);
            Assert.Equal("SAL-9201", stored.SourceDocNo);
            Assert.Equal(0m, stored.DownPaymentRemaining);

            // One active plan per source invoice.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInstallmentAsync(Company, new InstallmentPlan
                {
                    Mode = InstallmentModes.Advanced,
                    SourceDocTable = "SALES",
                    SourceDocId = 9201,
                    PartyCode = "501",
                    TotalAmount = 100m,
                    InstallmentCount = 1,
                    StartDate = new DateOnly(2026, 3, 1)
                }, "tester"));

            // Advanced rows never settle by a tracking mark.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CollectInstallmentAsync(Company, schedule[0].Id, 250m,
                    new DateOnly(2026, 3, 1), "", "tester"));
            Assert.Equal(0m, (await service.ListScheduleAsync(Company, planId))[0].PaidAmount);

            // Draft and fully paid invoices refuse an advanced plan.
            await SeedSalesInvoiceAsync(connectionString, 9202, "SAL-9202", 500m, status: "Draft");
            await SeedSalesInvoiceAsync(connectionString, 9203, "SAL-9203", 500m, paid: 500m);
            foreach (var docId in new[] { 9202L, 9203L })
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreateInstallmentAsync(Company, new InstallmentPlan
                    {
                        Mode = InstallmentModes.Advanced,
                        SourceDocTable = "SALES",
                        SourceDocId = docId,
                        PartyCode = "501",
                        TotalAmount = 500m,
                        InstallmentCount = 2,
                        StartDate = new DateOnly(2026, 3, 1)
                    }, "tester"));
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installment_Advanced_VoucherCycle_PartialExternalAndReversalRelease()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            await SeedSalesInvoiceAsync(connectionString, 9211, "SAL-9211", 1000m);
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                Mode = InstallmentModes.Advanced,
                SourceDocTable = "SALES",
                SourceDocId = 9211,
                PartyCode = "501",
                TotalAmount = 1000m,
                DownPayment = 0m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);

            // From the installment row: receipt voucher prefilled in
            // the UI; here the same party link posts a PARTIAL 200 of
            // the 500 row and reflects atomically.
            var voucherId = await PostPartyVoucherAsync(connectionString, "RCV", 200m,
                new DateOnly(2026, 3, 1), "C", 501, "501",
                "SALES", "SAL", 9211, "SAL-9211", planId, schedule[0].Id);
            var rows = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(200m, rows[0].PaidAmount);
            Assert.Equal(ScheduleStatuses.Partial, rows[0].Status);
            Assert.Equal(200m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM sales_documents WHERE doc_id = 9211"));
            Assert.Equal(200m, await ScalarAsync(connectionString,
                $"SELECT COALESCE(SUM(credit),0) FROM party_ledger WHERE company_id = '{Company}' AND doc_kind = 'RCV'"));
            var collections = await service.ListInstallmentCollectionsAsync(Company, planId);
            var reflected = Assert.Single(collections);
            Assert.Equal(InstallmentCollectionKinds.AdvancedVoucher, reflected.CollectionKind);
            Assert.Equal(200m, reflected.NetAmount);
            Assert.NotNull(reflected.PaymentAllocationId);

            // Direct reversal of a voucher reflection is refused:
            // the origin voucher owns the money.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReverseInstallmentCollectionAsync(Company, reflected.Id,
                    new DateOnly(2026, 3, 2), "wrong window", "tester"));

            // External receipt (no installment context) allocated to
            // the invoice in reconciliation reflects oldest-first:
            // finishes row 1 (300) and pays row 2 (500).
            await PostPartyVoucherAsync(connectionString, "RCV", 800m,
                new DateOnly(2026, 3, 5), "C", 501, "501");
            var paymentLedgerId = (long)await ScalarAsync(connectionString,
                $"SELECT MAX(ledger_id) FROM party_ledger WHERE company_id = '{Company}' AND doc_kind = 'RCV'");
            var reconciliation = new ReconciliationRepository("SQLite", connectionString);
            await reconciliation.AllocateAsync(Company, "C", paymentLedgerId,
                "SALES", 9211, 800m, "tester");
            rows = await service.ListScheduleAsync(Company, planId);
            Assert.All(rows, r => Assert.Equal(ScheduleStatuses.Paid, r.Status));
            Assert.Equal(InstallmentStatuses.Completed,
                Assert.Single(await service.ListInstallmentsAsync(Company, "501", null)).Status);
            Assert.Equal(1000m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM sales_documents WHERE doc_id = 9211"));
            collections = await service.ListInstallmentCollectionsAsync(Company, planId);
            Assert.Equal(1000m, collections.Where(c => c.Status == "Posted").Sum(c => c.NetAmount));
            Assert.Contains(collections,
                c => c.CollectionKind == InstallmentCollectionKinds.ExternalVoucher);

            // Reversing the first voucher from its origin releases
            // its allocation + reflection: row 1 reopens by 200, the
            // plan reopens, invoice paid drops, released subtracted.
            var store = new JournalRepository("SQLite", connectionString);
            await store.ReverseAsync(voucherId, "tester", "Receipt reversed");
            rows = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(300m, rows[0].PaidAmount);
            Assert.Equal(ScheduleStatuses.Partial, rows[0].Status);
            Assert.Equal(InstallmentStatuses.Active,
                Assert.Single(await service.ListInstallmentsAsync(Company, "501", null)).Status);
            Assert.Equal(800m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM sales_documents WHERE doc_id = 9211"));
            collections = await service.ListInstallmentCollectionsAsync(Company, planId);
            Assert.Equal(800m, collections.Where(c => c.Status == "Posted").Sum(c => c.NetAmount));
            Assert.Contains(collections, c => c.Status == "Reversed" && c.ReleasedAmount == 200m);
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installment_OneShotReceiptWithoutPlan_CreatesNoPlanOrSchedule()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Fully credit invoice paid in ONE receipt, Installments
            // button never pressed: plain settlement, no plan.
            await SeedSalesInvoiceAsync(connectionString, 9221, "SAL-9221", 700m);
            await PostPartyVoucherAsync(connectionString, "RCV", 700m,
                new DateOnly(2026, 3, 1), "C", 501, "501",
                "SALES", "SAL", 9221, "SAL-9221");
            Assert.Equal(700m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM sales_documents WHERE doc_id = 9221"));
            Assert.Empty(await service.ListInstallmentsAsync(Company, null, null));
            Assert.Equal(0m, await ScalarAsync(connectionString,
                $"SELECT COUNT(*) FROM installment_collections WHERE company_id = '{Company}'"));
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installment_Advanced_ManualDownPayment_CoveredAndUncovered()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Already-paid down payment: invoice 1000, 200 paid,
            // plan total 1000 with covered down 200, schedule 800.
            await SeedSalesInvoiceAsync(connectionString, 9231, "SAL-9231", 1000m, paid: 200m);
            var coveredPlan = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                Mode = InstallmentModes.Advanced,
                SourceDocTable = "SALES",
                SourceDocId = 9231,
                PartyCode = "501",
                TotalAmount = 1000m,
                DownPayment = 200m,
                DownPaymentCovered = true,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            Assert.Equal(800m, (await service.ListScheduleAsync(Company, coveredPlan)).Sum(r => r.Amount));

            // Uncovered down payment: remaining 1000, down 200 still
            // to collect, schedule 800; the first voucher covers the
            // down payment before the schedule rows.
            await SeedSalesInvoiceAsync(connectionString, 9232, "SAL-9232", 1000m);
            var uncoveredPlan = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                Mode = InstallmentModes.Advanced,
                SourceDocTable = "SALES",
                SourceDocId = 9232,
                PartyCode = "501",
                TotalAmount = 1000m,
                DownPayment = 200m,
                DownPaymentCovered = false,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            var stored = (await service.ListInstallmentsAsync(Company, "501", null))
                .Single(p => p.Id == uncoveredPlan);
            Assert.Equal(200m, stored.DownPaymentRemaining);
            await PostPartyVoucherAsync(connectionString, "RCV", 300m,
                new DateOnly(2026, 3, 1), "C", 501, "501",
                "SALES", "SAL", 9232, "SAL-9232");
            stored = (await service.ListInstallmentsAsync(Company, "501", null))
                .Single(p => p.Id == uncoveredPlan);
            Assert.Equal(0m, stored.DownPaymentRemaining);
            Assert.Equal(200m, stored.DownPaymentCoveredAmount);
            var rows = await service.ListScheduleAsync(Company, uncoveredPlan);
            Assert.Equal(100m, rows[0].PaidAmount);
            Assert.Equal(ScheduleStatuses.Partial, rows[0].Status);
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installment_Advanced_SupplierPurchase_UsesPaymentVoucher()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            await ExecAsync(connectionString, $"""
                INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id)
                VALUES ('{Guid.NewGuid():D}', '{Company}', 'S', '601', 'Installment supplier', 601);
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                SELECT '{Guid.NewGuid():D}', company_id, '2201', 'Payables', 'LIABILITY', 1, 1, 0
                FROM companies WHERE company_code = '{Company}';
                INSERT INTO purchase_documents
                    (doc_id, company_id, doc_kind, doc_no, doc_date, party_id,
                     party_code, currency_code, exchange_rate, grand_total,
                     paid_amount, status, is_deleted)
                VALUES (9241, '{Company}', 'PUR', 'PUR-9241', '2026-01-20', 601,
                        '601', 'KWD', 1, 600, 0, 'Posted', 0);
                """);
            // The purchase-match policy must not block this fixture:
            // disable it explicitly for the company.
            await ExecAsync(connectionString, $"""
                INSERT INTO purchase_match_policies (company_code, is_enabled, policy_version)
                VALUES ('{Company}', 0, 1)
                ON CONFLICT(company_code) DO UPDATE SET is_enabled = 0;
                """);
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                Mode = InstallmentModes.Advanced,
                SourceDocTable = "PURCHASE",
                SourceDocId = 9241,
                PartyCode = "601",
                TotalAmount = 600m,
                DownPayment = 0m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 3, 1)
            }, "tester");
            var schedule = await service.ListScheduleAsync(Company, planId);
            await PostPartyVoucherAsync(connectionString, "PAY", 300m,
                new DateOnly(2026, 3, 1), "S", 601, "601",
                "PURCHASE", "PUR", 9241, "PUR-9241", planId, schedule[0].Id);
            var rows = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(ScheduleStatuses.Paid, rows[0].Status);
            Assert.Equal(300m, await ScalarAsync(connectionString,
                "SELECT paid_amount FROM purchase_documents WHERE doc_id = 9241"));
            Assert.Equal(300m, await ScalarAsync(connectionString,
                $"SELECT COALESCE(SUM(debit),0) FROM party_ledger WHERE company_id = '{Company}' AND doc_kind = 'PAY'"));
        }
        finally { cleanup(); }
    }

    // ----------------------------------------------------------------- loyalty

    [Fact]
    public async Task Loyalty_EarnRedeem_AndInsufficientBalanceBlocked()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            Assert.Equal(100m, await service.EarnPointsAsync(Company, "CUST-9", 100m, "POS-1", null, "tester"));
            Assert.Equal(70m, await service.RedeemPointsAsync(Company, "CUST-9", 30m, "POS-2", null, "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RedeemPointsAsync(Company, "CUST-9", 71m, "POS-3", null, "tester"));
            // Redeeming for a party with no account is blocked too.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RedeemPointsAsync(Company, "GHOST", 1m, null, null, "tester"));

            var accounts = await service.ListLoyaltyAccountsAsync(Company);
            var account = Assert.Single(accounts);
            Assert.Equal(70m, account.PointsBalance);
            var entries = await service.ListLoyaltyEntriesAsync(Company, account.Id);
            Assert.Equal(2, entries.Count);
            Assert.Equal(70m, entries.Sum(e => e.Points));
        }
        finally
        {
            cleanup();
        }
    }

    // ---------------------------------------------------------------- delivery

    [Fact]
    public async Task Delivery_RequestFlow_AndDriverCashClose()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var id = await service.SaveDeliveryRequestAsync(Company, new DeliveryRequest
            {
                RequestDate = new DateOnly(2026, 2, 1),
                PartyCode = "501",
                Address = "Main Street 1",
                AreaCode = "NORTH",
                Amount = 250m
            }, "tester");
            var requests = await service.ListDeliveryRequestsAsync(Company);
            var request = Assert.Single(requests);
            Assert.Equal(1, request.DocNo); // auto-numbered
            Assert.Equal(DeliveryStatuses.Pending, request.Status);

            // Cannot deliver before assignment; assignment requires a driver.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Delivered, null, "tester"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Assigned, null, "tester"));
            await service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Assigned, "DRV-1", "tester");
            await service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Delivered, null, "tester");
            Assert.Equal(DeliveryStatuses.Delivered,
                (await service.ListDeliveryRequestsAsync(Company)).Single().Status);

            var settlementId = await service.CloseDriverCashAsync(
                Company, "DRV-1", new DateOnly(2026, 2, 1), 1000m, 25m, "tester");
            Assert.False(string.IsNullOrWhiteSpace(settlementId));
            var settlement = Assert.Single(await service.ListDriverSettlementsAsync(Company));
            Assert.Equal(975m, settlement.NetAmount);
            Assert.Equal("Closed", settlement.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseDriverCashAsync(Company, "DRV-1", new DateOnly(2026, 2, 1), 100m, 101m, "tester"));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Delivery_LinkPodVehicle_AndReturnedFlow()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // Driver master with a vehicle (the desk defaults from it).
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var seed = connection.CreateCommand();
                seed.CommandText = """
                    INSERT INTO drivers (id, company_id, code, name_en, vehicle_no, is_active, is_deleted, created_by)
                    VALUES ('drv-9', $company, 'DRV-9', 'Driver Nine', 'VAN-9', 1, 0, 'tester');
                    """;
                seed.Parameters.AddWithValue("$company", Company);
                await seed.ExecuteNonQueryAsync();
            }

            // Dispatch linked to a delivery note (W4): link + vehicle persist.
            var id = await service.SaveDeliveryRequestAsync(Company, new DeliveryRequest
            {
                RequestDate = new DateOnly(2026, 2, 1),
                PartyCode = "501",
                Address = "Main Street 1",
                DriverCode = "DRV-9",
                Amount = 250m,
                SalesDocId = 123,
                SalesDocKind = "DLV"
            }, "tester");
            var request = Assert.Single(await service.ListDeliveryRequestsAsync(Company));
            Assert.Equal(123, request.SalesDocId);
            Assert.Equal("DLV", request.SalesDocKind);
            Assert.Equal("VAN-9", request.VehicleNo); // defaulted from the driver card

            // Proof of delivery requires a receiver name.
            await service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Assigned, "DRV-9", "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DeliverWithProofAsync(Company, id, "  ", null, "tester"));

            var signature = new byte[] { 1, 2, 3, 4 };
            await service.DeliverWithProofAsync(Company, id, "Receiver Name", signature, "tester");
            request = Assert.Single(await service.ListDeliveryRequestsAsync(Company));
            Assert.Equal(DeliveryStatuses.Delivered, request.Status);
            Assert.Equal("Receiver Name", request.ReceivedBy);
            Assert.False(string.IsNullOrWhiteSpace(request.DeliveredAt)); // stamped automatically
            Assert.Equal(signature, request.SignatureImage);

            // Returned flow: Delivered -> Returned is allowed, Pending -> Returned is not.
            await service.SetDeliveryStatusAsync(Company, id, DeliveryStatuses.Returned, null, "tester");
            Assert.Equal(DeliveryStatuses.Returned,
                Assert.Single(await service.ListDeliveryRequestsAsync(Company)).Status);

            var otherId = await service.SaveDeliveryRequestAsync(Company, new DeliveryRequest
            {
                RequestDate = new DateOnly(2026, 2, 2),
                PartyCode = "501",
                Amount = 10m
            }, "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetDeliveryStatusAsync(Company, otherId, DeliveryStatuses.Returned, null, "tester"));
        }
        finally
        {
            cleanup();
        }
    }

    // ----------------------------------------------------------------- helpers

    private static Dictionary<string, object?> Values(params (string Key, object? Value)[] pairs)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in pairs)
            dict[key] = value;
        return dict;
    }

    private static async Task<(DefinitionService Service, string ConnectionString, Action Cleanup)> CreateAsync()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"shoutech-definitions-{Guid.NewGuid():N}.sqlite3");
        var connectionString = $"Data Source={databasePath};";
        ApplySqliteMigrations(databasePath);
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code)
                VALUES ($companyId, $companyCode, 'Definition test company', 'Definition test company', 'KWD');

                INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id)
                VALUES ($partyId, $companyCode, 'C', '501', 'Installment customer', 501);

                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                VALUES ($bankAccountId, $companyId, '132', 'Bank', 'ASSET', 1, 1, 0),
                       ($commissionAccountId, $companyId, '635', 'Card commission expense', 'EXPENSE', 1, 1, 0),
                       ($inactiveAccountId, $companyId, '998', 'Closed bank', 'ASSET', 1, 0, 0),
                       ($cashAccountId, $companyId, '131', 'Cash', 'ASSET', 1, 1, 0),
                       ($receivableAccountId, $companyId, '1201', 'Receivables', 'ASSET', 1, 1, 0);

                INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                VALUES ($companyId, 2026, '', '2026-01-01', '2026-12-31', 1, 0);
                INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                SELECT lower(hex(randomblob(4)))||'-'||lower(hex(randomblob(2)))||'-4'||substr(lower(hex(randomblob(2))),2)||'-a'||substr(lower(hex(randomblob(2))),2)||'-'||lower(hex(randomblob(6))),
                       fy.company_id, fy.fiscal_year_id, m.month_no, printf('2026-%02d', m.month_no),
                       printf('2026-%02d-01', m.month_no),
                       date(printf('2026-%02d-01', m.month_no), '+1 month', '-1 day'), 'OPEN'
                FROM fiscal_years fy
                JOIN (SELECT 1 month_no UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9 UNION ALL SELECT 10 UNION ALL SELECT 11 UNION ALL SELECT 12) m
                WHERE fy.company_id = $companyId AND fy.fiscal_year = 2026;
                """;
            seed.Parameters.AddWithValue("$companyId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$companyCode", Company);
            seed.Parameters.AddWithValue("$partyId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$bankAccountId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$commissionAccountId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$inactiveAccountId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$cashAccountId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$receivableAccountId", Guid.NewGuid().ToString("D"));
            await seed.ExecuteNonQueryAsync();
        }
        var repository = new DefinitionRepository("SQLite", connectionString);
        var service = new DefinitionService(repository, _ => true);
        Action cleanup = () =>
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                var sidecar = databasePath + suffix;
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
        };
        return (service, connectionString, cleanup);
    }

    private static void ApplySqliteMigrations(string databasePath)
    {
        TstMig.ApplySqliteMigrations(databasePath);
    }
}
