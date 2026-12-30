using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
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
        Assert.Equal("cls_attributes", DefSets.Get(DefSets.MaterialSpecs).Table);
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

    [Theory]
    [InlineData("DAILY", 1, 2)]
    [InlineData("WEEKLY", 7, 14)]
    [InlineData("MONTHLY", 31, 59)]
    [InlineData("YEARLY", 365, 730)]
    public void Schedule_SupportsAllFrequencies(string frequency, int secondOffset, int thirdOffset)
    {
        var start = new DateOnly(2026, 1, 1);
        var rows = DefinitionService.BuildSchedule(90m, 0m, 3, start, frequency);
        Assert.Equal(start, rows[0].DueDate);
        Assert.Equal(start.AddDays(secondOffset), rows[1].DueDate);
        if (frequency == "MONTHLY")
            Assert.Equal(new DateOnly(2026, 3, 1), rows[2].DueDate);
        else if (frequency == "YEARLY")
            Assert.Equal(new DateOnly(2028, 1, 1), rows[2].DueDate);
        else
            Assert.Equal(start.AddDays(thirdOffset), rows[2].DueDate);
        Assert.Equal(90m, rows.Sum(row => row.Amount));
    }

    [Fact]
    public void Schedule_RejectsUnknownFrequency()
    {
        Assert.Throws<InvalidOperationException>(() =>
            DefinitionService.BuildSchedule(100m, 0m, 2, new DateOnly(2026, 1, 1), "HOURLY"));
    }

    [Theory]
    [InlineData(1000, 25, 250)]
    [InlineData(1250, 12.5, 156.25)]
    [InlineData(100, 100, 100)]
    public void CollectionAmount_UsesBalancePercentage(decimal balance, decimal percent, decimal expected)
    {
        Assert.Equal(expected, DefinitionService.CalculateCollectionAmount(balance, percent));
    }

    [Fact]
    public void CollectionAmount_RejectsInvalidBalanceAndPercentage()
    {
        Assert.Throws<InvalidOperationException>(() => DefinitionService.CalculateCollectionAmount(0m, 50m));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.CalculateCollectionAmount(-10m, 50m));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.CalculateCollectionAmount(100m, 0m));
        Assert.Throws<InvalidOperationException>(() => DefinitionService.CalculateCollectionAmount(100m, 100.01m));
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
                Values(("party_code", "501"), ("cls_code", "MAT-1"), ("price", 42.5m)), "tester");
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.CustomerPrices, Company, null,
                Values(("party_code", "501"), ("cls_code", "MAT-1"), ("price", 1m)), "tester"));
            // Same material for another party is fine.
            await service.SaveAsync(DefSets.CustomerPrices, Company, null,
                Values(("party_code", "502"), ("cls_code", "MAT-1"), ("price", 43m)), "tester");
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
    public async Task MaterialSpecs_UnknownMaterial_IsRejected()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            // cls_id is a lookup column: an id that matches no
            // material of the company must be refused, not stored.
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.MaterialSpecs, Company, null,
                Values(("cls_id", 999999L), ("attr_key", "weight"), ("attr_value", "10")), "tester"));
            Assert.Empty(await service.ListAsync(DefSets.MaterialSpecs, Company));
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
                Values(("code", "VISA"), ("name_en", "Visa (company)"), ("kind", "Card"), ("commission_pct", 1.75m), ("is_pos_enabled", true)), "tester");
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
    public async Task UnitsOfMeasure_LegacyTable_RoundTrips()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            // The public API receives the company code; the repository maps
            // the legacy UOM foreign key to the canonical company_id.
            var id = await service.SaveAsync(DefSets.UnitsOfMeasure, Company, null,
                Values(("uom_code", "PCS")), "tester");
            Assert.False(string.IsNullOrWhiteSpace(id));
            var rows = await service.ListAsync(DefSets.UnitsOfMeasure, Company);
            Assert.Contains(rows, r => Convert.ToString(r.Values["uom_code"]) == "PCS");
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(
                DefSets.UnitsOfMeasure, Company, null, Values(("uom_code", "PCS")), "tester"));
        }
        finally
        {
            cleanup();
        }
    }

    // ------------------------------------------------------------ installments

    [Fact]
    public async Task Installment_RejectsManualDownPayment_AndDirectCollectionIsDisabled()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInstallmentAsync(Company, new InstallmentPlan
                {
                    PartyCode = "501",
                    DocRef = "INV-900",
                    TotalAmount = 1000m,
                    DownPayment = 100m,
                    InstallmentCount = 3,
                    StartDate = new DateOnly(2026, 2, 1)
                }, "tester"));

            Assert.Empty(await service.ListInstallmentsAsync(Company, "501", null));

            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-900",
                TotalAmount = 900m,
                DownPayment = 0m,
                InstallmentCount = 3,
                StartDate = new DateOnly(2026, 2, 1)
            }, "tester");

            var schedule = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(3, schedule.Count);
            Assert.Equal(900m, schedule.Sum(row => row.Amount));

            await Assert.ThrowsAsync<NotSupportedException>(() =>
                service.CollectInstallmentAsync(
                    Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 1), "tester"));

            var unchanged = await service.ListScheduleAsync(Company, planId);
            Assert.All(unchanged, row =>
            {
                Assert.Equal(0m, row.PaidAmount);
                Assert.Equal(ScheduleStatuses.Due, row.Status);
            });

            var stored = Assert.Single(await service.ListInstallmentsAsync(Company, "501", null));
            Assert.Equal(InstallmentStatuses.Active, stored.Status);
            Assert.Equal(0m, stored.PaidTotal);
            Assert.Equal(900m, stored.TotalAmount);
            Assert.Equal(900m, stored.Remaining);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_RepositoryRejectsManualDownPayment()
    {
        var (_, connectionString, cleanup) = await CreateAsync();
        try
        {
            var repository = new DefinitionRepository("SQLite", connectionString);
            var plan = new InstallmentPlan
            {
                Id = "PLAN-UNVERIFIED-DOWNPAYMENT",
                PartyCode = "501",
                DocRef = "INV-900",
                TotalAmount = 1000m,
                DownPayment = 100m,
                InstallmentCount = 1,
                StartDate = new DateOnly(2026, 2, 1)
            };
            var schedule = new[]
            {
                new InstallmentScheduleRow
                {
                    Id = "SCHEDULE-UNVERIFIED-DOWNPAYMENT",
                    Seq = 1,
                    DueDate = new DateOnly(2026, 2, 1),
                    Amount = 900m,
                    Status = ScheduleStatuses.Due
                }
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repository.CreateInstallmentAsync(Company, plan, schedule, "tester"));

            Assert.Empty(await repository.ListInstallmentsAsync(Company, "501", null));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_MigratedPlansDefaultToLegacyReadOnlyMode()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO installments (
                        id, company_id, party_code, doc_ref, total_amount, down_payment,
                        installment_count, start_date, status, notes, created_by
                    )
                    VALUES (
                        'LEGACY-INSTALLMENT-01', $company, 'Legacy customer', 'LEGACY-REF',
                        300, 0, 3, '2026-02-01', 'Active', 'Existing plan', 'tester'
                    );
                    """;
                command.Parameters.AddWithValue("$company", Company);
                await command.ExecuteNonQueryAsync();
            }

            var legacy = Assert.Single(await service.ListInstallmentsAsync(Company, "Legacy customer", null));
            Assert.Equal("LEGACY-INSTALLMENT-01", legacy.Id);
            Assert.Equal(InstallmentModes.LegacyUnlinked, legacy.Mode);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_IndependentModeAllowsFreeTextCustomerButLinkedModeRequiresInvoice()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "Walk-in customer",
                DocRef = "MANUAL-PLAN-01",
                TotalAmount = 100m,
                DownPayment = 0m,
                InstallmentCount = 2,
                StartDate = new DateOnly(2026, 2, 1),
                Mode = InstallmentModes.Independent
            }, "tester");

            var stored = Assert.Single(await service.ListInstallmentsAsync(Company, "Walk-in customer", null));
            Assert.Equal(planId, stored.Id);
            Assert.Equal(InstallmentModes.Independent, stored.Mode);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInstallmentAsync(Company, new InstallmentPlan
                {
                    PartyCode = "501",
                    DocRef = "INV-UNVERIFIED",
                    TotalAmount = 100m,
                    DownPayment = 0m,
                    InstallmentCount = 2,
                    StartDate = new DateOnly(2026, 2, 1),
                    Mode = InstallmentModes.InvoiceLinked,
                    SourceDocTable = "SALES",
                    SourceDocId = 999999
                }, "tester"));

            Assert.Empty(await service.ListInstallmentsAsync(Company, "501", null));
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_IndependentManualPaymentsArePartialAndDoNotPostAccounting()
    {
        var (service, connectionString, cleanup) = await CreateAsync();
        try
        {
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "Manual customer",
                DocRef = "MANUAL-PARTIAL-01",
                TotalAmount = 900m,
                DownPayment = 0m,
                InstallmentCount = 3,
                StartDate = new DateOnly(2026, 2, 1),
                Mode = InstallmentModes.Independent
            }, "tester");
            var initial = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(3, initial.Count);
            Assert.All(initial, row => Assert.Equal(0m, row.PaidAmount));

            long journalsBefore;
            long partyLedgerBefore;
            long paymentAllocationsBefore;
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var count = connection.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM journal_entries";
                journalsBefore = Convert.ToInt64(await count.ExecuteScalarAsync());
                count.CommandText = "SELECT COUNT(*) FROM party_ledger";
                partyLedgerBefore = Convert.ToInt64(await count.ExecuteScalarAsync());
                count.CommandText = "SELECT COUNT(*) FROM payment_allocations";
                paymentAllocationsBefore = Convert.ToInt64(await count.ExecuteScalarAsync());
            }

            var first = initial[0];
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordManualInstallmentPaymentAsync(
                    Company, first.Id, 10m, DateOnly.FromDateTime(DateTime.Today).AddDays(1),
                    "FUTURE-001", "Future date must be rejected", "tester"));
            await service.RecordManualInstallmentPaymentAsync(
                Company, first.Id, 100m, new DateOnly(2026, 2, 3), "REF-001", "First partial", "tester");
            var afterFirst = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(100m, afterFirst[0].PaidAmount);
            Assert.Equal(200m, afterFirst[0].Remaining);
            Assert.Equal("REF-001", afterFirst[0].ManualPaymentReference);
            Assert.Equal(0m, afterFirst[1].PaidAmount);
            Assert.Equal(300m, afterFirst[1].Remaining);

            await service.RecordManualInstallmentPaymentAsync(
                Company, first.Id, 50m, new DateOnly(2026, 2, 4), "REF-002", "Second partial", "tester");
            var afterSecond = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(150m, afterSecond[0].PaidAmount);
            Assert.Equal(150m, afterSecond[0].Remaining);
            Assert.Equal(0m, afterSecond[1].PaidAmount);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordManualInstallmentPaymentAsync(
                    Company, first.Id, 151m, new DateOnly(2026, 2, 5), "REF-OVER", null, "tester"));

            await service.RecordManualInstallmentPaymentAsync(
                Company, first.Id, 150m, new DateOnly(2026, 2, 6), "REF-003", "Final part", "tester");
            var finalSchedule = await service.ListScheduleAsync(Company, planId);
            Assert.Equal(300m, finalSchedule[0].PaidAmount);
            Assert.Equal(0m, finalSchedule[0].Remaining);
            Assert.Equal(ScheduleStatuses.Paid, finalSchedule[0].Status);
            Assert.Equal(0m, finalSchedule[1].PaidAmount);
            Assert.Equal(300m, finalSchedule[1].Remaining);

            var payments = await service.ListManualInstallmentPaymentsAsync(Company, planId);
            Assert.Equal(3, payments.Count);
            Assert.Equal(new[] { 100m, 50m, 150m }, payments.Select(payment => payment.Amount).ToArray());
            Assert.Equal(new[] { "REF-001", "REF-002", "REF-003" }, payments.Select(payment => payment.ReferenceNo).ToArray());
            Assert.Equal(new[] { "First partial", "Second partial", "Final part" }, payments.Select(payment => payment.Notes).ToArray());

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var count = connection.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM journal_entries";
                Assert.Equal(journalsBefore, Convert.ToInt64(await count.ExecuteScalarAsync()));
                count.CommandText = "SELECT COUNT(*) FROM party_ledger";
                Assert.Equal(partyLedgerBefore, Convert.ToInt64(await count.ExecuteScalarAsync()));
                count.CommandText = "SELECT COUNT(*) FROM payment_allocations";
                Assert.Equal(paymentAllocationsBefore, Convert.ToInt64(await count.ExecuteScalarAsync()));
            }

            var storedPlan = Assert.Single(await service.ListInstallmentsAsync(Company, "Manual customer", null));
            Assert.Equal(InstallmentStatuses.Active, storedPlan.Status);
            Assert.Equal(300m, storedPlan.PaidTotal);
            Assert.Equal(600m, storedPlan.Remaining);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_UpcomingDueRowsIncludeOverdueTodayTomorrowAndExcludeFullyPaidRows()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var yesterday = today.AddDays(-1);
            var tomorrow = today.AddDays(1);
            var overduePlanId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-OVERDUE",
                TotalAmount = 100m,
                DownPayment = 0m,
                InstallmentCount = 1,
                StartDate = yesterday,
                Mode = InstallmentModes.Independent
            }, "tester");
            var todayPlanId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-DUE-TODAY",
                TotalAmount = 100m,
                DownPayment = 0m,
                InstallmentCount = 1,
                StartDate = today,
                Mode = InstallmentModes.Independent
            }, "tester");
            await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "501",
                DocRef = "INV-DUE-TOMORROW",
                TotalAmount = 120m,
                DownPayment = 0m,
                InstallmentCount = 1,
                StartDate = tomorrow,
                Mode = InstallmentModes.Independent
            }, "tester");

            var overdueSchedule = Assert.Single(await service.ListScheduleAsync(Company, overduePlanId));
            await service.RecordManualInstallmentPaymentAsync(
                Company, overdueSchedule.Id, 40m, today, "OVER-001", "Partial overdue payment", "tester");

            var upcoming = await service.ListUpcomingInstallmentsAsync(Company, DateOnly.MinValue, tomorrow);
            Assert.Equal(3, upcoming.Count);
            Assert.Equal("INV-OVERDUE", upcoming[0].DocRef);
            Assert.Equal(60m, upcoming[0].Remaining);
            Assert.Equal(today, upcoming[1].DueDate);
            Assert.Equal(tomorrow, upcoming[2].DueDate);

            var todaySchedule = Assert.Single(await service.ListScheduleAsync(Company, todayPlanId));
            await service.RecordManualInstallmentPaymentAsync(
                Company, todaySchedule.Id, 100m, today, "TODAY-001", "Paid today", "tester");

            var afterPosting = await service.ListUpcomingInstallmentsAsync(Company, DateOnly.MinValue, tomorrow);
            Assert.Equal(2, afterPosting.Count);
            Assert.Equal("INV-OVERDUE", afterPosting[0].DocRef);
            Assert.Equal(60m, afterPosting[0].Remaining);
            Assert.Equal("INV-DUE-TOMORROW", afterPosting[1].DocRef);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task Installment_IndependentFullPaymentCompletesPlanAndRemovesDueAlert()
    {
        var (service, _, cleanup) = await CreateAsync();
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
            {
                PartyCode = "Manual completion customer",
                DocRef = "MANUAL-COMPLETE-01",
                TotalAmount = 250m,
                DownPayment = 0m,
                InstallmentCount = 1,
                StartDate = today,
                Mode = InstallmentModes.Independent
            }, "tester");

            var schedule = Assert.Single(await service.ListScheduleAsync(Company, planId));
            await service.RecordManualInstallmentPaymentAsync(
                Company, schedule.Id, 250m, today, "FULL-001", "Paid in full", "tester");

            var plan = Assert.Single(await service.ListInstallmentsAsync(Company, "Manual completion customer", null));
            Assert.Equal(InstallmentStatuses.Completed, plan.Status);
            Assert.Equal(250m, plan.PaidTotal);
            Assert.Equal(0m, plan.Remaining);

            var upcoming = await service.ListUpcomingInstallmentsAsync(Company, today, today.AddDays(1));
            Assert.DoesNotContain(upcoming, row => row.DocRef == "MANUAL-COMPLETE-01");
            var payments = await service.ListManualInstallmentPaymentsAsync(Company, planId);
            Assert.Single(payments);
            Assert.Equal(250m, payments[0].Amount);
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
                INSERT INTO companies (company_id, company_code, company_name, company_name_en, currency_code)
                VALUES ($companyId, $companyCode, 'Definition test company', 'Definition test company', 'SAR');

                INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id)
                VALUES ($partyId, $companyCode, 'C', '501', 'Installment customer', 501);
                """;
            seed.Parameters.AddWithValue("$companyId", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$companyCode", Company);
            seed.Parameters.AddWithValue("$partyId", Guid.NewGuid().ToString("D"));
            await seed.ExecuteNonQueryAsync();
        }
        var repository = new DefinitionRepository("SQLite", connectionString);
        var service = new DefinitionService(repository);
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
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "dba", "mig")))
            root = root.Parent;

        Assert.NotNull(root);
        var migratorRoot = Path.Combine(root!.FullName, "tools", "SqlMigrator", "bin");
        var migrator = Path.Combine(migratorRoot, "Release", "net10.0", "SqlMigrator.dll");
        if (Directory.Exists(migratorRoot))
        {
            foreach (var candidate in Directory.EnumerateFiles(migratorRoot, "SqlMigrator.dll", SearchOption.AllDirectories))
            {
                if (!File.Exists(migrator) || File.GetLastWriteTimeUtc(candidate) > File.GetLastWriteTimeUtc(migrator))
                    migrator = candidate;
            }
        }
        Assert.True(File.Exists(migrator), $"SQL migrator was not built: {migrator}");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = root.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add(migrator);
        process.StartInfo.ArgumentList.Add("--provider");
        process.StartInfo.ArgumentList.Add("sqlite");
        process.StartInfo.ArgumentList.Add("--connection");
        process.StartInfo.ArgumentList.Add($"Data Source={databasePath};");

        Assert.True(process.Start(), "Could not start the DBA SQL migrator.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "DBA SQL migrations timed out.");
        var output = stdout.GetAwaiter().GetResult();
        var errors = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0,
            $"Applying SQLite DBA migrations failed (exit {process.ExitCode}).\n{output}\n{errors}");
    }
}
