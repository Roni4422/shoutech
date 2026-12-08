// HrFormulaHarness — HR formula engine proof (owner directive
// 2026-12-02). Sections:
//   A: bounded formula evaluator — hand cases + rejections.
//   B: calculator with formula/slab lines + governed divisor.
//   C: generic bank CSV shape.
//   D: repository on a real migrated SQLite database — settings,
//   E: employee loans/advances + leave-overlap guard (stage 7),
//      slabs, invalid-formula refusal, run generation with overtime
//      attendance, posting, bank rows, draft refusal.
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

var pass = 0;
var fail = 0;
void Report(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

void RunSection(string title, Action<Check> section)
{
    try { section((n, c, d) => Report(n, c, d)); }
    catch (Exception ex) { Report($"{title} section executes headlessly", false, ex.GetType().Name + ": " + ex.Message); }
}

RunSection("A", check =>
{
    var vars = new Dictionary<string, decimal>
    {
        ["base"] = 3000m, ["gross"] = 3187.50m, ["paid_days"] = 30m,
        ["period_days"] = 30m, ["unpaid_days"] = 0m, ["absent_days"] = 0m,
        ["overtime_hours"] = 10m, ["daily_rate"] = 100m
    };
    check("A1 overtime formula = 187.50",
        PayrollFormula.Evaluate("overtime_hours * daily_rate / 8 * 1.5", vars) == 187.50m);
    check("A2 precedence + parentheses",
        PayrollFormula.Evaluate("(base + 200) * 0.1", vars) == 320m);
    check("A3 min/max/round/abs",
        PayrollFormula.Evaluate("round(max(base * 0.333, 10) + abs(-2), 2)", vars) == 1001m);
    check("A4 modulo",
        PayrollFormula.Evaluate("base % 7", vars) == 4m);
    check("A5 unknown variable rejected at validation",
        PayrollFormula.Validate("salary * 2") is not null);
    check("A6 unknown function rejected at validation",
        PayrollFormula.Validate("sqrt(base)") is not null);
    check("A7 trailing operator rejected",
        PayrollFormula.Validate("base +") is not null);
    var divZero = false;
    try { PayrollFormula.Evaluate("base / (base - base)", vars); }
    catch (PayrollFormula.FormulaException) { divZero = true; }
    check("A8 division by zero throws FormulaException", divZero);
});

RunSection("B", check =>
{
    var slab = new HrTaxSlabTable
    {
        Code = "TAX", NameEn = "Tax",
        Bands =
        {
            new HrTaxSlabBand { FromAmount = 0m, ToAmount = 1000m, RatePercent = 0m },
            new HrTaxSlabBand { FromAmount = 1000m, ToAmount = 3000m, RatePercent = 10m },
            new HrTaxSlabBand { FromAmount = 3000m, ToAmount = null, RatePercent = 20m }
        }
    };
    check("B1 slab progressive charge(4000) = 400", slab.Charge(4000m) == 400m);
    check("B2 slab charge at band edge = 0", slab.Charge(1000m) == 0m);

    // Base 3000, divisor 30, overtime 10h -> OT 187.50, gross
    // 3187.50; slab on gross: 0 + 200 + 37.50 = 237.50; net 2950.
    var result = PayrollCalculator.Calculate(3000m, new[]
    {
        new PayrollCalculator.CalcLine("OT", "Overtime", HrComponentKinds.Earning, HrCalcTypes.Formula, 0m, 0m, "501",
            "overtime_hours * daily_rate / 8 * 1.5"),
        new PayrollCalculator.CalcLine("TAX", "Tax", HrComponentKinds.Deduction, HrCalcTypes.Slab, 0m, 0m, "2211",
            null, slab)
    }, 0m, 0m, 30m, 10m);
    check("B3 formula+slab gross = 3187.50", result.GrossPay == 3187.50m, result.GrossPay.ToString());
    check("B4 slab deduction = 237.50", result.TotalDeductions == 237.50m, result.TotalDeductions.ToString());
    check("B5 net = 2950", result.NetPay == 2950m, result.NetPay.ToString());

    var feb = PayrollCalculator.Calculate(2800m, Array.Empty<PayrollCalculator.CalcLine>(), 0m, 1m, 28m, 0m);
    check("B6 CalendarDays divisor 28: one absent day = 100", feb.NetPay == 2700m, feb.NetPay.ToString());
    check("B7 default settings divisor = 30", new HrPayrollSettings().DivisorFor(2026, 2) == 30m);
    check("B8 CalendarDays Feb 2026 = 28",
        new HrPayrollSettings { DivisorMode = HrDivisorModes.CalendarDays }.DivisorFor(2026, 2) == 28m);

    var negative = false;
    try
    {
        PayrollCalculator.Calculate(1000m, new[]
        {
            new PayrollCalculator.CalcLine("NEG", "Negative", HrComponentKinds.Earning, HrCalcTypes.Formula, 0m, 0m, "501", "0 - base")
        }, 0m, 0m);
    }
    catch (PayrollFormula.FormulaException) { negative = true; }
    check("B9 negative formula amount refused", negative);
});

RunSection("C", check =>
{
    var csv = PayrollBankFile.BuildCsv(new[]
    {
        new HrBankFileRow("E001", "Ahmad, Ali", "Bank A", "123", "SA00", 2950m, "SAR", "PR-2026-02")
    });
    var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    check("C1 CSV header", lines[0] == "employee_code,employee_name,bank_name,account_no,iban,amount,currency,reference", lines[0]);
    check("C2 CSV row with quoted comma name", lines[1] == "E001,\"Ahmad, Ali\",Bank A,123,SA00,2950.00,SAR,PR-2026-02", lines[1]);
});

await RunRepositorySectionAsync();

async Task RunRepositorySectionAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "hr-formula-harness-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var dbPath = Path.Combine(root, "hr.db");
        var companyId = Guid.NewGuid();
        const string company = "HRF";
        const string actor = "harness";
        var migrated = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        Report("D1 migrations apply (incl. 148)", migrated.Success, migrated.Message ?? string.Empty);
        if (!migrated.Success) return;

        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};"))
        {
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyId:D}', '{company}', 'HRF', 'HRF', 'SAR');");
            Exec($"INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed) VALUES ('{companyId:D}', 2026, '', '2026-01-01', '2026-12-31', 1, 0);");
            long yearId;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"SELECT fiscal_year_id FROM fiscal_years WHERE company_id = '{companyId:D}' AND fiscal_year = 2026";
                yearId = Convert.ToInt64(cmd.ExecuteScalar());
            }
            for (var m = 1; m <= 12; m++)
                Exec($"INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', {yearId}, {m}, '2026-{m:D2}', '2026-{m:D2}-01', '{new DateTime(2026, m, 1).AddMonths(1).AddDays(-1):yyyy-MM-dd}', 'OPEN');");
            foreach (var (code, name, type) in new[]
            {
                ("501", "Salaries and Wages", "EXPENSE"), ("2204", "Salaries Payable", "LIABILITY"),
                ("2211", "Payroll Taxes Payable", "LIABILITY")
            })
                Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");
        }

        var repo = new HrRepository("SQLite", $"Data Source={dbPath};");

        await repo.SavePayrollSettingsAsync(company,
            new HrPayrollSettings { DivisorMode = HrDivisorModes.CalendarDays }, actor);
        var settings = await repo.GetPayrollSettingsAsync(company);
        Report("D2 settings round-trip (CalendarDays)", settings.DivisorMode == HrDivisorModes.CalendarDays);

        var slab = new HrTaxSlabTable
        {
            Code = "TAX", NameEn = "Tax",
            Bands =
            {
                new HrTaxSlabBand { FromAmount = 0m, ToAmount = 1000m, RatePercent = 0m },
                new HrTaxSlabBand { FromAmount = 1000m, ToAmount = null, RatePercent = 10m }
            }
        };
        await repo.SaveSlabTableAsync(company, slab, actor);
        var loadedSlab = (await repo.GetSlabTablesAsync(company)).Single();
        Report("D3 slab round-trip charge(3000) = 200", loadedSlab.Charge(3000m) == 200m, loadedSlab.Charge(3000m).ToString());

        string? badCode = null;
        try
        {
            await repo.SaveComponentAsync(company, new HrSalaryComponent
            {
                Code = "BAD", NameEn = "Bad", Kind = HrComponentKinds.Earning,
                DefaultCalcType = HrCalcTypes.Formula, DefaultFormula = "unknown_var * 2"
            }, actor);
        }
        catch (AppError ex) { badCode = ex.Code; }
        Report("D4 invalid formula refused with HR-1011", badCode == ErrorCodes.HrFormulaInvalid, badCode ?? "none");

        var ot = new HrSalaryComponent
        {
            Code = "OT", NameEn = "Overtime", Kind = HrComponentKinds.Earning,
            DefaultCalcType = HrCalcTypes.Formula,
            DefaultFormula = "overtime_hours * daily_rate / 8 * 1.5"
        };
        await repo.SaveComponentAsync(company, ot, actor);
        var tax = new HrSalaryComponent
        {
            Code = "TAX", NameEn = "Tax", Kind = HrComponentKinds.Deduction,
            DefaultCalcType = HrCalcTypes.Slab, DefaultSlabTableId = slab.Id
        };
        await repo.SaveComponentAsync(company, tax, actor);

        var structure = new HrSalaryStructure
        {
            Code = "STD", NameEn = "Standard",
            Lines =
            {
                new HrStructureLine { ComponentId = ot.Id, ComponentCode = "OT", Kind = HrComponentKinds.Earning, CalcType = HrCalcTypes.Formula, Formula = ot.DefaultFormula, AccountCode = "501", IsActive = true },
                new HrStructureLine { ComponentId = tax.Id, ComponentCode = "TAX", Kind = HrComponentKinds.Deduction, CalcType = HrCalcTypes.Slab, SlabTableId = slab.Id, AccountCode = "2211", IsActive = true }
            }
        };
        await repo.SaveStructureAsync(company, structure, actor);

        var employee = new HrEmployee
        {
            EmployeeCode = "E001", FirstName = "Ahmad", LastName = "Ali",
            Status = HrEmployeeStatuses.Active, SalaryMode = HrSalaryModes.Bank,
            BankName = "Bank A", BankAccountNo = "123", BankIban = "SA00",
            BaseSalary = 2800m, CurrencyCode = "SAR", HireDate = "2025-01-01"
        };
        await repo.SaveEmployeeAsync(company, employee, actor);
        await repo.SaveAssignmentAsync(company, new HrSalaryAssignment
        {
            EmployeeId = employee.Id, StructureId = structure.Id,
            BaseSalary = 2800m, CurrencyCode = "SAR", FromDate = "2025-01-01", IsActive = true
        }, actor);
        await repo.SaveAttendanceBatchAsync(company, new[]
        {
            new HrAttendanceRecord { EmployeeId = employee.Id, AttendanceDate = "2026-02-02", Status = HrAttendanceStatuses.Present, OvertimeHours = 8m }
        }, actor);

        // Feb 2026, CalendarDays divisor 28: daily rate 100.
        // OT = 8 * 100 / 8 * 1.5 = 150. Gross 2950.
        // Slab: 0 + 10% of (2950-1000) = 195. Net 2755.
        var run = await repo.GenerateRunAsync(company, 2026, 2, actor);
        var slip = run.Payslips.Single();
        Report("D5 run divisor snapshot = 28", run.PeriodDivisor == 28m, run.PeriodDivisor.ToString());
        Report("D6 slip overtime hours = 8", slip.OvertimeHours == 8m, slip.OvertimeHours.ToString());
        Report("D7 slip gross = 2950", slip.GrossPay == 2950m, slip.GrossPay.ToString());
        Report("D8 slip net = 2755", slip.NetPay == 2755m, slip.NetPay.ToString());

        string? draftCode = null;
        try { await repo.GetBankFileRowsAsync(company, run.Id); }
        catch (AppError ex) { draftCode = ex.Code; }
        Report("D9 draft run bank file refused HR-1014", draftCode == ErrorCodes.HrBankFileInvalid, draftCode ?? "none");

        await repo.PostRunAsync(company, run.Id, actor);
        var rows = await repo.GetBankFileRowsAsync(company, run.Id);
        var csv = PayrollBankFile.BuildCsv(rows);
        Report("D10 posted run bank CSV carries net 2755.00",
            csv.Contains("E001,Ahmad Ali,Bank A,123,SA00,2755.00,SAR,") && rows.Count == 1, csv.Replace("\r\n", " / "));

        // ---- E: employee loans/advances (stage 7, migration 152) ----
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};"))
        {
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            foreach (var (code, name, type) in new[] { ("1206", "Advances and Imprests", "ASSET"), ("131", "Cash", "ASSET") })
                Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");
        }
        var loan = new HrEmployeeLoan
        {
            LoanNo = "LN-1", EmployeeId = employee.Id, Kind = HrLoanKinds.Advance,
            Principal = 500m, InstallmentAmount = 200m,
            DisbursementDate = "2026-02-15", FirstRecoveryDate = "2026-03-01",
            ReceivableAccount = "1206", PaymentAccount = "131", CurrencyCode = "SAR"
        };
        var loanDoc = await repo.CreateLoanAsync(company, loan, actor);
        Report("E1 loan disbursed with journal", loanDoc.Length > 0, loanDoc);
        string? dupCode = null;
        try { await repo.CreateLoanAsync(company, new HrEmployeeLoan { LoanNo = "LN-1", EmployeeId = employee.Id, Principal = 10m, InstallmentAmount = 10m, DisbursementDate = "2026-02-16", FirstRecoveryDate = "2026-03-01" }, actor); }
        catch (AppError ex) { dupCode = ex.Code; }
        Report("E2 duplicate loan number refused HR-1015", dupCode == ErrorCodes.HrLoanInvalid, dupCode ?? "none");

        // March: base 2800, slab tax 180, loan recovery 200 -> net 2420.
        var march = await repo.GenerateRunAsync(company, 2026, 3, actor);
        var marchSlip = march.Payslips.Single();
        Report("E3 March net 2420 after loan recovery", marchSlip.NetPay == 2420m, marchSlip.NetPay.ToString());
        Report("E4 one LOAN_RECOVERY system line of 200",
            marchSlip.Lines.Count(l => l.ComponentCode == PayrollCalculator.LoanRecoveryComponentCode && l.IsSystem && l.Amount == 200m) == 1);
        var marchAgain = await repo.GenerateRunAsync(company, 2026, 3, actor);
        Report("E5 regeneration replaces draft recovery (still 200, net 2420)",
            marchAgain.Payslips.Single().NetPay == 2420m
            && marchAgain.Payslips.Single().Lines.Count(l => l.ComponentCode == PayrollCalculator.LoanRecoveryComponentCode) == 1);
        await repo.PostRunAsync(company, marchAgain.Id, actor);
        var afterMarch = (await repo.GetLoansAsync(company)).Single(l => l.LoanNo == "LN-1");
        Report("E6 posted recovery 200, outstanding 300, still Active",
            afterMarch.RecoveredAmount == 200m && afterMarch.Outstanding == 300m && afterMarch.Status == HrLoanStatuses.Active);
        await repo.ReverseRunAsync(company, marchAgain.Id, actor);
        var afterReverse = (await repo.GetLoansAsync(company)).Single(l => l.LoanNo == "LN-1");
        Report("E7 run reversal un-collects recovery (recovered 0)",
            afterReverse.RecoveredAmount == 0m && afterReverse.Status == HrLoanStatuses.Active);
        await repo.PostRunAsync(company, marchAgain.Id, actor);

        var april = await repo.GenerateRunAsync(company, 2026, 4, actor);
        await repo.PostRunAsync(company, april.Id, actor);
        var may = await repo.GenerateRunAsync(company, 2026, 5, actor);
        Report("E8 final recovery capped at outstanding 100",
            may.Payslips.Single().Lines.Single(l => l.ComponentCode == PayrollCalculator.LoanRecoveryComponentCode).Amount == 100m);
        await repo.PostRunAsync(company, may.Id, actor);
        var settled = (await repo.GetLoansAsync(company)).Single(l => l.LoanNo == "LN-1");
        Report("E9 loan Settled at principal 500",
            settled.Status == HrLoanStatuses.Settled && settled.RecoveredAmount == 500m && settled.Outstanding == 0m);
        string? cancelCode = null;
        try { await repo.CancelLoanAsync(company, settled.Id, actor); }
        catch (AppError ex) { cancelCode = ex.Code; }
        Report("E10 settled loan cancel refused HR-1015", cancelCode == ErrorCodes.HrLoanInvalid, cancelCode ?? "none");

        var fresh = new HrEmployeeLoan
        {
            LoanNo = "LN-2", EmployeeId = employee.Id, Principal = 100m, InstallmentAmount = 100m,
            DisbursementDate = "2026-05-20", FirstRecoveryDate = "2026-06-01"
        };
        await repo.CreateLoanAsync(company, fresh, actor);
        await repo.CancelLoanAsync(company, fresh.Id, actor);
        Report("E11 fresh loan cancels with disbursement reversal",
            (await repo.GetLoansAsync(company)).Single(l => l.LoanNo == "LN-2").Status == HrLoanStatuses.Cancelled);

        // Overlapping approved leave is refused (HR-1016).
        var unpaid = (await repo.GetLeaveTypesAsync(company)).Single(t => t.Code == "UNPAID");
        var leave1 = new HrLeaveApplication { EmployeeId = employee.Id, LeaveTypeId = unpaid.Id, FromDate = "2026-06-10", ToDate = "2026-06-11" };
        await repo.SaveLeaveApplicationAsync(company, leave1, actor);
        await repo.ApproveLeaveAsync(company, leave1.Id, allowOverride: true, actor);
        var leave2 = new HrLeaveApplication { EmployeeId = employee.Id, LeaveTypeId = unpaid.Id, FromDate = "2026-06-11", ToDate = "2026-06-12" };
        await repo.SaveLeaveApplicationAsync(company, leave2, actor);
        string? overlapCode = null;
        try { await repo.ApproveLeaveAsync(company, leave2.Id, allowOverride: true, actor); }
        catch (AppError ex) { overlapCode = ex.Code; }
        Report("E12 overlapping approved leave refused HR-1016", overlapCode == ErrorCodes.HrLeaveOverlap, overlapCode ?? "none");
    }
    catch (Exception ex)
    {
        Report("D repository section executes headlessly", false, ex.GetType().Name + ": " + ex.Message);
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(root, recursive: true); } catch { /* harness cleanup best effort */ }
    }
}

Console.WriteLine($"HrFormulaHarness: {pass} PASS / {fail} FAIL");
return fail == 0 ? 0 : 1;

delegate void Check(string name, bool condition, string detail = "");
