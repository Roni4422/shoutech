namespace ShouTech.Domain.Entities;

/// <summary>Employee lifecycle (migration 065, design section 3.2).
/// Only Active employees enter a payroll run or the attendance grid;
/// Terminated employees keep all history and leave payroll.</summary>
public static class HrEmployeeStatuses
{
    public const string Active = "Active";
    public const string Suspended = "Suspended";
    public const string Terminated = "Terminated";
    public static readonly IReadOnlyList<string> All = new[] { Active, Suspended, Terminated };
}

/// <summary>Employment types (stored vocabulary, extensible per company).</summary>
public static class HrEmploymentTypes
{
    public const string FullTime = "Full-time";
    public const string PartTime = "Part-time";
    public const string Contract = "Contract";
    public const string Intern = "Intern";
    public const string Temporary = "Temporary";
    public static readonly IReadOnlyList<string> All = new[] { FullTime, PartTime, Contract, Intern, Temporary };
}

/// <summary>How the salary is paid (employee card, design section 3.2).</summary>
public static class HrSalaryModes
{
    public const string Bank = "Bank";
    public const string Cash = "Cash";
    public const string Cheque = "Cheque";
    public static readonly IReadOnlyList<string> All = new[] { Bank, Cash, Cheque };
}

/// <summary>Daily attendance statuses (design section 3.3).</summary>
public static class HrAttendanceStatuses
{
    public const string Present = "Present";
    public const string Absent = "Absent";
    public const string Late = "Late";
    public const string Leave = "Leave";
    public const string HalfDay = "HalfDay";
    public static readonly IReadOnlyList<string> All = new[] { Present, Absent, Late, Leave, HalfDay };

    /// <summary>One-letter bulk-grid codes (HrAttendanceWin): P/A/L/V/H.</summary>
    public static string? FromCode(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "P" => Present, "A" => Absent, "L" => Late, "V" => Leave, "H" => HalfDay,
        _ => null
    };
    public static string ToCode(string status) => status switch
    {
        Present => "P", Absent => "A", Late => "L", Leave => "V", HalfDay => "H",
        _ => string.Empty
    };
}

/// <summary>Leave application lifecycle (design section 3.4).</summary>
public static class HrLeaveStatuses
{
    public const string Open = "Open";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public static readonly IReadOnlyList<string> All = new[] { Open, Approved, Rejected, Cancelled };
}

/// <summary>Salary component kinds (design section 3.5). Employer
/// components are company cost only: they never touch gross or net.</summary>
public static class HrComponentKinds
{
    public const string Earning = "Earning";
    public const string Deduction = "Deduction";
    public const string Employer = "Employer";
    public static readonly IReadOnlyList<string> All = new[] { Earning, Deduction, Employer };
}

/// <summary>Component calculation kinds. Rates live in DATA (structure
/// lines), never in code — no country's law is hardcoded. Formula lines
/// carry a bounded expression (see PayrollFormula); Slab lines read a
/// stored progressive band table (see HrTaxSlabTable).</summary>
public static class HrCalcTypes
{
    public const string Fixed = "Fixed";
    public const string PercentOfBase = "PercentOfBase";
    public const string PercentOfGross = "PercentOfGross";
    public const string Formula = "Formula";
    public const string Slab = "Slab";
    public static readonly IReadOnlyList<string> All = new[] { Fixed, PercentOfBase, PercentOfGross, Formula, Slab };
}

/// <summary>How the payroll period divisor (daily-rate denominator) is
/// chosen per company (migration 148). Fixed30 preserves the original
/// monthly-payroll behavior; CalendarDays uses the real month length;
/// Custom uses the stored company value.</summary>
public static class HrDivisorModes
{
    public const string Fixed30 = "Fixed30";
    public const string CalendarDays = "CalendarDays";
    public const string Custom = "Custom";
    public static readonly IReadOnlyList<string> All = new[] { Fixed30, CalendarDays, Custom };
}

/// <summary>Payroll run / payslip lifecycles (design section 3.6).
/// Reversal is an event, not a status: a reversed run returns to Draft.</summary>
public static class HrPayrollStatuses
{
    public const string Draft = "Draft";
    public const string Posted = "Posted";
    public const string Final = "Final";
}

/// <summary>Canonical GL accounts for payroll defaults (every seeded
/// chart template carries both postable; see design section 5).</summary>
public static class HrGlAccounts
{
    public const string SalaryExpense = "501";
    public const string SalariesPayable = "2204";
    public const string Cash = "131";
    public const string Bank = "132";
    /// <summary>Advances and Imprests (postable in most chart
    /// templates; a loan may name another receivable account).</summary>
    public const string EmployeeAdvances = "1206";
}

/// <summary>Employee loan/advance kinds (migration 152, stage 7).
/// Both disburse to a receivable and recover through payroll; an
/// Advance is the short salary-advance form of the same document.</summary>
public static class HrLoanKinds
{
    public const string Loan = "Loan";
    public const string Advance = "Advance";
    public static readonly IReadOnlyList<string> All = new[] { Loan, Advance };
}

/// <summary>Employee loan lifecycle: Active while money is owed,
/// Settled when posted recoveries reach the principal, Cancelled
/// when the disbursement is reversed before any recovery.</summary>
public static class HrLoanStatuses
{
    public const string Active = "Active";
    public const string Settled = "Settled";
    public const string Cancelled = "Cancelled";
    public static readonly IReadOnlyList<string> All = new[] { Active, Settled, Cancelled };
}

/// <summary>One employee loan/advance (migration 152). RecoveredAmount
/// is the POSTED recovery total resolved by the repository; draft-run
/// recoveries never reduce the outstanding balance until posting.</summary>
public sealed class HrEmployeeLoan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string LoanNo { get; set; } = string.Empty;
    public Guid EmployeeId { get; set; }
    public string? EmployeeCode { get; set; }
    public string? EmployeeName { get; set; }
    public string Kind { get; set; } = HrLoanKinds.Loan;
    public decimal Principal { get; set; }
    public decimal InstallmentAmount { get; set; }
    public decimal RecoveredAmount { get; set; }
    public decimal Outstanding => Principal - RecoveredAmount;
    public string DisbursementDate { get; set; } = string.Empty;
    public string FirstRecoveryDate { get; set; } = string.Empty;
    public string ReceivableAccount { get; set; } = HrGlAccounts.EmployeeAdvances;
    public string PaymentAccount { get; set; } = HrGlAccounts.Cash;
    public string CurrencyCode { get; set; } = "";
    public string Status { get; set; } = HrLoanStatuses.Active;
    public string? JournalDocNo { get; set; }
    public string? Notes { get; set; }

    /// <summary>The recovery due in one run: the installment, capped
    /// at what is still owed, never negative (pure; stage 7).</summary>
    public static decimal RecoveryDue(decimal principal, decimal alreadyRecovered, decimal installment)
    {
        var outstanding = principal - alreadyRecovered;
        if (outstanding <= 0 || installment <= 0) return 0m;
        return PayrollCalculator.Round(Math.Min(installment, outstanding));
    }
}

/// <summary>A department (tree master, design section 3.1).</summary>
public sealed class HrDepartment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public Guid? ParentId { get; set; }
    public Guid? ManagerEmployeeId { get; set; }
    public string? CostCenter { get; set; }
    public bool IsActive { get; set; } = true;
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";
}

/// <summary>A designation / job title (design section 3.1).</summary>
public sealed class HrDesignation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public Guid? DepartmentId { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";
}

/// <summary>The employee card (design section 3.2 — the comparison's
/// CORE field set). Department/Designation/ReportsTo display names are
/// repository-resolved snapshots for grids; the ids are the truth.</summary>
public sealed class HrEmployee
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EmployeeCode { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string? MiddleName { get; set; }
    public string? LastName { get; set; }
    public string? NameAr { get; set; }
    public string? Gender { get; set; }
    public string? DateOfBirth { get; set; }
    public string? NationalId { get; set; }
    public string? PassportNo { get; set; }
    public string? SocialInsuranceNo { get; set; }
    public string? TaxId { get; set; }
    public string? Phone { get; set; }
    public string? Mobile { get; set; }
    public string? PersonalEmail { get; set; }
    public string? WorkEmail { get; set; }
    public string? AddressPresent { get; set; }
    public string? AddressPermanent { get; set; }
    public string? EmergencyContactName { get; set; }
    public string? EmergencyContactPhone { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public Guid? DesignationId { get; set; }
    public string? DesignationName { get; set; }
    public string? Branch { get; set; }
    public Guid? ReportsToId { get; set; }
    public string? ReportsToName { get; set; }
    public string? CostCenter { get; set; }
    public string HireDate { get; set; } = string.Empty;
    public string EmploymentType { get; set; } = HrEmploymentTypes.FullTime;
    public string Status { get; set; } = HrEmployeeStatuses.Active;
    public string? TerminationDate { get; set; }
    public string? TerminationReason { get; set; }
    public string SalaryMode { get; set; } = HrSalaryModes.Bank;
    public string? BankName { get; set; }
    public string? BankAccountNo { get; set; }
    public string? BankIban { get; set; }
    public decimal BaseSalary { get; set; }
    public string CurrencyCode { get; set; } = "";
    public string? UserId { get; set; }
    public string? Notes { get; set; }

    /// <summary>Full display name: first + middle + last, trimmed.</summary>
    public string FullName => string.Join(" ", new[] { FirstName, MiddleName, LastName }
        .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
    public string DisplayName => string.IsNullOrWhiteSpace(EmployeeCode) ? FullName : $"{EmployeeCode} — {FullName}";
}

/// <summary>One daily attendance record (design section 3.3).</summary>
public sealed class HrAttendanceRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public string AttendanceDate { get; set; } = string.Empty;
    public string Status { get; set; } = HrAttendanceStatuses.Present;
    public string? InTime { get; set; }
    public string? OutTime { get; set; }
    public decimal OvertimeHours { get; set; }
    public Guid? LeaveApplicationId { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Per-employee monthly attendance totals (report + payroll input).</summary>
public sealed record HrAttendanceSummaryRow(
    Guid EmployeeId, string EmployeeCode, string EmployeeName,
    int PresentDays, int AbsentDays, int LateDays, int LeaveDays,
    decimal HalfDays, decimal OvertimeHours)
{
    /// <summary>Absence weight for payroll: full absent days + half of half-days.</summary>
    public decimal AbsentWeight => AbsentDays + HalfDays * 0.5m;
}

/// <summary>A leave type master (design section 3.4).</summary>
public sealed class HrLeaveType
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public decimal AnnualDays { get; set; }
    public bool IsPaid { get; set; } = true;
    public bool IsCarryForward { get; set; }
    public decimal MaxCarryForward { get; set; }
    public bool IsActive { get; set; } = true;
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";
}

/// <summary>One employee × type × year balance row.</summary>
public sealed class HrLeaveBalance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public string? EmployeeCode { get; set; }
    public string? EmployeeName { get; set; }
    public Guid LeaveTypeId { get; set; }
    public string? LeaveTypeCode { get; set; }
    public string? LeaveTypeName { get; set; }
    public int Year { get; set; }
    public decimal AllocatedDays { get; set; }
    public decimal UsedDays { get; set; }
    public decimal Balance => AllocatedDays - UsedDays;
}

/// <summary>A leave application with its approval workflow state.</summary>
public sealed class HrLeaveApplication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public string? EmployeeCode { get; set; }
    public string? EmployeeName { get; set; }
    public Guid LeaveTypeId { get; set; }
    public string? LeaveTypeCode { get; set; }
    public string? LeaveTypeName { get; set; }
    public bool LeaveTypeIsPaid { get; set; } = true;
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    public decimal TotalDays { get; set; }
    public bool HalfDay { get; set; }
    public string? Reason { get; set; }
    public string Status { get; set; } = HrLeaveStatuses.Open;
    public string? DecidedBy { get; set; }
    public string? DecidedAt { get; set; }
    public string? DecisionNotes { get; set; }

    /// <summary>Calendar days inclusive of both ends; a single-day
    /// half-day application counts 0.5 (design section 3.4).</summary>
    public static decimal ComputeDays(string fromDate, string toDate, bool halfDay)
    {
        var from = DateOnly.Parse(fromDate, System.Globalization.CultureInfo.InvariantCulture);
        var to = DateOnly.Parse(toDate, System.Globalization.CultureInfo.InvariantCulture);
        var days = to.DayNumber - from.DayNumber + 1;
        if (days == 1 && halfDay) return 0.5m;
        return days;
    }

    /// <summary>Leave days split by calendar year, so a leave crossing
    /// 31 Dec deducts each year's balance only for that year's days
    /// (Dynamics/Frappe HR leave periods). A single-day half-day
    /// application is 0.5 in its year.</summary>
    public IReadOnlyList<(int Year, decimal Days)> DaysByYear()
    {
        var from = DateOnly.Parse(FromDate, System.Globalization.CultureInfo.InvariantCulture);
        var to = DateOnly.Parse(ToDate, System.Globalization.CultureInfo.InvariantCulture);
        if (from == to && HalfDay) return new[] { (from.Year, 0.5m) };
        var result = new List<(int, decimal)>();
        for (var day = from; day <= to;)
        {
            var yearEnd = new DateOnly(day.Year, 12, 31);
            var segmentEnd = yearEnd < to ? yearEnd : to;
            result.Add((day.Year, segmentEnd.DayNumber - day.DayNumber + 1));
            day = segmentEnd.AddDays(1);
        }
        return result;
    }
}

/// <summary>A salary component in the company catalog (design 3.5).</summary>
public sealed class HrSalaryComponent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string Kind { get; set; } = HrComponentKinds.Earning;
    public string DefaultCalcType { get; set; } = HrCalcTypes.Fixed;
    public decimal DefaultAmount { get; set; }
    public decimal DefaultPercent { get; set; }
    public string? DefaultFormula { get; set; }
    public Guid? DefaultSlabTableId { get; set; }
    public bool IsActive { get; set; } = true;
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";
}

/// <summary>One structure line: a component with this structure's
/// calculation parameters and GL account mapping.</summary>
public sealed class HrStructureLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ComponentId { get; set; }
    public string? ComponentCode { get; set; }
    public string? ComponentName { get; set; }
    public string Kind { get; set; } = HrComponentKinds.Earning;
    public int LineNo { get; set; }
    public string CalcType { get; set; } = HrCalcTypes.Fixed;
    public decimal Amount { get; set; }
    public decimal Percent { get; set; }
    public string? Formula { get; set; }
    public Guid? SlabTableId { get; set; }
    public string? SlabTableCode { get; set; }
    /// <summary>Earning/Employer: the expense (Dr) account. Deduction:
    /// the payable (Cr) account. Null = the design defaults
    /// (501 / 2204) applied by the calculator's caller.</summary>
    public string? AccountCode { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>A salary structure (design section 3.5).</summary>
public sealed class HrSalaryStructure
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string AppliesTo { get; set; } = "Employee";
    public bool IsActive { get; set; } = true;
    public List<HrStructureLine> Lines { get; set; } = new();
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";
}

/// <summary>A salary assignment: an employee (or a designation default)
/// bound to a structure with a contractual base (design section 3.5).
/// Exactly one of EmployeeId / DesignationId is set.</summary>
public sealed class HrSalaryAssignment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? EmployeeId { get; set; }
    public Guid? DesignationId { get; set; }
    public Guid StructureId { get; set; }
    public string? StructureCode { get; set; }
    public decimal BaseSalary { get; set; }
    public string CurrencyCode { get; set; } = "";
    public string FromDate { get; set; } = string.Empty;
    public string? ToDate { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>One computed payslip line (calculator output / stored row).</summary>
public sealed class HrPayslipLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int LineNo { get; set; }
    public string ComponentCode { get; set; } = string.Empty;
    public string? ComponentName { get; set; }
    public string Kind { get; set; } = HrComponentKinds.Earning;
    public string CalcType { get; set; } = HrCalcTypes.Fixed;
    public decimal Amount { get; set; }
    public bool IsSystem { get; set; }
    public string? AccountCode { get; set; }
    public string? Notes { get; set; }
}

/// <summary>One payslip (design section 3.6). Name/department snapshots
/// make the slip a historical document.</summary>
public sealed class HrPayslip
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string? DepartmentName { get; set; }
    public string? DesignationName { get; set; }
    public string? CostCenter { get; set; }
    public decimal BaseSalary { get; set; }
    public decimal PeriodDays { get; set; } = PayrollCalculator.PeriodDivisor;
    public decimal PaidDays { get; set; } = PayrollCalculator.PeriodDivisor;
    public decimal UnpaidLeaveDays { get; set; }
    public decimal AbsentDays { get; set; }
    public decimal OvertimeHours { get; set; }
    public decimal GrossPay { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal NetPay { get; set; }
    public decimal EmployerCost { get; set; }
    public string Status { get; set; } = HrPayrollStatuses.Draft;
    public string? Notes { get; set; }
    public List<HrPayslipLine> Lines { get; set; } = new();
}

/// <summary>A monthly payroll run (design section 3.6).</summary>
public sealed class HrPayrollRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RunNo { get; set; } = string.Empty;
    public int PeriodYear { get; set; }
    public int PeriodMonth { get; set; }
    public string PeriodFrom { get; set; } = string.Empty;
    public string PeriodTo { get; set; } = string.Empty;
    public decimal PeriodDivisor { get; set; } = PayrollCalculator.PeriodDivisor;
    public string Status { get; set; } = HrPayrollStatuses.Draft;
    public decimal TotalGross { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalEmployer { get; set; }
    public int EmployeeCount { get; set; }
    public string CurrencyCode { get; set; } = "";
    public Guid? JournalEntryId { get; set; }
    public string? JournalDocNo { get; set; }
    public string? ReversedJournalDocNo { get; set; }
    public string? Notes { get; set; }
    public string? PostedBy { get; set; }
    public string? PostedAt { get; set; }
    public List<HrPayslip> Payslips { get; set; } = new();
}

/// <summary>One progressive band of a tax/statutory slab table: the
/// slice of the taxable amount between FromAmount and ToAmount (null =
/// open-ended) is charged at RatePercent. Bands are DATA — a country's
/// law is entered by the company, never hardcoded.</summary>
public sealed class HrTaxSlabBand
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int LineNo { get; set; }
    public decimal FromAmount { get; set; }
    public decimal? ToAmount { get; set; }
    public decimal RatePercent { get; set; }
}

/// <summary>A named progressive slab table (migration 148).</summary>
public sealed class HrTaxSlabTable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public List<HrTaxSlabBand> Bands { get; set; } = new();
    public string DisplayName => string.IsNullOrWhiteSpace(NameEn) ? Code : $"{Code} — {NameEn}";

    /// <summary>Progressive charge on a taxable amount: each band taxes
    /// only the slice inside it, so bracket constants accumulate
    /// automatically. Bands must be validated before use.</summary>
    public decimal Charge(decimal taxable)
    {
        if (taxable <= 0) return 0m;
        var total = 0m;
        foreach (var band in Bands.OrderBy(b => b.FromAmount))
        {
            if (taxable <= band.FromAmount) break;
            var sliceTop = band.ToAmount is decimal to ? Math.Min(taxable, to) : taxable;
            var slice = sliceTop - band.FromAmount;
            if (slice > 0) total += slice * band.RatePercent / 100m;
        }
        return PayrollCalculator.Round(total);
    }

    /// <summary>Structural band validation: sorted, non-overlapping,
    /// non-negative rates, open band only last. Returns an error
    /// message or null when valid.</summary>
    public string? Validate()
    {
        if (Bands.Count == 0) return "A slab table needs at least one band.";
        var ordered = Bands.OrderBy(b => b.FromAmount).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var band = ordered[i];
            if (band.FromAmount < 0) return "Slab band amounts cannot be negative.";
            if (band.RatePercent < 0 || band.RatePercent > 100) return "Slab band rates must be between 0 and 100.";
            if (band.ToAmount is decimal to && to <= band.FromAmount) return "A slab band's To amount must exceed its From amount.";
            if (band.ToAmount is null && i != ordered.Count - 1) return "Only the last slab band may be open-ended.";
            if (i > 0 && ordered[i - 1].ToAmount is decimal prevTo && band.FromAmount < prevTo)
                return "Slab bands must not overlap.";
        }
        return null;
    }
}

/// <summary>Per-company payroll settings (migration 148): how the
/// period divisor is chosen. Absent row = Fixed30 (original behavior).</summary>
public sealed class HrPayrollSettings
{
    public string DivisorMode { get; set; } = HrDivisorModes.Fixed30;
    public decimal CustomDivisor { get; set; } = PayrollCalculator.PeriodDivisor;

    /// <summary>End-of-service tiers (migration 173). The default is a
    /// common Arab labour pattern — half a month (15 days) of wage per
    /// service year for the first five years, a full month (30 days)
    /// per year thereafter — stored as company DATA so each company
    /// configures its own law/policy. It is a configurable default,
    /// not legal advice; no country's law is hardcoded as truth.</summary>
    public List<HrEosTier> EosTiers { get; set; } = HrEosTier.Defaults();
    /// <summary>Monthly wage the EOS/leave-encashment daily rate is
    /// derived from: contractual base, or the last final payslip gross.</summary>
    public string EosWageBasis { get; set; } = HrEosWageBases.BaseSalary;
    /// <summary>Dr account for EOS / leave encashment / final salary.</summary>
    public string EosExpenseAccount { get; set; } = HrGlAccounts.SalaryExpense;
    /// <summary>Cr account the net final settlement is payable through.</summary>
    public string EosPayableAccount { get; set; } = HrGlAccounts.SalariesPayable;

    /// <summary>Structural EOS-settings validation; error or null.</summary>
    public string? ValidateEos()
    {
        if (!HrEosWageBases.All.Contains(EosWageBasis.Trim()))
            return $"Unknown EOS wage basis '{EosWageBasis}'.";
        if (string.IsNullOrWhiteSpace(EosExpenseAccount)) return "An EOS expense account is required.";
        if (string.IsNullOrWhiteSpace(EosPayableAccount)) return "An EOS payable account is required.";
        if (string.Equals(EosExpenseAccount.Trim(), EosPayableAccount.Trim(), StringComparison.Ordinal))
            return "The EOS expense and payable accounts must differ.";
        return HrEosTier.Validate(EosTiers);
    }

    /// <summary>The divisor for one period. CalendarDays is the real
    /// month length; Custom must be positive (validated on save).</summary>
    public decimal DivisorFor(int year, int month) => DivisorMode switch
    {
        HrDivisorModes.CalendarDays => DateTime.DaysInMonth(year, month),
        HrDivisorModes.Custom => CustomDivisor > 0 ? CustomDivisor : PayrollCalculator.PeriodDivisor,
        _ => PayrollCalculator.PeriodDivisor
    };
}


/// <summary>EOS wage-basis choices (migration 173).</summary>
public static class HrEosWageBases
{
    public const string BaseSalary = "BaseSalary";
    public const string LastGross = "LastGross";
    public static readonly IReadOnlyList<string> All = new[] { BaseSalary, LastGross };
}

/// <summary>One end-of-service tier: service years in
/// [FromYears, ToYears) earn DaysPerYear days of wage per year
/// (pro-rated for part years). ToYears null = open-ended (last tier).
/// Tiers are company data (migration 173); the shipped default is a
/// common Arab pattern (15 days/year for the first 5 years, then
/// 30 days/year) and is explicitly configurable, not legal advice.</summary>
public sealed class HrEosTier
{
    public decimal FromYears { get; set; }
    public decimal? ToYears { get; set; }
    public decimal DaysPerYear { get; set; }

    public static List<HrEosTier> Defaults() => new()
    {
        new() { FromYears = 0m, ToYears = 5m, DaysPerYear = 15m },
        new() { FromYears = 5m, ToYears = null, DaysPerYear = 30m }
    };

    /// <summary>Tiers must start at 0, be contiguous and ascending,
    /// carry non-negative days, and only the last may be open-ended —
    /// so every service year falls in exactly one tier.</summary>
    public static string? Validate(IReadOnlyList<HrEosTier>? tiers)
    {
        if (tiers is null || tiers.Count == 0) return "At least one EOS tier is required.";
        var ordered = tiers.OrderBy(t => t.FromYears).ToList();
        if (ordered[0].FromYears != 0m) return "The first EOS tier must start at 0 years.";
        for (var i = 0; i < ordered.Count; i++)
        {
            var tier = ordered[i];
            if (tier.DaysPerYear < 0 || tier.DaysPerYear > 366)
                return "EOS tier days per year must be between 0 and 366.";
            if (tier.ToYears is decimal to && to <= tier.FromYears)
                return "An EOS tier's To years must exceed its From years.";
            if (tier.ToYears is null && i != ordered.Count - 1)
                return "Only the last EOS tier may be open-ended.";
            if (i > 0)
            {
                if (ordered[i - 1].ToYears is not decimal prevTo)
                    return "Only the last EOS tier may be open-ended.";
                if (tier.FromYears != prevTo)
                    return "EOS tiers must be contiguous (each From equals the previous To).";
            }
        }
        if (ordered[^1].ToYears is not null)
            return "The last EOS tier must be open-ended so long service is covered.";
        return null;
    }
}

/// <summary>
/// The end-of-service calculation — PURE, like PayrollCalculator.
/// Service length is anniversary-based: whole years plus the remaining
/// days over the days in that anniversary year, so a hire-to-same-date
/// span is exactly N years regardless of leap years. Each tier earns
/// DaysPerYear x (service years falling inside it); the total days are
/// paid at monthlyWage / divisor and scaled by the settlement's EOS
/// factor percent (100 = full entitlement; a company applying e.g. a
/// resignation fraction enters it explicitly — the factor is data on
/// the settlement document, never a hidden rule).
/// </summary>
public static class EosCalculator
{
    public sealed record Result(
        decimal ServiceYears, decimal EntitledDays, decimal DailyRate, decimal Amount);

    public static decimal ServiceYears(DateOnly hireDate, DateOnly terminationDate)
    {
        if (terminationDate < hireDate)
            throw new ArgumentOutOfRangeException(nameof(terminationDate),
                "Termination cannot precede the hire date.");
        var whole = terminationDate.Year - hireDate.Year;
        if (hireDate.AddYears(whole) > terminationDate) whole--;
        var anniversary = hireDate.AddYears(whole);
        var nextAnniversary = hireDate.AddYears(whole + 1);
        var remainderDays = terminationDate.DayNumber - anniversary.DayNumber;
        var yearDays = nextAnniversary.DayNumber - anniversary.DayNumber;
        return whole + (decimal)remainderDays / yearDays;
    }

    public static Result Calculate(
        DateOnly hireDate, DateOnly terminationDate, decimal monthlyWage,
        decimal divisor, IReadOnlyList<HrEosTier> tiers, decimal factorPercent = 100m)
    {
        if (monthlyWage < 0) throw new ArgumentOutOfRangeException(nameof(monthlyWage));
        if (divisor <= 0) throw new ArgumentOutOfRangeException(nameof(divisor));
        if (factorPercent < 0 || factorPercent > 100)
            throw new ArgumentOutOfRangeException(nameof(factorPercent));
        if (HrEosTier.Validate(tiers) is string error)
            throw new ArgumentException(error, nameof(tiers));
        var years = ServiceYears(hireDate, terminationDate);
        var days = 0m;
        foreach (var tier in tiers.OrderBy(t => t.FromYears))
        {
            var top = tier.ToYears is decimal to ? Math.Min(years, to) : years;
            var inside = top - tier.FromYears;
            if (inside > 0) days += inside * tier.DaysPerYear;
        }
        var dailyRate = monthlyWage / divisor;
        var amount = PayrollCalculator.Round(days * dailyRate * factorPercent / 100m);
        return new Result(
            decimal.Round(years, 4, MidpointRounding.AwayFromZero),
            decimal.Round(days, 4, MidpointRounding.AwayFromZero),
            PayrollCalculator.Round(dailyRate), amount);
    }
}

/// <summary>Final-settlement lifecycle (migration 173). Draft is a
/// computed snapshot awaiting posting; Posted has its GL journal,
/// loan recoveries and leave consumption; Reversed is terminal (the
/// journal is reversed, recoveries/leave restored, employee status
/// restored) — a corrected settlement is a new document.</summary>
public static class HrSettlementStatuses
{
    public const string Draft = "Draft";
    public const string Posted = "Posted";
    public const string Reversed = "Reversed";
    public static readonly IReadOnlyList<string> All = new[] { Draft, Posted, Reversed };
}

/// <summary>One loan deducted in full by a final settlement (snapshot).</summary>
public sealed class HrSettlementLoanLine
{
    public Guid LoanId { get; set; }
    public string LoanNo { get; set; } = string.Empty;
    public string ReceivableAccount { get; set; } = HrGlAccounts.EmployeeAdvances;
    public decimal Amount { get; set; }
}

/// <summary>One paid-leave type encashed by a final settlement
/// (snapshot; posting consumes the balance, reversal restores it).</summary>
public sealed class HrSettlementLeaveLine
{
    public Guid LeaveTypeId { get; set; }
    public string LeaveTypeCode { get; set; } = string.Empty;
    public int Year { get; set; }
    public decimal Days { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// A final settlement (migration 173): EOS + unused paid-leave
/// encashment + unpaid final-period salary + other earnings, less
/// outstanding loans/advances in full and other deductions. Every
/// input (wage, divisor, tiers via entitled days, factor, accounts)
/// is snapshotted on the document so it stays reproducible after
/// settings change. Net may be negative (employee owes the company);
/// posting then debits the payable account instead of crediting it.
/// </summary>
public sealed class HrFinalSettlement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string SettlementNo { get; set; } = string.Empty;
    public Guid EmployeeId { get; set; }
    public string? EmployeeCode { get; set; }
    public string? EmployeeName { get; set; }
    public string HireDate { get; set; } = string.Empty;
    public string TerminationDate { get; set; } = string.Empty;
    public string? TerminationReason { get; set; }
    public string PreviousStatus { get; set; } = HrEmployeeStatuses.Active;
    public decimal ServiceYears { get; set; }
    public decimal MonthlyWage { get; set; }
    public string WageBasis { get; set; } = HrEosWageBases.BaseSalary;
    public decimal Divisor { get; set; } = PayrollCalculator.PeriodDivisor;
    public decimal EosFactorPercent { get; set; } = 100m;
    public decimal EosDays { get; set; }
    public decimal EosAmount { get; set; }
    public decimal LeaveDays { get; set; }
    public decimal LeaveAmount { get; set; }
    public decimal UnpaidSalaryDays { get; set; }
    public decimal UnpaidSalaryAmount { get; set; }
    public decimal OtherEarnings { get; set; }
    public decimal LoanDeductions { get; set; }
    public decimal OtherDeductions { get; set; }
    public string? OtherDeductionAccount { get; set; }
    public decimal NetAmount { get; set; }
    public string ExpenseAccount { get; set; } = HrGlAccounts.SalaryExpense;
    public string PayableAccount { get; set; } = HrGlAccounts.SalariesPayable;
    public string CurrencyCode { get; set; } = "";
    public string Status { get; set; } = HrSettlementStatuses.Draft;
    public string? JournalDocNo { get; set; }
    public string? ReversedJournalDocNo { get; set; }
    public string? Notes { get; set; }
    public string? PostedBy { get; set; }
    public string? PostedAt { get; set; }
    public List<HrSettlementLoanLine> LoanLines { get; set; } = new();
    public List<HrSettlementLeaveLine> LeaveLines { get; set; } = new();
}

/// <summary>One bank-payment row for a posted run (net pay to the
/// employee's bank account). Pure data; CSV rendering is
/// PayrollBankFile's job.</summary>
public sealed record HrBankFileRow(
    string EmployeeCode, string EmployeeName, string? BankName,
    string? BankAccountNo, string? BankIban, decimal Amount,
    string CurrencyCode, string Reference);

/// <summary>
/// The generic bank payment file: a plain CSV any bank portal or
/// spreadsheet can import. ShouTech invents no bank-specific format;
/// columns are the universal payment facts. Pure and testable.
/// </summary>
public static class PayrollBankFile
{
    public static string BuildCsv(IReadOnlyList<HrBankFileRow> rows)
    {
        var sb = new System.Text.StringBuilder();
        // Explicit CRLF: a bank file must not depend on the OS newline.
        sb.Append("employee_code,employee_name,bank_name,account_no,iban,amount,currency,reference\r\n");
        foreach (var row in rows)
        {
            sb.Append(Csv(row.EmployeeCode)).Append(',')
              .Append(Csv(row.EmployeeName)).Append(',')
              .Append(Csv(row.BankName)).Append(',')
              .Append(Csv(row.BankAccountNo)).Append(',')
              .Append(Csv(row.BankIban)).Append(',')
              .Append(row.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(Csv(row.CurrencyCode)).Append(',')
              .Append(Csv(row.Reference)).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Csv(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}

/// <summary>Report row: payroll totals per department for one run.</summary>
public sealed record HrPayrollDeptRow(
    string DepartmentName, int EmployeeCount,
    decimal Gross, decimal Deductions, decimal Net, decimal Employer);

/// <summary>
/// A bounded payroll formula evaluator (migration 148). Frappe HR and
/// Odoo evaluate Python expressions for salary components; a commercial
/// desktop ERP must not execute stored code, so ShouTech adapts the
/// same variable model (base, gross, paid_days, ...) into a small
/// arithmetic grammar: numbers, known variables, + - * / %, unary
/// minus, parentheses, and min/max/round/abs. Anything else — member
/// access, strings, unknown names, division by zero — is refused.
/// Pure: same inputs, same result, fully testable.
/// </summary>
public static class PayrollFormula
{
    /// <summary>The variables a formula may use. gross is the running
    /// gross for earnings and the final gross for deductions/employer.</summary>
    public static readonly IReadOnlyList<string> Variables = new[]
    {
        "base", "gross", "paid_days", "period_days", "unpaid_days",
        "absent_days", "overtime_hours", "daily_rate"
    };

    /// <summary>Parses and validates a formula without values. Returns
    /// an error message or null when valid.</summary>
    public static string? Validate(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) return "A formula is required.";
        try
        {
            var parser = new Parser(formula);
            parser.ParseAll();
            return null;
        }
        catch (FormulaException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Evaluates a formula against variable values. Throws
    /// FormulaException on any invalid input or arithmetic fault.</summary>
    public static decimal Evaluate(string formula, IReadOnlyDictionary<string, decimal> variables)
    {
        var parser = new Parser(formula);
        var node = parser.ParseAll();
        return node.Eval(variables);
    }

    public sealed class FormulaException : Exception
    {
        public FormulaException(string message) : base(message) { }
    }

    private abstract class Node
    {
        public abstract decimal Eval(IReadOnlyDictionary<string, decimal> vars);
    }

    private sealed class NumNode(decimal value) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> vars) => value;
    }

    private sealed class VarNode(string name) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> vars)
            => vars.TryGetValue(name, out var value)
                ? value
                : throw new FormulaException($"Unknown formula variable '{name}'.");
    }

    private sealed class BinNode(char op, Node left, Node right) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> vars)
        {
            var a = left.Eval(vars);
            var b = right.Eval(vars);
            return op switch
            {
                '+' => a + b,
                '-' => a - b,
                '*' => a * b,
                '/' => b == 0 ? throw new FormulaException("Division by zero in formula.") : a / b,
                '%' => b == 0 ? throw new FormulaException("Division by zero in formula.") : a % b,
                _ => throw new FormulaException($"Unknown operator '{op}'.")
            };
        }
    }

    private sealed class NegNode(Node inner) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> vars) => -inner.Eval(vars);
    }

    private sealed class FuncNode(string name, List<Node> args) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> vars)
        {
            var values = args.Select(a => a.Eval(vars)).ToList();
            return name switch
            {
                "min" => values.Min(),
                "max" => values.Max(),
                "abs" => Math.Abs(values[0]),
                "round" => values.Count == 1
                    ? decimal.Round(values[0], 2, MidpointRounding.AwayFromZero)
                    : decimal.Round(values[0], (int)values[1], MidpointRounding.AwayFromZero),
                _ => throw new FormulaException($"Unknown formula function '{name}'.")
            };
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;

        public Parser(string text) => _text = text;

        public Node ParseAll()
        {
            var node = ParseExpr();
            SkipWs();
            if (_pos != _text.Length)
                throw new FormulaException($"Unexpected text at position {_pos + 1} in formula.");
            return node;
        }

        private void SkipWs()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        private char Peek()
        {
            SkipWs();
            return _pos < _text.Length ? _text[_pos] : '\0';
        }

        private Node ParseExpr()
        {
            var node = ParseTerm();
            while (Peek() is '+' or '-')
            {
                var op = _text[_pos++];
                node = new BinNode(op, node, ParseTerm());
            }
            return node;
        }

        private Node ParseTerm()
        {
            var node = ParseFactor();
            while (Peek() is '*' or '/' or '%')
            {
                var op = _text[_pos++];
                node = new BinNode(op, node, ParseFactor());
            }
            return node;
        }

        private Node ParseFactor()
        {
            var c = Peek();
            if (c == '-')
            {
                _pos++;
                return new NegNode(ParseFactor());
            }
            if (c == '+')
            {
                _pos++;
                return ParseFactor();
            }
            if (c == '(')
            {
                _pos++;
                var node = ParseExpr();
                if (Peek() != ')') throw new FormulaException("Missing closing parenthesis in formula.");
                _pos++;
                return node;
            }
            if (char.IsDigit(c) || c == '.')
                return ParseNumber();
            if (char.IsLetter(c) || c == '_')
                return ParseName();
            throw new FormulaException($"Unexpected character '{c}' in formula.");
        }

        private Node ParseNumber()
        {
            var start = _pos;
            var seenDot = false;
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
            {
                if (_text[_pos] == '.')
                {
                    if (seenDot) throw new FormulaException("Malformed number in formula.");
                    seenDot = true;
                }
                _pos++;
            }
            var text = _text[start.._pos];
            return decimal.TryParse(text, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? new NumNode(value)
                : throw new FormulaException($"Malformed number '{text}' in formula.");
        }

        private Node ParseName()
        {
            var start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
                _pos++;
            var name = _text[start.._pos].ToLowerInvariant();
            if (Peek() == '(')
            {
                if (name is not ("min" or "max" or "round" or "abs"))
                    throw new FormulaException($"Unknown formula function '{name}'.");
                _pos++;
                var args = new List<Node> { ParseExpr() };
                while (Peek() == ',')
                {
                    _pos++;
                    args.Add(ParseExpr());
                }
                if (Peek() != ')') throw new FormulaException("Missing closing parenthesis in formula.");
                _pos++;
                if (name == "abs" && args.Count != 1)
                    throw new FormulaException("abs() takes exactly one argument.");
                if (name == "round" && args.Count > 2)
                    throw new FormulaException("round() takes one or two arguments.");
                return new FuncNode(name, args);
            }
            if (!Variables.Contains(name))
                throw new FormulaException($"Unknown formula variable '{name}'.");
            return new VarNode(name);
        }
    }
}

/// <summary>
/// The payroll calculation model (design section 4) — PURE: no I/O, no
/// clock, no database. The repository feeds it stored inputs and stores
/// its output verbatim, so the Kern.Tests facts and the live engine can
/// never disagree.
///
/// Rules: daily rate = base / 30 (the monthly-payroll divisor, stored
/// per payslip); earnings Fixed / % of base / % of gross (gross-% lines
/// are computed on base + all other earnings, order-independent);
/// deductions likewise (% of gross uses the final gross); unpaid leave
/// and absence are EXPLICIT system deduction lines at the daily rate —
/// never silent; employer components are cost-only. Every line is
/// rounded to 2 decimals (AwayFromZero) and totals are sums of the
/// rounded lines, so a slip always foots exactly.
/// </summary>
public static class PayrollCalculator
{
    /// <summary>The monthly divisor: daily rate = base salary / 30.</summary>
    public const decimal PeriodDivisor = 30m;

    public const string BaseComponentCode = "BASIC";
    public const string UnpaidLeaveComponentCode = "UNPAID_LEAVE";
    public const string AbsenceComponentCode = "ABSENCE";
    public const string LoanRecoveryComponentCode = "LOAN_RECOVERY";

    public static decimal Round(decimal value)
        => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>One structure line as the calculator sees it. Formula
    /// lines carry their expression; Slab lines carry the resolved
    /// band table (the repository loads bands — the calculator stays
    /// pure and never touches the database).</summary>
    public sealed record CalcLine(
        string ComponentCode, string? ComponentName, string Kind,
        string CalcType, decimal Amount, decimal Percent, string? AccountCode,
        string? Formula = null, HrTaxSlabTable? SlabTable = null);

    /// <summary>The computed slip: lines + footed totals.</summary>
    public sealed record CalcResult(
        IReadOnlyList<HrPayslipLine> Lines, decimal GrossPay,
        decimal TotalDeductions, decimal NetPay, decimal EmployerCost,
        decimal PaidDays, decimal DailyRate);

    public static CalcResult Calculate(
        decimal baseSalary, IReadOnlyList<CalcLine> structureLines,
        decimal unpaidLeaveDays, decimal absentDays)
        => Calculate(baseSalary, structureLines, unpaidLeaveDays, absentDays, PeriodDivisor, 0m);

    /// <summary>Full calculation with the company's period divisor and
    /// the employee's overtime hours (migration 148). The divisor
    /// drives the daily rate and paid days; overtime reaches money
    /// only through a Formula line that uses overtime_hours.</summary>
    public static CalcResult Calculate(
        decimal baseSalary, IReadOnlyList<CalcLine> structureLines,
        decimal unpaidLeaveDays, decimal absentDays,
        decimal periodDivisor, decimal overtimeHours,
        decimal prorationFactor = 1m)
    {
        if (baseSalary < 0) throw new ArgumentOutOfRangeException(nameof(baseSalary));
        if (unpaidLeaveDays < 0) throw new ArgumentOutOfRangeException(nameof(unpaidLeaveDays));
        if (absentDays < 0) throw new ArgumentOutOfRangeException(nameof(absentDays));
        if (periodDivisor <= 0) throw new ArgumentOutOfRangeException(nameof(periodDivisor));
        if (overtimeHours < 0) throw new ArgumentOutOfRangeException(nameof(overtimeHours));
        if (prorationFactor is < 0m or > 1m) throw new ArgumentOutOfRangeException(nameof(prorationFactor));
        // P1 proration: an employee hired or terminated mid-period
        // earns the employed fraction of the month. The BASIC line,
        // fixed earnings and fixed employer components scale by the
        // factor; percent lines scale through the prorated base /
        // gross; absence and unpaid-leave deductions stay at the
        // FULL daily rate (a day absent is a day unpaid).
        var dailyRate = baseSalary / periodDivisor;
        var effectiveBase = Round(baseSalary * prorationFactor);
        var paidDaysRaw = periodDivisor * prorationFactor - unpaidLeaveDays - absentDays;
        var paidDays = paidDaysRaw < 0 ? 0m : paidDaysRaw;

        Dictionary<string, decimal> Vars(decimal gross) => new()
        {
            ["base"] = effectiveBase,
            ["gross"] = gross,
            ["paid_days"] = paidDays,
            ["period_days"] = periodDivisor,
            ["unpaid_days"] = unpaidLeaveDays,
            ["absent_days"] = absentDays,
            ["overtime_hours"] = overtimeHours,
            ["daily_rate"] = dailyRate
        };

        var lines = new List<HrPayslipLine>();
        var lineNo = 0;
        void Add(string code, string? name, string kind, string calc, decimal amount,
            bool system, string? account, string? notes)
            => lines.Add(new HrPayslipLine
            {
                LineNo = ++lineNo, ComponentCode = code, ComponentName = name,
                Kind = kind, CalcType = calc, Amount = Round(amount),
                IsSystem = system, AccountCode = account, Notes = notes
            });

        // The base itself is always a line (BASIC) so a printed slip shows it.
        Add(BaseComponentCode, "Basic Salary", HrComponentKinds.Earning,
            HrCalcTypes.Fixed, effectiveBase, false, HrGlAccounts.SalaryExpense,
            prorationFactor < 1m ? $"Prorated {prorationFactor:P1} of the period" : null);

        decimal Value(CalcLine l, decimal grossBase)
        {
            var value = l.CalcType switch
            {
                HrCalcTypes.Fixed => l.Amount,
                HrCalcTypes.PercentOfBase => effectiveBase * l.Percent / 100m,
                HrCalcTypes.PercentOfGross => grossBase * l.Percent / 100m,
                HrCalcTypes.Formula => PayrollFormula.Evaluate(
                    l.Formula ?? throw new PayrollFormula.FormulaException(
                        $"Component '{l.ComponentCode}' is formula-based but has no formula."),
                    Vars(grossBase)),
                HrCalcTypes.Slab => (l.SlabTable
                    ?? throw new PayrollFormula.FormulaException(
                        $"Component '{l.ComponentCode}' is slab-based but has no slab table."))
                    .Charge(l.Kind == HrComponentKinds.Earning ? effectiveBase : grossBase),
                _ => throw new InvalidOperationException($"Unknown calculation type '{l.CalcType}'.")
            };
            if (value < 0)
                throw new PayrollFormula.FormulaException(
                    $"Component '{l.ComponentCode}' computed a negative amount.");
            return value;
        }

        // Earnings: plain lines first (formula lines see the running
        // gross = base + earnings already computed, in line order),
        // then gross-% lines on (base + plain earnings).
        var earnings = structureLines.Where(l => l.Kind == HrComponentKinds.Earning).ToList();
        var plainEarnings = earnings.Where(l => l.CalcType != HrCalcTypes.PercentOfGross).ToList();
        var grossEarnings = earnings.Where(l => l.CalcType == HrCalcTypes.PercentOfGross).ToList();
        var plainSum = 0m;
        foreach (var l in plainEarnings)
        {
            var v = Round(Value(l, effectiveBase + plainSum)
                * (l.CalcType == HrCalcTypes.Fixed ? prorationFactor : 1m));
            plainSum += v;
            Add(l.ComponentCode, l.ComponentName, l.Kind, l.CalcType, v, false, l.AccountCode, null);
        }
        var gross = effectiveBase + plainSum;
        foreach (var l in grossEarnings)
        {
            var v = Round(Value(l, gross));
            gross += v;
            Add(l.ComponentCode, l.ComponentName, l.Kind, l.CalcType, v, false, l.AccountCode, null);
        }

        // Deductions: structure lines (% of gross uses the final gross).
        var deductions = 0m;
        foreach (var l in structureLines.Where(l => l.Kind == HrComponentKinds.Deduction))
        {
            var v = Round(Value(l, gross));
            deductions += v;
            Add(l.ComponentCode, l.ComponentName, l.Kind, l.CalcType, v, false, l.AccountCode, null);
        }

        // Explicit attendance/leave deductions — never silent (design 4.4).
        if (unpaidLeaveDays > 0)
        {
            var v = Round(dailyRate * unpaidLeaveDays);
            deductions += v;
            Add(UnpaidLeaveComponentCode, "Unpaid Leave Deduction", HrComponentKinds.Deduction,
                HrCalcTypes.Fixed, v, true, null,
                $"{unpaidLeaveDays} day(s) x {Round(dailyRate)}");
        }
        if (absentDays > 0)
        {
            var v = Round(dailyRate * absentDays);
            deductions += v;
            Add(AbsenceComponentCode, "Absence Deduction", HrComponentKinds.Deduction,
                HrCalcTypes.Fixed, v, true, null,
                $"{absentDays} day(s) x {Round(dailyRate)}");
        }

        // Employer contributions: cost only, excluded from gross/net.
        var employer = 0m;
        foreach (var l in structureLines.Where(l => l.Kind == HrComponentKinds.Employer))
        {
            var v = Round(Value(l, gross)
                * (l.CalcType == HrCalcTypes.Fixed ? prorationFactor : 1m));
            employer += v;
            Add(l.ComponentCode, l.ComponentName, l.Kind, l.CalcType, v, false, l.AccountCode, null);
        }

        return new CalcResult(lines, Round(gross), Round(deductions),
            Round(gross - deductions), Round(employer), paidDays, dailyRate);
    }
}
