using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Phase 3 service-layer coverage: depreciation math (straight-line and
/// declining-balance, incl. pro-rated accumulated depreciation), project/task
/// validation, and reconciliation input validation. Repository fakes keep the
/// tests at the service contract, following the existing Kern.Tests patterns.
/// </summary>
public class Phase3ServiceTests
{
    // ---------------------------------------------------------------- Assets

    [Fact]
    public void StraightLine_Schedule_ReachesSalvageExactly()
    {
        var asset = new FixedAsset
        {
            Code = "A1", Name = "Truck", Cost = 10000m, SalvageValue = 1000m,
            UsefulLifeYears = 3, DepreciationMethod = DepreciationMethods.StraightLine,
            PurchaseDate = new DateOnly(2024, 1, 1)
        };

        var rows = AssetService.BuildSchedule(asset);

        Assert.Equal(3, rows.Count);
        Assert.Equal(3000m, rows[0].Depreciation);
        Assert.Equal(7000m, rows[0].BookValue);
        Assert.Equal(9000m, rows[2].Accumulated);
        Assert.Equal(1000m, rows[2].BookValue);
    }

    [Fact]
    public void DecliningBalance_Schedule_NeverDropsBelowSalvage()
    {
        var asset = new FixedAsset
        {
            Code = "A2", Name = "Machine", Cost = 10000m, SalvageValue = 500m,
            UsefulLifeYears = 5, DepreciationMethod = DepreciationMethods.DecliningBalance,
            PurchaseDate = new DateOnly(2024, 1, 1)
        };

        var rows = AssetService.BuildSchedule(asset);

        Assert.Equal(4000m, rows[0].Depreciation); // 40% double-declining on 10000
        Assert.All(rows, r => Assert.True(r.BookValue >= 500m));
        Assert.Equal(500m, rows[^1].BookValue);
        Assert.Equal(9500m, rows[^1].Accumulated);
    }

    [Fact]
    public void AccumulatedDepreciation_ProRatesByWholeMonths_AndCapsAtDepreciableBase()
    {
        var asset = new FixedAsset
        {
            Code = "A3", Name = "Laptop pool", Cost = 12000m, SalvageValue = 0m,
            UsefulLifeYears = 4, DepreciationMethod = DepreciationMethods.StraightLine,
            PurchaseDate = new DateOnly(2024, 1, 15)
        };

        Assert.Equal(0m, AssetService.AccumulatedDepreciation(asset, new DateOnly(2024, 1, 14)));
        Assert.Equal(1500m, AssetService.AccumulatedDepreciation(asset, new DateOnly(2024, 7, 15))); // 6 x 250
        Assert.Equal(3000m, AssetService.AccumulatedDepreciation(asset, new DateOnly(2025, 1, 15))); // 12 months
        Assert.Equal(12000m, AssetService.AccumulatedDepreciation(asset, new DateOnly(2030, 6, 1))); // capped
        Assert.Equal(0m, AssetService.BookValue(asset, new DateOnly(2030, 6, 1)));
    }

    [Fact]
    public void CalendarSchedule_LastFourYearsShape_AndStopsAtCost()
    {
        // Man's lower table: asset bought 2023, cost 10000, 25%
        // straight-line -> 2500 in each of 2023..2026, accumulated
        // equals cost in 2026 and depreciation stops there.
        var asset = new FixedAsset
        {
            Code = "A4", Name = "Press", Cost = 10000m, SalvageValue = 0m,
            UsefulLifeYears = 10, DepreciationRatePercent = 25m,
            DepreciationMethod = DepreciationMethods.StraightLine,
            PurchaseDate = new DateOnly(2023, 1, 1)
        };

        var rows = AssetService.BuildSchedule(asset);

        Assert.Equal(new[] { 2023, 2024, 2025, 2026 }, rows.Select(r => r.Year).ToArray());
        Assert.All(rows, r => Assert.Equal(2500m, r.Depreciation));
        Assert.Equal(10000m, rows[^1].Accumulated);
        Assert.Equal(0m, rows[^1].BookValue);
        Assert.Equal(10000m, AssetService.AccumulatedDepreciation(asset, new DateOnly(2030, 1, 1)));
    }

    [Fact]
    public void DecliningRate_AppliesToOpeningBook_AndLandsOnSalvage()
    {
        var asset = new FixedAsset
        {
            Code = "A5", Name = "Car", Cost = 10000m, SalvageValue = 0m,
            UsefulLifeYears = 4, DepreciationRatePercent = 40m,
            DepreciationMethod = DepreciationMethods.DecliningBalance,
            PurchaseDate = new DateOnly(2023, 1, 1)
        };

        var rows = AssetService.BuildSchedule(asset);

        Assert.Equal(4000m, rows[0].Depreciation); // 40% of 10000
        Assert.Equal(2400m, rows[1].Depreciation); // 40% of 6000
        Assert.Equal(10000m, rows[^1].Accumulated);
        Assert.Equal(0m, rows[^1].BookValue);
    }

    [Fact]
    public async Task AssetService_Save_RejectsInvalidRegisterData()
    {
        var service = new AssetService(new FakeAssetRepository());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = "X", Name = "Y", Cost = 100m, SalvageValue = 150m, UsefulLifeYears = 5 }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = "X", Name = "Y", Cost = 100m, UsefulLifeYears = 0 }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = " ", Name = "Y", Cost = 100m, UsefulLifeYears = 5 }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = "X", Name = "Y", Cost = -1m, UsefulLifeYears = 5 }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = "X", Name = "Y", Cost = 100m, UsefulLifeYears = 5, DepreciationRatePercent = 0m }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset { Code = "X", Name = "Y", Cost = 100m, UsefulLifeYears = 5, DepreciationRatePercent = 101m }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new FixedAsset
            {
                Code = "X", Name = "Y", Cost = 100m, UsefulLifeYears = 5,
                AssetAccountCode = "1102", AccumulatedAccountCode = "1102", ExpenseAccountCode = "505"
            }, "u1"));
    }

    [Fact]
    public async Task AssetService_Save_PersistsValidAsset()
    {
        var repo = new FakeAssetRepository();
        var service = new AssetService(repo);
        var asset = new FixedAsset { Code = "FA-1", Name = "Forklift", Cost = 25000m, SalvageValue = 2500m, UsefulLifeYears = 8 };

        var id = await service.SaveAsync("C1", asset, "u1");

        Assert.Equal(asset.Id, id);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task AssetService_BulkDepreciation_PostsEachActiveAsset_SkipsDisposed_FiltersByClass()
    {
        var repo = new FakeAssetRepository();
        repo.Items.Add(new FixedAsset
        {
            Code = "FA-1", Name = "Truck", Class = "Vehicles", Location = "Kuwait",
            Cost = 12000m, SalvageValue = 0m, UsefulLifeYears = 4,
            PurchaseDate = new DateOnly(2024, 1, 15)
        });
        repo.Items.Add(new FixedAsset
        {
            Code = "FA-2", Name = "Press", Class = "Machines", Location = "Kuwait",
            Cost = 10000m, SalvageValue = 1000m, UsefulLifeYears = 3,
            PurchaseDate = new DateOnly(2024, 1, 1)
        });
        repo.Items.Add(new FixedAsset
        {
            Code = "FA-3", Name = "Old car", Class = "Vehicles", Location = "Ahmadi",
            Cost = 8000m, SalvageValue = 0m, UsefulLifeYears = 4,
            PurchaseDate = new DateOnly(2024, 1, 1),
            Status = AssetStatuses.Disposed, DisposalDate = new DateOnly(2024, 7, 1)
        });
        var service = new AssetService(repo);

        var rows = await service.PostDepreciationBulkAsync("C1", new DateOnly(2025, 1, 15), "u1");

        Assert.Equal(2, rows.Count); // disposed FA-3 skipped
        Assert.Equal(3000m, rows[0].Accumulated); // FA-1: 12 x 250
        Assert.Equal("AST-DEP-FA-1", rows[0].JournalNo);
        Assert.Equal(3000m, rows[1].Accumulated); // FA-2: (10000-1000)/3, 12 months
        Assert.Equal(2, repo.DepreciationCalls.Count);

        var vehicles = await service.PostDepreciationBulkAsync(
            "C1", new DateOnly(2025, 1, 15), "u1", assetClass: "vehicles");
        Assert.Single(vehicles);
        Assert.Equal("FA-1", vehicles[0].Code);
    }

    [Fact]
    public async Task AssetService_DimensionSummary_GroupsClassLocationStatus_ExpectedNumbers()
    {
        var repo = new FakeAssetRepository();
        repo.Items.Add(new FixedAsset
        {
            Code = "FA-1", Name = "Truck", Class = "Vehicles", Location = "Kuwait",
            Cost = 12000m, SalvageValue = 0m, UsefulLifeYears = 4,
            PurchaseDate = new DateOnly(2024, 1, 15)
        });
        repo.Items.Add(new FixedAsset
        {
            Code = "FA-2", Name = "Van", Class = "Vehicles", Location = "Ahmadi",
            Cost = 12000m, SalvageValue = 0m, UsefulLifeYears = 4,
            PurchaseDate = new DateOnly(2024, 1, 15)
        });
        var service = new AssetService(repo);

        var rows = await service.GetDimensionSummaryAsync("C1", new DateOnly(2025, 1, 15));

        var vehicles = rows.Single(r => r.Dimension == "Class" && r.Value == "Vehicles");
        Assert.Equal(2, vehicles.Count);
        Assert.Equal(24000m, vehicles.Cost);
        Assert.Equal(6000m, vehicles.Accumulated); // 2 x 12 x 250
        Assert.Equal(18000m, vehicles.BookValue);
        Assert.Equal(9000m, rows.Single(r => r.Dimension == "Location" && r.Value == "Kuwait").BookValue);
        Assert.Equal(2, rows.Single(r => r.Dimension == "Status").Count);
    }


    // Phenix P1 (migration 224): asset class defaults, transfer log,
    // branch/cost-centre dimensional balances.
    [Fact]
    public async Task AssetClass_ApplyDefaults_TransferLog_BranchCostCenterDimensions()
    {
        var cls = new AssetClass
        {
            Code = "VEH", NameEn = "Vehicles", DepreciationMethod = "DecliningBalance",
            UsefulLifeYears = 5, SalvagePct = 10m,
            AssetAccountCode = "1501", AccumulatedAccountCode = "1502",
            ExpenseAccountCode = "6101"
        };
        var asset = new FixedAsset { Code = "FA-9", Name = "Truck", Cost = 20000m };
        cls.ApplyDefaults(asset);
        Assert.Equal(cls.Id, asset.AssetClassId);
        Assert.Equal("VEH", asset.Class);
        Assert.Equal("DecliningBalance", asset.DepreciationMethod);
        Assert.Equal(5, asset.UsefulLifeYears);
        Assert.Equal(2000m, asset.SalvageValue); // 10% of 20000
        Assert.Equal("1501", asset.AssetAccountCode);
        // Typed account is never overwritten by class defaults.
        asset.AssetAccountCode = "1599";
        cls.ApplyDefaults(asset);
        Assert.Equal("1599", asset.AssetAccountCode);

        var repo = new FakeAssetRepository();
        asset.Location = "Kuwait";
        asset.BranchCode = "BR1";
        asset.CostCenterCode = "CC1";
        repo.Items.Add(asset);
        var service = new AssetService(repo);
        await service.SaveAssetClassAsync("C1", cls, "u1");
        Assert.Single(await service.GetAssetClassesAsync("C1"));

        var transfer = await service.TransferAsync("C1", asset.Id,
            "Ahmadi", "BR2", "CC2", "Ali", new DateOnly(2026, 1, 10), "move", "u1");
        Assert.Equal("Kuwait", transfer.FromLocation);
        Assert.Equal("Ahmadi", transfer.ToLocation);
        Assert.Equal("BR1", transfer.FromBranchCode);
        Assert.Equal("BR2", asset.BranchCode);
        Assert.Equal("CC2", asset.CostCenterCode);
        Assert.Single(await service.GetTransfersAsync("C1", asset.Id));

        var rows = await service.GetDimensionSummaryAsync("C1", new DateOnly(2026, 1, 15));
        Assert.Equal(1, rows.Single(r => r.Dimension == "Branch" && r.Value == "BR2").Count);
        Assert.Equal(1, rows.Single(r => r.Dimension == "CostCenter" && r.Value == "CC2").Count);
        Assert.Equal(1, rows.Single(r => r.Dimension == "Custodian" && r.Value == "Ali").Count);
    }

    // -------------------------------------------------------------- Projects

    [Fact]
    public async Task ProjectService_Save_RejectsInvalidProjects()
    {
        var service = new ProjectService(new FakeProjectRepository());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new Project { Code = "P1", Name = "X", Budget = -5m }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new Project { Code = "P1", Name = "X", StartDate = new DateOnly(2026, 5, 1), EndDate = new DateOnly(2026, 4, 1) }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new Project { Code = "P1", Name = "X", Status = "Bogus" }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveAsync("C1", new Project { Code = "", Name = "X" }, "u1"));
    }

    [Fact]
    public async Task ProjectService_SaveAndTask_RoundTrip()
    {
        var repo = new FakeProjectRepository();
        var service = new ProjectService(repo);
        var project = new Project
        {
            Code = "PRJ-1", Name = "Warehouse fit-out", Budget = 50000m,
            StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2026, 6, 30),
            Status = ProjectStatuses.Active
        };

        var id = await service.SaveAsync("C1", project, "u1");
        var taskId = await service.SaveTaskAsync("C1", new ProjectTask { ProjectId = id, Name = "Survey", Status = ProjectTaskStatuses.ToDo }, "u1");

        Assert.Single(repo.Items);
        Assert.Equal(taskId, repo.Tasks.Single().Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveTaskAsync("C1", new ProjectTask { ProjectId = id, Name = " ", Status = ProjectTaskStatuses.ToDo }, "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveTaskAsync("C1", new ProjectTask { ProjectId = id, Name = "Ok", Status = "Nope" }, "u1"));
    }

    // -------------------------------------------------------- Reconciliation

    [Fact]
    public async Task ReconciliationService_Allocate_ValidatesInputsBeforeRepository()
    {
        var repo = new FakeReconciliationRepository();
        var service = new ReconciliationService(repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateAsync("C1", "C", 10, "SALES", 20, 0m, "u1"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AllocateAsync("C1", "X", 10, "SALES", 20, 5m, "u1"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AllocateAsync("C1", "C", 10, "LEDGER", 20, 5m, "u1"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AllocateAsync("C1", "C", 0, "SALES", 20, 5m, "u1"));
        Assert.Null(repo.LastCall);
    }

    [Fact]
    public async Task ReconciliationService_Allocate_PassesThroughToRepository()
    {
        var repo = new FakeReconciliationRepository();
        var service = new ReconciliationService(repo);

        var id = await service.AllocateAsync("C1", "S", 42, "PURCHASE", 77, 125.50m, "u1", "partial");

        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal((42L, "PURCHASE", 77L, 125.50m), repo.LastCall);
    }

    // ------------------------------------------------------------------ Fakes

    private sealed class FakeAssetRepository : IAssetRepository
    {
        public List<FixedAsset> Items { get; } = new();
        public Task<IReadOnlyList<FixedAsset>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FixedAsset>>(Items);
        public Task<IReadOnlyList<FixedAssetScheduleRow>> GetSchedulesAsync(string companyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FixedAssetScheduleRow>>(
                Items.SelectMany(a => AssetDepreciation.BuildCalendarSchedule(a)).ToList());
        public Task SaveAsync(string companyId, FixedAsset asset, string userId, CancellationToken cancellationToken = default)
        {
            Items.RemoveAll(a => a.Id == asset.Id);
            Items.Add(asset);
            return Task.CompletedTask;
        }
        public Task SoftDeleteAsync(string companyId, Guid assetId, string userId, CancellationToken cancellationToken = default)
        {
            Items.RemoveAll(a => a.Id == assetId);
            return Task.CompletedTask;
        }
        public List<(Guid AssetId, decimal Accumulated)> DepreciationCalls { get; } = new();
        public Task<string?> PostDepreciationAsync(string companyId, Guid assetId, decimal accumulatedDepreciation, DateOnly asOf, string userId, CancellationToken cancellationToken = default)
        {
            DepreciationCalls.Add((assetId, accumulatedDepreciation));
            var code = Items.FirstOrDefault(a => a.Id == assetId)?.Code ?? "?";
            return Task.FromResult<string?>($"AST-DEP-{code}");
        }
        public Task<string> ReverseDepreciationAsync(string companyId, Guid assetId, Guid? journalEntryId, string reason, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
        public Task<string> PostAcquisitionAsync(string companyId, Guid assetId, string counterpartAccountCode, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
        public Task<string> ReverseAcquisitionAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
        public Task<string> DisposeAsync(string companyId, Guid assetId, DateOnly disposalDate, decimal proceeds, string proceedsAccountCode, decimal accumulatedDepreciation, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
        public Task<string> ReverseDisposalAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
        public List<AssetClass> Classes { get; } = new();
        public List<AssetTransfer> Transfers { get; } = new();
        public Task<IReadOnlyList<AssetClass>> GetAssetClassesAsync(string companyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AssetClass>>(Classes);
        public Task SaveAssetClassAsync(string companyId, AssetClass assetClass, string userId, CancellationToken cancellationToken = default)
        {
            Classes.RemoveAll(c => c.Id == assetClass.Id);
            Classes.Add(assetClass);
            return Task.CompletedTask;
        }
        public Task<AssetTransfer> TransferAsync(string companyId, Guid assetId, string? toLocation,
            string? toBranchCode, string? toCostCenterCode, string? toCustodian,
            DateOnly transferDate, string? notes, string userId,
            CancellationToken cancellationToken = default)
        {
            var asset = Items.First(a => a.Id == assetId);
            var transfer = new AssetTransfer(Guid.NewGuid(), assetId, transferDate,
                asset.Location, toLocation ?? asset.Location,
                asset.BranchCode, toBranchCode ?? asset.BranchCode,
                asset.CostCenterCode, toCostCenterCode ?? asset.CostCenterCode,
                asset.Custodian, toCustodian ?? asset.Custodian, notes, userId);
            asset.Location = transfer.ToLocation;
            asset.BranchCode = transfer.ToBranchCode;
            asset.CostCenterCode = transfer.ToCostCenterCode;
            asset.Custodian = transfer.ToCustodian;
            Transfers.Add(transfer);
            return Task.FromResult(transfer);
        }
        public Task<IReadOnlyList<AssetTransfer>> GetTransfersAsync(string companyId, Guid assetId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AssetTransfer>>(
                Transfers.Where(t => t.AssetId == assetId).ToList());
    }

    private sealed class FakeProjectRepository : IProjectRepository
    {
        public List<Project> Items { get; } = new();
        public List<ProjectTask> Tasks { get; } = new();
        public Task<IReadOnlyList<Project>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Project>>(Items);
        public Task SaveAsync(string companyId, Project project, string userId, CancellationToken cancellationToken = default)
        {
            Items.RemoveAll(p => p.Id == project.Id);
            Items.Add(project);
            return Task.CompletedTask;
        }
        public Task<ProjectFinancials> GetFinancialsAsync(string companyId, string projectCode, CancellationToken cancellationToken = default)
            => Task.FromResult(new ProjectFinancials(projectCode, 0m, 0m, 0m, 0m));
        public Task SoftDeleteAsync(string companyId, Guid projectId, string userId, CancellationToken cancellationToken = default)
        {
            Items.RemoveAll(p => p.Id == projectId);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<ProjectTask>> GetTasksAsync(string companyId, Guid projectId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ProjectTask>>(Tasks.Where(t => t.ProjectId == projectId).ToList());
        public Task SaveTaskAsync(string companyId, ProjectTask task, string userId, CancellationToken cancellationToken = default)
        {
            Tasks.RemoveAll(t => t.Id == task.Id);
            Tasks.Add(task);
            return Task.CompletedTask;
        }
        public Task SoftDeleteTaskAsync(string companyId, Guid taskId, string userId, CancellationToken cancellationToken = default)
        {
            Tasks.RemoveAll(t => t.Id == taskId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReconciliationRepository : IReconciliationRepository
    {
        public (long Payment, string DocTable, long Doc, decimal Amount)? LastCall { get; private set; }
        public Task<IReadOnlyList<OpenDocumentRow>> GetOpenDocumentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpenDocumentRow>>(Array.Empty<OpenDocumentRow>());
        public Task<IReadOnlyList<UnallocatedPaymentRow>> GetPaymentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UnallocatedPaymentRow>>(Array.Empty<UnallocatedPaymentRow>());
        public Task<Guid> AllocateAsync(string companyId, string partyKind, long paymentLedgerId, string docTable, long docId, decimal amount, string userId, string? note = null, decimal discountAmount = 0m, decimal? docAmount = null, CancellationToken cancellationToken = default)
        {
            LastCall = (paymentLedgerId, docTable, docId, amount);
            return Task.FromResult(Guid.NewGuid());
        }
        public Task AllocateBatchAsync(string companyId, string partyKind, long paymentLedgerId, IReadOnlyList<(string DocTable, long DocId, decimal Amount, decimal DiscountAmount, decimal? DocAmount)> plan, string userId, string? note, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Guid> UnallocateAsync(string companyId, Guid allocationId, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<Guid> UnallocateLatestAdvanceAsync(string companyId, long paymentLedgerId, string docTable, long docId, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<Guid> RefundCustomerAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, DateOnly? refundDate = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<Guid> RefundSupplierAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, DateOnly? refundDate = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());
    }
}
