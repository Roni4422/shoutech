using System;
using System.Threading.Tasks;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests
{
    /// <summary>
    /// Service-layer permissions: ordinary HR / CRM / manufacturing CRUD
    /// (and BOM + manufacturing-operations, which had no predicate at
    /// all) must be refused at the service entry when the session
    /// predicate denies the operation — before any repository access,
    /// so these use inert repositories. AppHost wires Permissions.Has
    /// into every one of these services.
    /// </summary>
    public class ServicePermissionTests
    {
        private const string Cs = "Data Source=:memory:;";
        private const string Company = "PERM-CO";
        private const string Actor = "perm-test";

        private static async Task AssertDenied(Func<Task> action, string permission)
        {
            var error = await Assert.ThrowsAsync<AppError>(action);
            Assert.Equal(ErrorCodes.PermissionDenied, error.Code);
            Assert.Contains(permission, error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Hr_OrdinaryCrud_DeniedWithoutEditPermissions()
        {
            var hr = new HrService(new HrRepository("SQLite", Cs), _ => false);
            await AssertDenied(() => hr.SaveDepartmentAsync(Company, new HrDepartment(), Actor), "HR.ORG.EDIT");
            await AssertDenied(() => hr.DeleteDepartmentAsync(Company, Guid.NewGuid(), Actor), "HR.ORG.EDIT");
            await AssertDenied(() => hr.SaveEmployeeAsync(Company, new HrEmployee(), Actor), "HR.EMPLOYEE.EDIT");
            await AssertDenied(() => hr.DeleteEmployeeAsync(Company, Guid.NewGuid(), Actor), "HR.EMPLOYEE.EDIT");
            await AssertDenied(() => hr.SaveAttendanceBatchAsync(Company, Array.Empty<HrAttendanceRecord>(), Actor), "HR.ATTENDANCE.EDIT");
            await AssertDenied(() => hr.SaveLeaveTypeAsync(Company, new HrLeaveType(), Actor), "HR.LEAVE.EDIT");
            await AssertDenied(() => hr.SaveLeaveApplicationAsync(Company, new HrLeaveApplication(), Actor), "HR.LEAVE.EDIT");
            await AssertDenied(() => hr.CancelLeaveAsync(Company, Guid.NewGuid(), Actor), "HR.LEAVE.EDIT");
            await AssertDenied(() => hr.SaveComponentAsync(Company, new HrSalaryComponent(), Actor), "HR.PAYROLL.EDIT");
            await AssertDenied(() => hr.SaveStructureAsync(Company, new HrSalaryStructure(), Actor), "HR.PAYROLL.EDIT");
            await AssertDenied(() => hr.GenerateRunAsync(Company, 2026, 11, Actor), "HR.PAYROLL.EDIT");
            await AssertDenied(() => hr.CreateSettlementAsync(Company, new HrFinalSettlement(), Actor), "HR.SETTLEMENT.EDIT");
            await AssertDenied(() => hr.DeleteDraftSettlementAsync(Company, Guid.NewGuid(), Actor), "HR.SETTLEMENT.EDIT");
            await AssertDenied(() => hr.SavePayrollSettingsAsync(Company, new HrPayrollSettings(), Actor), "HR.PAYROLL.EDIT");
        }

        [Fact]
        public async Task Crm_OrdinaryCrud_DeniedWithoutEditPermissions()
        {
            var crm = new CrmService(new CrmRepository("SQLite", Cs), _ => false);
            await AssertDenied(() => crm.SaveStageAsync(Company, new CrmStage(), Actor), "CRM.STAGE.EDIT");
            await AssertDenied(() => crm.DeleteStageAsync(Company, Guid.NewGuid(), Actor), "CRM.STAGE.EDIT");
            await AssertDenied(() => crm.SaveCampaignAsync(Company, new CrmCampaign(), Actor), "CRM.CAMPAIGN.EDIT");
            await AssertDenied(() => crm.SaveLeadAsync(Company, new CrmLead(), Actor), "CRM.LEAD.EDIT");
            await AssertDenied(() => crm.DeleteLeadAsync(Company, Guid.NewGuid(), Actor), "CRM.LEAD.EDIT");
            await AssertDenied(() => crm.SaveOpportunityAsync(Company, new CrmOpportunity(), Actor), "CRM.OPP.EDIT");
            await AssertDenied(() => crm.DeleteOpportunityAsync(Company, Guid.NewGuid(), Actor), "CRM.OPP.EDIT");
            await AssertDenied(() => crm.MoveStageAsync(Company, Guid.NewGuid(), Guid.NewGuid(), null, null, null, Actor), "CRM.OPP.EDIT");
            await AssertDenied(() => crm.SaveActivityAsync(Company, new CrmActivity(), Actor), "CRM.ACTIVITY.EDIT");
            await AssertDenied(() => crm.CompleteActivityAsync(Company, Guid.NewGuid(), null, Actor), "CRM.ACTIVITY.EDIT");
            await AssertDenied(() => crm.SaveServiceRequestAsync(Company, new CrmServiceRequest(), Actor), "CRM.SERVICE.EDIT");
            await AssertDenied(() => crm.DeleteServiceRequestAsync(Company, Guid.NewGuid(), Actor), "CRM.SERVICE.EDIT");
        }

        [Fact]
        public async Task Manufacturing_OrdinaryCrud_DeniedWithoutPermissions()
        {
            var orders = new MfgOrderService(new MfgOrderRepository("SQLite", Cs), _ => false);
            await AssertDenied(() => orders.SaveDraftAsync(Company, new MfgOrder(), Actor), "MFG.ORDER.CREATE");
            await AssertDenied(() => orders.SaveDraftAsync(Company, new MfgOrder { DocNo = 7 }, Actor), "MFG.ORDER.UPDATE");

            var boms = new BomService(new BomRepository("SQLite", Cs), _ => false);
            await AssertDenied(() => boms.SaveAsync(Company, new Bom(), Actor), "MFG.BOM.MANAGE");
            await AssertDenied(() => boms.DeleteAsync(Company, Guid.NewGuid(), Actor), "MFG.BOM.MANAGE");

            var ops = new MfgOpsService(new MfgOpsRepository("SQLite", Cs), _ => false);
            await AssertDenied(() => ops.SaveWorkCenterAsync(Company, new WorkCenter(), Actor), "MFG.WORKCENTER.MANAGE");
            await AssertDenied(() => ops.DeleteWorkCenterAsync(Company, Guid.NewGuid(), Actor), "MFG.WORKCENTER.MANAGE");
            await AssertDenied(() => ops.GenerateJobCardsAsync(Company, Guid.NewGuid(), Actor), "MFG.JOBCARD.EXECUTE");
            await AssertDenied(() => ops.StartJobCardAsync(Company, Guid.NewGuid(), Actor), "MFG.JOBCARD.EXECUTE");
            await AssertDenied(() => ops.RecordTimeAsync(Company, Guid.NewGuid(), 30m, null, null, Actor), "MFG.JOBCARD.EXECUTE");
            await AssertDenied(() => ops.CompleteJobCardAsync(Company, Guid.NewGuid(), 1m, 0m, Actor), "MFG.JOBCARD.EXECUTE");
        }

        [Fact]
        public async Task GrantedPermission_PassesGateToValidation()
        {
            // With the permission granted the gate opens and ordinary
            // validation runs (empty department code), proving the
            // denial above is the permission check, not the payload.
            var hr = new HrService(new HrRepository("SQLite", Cs), _ => true);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => hr.SaveDepartmentAsync(Company, new HrDepartment(), Actor));
        }
    }
}
