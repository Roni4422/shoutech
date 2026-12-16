using System;
using System.Threading.Tasks;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Cycles verification (2026-12-16): service-layer RBAC for HR, CRM
/// and manufacturing. The windows already gate these operations; a
/// direct service caller must not bypass them. Denial throws the
/// cataloged permission error before any repository/database access,
/// so a dummy connection string is enough to prove the gate.
/// </summary>
public sealed class CycVerT
{
    private const string Dummy = "Data Source=:memory:";

    [Fact]
    public async Task HrService_SensitiveOperations_RequirePermission()
    {
        var denied = new HrService(new HrRepository("SQLite", Dummy), _ => false);
        var post = await Assert.ThrowsAsync<AppError>(
            () => denied.PostRunAsync("CO", Guid.NewGuid(), "user"));
        Assert.Equal(ErrorCodes.PermissionDenied, post.Code);
        await Assert.ThrowsAsync<AppError>(
            () => denied.ApproveLeaveAsync("CO", Guid.NewGuid(), false, "user"));
        await Assert.ThrowsAsync<AppError>(
            () => denied.PostSettlementAsync("CO", Guid.NewGuid(), "user"));
        await Assert.ThrowsAsync<AppError>(
            () => denied.BuildBankFileCsvAsync("CO", Guid.NewGuid()));

        // The override flag needs its own permission on top of approve.
        var approveOnly = new HrService(new HrRepository("SQLite", Dummy),
            permission => permission == "HR.LEAVE.APPROVE");
        var over = await Assert.ThrowsAsync<AppError>(
            () => approveOnly.ApproveLeaveAsync("CO", Guid.NewGuid(), true, "user"));
        Assert.Equal(ErrorCodes.PermissionDenied, over.Code);
    }

    [Fact]
    public async Task CrmAndMfgServices_SensitiveOperations_RequirePermission()
    {
        var crm = new CrmService(new CrmRepository("SQLite", Dummy), _ => false);
        var convert = await Assert.ThrowsAsync<AppError>(
            () => crm.ConvertLeadAsync("CO", Guid.NewGuid(), "user", "SAR"));
        Assert.Equal(ErrorCodes.PermissionDenied, convert.Code);
        await Assert.ThrowsAsync<AppError>(
            () => crm.CreateQuotationAsync("CO", Guid.NewGuid(), "user"));

        var mfg = new MfgOrderService(new MfgOrderRepository("SQLite", Dummy), _ => false);
        var post = await Assert.ThrowsAsync<AppError>(
            () => mfg.PostAsync("CO", Guid.NewGuid(), "user"));
        Assert.Equal(ErrorCodes.PermissionDenied, post.Code);
        await Assert.ThrowsAsync<AppError>(
            () => mfg.CancelAsync("CO", Guid.NewGuid(), "user"));
        await Assert.ThrowsAsync<AppError>(
            () => mfg.FinishAsync("CO", Guid.NewGuid(), 1m, Array.Empty<ShouTech.Domain.Entities.MfgReceiptLine>(), "user"));
    }
}
