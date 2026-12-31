using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// BUILD HR/Payroll (migration 065) — pins, against real migrated
/// SQLite databases:
///   * the pure PayrollCalculator: the design's worked case nets
///     exactly 1213.33, % -of-gross is order-independent, employer
///     components never touch gross/net, per-line rounding foots;
///   * the employee round-trip (full card persists + reloads
///     identically) and the lifecycle rule: a terminated employee is
///     excluded from a new payroll run;
///   * leave: allocate 30 → approve 5 → balance 25; a 26-day
///     application is refused with HR-1003 and allowed with the
///     override; approval writes Leave attendance rows;
///   * payroll posting: GL balanced with the per-component account
///     split, source-linked to the run; reversal nets GL to zero and
///     re-opens the payslips; a payment voucher through GlPosting
///     reduces the 2204 payable by the net.
/// Execution requires Windows (net8.0-windows testhost); the same
/// scenarios are verified headlessly by
/// ~/workspace/research/build-hr/hr_harness.py (see
/// docs/BUILD_HR_DESIGN.md).
/// </summary>
public class HrPayrollTests
{
    private const string Actor = "hr-test";
    private const string Company = "HR1";

    // ------------------------------------------------------------------
    // Pure calculator
    // ------------------------------------------------------------------

    [Fact]
    public void Calculator_WorkedCase_NetIs1213_33()
    {
        var result = PayrollCalculator.Calculate(1000m, new[]
        {
            new PayrollCalculator.CalcLine("HOUSING", "Housing Allowance", HrComponentKinds.Earning, HrCalcTypes.PercentOfBase, 0m, 25m, "501"),
            new PayrollCalculator.CalcLine("TRANSPORT", "Transport Allowance", HrComponentKinds.Earning, HrCalcTypes.Fixed, 100m, 0m, "501"),
            new PayrollCalculator.CalcLine("SOCIAL", "Social Insurance", HrComponentKinds.Deduction, HrCalcTypes.PercentOfBase, 0m, 7m, "2211")
        }, unpaidLeaveDays: 2m, absentDays: 0m);

        Assert.Equal(1350m, result.GrossPay);
        Assert.Equal(136.67m, result.TotalDeductions);
        Assert.Equal(1213.33m, result.NetPay);
        Assert.Equal(28m, result.PaidDays);
        var unpaid = Assert.Single(result.Lines, l => l.ComponentCode == PayrollCalculator.UnpaidLeaveComponentCode);
        Assert.True(unpaid.IsSystem);
        Assert.Equal(66.67m, unpaid.Amount);
        Assert.Equal(0m, result.EmployerCost);
    }

    [Fact]
    public void Calculator_Proration_ScalesBaseFixedAndEmployer_AbsenceStaysDaily()
    {
        var result = PayrollCalculator.Calculate(1000m, new[]
        {
            new PayrollCalculator.CalcLine("HOUSING", "Housing", HrComponentKinds.Earning, HrCalcTypes.PercentOfBase, 0m, 25m, "501"),
            new PayrollCalculator.CalcLine("TRANSPORT", "Transport", HrComponentKinds.Earning, HrCalcTypes.Fixed, 100m, 0m, "501"),
            new PayrollCalculator.CalcLine("SOCIAL_ER", "Employer Social", HrComponentKinds.Employer, HrCalcTypes.Fixed, 80m, 0m, "501")
        }, unpaidLeaveDays: 0m, absentDays: 1m, periodDivisor: 30m, overtimeHours: 0m, prorationFactor: 0.5m);
        // Base 500 + housing 125 + transport 50 = 675 gross; one absent
        // day still deducts the full daily rate 1000/30 = 33.33.
        Assert.Equal(675m, result.GrossPay);
        Assert.Equal(641.67m, result.NetPay);
        Assert.Equal(40m, result.EmployerCost);
        Assert.Equal(14m, result.PaidDays);
    }

    [Fact]
    public void Calculator_PercentOfGross_OrderIndependent_EmployerExcludedFromNet()
    {
        PayrollCalculator.CalcLine[] Lines() => new[]
        {
            new PayrollCalculator.CalcLine("BONUS_PCT", "Bonus", HrComponentKinds.Earning, HrCalcTypes.PercentOfGross, 0m, 10m, "501"),
            new PayrollCalculator.CalcLine("ALLOW", "Allowance", HrComponentKinds.Earning, HrCalcTypes.Fixed, 200m, 0m, "501"),
            new PayrollCalculator.CalcLine("TAX", "Tax", HrComponentKinds.Deduction, HrCalcTypes.PercentOfGross, 0m, 10m, "2204"),
            new PayrollCalculator.CalcLine("SOCIAL_ER", "Employer Social", HrComponentKinds.Employer, HrCalcTypes.PercentOfBase, 0m, 12m, "501")
        };
        var forward = PayrollCalculator.Calculate(1000m, Lines(), 0m, 0m);
        var reversed = PayrollCalculator.Calculate(1000m, Lines().Reverse().ToArray(), 0m, 0m);
        // Gross = 1000 + 200 + 10% x 1200 = 1320; tax = 10% x 1320 = 132; net = 1188.
        Assert.Equal(1320m, forward.GrossPay);
        Assert.Equal(132m, forward.TotalDeductions);
        Assert.Equal(1188m, forward.NetPay);
        Assert.Equal(120m, forward.EmployerCost);
        Assert.Equal(forward.GrossPay, reversed.GrossPay);
        Assert.Equal(forward.NetPay, reversed.NetPay);
    }

    [Fact]
    public void Calculator_AbsenceLine_Explicit_AndRoundingFoots()
    {
        var result = PayrollCalculator.Calculate(999m, Array.Empty<PayrollCalculator.CalcLine>(), 0m, 1m);
        var absence = Assert.Single(result.Lines, l => l.ComponentCode == PayrollCalculator.AbsenceComponentCode);
        Assert.True(absence.IsSystem);
        Assert.Equal(33.30m, absence.Amount); // 999 / 30 = 33.30 exactly
        Assert.Equal(999m - 33.30m, result.NetPay);
        Assert.Equal(result.Lines.Where(l => l.Kind == HrComponentKinds.Earning).Sum(l => l.Amount), result.GrossPay);
    }

    [Fact]
    public void Calculator_FormulaLines_HandComputed()
    {
        // Base 3000 / divisor 30 = 100 per day. Overtime 10h at 1.5x
        // the 8-hour rate: 10 * 100 / 8 * 1.5 = 187.50. Gross 3187.50.
        // Deduction formula caps 10% of gross at 250 -> 250. Net 2937.50.
        var result = PayrollCalculator.Calculate(3000m, new[]
        {
            new PayrollCalculator.CalcLine("OT", "Overtime", HrComponentKinds.Earning, HrCalcTypes.Formula, 0m, 0m, "501",
                "overtime_hours * daily_rate / 8 * 1.5"),
            new PayrollCalculator.CalcLine("FUND", "Fund", HrComponentKinds.Deduction, HrCalcTypes.Formula, 0m, 0m, "2211",
                "min(gross * 0.1, 250)")
        }, unpaidLeaveDays: 0m, absentDays: 0m, periodDivisor: 30m, overtimeHours: 10m);

        Assert.Equal(3187.50m, result.GrossPay);
        Assert.Equal(250m, result.TotalDeductions);
        Assert.Equal(2937.50m, result.NetPay);
        Assert.Equal(187.50m, Assert.Single(result.Lines, l => l.ComponentCode == "OT").Amount);
    }

    [Fact]
    public void Formula_RejectsUnknownNames_DivisionByZero_AndNegativeResults()
    {
        Assert.NotNull(PayrollFormula.Validate("salary * 2"));
        Assert.NotNull(PayrollFormula.Validate("base +"));
        Assert.Null(PayrollFormula.Validate("round(base * 0.1, 2) + abs(-5)"));
        var vars = new Dictionary<string, decimal> { ["base"] = 100m };
        Assert.Throws<PayrollFormula.FormulaException>(() => PayrollFormula.Evaluate("base / (base - base)", vars));
        Assert.Throws<PayrollFormula.FormulaException>(() => PayrollCalculator.Calculate(1000m, new[]
        {
            new PayrollCalculator.CalcLine("NEG", "Negative", HrComponentKinds.Earning, HrCalcTypes.Formula, 0m, 0m, "501", "0 - base")
        }, 0m, 0m));
    }

    [Fact]
    public void Slab_ProgressiveCharge_AndBandValidation()
    {
        var table = new HrTaxSlabTable
        {
            Code = "TAX", NameEn = "Tax",
            Bands =
            {
                new HrTaxSlabBand { FromAmount = 0m, ToAmount = 1000m, RatePercent = 0m },
                new HrTaxSlabBand { FromAmount = 1000m, ToAmount = 3000m, RatePercent = 10m },
                new HrTaxSlabBand { FromAmount = 3000m, ToAmount = null, RatePercent = 20m }
            }
        };
        Assert.Null(table.Validate());
        Assert.Equal(0m, table.Charge(1000m));
        Assert.Equal(400m, table.Charge(4000m)); // 0 + 200 + 200
        Assert.Equal(200m, table.Charge(3000m));
        table.Bands[1].FromAmount = 500m; // overlaps the first band
        Assert.NotNull(table.Validate());
    }

    [Fact]
    public void Divisor_CalendarDays_February2026_Is28()
    {
        var settings = new HrPayrollSettings { DivisorMode = HrDivisorModes.CalendarDays };
        Assert.Equal(28m, settings.DivisorFor(2026, 2));
        var result = PayrollCalculator.Calculate(2800m, Array.Empty<PayrollCalculator.CalcLine>(), 0m, 1m, 28m, 0m);
        Assert.Equal(2700m, result.NetPay); // one absent day = 2800 / 28 = 100
        Assert.Equal(30m, new HrPayrollSettings().DivisorFor(2026, 2));
    }

    [Fact]
    public void BankFile_CsvShape_AndQuoting()
    {
        var csv = PayrollBankFile.BuildCsv(new[]
        {
            new HrBankFileRow("E001", "Ahmad, Ali", "Bank A", "123", "SA00", 2937.50m, "SAR", "PR-2026-02")
        });
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("employee_code,employee_name,bank_name,account_no,iban,amount,currency,reference", lines[0]);
        Assert.Equal("E001,\"Ahmad, Ali\",Bank A,123,SA00,2937.50,SAR,PR-2026-02", lines[1]);
    }

    [Fact]
    public async Task FormulaEngine_SettingsSlabs_AndInvalidFormulaRefused()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);

        await repo.SavePayrollSettingsAsync(Company,
            new HrPayrollSettings { DivisorMode = HrDivisorModes.Custom, CustomDivisor = 26m }, Actor);
        var settings = await repo.GetPayrollSettingsAsync(Company);
        Assert.Equal(HrDivisorModes.Custom, settings.DivisorMode);
        Assert.Equal(26m, settings.DivisorFor(2026, 2));

        var badSettings = await Assert.ThrowsAsync<AppError>(() => repo.SavePayrollSettingsAsync(Company,
            new HrPayrollSettings { DivisorMode = HrDivisorModes.Custom, CustomDivisor = 0m }, Actor));
        Assert.Equal(ErrorCodes.HrPayrollSettingsInvalid, badSettings.Code);

        var table = new HrTaxSlabTable
        {
            Code = "TAX", NameEn = "Tax",
            Bands = { new HrTaxSlabBand { FromAmount = 0m, ToAmount = null, RatePercent = 5m } }
        };
        await repo.SaveSlabTableAsync(Company, table, Actor);
        var loaded = Assert.Single(await repo.GetSlabTablesAsync(Company));
        Assert.Equal(50m, loaded.Charge(1000m));

        var badFormula = await Assert.ThrowsAsync<AppError>(() => repo.SaveComponentAsync(Company, new HrSalaryComponent
        {
            Code = "BAD", NameEn = "Bad", Kind = HrComponentKinds.Earning,
            DefaultCalcType = HrCalcTypes.Formula, DefaultFormula = "unknown_var * 2"
        }, Actor));
        Assert.Equal(ErrorCodes.HrFormulaInvalid, badFormula.Code);

        var draftBank = await Assert.ThrowsAsync<AppError>(() => repo.GetBankFileRowsAsync(Company, Guid.NewGuid()));
        Assert.Equal(ErrorCodes.HrBankFileInvalid, draftBank.Code);
    }

    // ------------------------------------------------------------------
    // Repository integration
    // ------------------------------------------------------------------

    [Fact]
    public async Task Employee_RoundTrip_Identical_AndTerminatedExcludedFromRun()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var dept = new HrDepartment { Code = "OPS", NameEn = "Operations" };
        await repo.SaveDepartmentAsync(Company, dept, Actor);
        var desig = new HrDesignation { Code = "MGR", NameEn = "Manager", DepartmentId = dept.Id };
        await repo.SaveDesignationAsync(Company, desig, Actor);

        var employee = FullEmployee("E-001", dept.Id, desig.Id);
        await repo.SaveEmployeeAsync(Company, employee, Actor);
        var loaded = await repo.GetEmployeeAsync(Company, employee.Id);
        Assert.NotNull(loaded);
        Assert.Equal(employee.EmployeeCode, loaded!.EmployeeCode);
        Assert.Equal(employee.FirstName, loaded.FirstName);
        Assert.Equal(employee.MiddleName, loaded.MiddleName);
        Assert.Equal(employee.LastName, loaded.LastName);
        Assert.Equal(employee.NameAr, loaded.NameAr);
        Assert.Equal(employee.NationalId, loaded.NationalId);
        Assert.Equal(employee.SocialInsuranceNo, loaded.SocialInsuranceNo);
        Assert.Equal(employee.BankAccountNo, loaded.BankAccountNo);
        Assert.Equal(employee.DepartmentId, loaded.DepartmentId);
        Assert.Equal(employee.DesignationId, loaded.DesignationId);
        Assert.Equal(employee.HireDate, loaded.HireDate);
        Assert.Equal(employee.BaseSalary, loaded.BaseSalary);
        Assert.Equal(employee.CostCenter, loaded.CostCenter);
        Assert.Equal(employee.EmergencyContactPhone, loaded.EmergencyContactPhone);

        var second = FullEmployee("E-002", dept.Id, desig.Id);
        await repo.SaveEmployeeAsync(Company, second, Actor);
        second.Status = HrEmployeeStatuses.Terminated;
        second.TerminationDate = "2026-02-15";
        second.TerminationReason = "Resigned";
        await repo.SaveEmployeeAsync(Company, second, Actor);

        var run = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(employee.Id, slip.EmployeeId);
    }

    [Fact]
    public async Task Leave_GrantApprove_Balance25_OverBalanceRefusedWithoutOverride()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-001", null, null);
        await repo.SaveEmployeeAsync(Company, employee, Actor);
        var annual = (await repo.GetLeaveTypesAsync(Company)).Single(t => t.Code == "ANNUAL");
        await repo.AllocateLeaveAsync(Company, employee.Id, annual.Id, 2026, 30m, Actor);

        var five = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = annual.Id,
            FromDate = "2026-03-02", ToDate = "2026-03-06", Reason = "Family"
        };
        await repo.SaveLeaveApplicationAsync(Company, five, Actor);
        Assert.Equal(5m, five.TotalDays);
        await repo.ApproveLeaveAsync(Company, five.Id, allowOverride: false, Actor);

        var balance = Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026));
        Assert.Equal(25m, balance.Balance);
        var attendance = await repo.GetAttendanceAsync(Company, 2026, 3);
        Assert.Equal(5, attendance.Count(r => r.Status == HrAttendanceStatuses.Leave && r.LeaveApplicationId == five.Id));

        var big = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = annual.Id,
            FromDate = "2026-04-01", ToDate = "2026-04-26", Reason = "Long trip"
        };
        await repo.SaveLeaveApplicationAsync(Company, big, Actor);
        Assert.Equal(26m, big.TotalDays);
        var error = await Assert.ThrowsAsync<AppError>(() => repo.ApproveLeaveAsync(Company, big.Id, allowOverride: false, Actor));
        Assert.Equal(ErrorCodes.HrLeaveBalanceInsufficient, error.Code);
        await repo.ApproveLeaveAsync(Company, big.Id, allowOverride: true, Actor);
        var after = Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026));
        Assert.Equal(-1m, after.Balance);
    }

    [Fact]
    public async Task Leave_CarryForwardCapped_CrossYearSplit_CancelRestores()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-001", null, null);
        await repo.SaveEmployeeAsync(Company, employee, Actor);
        var annual = (await repo.GetLeaveTypesAsync(Company)).Single(t => t.Code == "ANNUAL");
        annual.IsCarryForward = true;
        annual.MaxCarryForward = 10m;
        await repo.SaveLeaveTypeAsync(Company, annual, Actor);

        // 2026: allocate 30, use 5 -> 25 unused; carry capped at 10,
        // so 2027 allocation 30 becomes 40. Re-allocating is idempotent.
        await repo.AllocateLeaveAsync(Company, employee.Id, annual.Id, 2026, 30m, Actor);
        var five = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = annual.Id,
            FromDate = "2026-03-02", ToDate = "2026-03-06"
        };
        await repo.SaveLeaveApplicationAsync(Company, five, Actor);
        await repo.ApproveLeaveAsync(Company, five.Id, allowOverride: false, Actor);
        await repo.AllocateLeaveAsync(Company, employee.Id, annual.Id, 2027, 30m, Actor);
        await repo.AllocateLeaveAsync(Company, employee.Id, annual.Id, 2027, 30m, Actor);
        var b2027 = Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2027));
        Assert.Equal(40m, b2027.AllocatedDays);
        Assert.Equal(40m, b2027.Balance);

        // Cross-year leave 2026-12-30..2027-01-02 = 2 days in 2026,
        // 2 in 2027; each year deducts only its own segment.
        var cross = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = annual.Id,
            FromDate = "2026-12-30", ToDate = "2027-01-02"
        };
        await repo.SaveLeaveApplicationAsync(Company, cross, Actor);
        Assert.Equal(new[] { (2026, 2m), (2027, 2m) }, cross.DaysByYear().ToArray());
        await repo.ApproveLeaveAsync(Company, cross.Id, allowOverride: false, Actor);
        Assert.Equal(23m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026)).Balance);
        Assert.Equal(38m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2027)).Balance);

        await repo.CancelLeaveAsync(Company, cross.Id, Actor);
        Assert.Equal(25m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026)).Balance);
        Assert.Equal(40m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2027)).Balance);
    }

    [Fact]
    public async Task Payroll_Posting_GlSplitExact_ReversalNetsZero_PaymentReducesPayable()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-001", null, null);
        await repo.SaveEmployeeAsync(Company, employee, Actor);

        var components = await repo.GetComponentsAsync(Company);
        Guid Comp(string code) => components.Single(c => c.Code == code).Id;
        var structure = new HrSalaryStructure
        {
            Code = "STD", NameEn = "Standard", AppliesTo = "Employee",
            Lines = new List<HrStructureLine>
            {
                new() { ComponentId = Comp("HOUSING"), CalcType = HrCalcTypes.PercentOfBase, Percent = 25m, AccountCode = "501", IsActive = true },
                new() { ComponentId = Comp("TRANSPORT"), CalcType = HrCalcTypes.Fixed, Amount = 100m, AccountCode = "501", IsActive = true },
                new() { ComponentId = Comp("SOCIAL"), CalcType = HrCalcTypes.PercentOfBase, Percent = 7m, AccountCode = "2211", IsActive = true }
            }
        };
        await repo.SaveStructureAsync(Company, structure, Actor);
        await repo.SaveAssignmentAsync(Company, new HrSalaryAssignment
        {
            EmployeeId = employee.Id, StructureId = structure.Id, BaseSalary = 1000m,
            CurrencyCode = "SAR", FromDate = "2026-01-01", IsActive = true
        }, Actor);

        var unpaidType = (await repo.GetLeaveTypesAsync(Company)).Single(t => t.Code == "UNPAID");
        var leave = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = unpaidType.Id,
            FromDate = "2026-03-10", ToDate = "2026-03-11", Reason = "Personal"
        };
        await repo.SaveLeaveApplicationAsync(Company, leave, Actor);
        await repo.ApproveLeaveAsync(Company, leave.Id, allowOverride: true, Actor);

        var run = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(1213.33m, slip.NetPay);
        Assert.Equal(run.TotalNet, run.Payslips.Sum(p => p.NetPay));
        Assert.Equal(1350m, run.TotalGross);

        var doc = await repo.PostRunAsync(Company, run.Id, Actor);
        Assert.StartsWith("JRN-", doc);
        Assert.Equal(1283.33m, GlNet(db, "PAYROLL", run.Id, "501"));   // Dr salary expense (1350 gross - 66.67 never-owed unpaid leave)
        Assert.Equal(-70m, GlNet(db, "PAYROLL", run.Id, "2211"));       // Cr social payable
        Assert.Equal(-1213.33m, GlNet(db, "PAYROLL", run.Id, "2204"));  // Cr net payable
        var posted = await repo.GetRunAsync(Company, run.Id);
        Assert.Equal(HrPayrollStatuses.Posted, posted!.Status);
        Assert.Equal(HrPayrollStatuses.Final, posted.Payslips[0].Status);

        await repo.ReverseRunAsync(Company, run.Id, Actor);
        Assert.Equal(0m, GlNet(db, "PAYROLL", run.Id, "501", includeReversed: true));
        Assert.Equal(0m, GlNet(db, "PAYROLL", run.Id, "2204", includeReversed: true));
        var reopened = await repo.GetRunAsync(Company, run.Id);
        Assert.Equal(HrPayrollStatuses.Draft, reopened!.Status);
        Assert.Equal(HrPayrollStatuses.Draft, reopened.Payslips[0].Status);

        // Re-post, then pay through the voucher path (GlPosting, the
        // engine CshWin uses): Dr 2204 / Cr 131 settles the payable.
        // Balances here are all-entries (original + reversal + repost).
        await repo.PostRunAsync(Company, run.Id, Actor);
        Assert.Equal(-1213.33m, GlNet(db, "PAYROLL", run.Id, "2204", includeReversed: true));
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            GlPosting.PostInTransaction(connection, transaction, "SQLite",
                new GlDocumentRequest(db.CompanyId, new DateOnly(2026, 4, 1),
                    "Salaries payment PR-2026-03", "PAYROLL-PAY", run.Id.ToString("D") + "-PAY", "PR-2026-03-PAY",
                    "SAR", 0m, new[]
                    {
                        new GlLineRequest("2204", 1213.33m, 0m),
                        new GlLineRequest("131", 0m, 1213.33m)
                    }), Actor);
            transaction.Commit();
        }
        Assert.Equal(0m, GlNet(db, "PAYROLL", run.Id, "2204", includeReversed: true)
            + GlNet(db, "PAYROLL-PAY", run.Id, "2204", includeReversed: true, sourceIdSuffix: "-PAY"));
    }

    [Fact]
    public async Task Loan_DisbursesRecoversSettles_AndOverlapLeaveRefused()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-001", null, null);
        await repo.SaveEmployeeAsync(Company, employee, Actor);

        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-1", EmployeeId = employee.Id, Kind = HrLoanKinds.Advance,
            Principal = 500m, InstallmentAmount = 200m,
            DisbursementDate = "2026-02-15", FirstRecoveryDate = "2026-03-01",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        await repo.CreateLoanAsync(Company, loan, Actor);
        Assert.Equal(500m, GlNet(db, "HR-LOAN", loan.Id, "1206"));
        Assert.Equal(-500m, GlNet(db, "HR-LOAN", loan.Id, "131"));

        // Base 1000, no structure: March net = 1000 - 200 recovery.
        var march = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        Assert.Equal(800m, march.Payslips.Single().NetPay);
        Assert.Single(march.Payslips.Single().Lines,
            l => l.ComponentCode == PayrollCalculator.LoanRecoveryComponentCode && l.IsSystem);
        var regenerated = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        Assert.Equal(800m, regenerated.Payslips.Single().NetPay);

        await repo.PostRunAsync(Company, regenerated.Id, Actor);
        var afterMarch = Assert.Single(await repo.GetLoansAsync(Company));
        Assert.Equal(200m, afterMarch.RecoveredAmount);
        Assert.Equal(-200m, GlNet(db, "PAYROLL", regenerated.Id, "1206"));

        await repo.ReverseRunAsync(Company, regenerated.Id, Actor);
        Assert.Equal(0m, Assert.Single(await repo.GetLoansAsync(Company)).RecoveredAmount);
        await repo.PostRunAsync(Company, regenerated.Id, Actor);

        var april = await repo.GenerateRunAsync(Company, 2026, 4, Actor);
        await repo.PostRunAsync(Company, april.Id, Actor);
        var may = await repo.GenerateRunAsync(Company, 2026, 5, Actor);
        Assert.Equal(900m, may.Payslips.Single().NetPay); // final recovery capped at 100
        await repo.PostRunAsync(Company, may.Id, Actor);
        var settled = Assert.Single(await repo.GetLoansAsync(Company));
        Assert.Equal(HrLoanStatuses.Settled, settled.Status);
        Assert.Equal(500m, settled.RecoveredAmount);
        var cancelError = await Assert.ThrowsAsync<AppError>(() => repo.CancelLoanAsync(Company, settled.Id, Actor));
        Assert.Equal(ErrorCodes.HrLoanInvalid, cancelError.Code);

        var unpaid = (await repo.GetLeaveTypesAsync(Company)).Single(t => t.Code == "UNPAID");
        var first = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = unpaid.Id,
            FromDate = "2026-06-10", ToDate = "2026-06-11"
        };
        await repo.SaveLeaveApplicationAsync(Company, first, Actor);
        await repo.ApproveLeaveAsync(Company, first.Id, allowOverride: true, Actor);
        var second = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = unpaid.Id,
            FromDate = "2026-06-11", ToDate = "2026-06-12"
        };
        await repo.SaveLeaveApplicationAsync(Company, second, Actor);
        var overlap = await Assert.ThrowsAsync<AppError>(
            () => repo.ApproveLeaveAsync(Company, second.Id, allowOverride: true, Actor));
        Assert.Equal(ErrorCodes.HrLeaveOverlap, overlap.Code);
    }


    [Fact]
    public async Task Payroll_MidPeriodHire_Prorated_PostedPeriodAttendanceFrozen_LoanCappedAtNet()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-P1", null, null);
        employee.HireDate = "2026-03-16"; // 16 of 31 March days employed
        employee.BaseSalary = 3100m;
        await repo.SaveEmployeeAsync(Company, employee, Actor);

        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-P1", EmployeeId = employee.Id, Kind = HrLoanKinds.Advance,
            Principal = 5000m, InstallmentAmount = 5000m,
            DisbursementDate = "2026-03-16", FirstRecoveryDate = "2026-03-31",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        await repo.CreateLoanAsync(Company, loan, Actor);

        // Out-of-order generation: April draft first must still commit
        // its recovery against the principal before March is generated.
        var april = await repo.GenerateRunAsync(Company, 2026, 4, Actor);
        Assert.Equal(0m, april.Payslips.Single().NetPay); // recovery capped at net, never negative

        var march = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        var slip = march.Payslips.Single();
        Assert.Equal(1600m, slip.GrossPay); // 3100 x 16/31, not a full month
        Assert.Equal(0m, slip.NetPay);      // loan recovery capped at the prorated net

        await repo.PostRunAsync(Company, march.Id, Actor);
        var frozen = await Assert.ThrowsAsync<AppError>(() => repo.SaveAttendanceBatchAsync(Company,
            new[]
            {
                new HrAttendanceRecord
                {
                    EmployeeId = employee.Id, AttendanceDate = "2026-03-20",
                    Status = HrAttendanceStatuses.Absent
                }
            }, Actor));
        Assert.Equal(ErrorCodes.HrAttendancePostedPeriod, frozen.Code);
        Assert.Empty(await repo.GetAttendanceAsync(Company, 2026, 3));

        // Reversing the run re-opens the period for attendance.
        await repo.ReverseRunAsync(Company, march.Id, Actor);
        await repo.SaveAttendanceBatchAsync(Company,
            new[]
            {
                new HrAttendanceRecord
                {
                    EmployeeId = employee.Id, AttendanceDate = "2026-03-20",
                    Status = HrAttendanceStatuses.Absent
                }
            }, Actor);
        Assert.Single(await repo.GetAttendanceAsync(Company, 2026, 3));
    }

    [Fact]
    public async Task Payroll_LoanCollectedBySettlement_PostingDraftBlockedOverRecovery()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-P2", null, null);
        employee.HireDate = "2025-01-01";
        employee.BaseSalary = 3100m;
        await repo.SaveEmployeeAsync(Company, employee, Actor);

        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-P2", EmployeeId = employee.Id, Kind = HrLoanKinds.Advance,
            Principal = 1000m, InstallmentAmount = 1000m,
            DisbursementDate = "2026-02-15", FirstRecoveryDate = "2026-03-31",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        await repo.CreateLoanAsync(Company, loan, Actor);

        // The final settlement is drafted FIRST (it collects the loan
        // in full). Settlement creation rightly refuses while a draft
        // payroll run already plans recoveries for the employee, so
        // the stale-draft race this guards is the reverse order: a
        // payroll draft generated after the settlement was drafted.
        var settlement = await repo.CreateSettlementAsync(Company, new HrFinalSettlement
        {
            EmployeeId = employee.Id, TerminationDate = "2026-03-15",
            TerminationReason = "Resigned", EosFactorPercent = 100m
        }, Actor);
        Assert.Equal(1000m, settlement.LoanDeductions);

        // March draft then plans the full 1000 recovery again.
        var march = await repo.GenerateRunAsync(Company, 2026, 3, Actor);
        Assert.Equal(2100m, march.Payslips.Single().NetPay);

        // Posting the settlement collects the loan and settles it.
        await repo.PostSettlementAsync(Company, settlement.Id, Actor);
        Assert.Equal(HrLoanStatuses.Settled, Assert.Single(await repo.GetLoansAsync(Company)).Status);

        // Posting the stale draft would recover the principal twice:
        // refused at posting, run stays unposted.
        var blocked = await Assert.ThrowsAsync<AppError>(
            () => repo.PostRunAsync(Company, march.Id, Actor));
        Assert.Equal(ErrorCodes.HrLoanOverRecovery, blocked.Code);
    }

    // ------------------------------------------------------------------
    // End-of-service / final settlement (migration 173)
    // ------------------------------------------------------------------

    [Fact]
    public void Eos_DefaultTiers_ExactYears_Factor_AndTierValidation()
    {
        // Default tiers 15d/yr first 5y then 30d/yr; wage 3000/30=100/day.
        var five = EosCalculator.Calculate(new DateOnly(2021, 1, 1), new DateOnly(2026, 1, 1),
            3000m, 30m, HrEosTier.Defaults());
        Assert.Equal(5m, five.ServiceYears);
        Assert.Equal(75m, five.EntitledDays);
        Assert.Equal(7500m, five.Amount);
        var seven = EosCalculator.Calculate(new DateOnly(2019, 1, 1), new DateOnly(2026, 1, 1),
            3000m, 30m, HrEosTier.Defaults(), factorPercent: 50m);
        Assert.Equal(135m, seven.EntitledDays); // 75 + 2*30
        Assert.Equal(6750m, seven.Amount);      // half factor
        Assert.Equal(1m, EosCalculator.ServiceYears(new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 1)));
        Assert.NotNull(HrEosTier.Validate(new List<HrEosTier>
        {
            new() { FromYears = 0m, ToYears = 5m, DaysPerYear = 15m },
            new() { FromYears = 6m, ToYears = null, DaysPerYear = 30m } // gap year 5-6
        }));
        Assert.Null(HrEosTier.Validate(HrEosTier.Defaults()));
    }

    [Fact]
    public async Task Settlement_EosLeaveUnpaidMinusLoan_PostsGl_SettlesLoan_ConsumesLeave_ReversalRestores()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);
        var employee = FullEmployee("E-001", null, null);
        employee.HireDate = "2020-01-01";
        employee.BaseSalary = 3000m;
        await repo.SaveEmployeeAsync(Company, employee, Actor);

        var annual = (await repo.GetLeaveTypesAsync(Company)).Single(t => t.Code == "ANNUAL");
        await repo.AllocateLeaveAsync(Company, employee.Id, annual.Id, 2026, 30m, Actor);
        var leave = new HrLeaveApplication
        {
            EmployeeId = employee.Id, LeaveTypeId = annual.Id,
            FromDate = "2026-02-02", ToDate = "2026-02-06"
        };
        await repo.SaveLeaveApplicationAsync(Company, leave, Actor);
        await repo.ApproveLeaveAsync(Company, leave.Id, allowOverride: false, Actor);

        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-EOS", EmployeeId = employee.Id, Kind = HrLoanKinds.Advance,
            Principal = 500m, InstallmentAmount = 500m,
            DisbursementDate = "2026-02-15", FirstRecoveryDate = "2026-04-01",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        await repo.CreateLoanAsync(Company, loan, Actor);

        // Service 2020-01-01..2026-03-15 = 6.2y -> 75 + 1.2*30 = 111 days x 100 = 11100.
        // Leave 25d x 100 = 2500; unpaid 1-15 Mar = 15d x 100 = 1500; loan -500.
        var draft = await repo.CreateSettlementAsync(Company, new HrFinalSettlement
        {
            EmployeeId = employee.Id, TerminationDate = "2026-03-15",
            TerminationReason = "End of contract", EosFactorPercent = 100m
        }, Actor);
        Assert.Equal(HrSettlementStatuses.Draft, draft.Status);
        Assert.Equal(6.2m, draft.ServiceYears);
        Assert.Equal(11100m, draft.EosAmount);
        Assert.Equal(2500m, draft.LeaveAmount);
        Assert.Equal(1500m, draft.UnpaidSalaryAmount);
        Assert.Equal(500m, draft.LoanDeductions);
        Assert.Equal(14600m, draft.NetAmount);

        var duplicate = await Assert.ThrowsAsync<AppError>(() => repo.CreateSettlementAsync(Company,
            new HrFinalSettlement { EmployeeId = employee.Id, TerminationDate = "2026-03-15" }, Actor));
        Assert.Equal(ErrorCodes.HrSettlementStateInvalid, duplicate.Code);

        var doc = await repo.PostSettlementAsync(Company, draft.Id, Actor);
        Assert.StartsWith("JRN-", doc);
        Assert.Equal(15100m, GlNet(db, "HR-EOS", draft.Id, "501"));
        Assert.Equal(-500m, GlNet(db, "HR-EOS", draft.Id, "1206"));
        Assert.Equal(-14600m, GlNet(db, "HR-EOS", draft.Id, "2204"));
        var terminated = await repo.GetEmployeeAsync(Company, employee.Id);
        Assert.Equal(HrEmployeeStatuses.Terminated, terminated!.Status);
        Assert.Equal("2026-03-15", terminated.TerminationDate);
        Assert.Equal(HrLoanStatuses.Settled, Assert.Single(await repo.GetLoansAsync(Company)).Status);
        Assert.Equal(0m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026)).Balance);
        var repost = await Assert.ThrowsAsync<AppError>(() => repo.PostSettlementAsync(Company, draft.Id, Actor));
        Assert.Equal(ErrorCodes.HrSettlementStateInvalid, repost.Code);

        await repo.ReverseSettlementAsync(Company, draft.Id, Actor);
        Assert.Equal(0m, GlNet(db, "HR-EOS", draft.Id, "501", includeReversed: true));
        Assert.Equal(0m, GlNet(db, "HR-EOS", draft.Id, "2204", includeReversed: true));
        var restored = await repo.GetEmployeeAsync(Company, employee.Id);
        Assert.Equal(HrEmployeeStatuses.Active, restored!.Status);
        var reopenedLoan = Assert.Single(await repo.GetLoansAsync(Company));
        Assert.Equal(HrLoanStatuses.Active, reopenedLoan.Status);
        Assert.Equal(500m, reopenedLoan.Outstanding);
        Assert.Equal(25m, Assert.Single(await repo.GetLeaveBalancesAsync(Company, 2026)).Balance);
        Assert.Equal(HrSettlementStatuses.Reversed,
            Assert.Single(await repo.GetSettlementsAsync(Company)).Status);

        // A corrected settlement can be created and posted after reversal.
        var corrected = await repo.CreateSettlementAsync(Company, new HrFinalSettlement
        {
            EmployeeId = employee.Id, TerminationDate = "2026-03-15", EosFactorPercent = 100m
        }, Actor);
        Assert.Equal(14600m, corrected.NetAmount);
        await repo.PostSettlementAsync(Company, corrected.Id, Actor);
        Assert.Equal(HrEmployeeStatuses.Terminated, (await repo.GetEmployeeAsync(Company, employee.Id))!.Status);
    }

    [Fact]
    public async Task Settlement_NegativeNet_DebitsPayable_AndCustomTiersPersist()
    {
        using var db = await SeededAsync();
        var repo = new HrRepository("SQLite", db.ConnectionString);

        await repo.SavePayrollSettingsAsync(Company, new HrPayrollSettings
        {
            EosTiers = new List<HrEosTier>
            {
                new() { FromYears = 0m, ToYears = 2m, DaysPerYear = 10m },
                new() { FromYears = 2m, ToYears = null, DaysPerYear = 20m }
            },
            EosWageBasis = HrEosWageBases.BaseSalary,
            EosExpenseAccount = "501", EosPayableAccount = "2204"
        }, Actor);
        var settings = await repo.GetPayrollSettingsAsync(Company);
        Assert.Equal(2, settings.EosTiers.Count);
        Assert.Equal(20m, settings.EosTiers[1].DaysPerYear);
        var badTiers = await Assert.ThrowsAsync<AppError>(() => repo.SavePayrollSettingsAsync(Company,
            new HrPayrollSettings
            {
                EosTiers = new List<HrEosTier> { new() { FromYears = 1m, ToYears = null, DaysPerYear = 10m } }
            }, Actor));
        Assert.Equal(ErrorCodes.HrPayrollSettingsInvalid, badTiers.Code);

        var employee = FullEmployee("E-009", null, null);
        employee.HireDate = "2026-02-01";
        employee.BaseSalary = 1000m;
        await repo.SaveEmployeeAsync(Company, employee, Actor);
        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-BIG", EmployeeId = employee.Id, Kind = HrLoanKinds.Loan,
            Principal = 5000m, InstallmentAmount = 500m,
            DisbursementDate = "2026-02-05", FirstRecoveryDate = "2026-03-01",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        await repo.CreateLoanAsync(Company, loan, Actor);

        var draft = await repo.CreateSettlementAsync(Company, new HrFinalSettlement
        {
            EmployeeId = employee.Id, TerminationDate = "2026-02-10"
        }, Actor);
        Assert.True(draft.NetAmount < 0, $"net was {draft.NetAmount}");
        await repo.PostSettlementAsync(Company, draft.Id, Actor);
        // Employee owes the company: payable is debited by |net|.
        Assert.Equal(-draft.NetAmount, GlNet(db, "HR-EOS", draft.Id, "2204"));
        Assert.Equal(-5000m, GlNet(db, "HR-EOS", draft.Id, "1206"));
        Assert.Equal(HrLoanStatuses.Settled, Assert.Single(await repo.GetLoansAsync(Company)).Status);
    }

    // ------------------------------------------------------------------
    // Fixtures + helpers
    // ------------------------------------------------------------------

    private static HrEmployee FullEmployee(string code, Guid? departmentId, Guid? designationId) => new()
    {
        EmployeeCode = code, FirstName = "Ahmad", MiddleName = "Khaled", LastName = "Haddad",
        NameAr = "Ahmad Haddad", Gender = "Male", DateOfBirth = "1990-05-01",
        NationalId = "NAT-123", PassportNo = "P-456", SocialInsuranceNo = "SI-789", TaxId = "T-1",
        Phone = "011", Mobile = "055", PersonalEmail = "a@home.test", WorkEmail = "a@work.test",
        AddressPresent = "Street 1", AddressPermanent = "Street 2",
        EmergencyContactName = "Sara", EmergencyContactPhone = "056",
        DepartmentId = departmentId, DesignationId = designationId, Branch = "HQ",
        CostCenter = null, HireDate = "2025-01-15", EmploymentType = HrEmploymentTypes.FullTime,
        Status = HrEmployeeStatuses.Active, SalaryMode = HrSalaryModes.Bank,
        BankName = "Test Bank", BankAccountNo = "SA00-IBAN", BaseSalary = 1000m, CurrencyCode = "SAR"
    };

    private static decimal GlNet(TestDb db, string sourceType, Guid runId, string accountCode, bool includeReversed = false, string? sourceIdSuffix = null)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.debit - l.credit), 0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.source_doc_type = $type AND e.source_doc_id = $source
              AND a.account_code = $account AND ($all = 1 OR e.status = 1);
            """;
        cmd.Parameters.AddWithValue("$type", sourceType);
        cmd.Parameters.AddWithValue("$source", runId.ToString("D") + (sourceIdSuffix ?? string.Empty));
        cmd.Parameters.AddWithValue("$account", accountCode);
        cmd.Parameters.AddWithValue("$all", includeReversed ? 1 : 0);
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "hr-build-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "hr.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var db = new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };

        void Exec(string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        Exec($"""
            INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code)
            VALUES ('{companyId:D}', '{Company}', 'HR Test Co', 'HR Test Co', 'SAR');
            """);
        Exec($"""
            INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
            VALUES ('{companyId:D}', 2026, '', '2026-01-01', '2026-12-31', 1, 0);
            """);
        long yearId;
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT fiscal_year_id FROM fiscal_years WHERE company_id = '{companyId:D}' AND fiscal_year = 2026";
            yearId = Convert.ToInt64(cmd.ExecuteScalar());
        }
        for (var m = 1; m <= 12; m++)
            Exec($"""
                INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                VALUES ('{Guid.NewGuid():D}', '{companyId:D}', {yearId}, {m}, '2026-{m:D2}', '2026-{m:D2}-01', '{new DateTime(2026, m, 1).AddMonths(1).AddDays(-1):yyyy-MM-dd}', 'OPEN');
                """);
        foreach (var (code, name, type) in new[]
        {
            ("131", "Cash", "ASSET"), ("1206", "Advances and Imprests", "ASSET"), ("501", "Salaries and Wages", "EXPENSE"),
            ("2204", "Salaries and Wages Payable", "LIABILITY"), ("2211", "Payroll Taxes Payable", "LIABILITY")
        })
            Exec($"""
                INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);
                """);
        return db;
    }
}
