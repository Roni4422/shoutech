using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral HR / Payroll persistence (migration 065, design
/// docs/BUILD_HR_DESIGN.md): parameterized SQL only, company scoping
/// (by CODE — the party world) on every statement, single-transaction
/// writes, soft deletes. Payroll generation runs the pure
/// <see cref="PayrollCalculator"/>; posting runs through
/// <see cref="GlPosting"/> inside the run's own transaction, so the
/// run, its payslips and the journal commit or roll back together.
/// </summary>
public sealed class HrRepository : IHrRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public HrRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string BoolTrue => _provider == "PostgreSQL" ? "true" : "1";
    private string BoolFalse => _provider == "PostgreSQL" ? "false" : "0";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";
    private object Bool(bool value) => _provider == "PostgreSQL" ? value : (value ? 1 : 0);

    // ==================================================================
    // Departments / designations
    // ==================================================================

    public async Task<IReadOnlyList<HrDepartment>> GetDepartmentsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, parent_id, manager_employee_id, cost_center, is_active FROM hr_departments WHERE company_id = @company AND {NotDeleted} ORDER BY code");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrDepartment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrDepartment
            {
                Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                ParentId = ReadGuidOrNull(reader, 4), ManagerEmployeeId = ReadGuidOrNull(reader, 5),
                CostCenter = ReadString(reader, 6), IsActive = ReadBool(reader, 7)
            });
        return result;
    }

    public async Task SaveDepartmentAsync(string companyId, HrDepartment department, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(department);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_departments WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", department.Code.Trim()), ("@id", FormatGuid(department.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Department code '{department.Code.Trim()}' already exists for this company.", department.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_departments", department.Id, companyId, userId,
                new[]
                {
                    ("code", (object)department.Code.Trim()), ("name_en", (object)department.NameEn.Trim()),
                    ("name_ar", (object)department.NameAr.Trim()),
                    ("parent_id", (object?)NullGuid(department.ParentId)),
                    ("manager_employee_id", (object?)NullGuid(department.ManagerEmployeeId)),
                    ("cost_center", (object?)NullIfBlank(department.CostCenter)),
                    ("is_active", Bool(department.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteDepartmentAsync(string companyId, Guid departmentId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_employees WHERE company_id = @company AND department_id = @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(departmentId))).ConfigureAwait(false) > 0
                || await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_departments WHERE company_id = @company AND parent_id = @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(departmentId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This department is still referenced by employees or child departments and cannot be deleted.");
            await SoftDeleteAsync(connection, transaction, "hr_departments", companyId, departmentId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrDesignation>> GetDesignationsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, department_id, description, is_active FROM hr_designations WHERE company_id = @company AND {NotDeleted} ORDER BY code");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrDesignation>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrDesignation
            {
                Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                DepartmentId = ReadGuidOrNull(reader, 4), Description = ReadString(reader, 5),
                IsActive = ReadBool(reader, 6)
            });
        return result;
    }

    public async Task SaveDesignationAsync(string companyId, HrDesignation designation, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(designation);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_designations WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", designation.Code.Trim()), ("@id", FormatGuid(designation.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Designation code '{designation.Code.Trim()}' already exists for this company.", designation.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_designations", designation.Id, companyId, userId,
                new[]
                {
                    ("code", (object)designation.Code.Trim()), ("name_en", (object)designation.NameEn.Trim()),
                    ("name_ar", (object)designation.NameAr.Trim()),
                    ("department_id", (object?)NullGuid(designation.DepartmentId)),
                    ("description", (object?)NullIfBlank(designation.Description)),
                    ("is_active", Bool(designation.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteDesignationAsync(string companyId, Guid designationId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_employees WHERE company_id = @company AND designation_id = @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(designationId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This designation is still referenced by employees and cannot be deleted.");
            await SoftDeleteAsync(connection, transaction, "hr_designations", companyId, designationId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    // ==================================================================
    // Employees
    // ==================================================================

    private const string EmployeeSelect = """
        SELECT e.id, e.employee_code, e.first_name, e.middle_name, e.last_name, e.name_ar,
               e.gender, e.date_of_birth, e.national_id, e.passport_no, e.social_insurance_no,
               e.tax_id, e.phone, e.mobile, e.personal_email, e.work_email, e.address_present,
               e.address_permanent, e.emergency_contact_name, e.emergency_contact_phone,
               e.department_id, d.name_en, e.designation_id, g.name_en, e.branch,
               e.reports_to_id, e.cost_center, e.hire_date, e.employment_type, e.status,
               e.termination_date, e.termination_reason, e.salary_mode, e.bank_name,
               e.bank_account_no, e.bank_iban, e.base_salary, e.currency_code, e.user_id, e.notes
        FROM hr_employees e
        LEFT JOIN hr_departments d ON d.id = e.department_id
        LEFT JOIN hr_designations g ON g.id = e.designation_id
        """;

    public async Task<IReadOnlyList<HrEmployee>> GetEmployeesAsync(string companyId, string? status = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var statusFilter = string.IsNullOrWhiteSpace(status) ? string.Empty : " AND e.status = @status";
        await using var command = CreateCommand(connection, null,
            EmployeeSelect + $" WHERE e.company_id = @company AND e.{NotDeleted}{statusFilter} ORDER BY e.employee_code");
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(status)) Add(command, "@status", status.Trim());
        var result = new List<HrEmployee>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadEmployee(reader));
        // Reports-to display names resolve in a second pass (self-join
        // would double the column map for one label).
        var names = result.ToDictionary(e => e.Id, e => e.FullName);
        foreach (var employee in result)
            if (employee.ReportsToId is Guid managerId && names.TryGetValue(managerId, out var managerName))
                employee.ReportsToName = managerName;
        return result;
    }

    public async Task<HrEmployee?> GetEmployeeAsync(string companyId, Guid employeeId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            EmployeeSelect + $" WHERE e.company_id = @company AND e.id = @id AND e.{NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(employeeId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEmployee(reader) : null;
    }

    /// <summary>Previews the next employee code without consuming it;
    /// SaveEmployeeAsync reserves the final value inside the employee insert transaction.</summary>
    public async Task<string> NextEmployeeCodeAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await ResolveEmployeeCodeAsync(connection, transaction, companyId,
                allocate: false, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return preview;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<string> ResolveEmployeeCodeAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        bool allocate, CancellationToken cancellationToken)
    {
        var isPg = _provider == "PostgreSQL";
        var config = await SequenceAllocator.ReadConfigAsync(connection, transaction, isPg,
            companyId.Trim(), "EMP", SequenceAllocator.DefaultConfig("EMP", yearlyByDefault: false),
            cancellationToken).ConfigureAwait(false);
        long seed = 0;
        foreach (var prefix in new[] { config.Prefix, "EMP" }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var documentPrefix = prefix + "-";
            var suffixStart = documentPrefix.Length + 1;
            var substr = isPg ? "SUBSTRING(employee_code FROM @start)" : "SUBSTR(employee_code, @start)";
            var predicate = isPg
                ? $"{substr} ~ '^[0-9]+$'"
                : $"{substr} GLOB '[0-9]*' AND {substr} NOT GLOB '*[^0-9]*'";
            await using var maxCommand = CreateCommand(connection, transaction, $"""
                SELECT COALESCE(MAX(CAST({substr} AS {(isPg ? "BIGINT" : "INTEGER")})), 0)
                FROM hr_employees
                WHERE company_id = @company AND employee_code LIKE @pattern AND {predicate}
                """);
            Add(maxCommand, "@company", companyId.Trim());
            Add(maxCommand, "@pattern", $"{documentPrefix}%");
            Add(maxCommand, "@start", suffixStart);
            var value = Convert.ToInt64(
                await maxCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            seed = Math.Max(seed, value);
        }

        if (allocate)
        {
            var value = await SequenceAllocator.AllocateAsync(connection, transaction, isPg,
                companyId.Trim(), "EMP", 0, seed, config.StartValue - 1, cancellationToken)
                .ConfigureAwait(false);
            return SequenceAllocator.Format(config, 0, value);
        }

        var current = SequenceAllocator.PeekMax(connection, transaction, companyId.Trim(), "EMP");
        var next = checked(Math.Max(Math.Max(seed, current), config.StartValue - 1) + 1);
        if (next > SequenceAllocator.MaxValue)
            throw new AppError(ErrorCodes.NumberingLimitReached, "The EMP employee sequence has reached its supported limit.");
        return SequenceAllocator.Format(config, 0, next);
    }

    public async Task SaveEmployeeAsync(string companyId, HrEmployee employee, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(employee);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrEmployeesTable, employee.Id.ToString("D"));
            var existingCount = await CountAsync(connection, transaction,
                $"SELECT COUNT(*) FROM hr_employees WHERE company_id = @company AND id = @id",
                ("@company", companyId.Trim()), ("@id", FormatGuid(employee.Id))).ConfigureAwait(false);
            if (existingCount == 0)
            {
                var preview = await ResolveEmployeeCodeAsync(connection, transaction, companyId,
                    allocate: false, cancellationToken).ConfigureAwait(false);
                if (string.Equals(employee.EmployeeCode.Trim(), preview, StringComparison.OrdinalIgnoreCase))
                    employee.EmployeeCode = await ResolveEmployeeCodeAsync(connection, transaction, companyId,
                        allocate: true, cancellationToken).ConfigureAwait(false);
            }
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_employees WHERE company_id = @company AND employee_code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", employee.EmployeeCode.Trim()), ("@id", FormatGuid(employee.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrEmployeeCodeDuplicate,
                    $"Employee code '{employee.EmployeeCode.Trim()}' already exists for this company.", employee.EmployeeCode.Trim());
            await UpsertAsync(connection, transaction, "hr_employees", employee.Id, companyId, userId,
                new[]
                {
                    ("employee_code", (object)employee.EmployeeCode.Trim()),
                    ("first_name", (object)employee.FirstName.Trim()),
                    ("middle_name", (object?)NullIfBlank(employee.MiddleName)),
                    ("last_name", (object?)NullIfBlank(employee.LastName)),
                    ("name_ar", (object?)NullIfBlank(employee.NameAr)),
                    ("gender", (object?)NullIfBlank(employee.Gender)),
                    ("date_of_birth", (object?)NullIfBlank(employee.DateOfBirth)),
                    ("national_id", (object?)NullIfBlank(employee.NationalId)),
                    ("passport_no", (object?)NullIfBlank(employee.PassportNo)),
                    ("social_insurance_no", (object?)NullIfBlank(employee.SocialInsuranceNo)),
                    ("tax_id", (object?)NullIfBlank(employee.TaxId)),
                    ("phone", (object?)NullIfBlank(employee.Phone)),
                    ("mobile", (object?)NullIfBlank(employee.Mobile)),
                    ("personal_email", (object?)NullIfBlank(employee.PersonalEmail)),
                    ("work_email", (object?)NullIfBlank(employee.WorkEmail)),
                    ("address_present", (object?)NullIfBlank(employee.AddressPresent)),
                    ("address_permanent", (object?)NullIfBlank(employee.AddressPermanent)),
                    ("emergency_contact_name", (object?)NullIfBlank(employee.EmergencyContactName)),
                    ("emergency_contact_phone", (object?)NullIfBlank(employee.EmergencyContactPhone)),
                    ("department_id", (object?)NullGuid(employee.DepartmentId)),
                    ("designation_id", (object?)NullGuid(employee.DesignationId)),
                    ("branch", (object?)NullIfBlank(employee.Branch)),
                    ("reports_to_id", (object?)NullGuid(employee.ReportsToId)),
                    ("cost_center", (object?)NullIfBlank(employee.CostCenter)),
                    ("hire_date", (object)employee.HireDate.Trim()),
                    ("employment_type", (object)employee.EmploymentType.Trim()),
                    ("status", (object)employee.Status.Trim()),
                    ("termination_date", (object?)NullIfBlank(employee.TerminationDate)),
                    ("termination_reason", (object?)NullIfBlank(employee.TerminationReason)),
                    ("salary_mode", (object)employee.SalaryMode.Trim()),
                    ("bank_name", (object?)NullIfBlank(employee.BankName)),
                    ("bank_account_no", (object?)NullIfBlank(employee.BankAccountNo)),
                    ("bank_iban", (object?)NullIfBlank(employee.BankIban)),
                    ("base_salary", (object)employee.BaseSalary),
                    ("currency_code", (object)employee.CurrencyCode.Trim().ToUpperInvariant()),
                    ("user_id", (object?)NullIfBlank(employee.UserId)),
                    ("notes", (object?)NullIfBlank(employee.Notes))
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteEmployeeAsync(string companyId, Guid employeeId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // An employee with payslips is a historical document holder:
            // terminate them instead of deleting (design section 3.2).
            if (await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_payslips WHERE company_id = @company AND employee_id = @id",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(employeeId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This employee has payslips and cannot be deleted; terminate the employee instead.");
            if (await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_employee_loans WHERE company_id = @company AND employee_id = @id AND status = 'Active'",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(employeeId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This employee has an active loan or advance and cannot be deleted.");
            await SoftDeleteAsync(connection, transaction, "hr_employees", companyId, employeeId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    private static HrEmployee ReadEmployee(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), EmployeeCode = ReadString(reader, 1) ?? string.Empty,
        FirstName = ReadString(reader, 2) ?? string.Empty, MiddleName = ReadString(reader, 3),
        LastName = ReadString(reader, 4), NameAr = ReadString(reader, 5),
        Gender = ReadString(reader, 6), DateOfBirth = ReadString(reader, 7),
        NationalId = ReadString(reader, 8), PassportNo = ReadString(reader, 9),
        SocialInsuranceNo = ReadString(reader, 10), TaxId = ReadString(reader, 11),
        Phone = ReadString(reader, 12), Mobile = ReadString(reader, 13),
        PersonalEmail = ReadString(reader, 14), WorkEmail = ReadString(reader, 15),
        AddressPresent = ReadString(reader, 16), AddressPermanent = ReadString(reader, 17),
        EmergencyContactName = ReadString(reader, 18), EmergencyContactPhone = ReadString(reader, 19),
        DepartmentId = ReadGuidOrNull(reader, 20), DepartmentName = ReadString(reader, 21),
        DesignationId = ReadGuidOrNull(reader, 22), DesignationName = ReadString(reader, 23),
        Branch = ReadString(reader, 24), ReportsToId = ReadGuidOrNull(reader, 25),
        CostCenter = ReadString(reader, 26), HireDate = ReadString(reader, 27) ?? string.Empty,
        EmploymentType = ReadString(reader, 28) ?? HrEmploymentTypes.FullTime,
        Status = ReadString(reader, 29) ?? HrEmployeeStatuses.Active,
        TerminationDate = ReadString(reader, 30), TerminationReason = ReadString(reader, 31),
        SalaryMode = ReadString(reader, 32) ?? HrSalaryModes.Bank, BankName = ReadString(reader, 33),
        BankAccountNo = ReadString(reader, 34), BankIban = ReadString(reader, 35),
        BaseSalary = ReadDecimal(reader, 36),
        CurrencyCode = ReadString(reader, 37) ?? string.Empty, UserId = ReadString(reader, 38),
        Notes = ReadString(reader, 39)
    };

    // ==================================================================
    // Attendance
    // ==================================================================

    public async Task<IReadOnlyList<HrAttendanceRecord>> GetAttendanceAsync(string companyId, int year, int month, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var (from, to) = PeriodBounds(year, month);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT id, employee_id, attendance_date, status, in_time, out_time, overtime_hours, leave_application_id, notes FROM hr_attendance WHERE company_id = @company AND attendance_date >= @from AND attendance_date <= @to ORDER BY attendance_date, employee_id");
        Add(command, "@company", companyId.Trim());
        Add(command, "@from", from);
        Add(command, "@to", to);
        var result = new List<HrAttendanceRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadAttendance(reader));
        return result;
    }

    private static IEnumerable<string> LeaveDates(HrLeaveApplication app)
    {
        var from = DateOnly.Parse(app.FromDate, CultureInfo.InvariantCulture);
        var to = DateOnly.Parse(app.ToDate, CultureInfo.InvariantCulture);
        for (var day = from; day <= to; day = day.AddDays(1))
            yield return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>P1: attendance feeding a POSTED payroll period is
    /// frozen. Retroactive edits after posting would silently
    /// diverge the attendance register from the payslips and GL that
    /// were computed from it; reverse the run, correct, regenerate.</summary>
    private async Task GuardAttendancePeriodOpenAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        IEnumerable<string> dates, CancellationToken cancellationToken)
    {
        foreach (var date in dates.Distinct(StringComparer.Ordinal))
        {
            if (!DateOnly.TryParseExact(date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw new AppError(ErrorCodes.HrPayrollStateInvalid,
                    $"Attendance date '{date}' is not a valid yyyy-MM-dd date.", date);
            var posted = await CountAsync(connection, transaction,
                $"SELECT COUNT(*) FROM hr_payroll_runs WHERE company_id = @company AND period_year = @year AND period_month = @month AND status = 'Posted' AND {NotDeleted}",
                ("@company", companyId.Trim()), ("@year", (object)day.Year), ("@month", (object)day.Month)).ConfigureAwait(false);
            if (posted > 0)
                throw new AppError(ErrorCodes.HrAttendancePostedPeriod,
                    $"Attendance for {day:yyyy-MM-dd} falls in a posted payroll period and cannot be changed. Reverse the posted payroll run first.",
                    day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }

    public async Task SaveAttendanceBatchAsync(string companyId, IReadOnlyList<HrAttendanceRecord> records, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(records);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await GuardAttendancePeriodOpenAsync(connection, transaction, companyId,
                records.Select(r => r.AttendanceDate), cancellationToken).ConfigureAwait(false);
            foreach (var record in records)
            {
                // Leave rows owned by an approved application are not
                // overwritten by the bulk grid (they are leave, not entry).
                await using var command = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_attendance (id, company_id, employee_id, attendance_date, status, in_time, out_time, overtime_hours, notes, created_by, updated_by, updated_at)
                    VALUES (@id, @company, @emp, @date, @status, @in, @out, @ot, @notes, @actor, @actor, {NowExpr})
                    ON CONFLICT(company_id, employee_id, attendance_date) DO UPDATE SET
                        status = excluded.status, in_time = excluded.in_time, out_time = excluded.out_time,
                        overtime_hours = excluded.overtime_hours, notes = excluded.notes,
                        updated_by = excluded.updated_by, updated_at = excluded.updated_at
                    WHERE hr_attendance.leave_application_id IS NULL
                    """);
                Add(command, "@id", FormatGuid(record.Id == Guid.Empty ? Guid.NewGuid() : record.Id));
                Add(command, "@company", companyId.Trim());
                Add(command, "@emp", FormatGuid(record.EmployeeId));
                Add(command, "@date", record.AttendanceDate.Trim());
                Add(command, "@status", record.Status.Trim());
                Add(command, "@in", (object?)NullIfBlank(record.InTime) ?? DBNull.Value);
                Add(command, "@out", (object?)NullIfBlank(record.OutTime) ?? DBNull.Value);
                Add(command, "@ot", record.OvertimeHours);
                Add(command, "@notes", (object?)NullIfBlank(record.Notes) ?? DBNull.Value);
                Add(command, "@actor", userId.Trim());
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrAttendanceSummaryRow>> GetAttendanceSummaryAsync(string companyId, int year, int month, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var records = await GetAttendanceAsync(companyId, year, month, cancellationToken).ConfigureAwait(false);
        var employees = await GetEmployeesAsync(companyId, null, cancellationToken).ConfigureAwait(false);
        var byEmployee = records.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<HrAttendanceSummaryRow>();
        foreach (var employee in employees)
        {
            if (!byEmployee.TryGetValue(employee.Id, out var rows)) rows = new List<HrAttendanceRecord>();
            result.Add(new HrAttendanceSummaryRow(employee.Id, employee.EmployeeCode, employee.FullName,
                rows.Count(r => r.Status == HrAttendanceStatuses.Present),
                rows.Count(r => r.Status == HrAttendanceStatuses.Absent),
                rows.Count(r => r.Status == HrAttendanceStatuses.Late),
                rows.Count(r => r.Status == HrAttendanceStatuses.Leave),
                rows.Count(r => r.Status == HrAttendanceStatuses.HalfDay),
                rows.Sum(r => r.OvertimeHours)));
        }
        return result;
    }

    private static HrAttendanceRecord ReadAttendance(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), EmployeeId = ReadGuid(reader, 1),
        AttendanceDate = ReadString(reader, 2) ?? string.Empty, Status = ReadString(reader, 3) ?? HrAttendanceStatuses.Present,
        InTime = ReadString(reader, 4), OutTime = ReadString(reader, 5),
        OvertimeHours = ReadDecimal(reader, 6), LeaveApplicationId = ReadGuidOrNull(reader, 7),
        Notes = ReadString(reader, 8)
    };

    // ==================================================================
    // Leave
    // ==================================================================

    public async Task<IReadOnlyList<HrLeaveType>> GetLeaveTypesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureLeaveTypesAsync(connection, null, companyId, "system", cancellationToken).ConfigureAwait(false);
        return await LoadLeaveTypesAsync(connection, null, companyId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<HrLeaveType>> LoadLeaveTypesAsync(DbConnection connection, DbTransaction? transaction, string companyId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT id, code, name_en, name_ar, annual_days, is_paid, is_carry_forward, max_carry_forward, is_active FROM hr_leave_types WHERE company_id = @company AND {NotDeleted} ORDER BY code");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrLeaveType>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrLeaveType
            {
                Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                AnnualDays = ReadDecimal(reader, 4), IsPaid = ReadBool(reader, 5),
                IsCarryForward = ReadBool(reader, 6), MaxCarryForward = ReadDecimal(reader, 7),
                IsActive = ReadBool(reader, 8)
            });
        return result;
    }

    /// <summary>Seeds the design's neutral defaults on first use
    /// (ANNUAL 30 paid / SICK 15 paid / UNPAID unpaid / EMERGENCY 5
    /// paid). Editable data — no code depends on the codes.</summary>
    private async Task EnsureLeaveTypesAsync(DbConnection connection, DbTransaction? outerTransaction, string companyId, string userId, CancellationToken cancellationToken)
    {
        if (await CountAsync(connection, outerTransaction,
                $"SELECT COUNT(*) FROM hr_leave_types WHERE company_id = @company AND {NotDeleted}",
                ("@company", companyId.Trim())).ConfigureAwait(false) > 0)
            return;
        var ownTransaction = outerTransaction is null;
        var transaction = outerTransaction ?? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var (code, name, days, paid) in new[]
            {
                ("ANNUAL", "Annual Leave", 30m, true), ("SICK", "Sick Leave", 15m, true),
                ("UNPAID", "Unpaid Leave", 0m, false), ("EMERGENCY", "Emergency Leave", 5m, true)
            })
            {
                await using var insert = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_leave_types (id, company_id, code, name_en, name_ar, annual_days, is_paid, is_carry_forward, max_carry_forward, is_active, is_deleted, created_by)
                    VALUES (@id, @company, @code, @name, @name, @days, @paid, {BoolFalse}, 0, {BoolTrue}, {BoolFalse}, @actor)
                    """);
                Add(insert, "@id", FormatGuid(Guid.NewGuid()));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@code", code);
                Add(insert, "@name", name);
                Add(insert, "@days", days);
                Add(insert, "@paid", Bool(paid));
                Add(insert, "@actor", userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            if (ownTransaction) await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (ownTransaction) await RollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        finally { if (ownTransaction) await transaction.DisposeAsync().ConfigureAwait(false); }
    }

    public async Task SaveLeaveTypeAsync(string companyId, HrLeaveType leaveType, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(leaveType);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_leave_types WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", leaveType.Code.Trim()), ("@id", FormatGuid(leaveType.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Leave type code '{leaveType.Code.Trim()}' already exists for this company.", leaveType.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_leave_types", leaveType.Id, companyId, userId,
                new[]
                {
                    ("code", (object?)leaveType.Code.Trim()), ("name_en", (object)leaveType.NameEn.Trim()),
                    ("name_ar", (object)leaveType.NameAr.Trim()), ("annual_days", (object)leaveType.AnnualDays),
                    ("is_paid", Bool(leaveType.IsPaid)), ("is_carry_forward", Bool(leaveType.IsCarryForward)),
                    ("max_carry_forward", (object)leaveType.MaxCarryForward), ("is_active", Bool(leaveType.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteLeaveTypeAsync(string companyId, Guid leaveTypeId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SoftDeleteAsync(connection, transaction, "hr_leave_types", companyId, leaveTypeId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrLeaveBalance>> GetLeaveBalancesAsync(string companyId, int year, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT b.id, b.employee_id, e.employee_code, e.first_name, e.middle_name, e.last_name,
                   b.leave_type_id, t.code, t.name_en, b.year, b.allocated_days, b.used_days
            FROM hr_leave_balances b
            JOIN hr_employees e ON e.id = b.employee_id
            JOIN hr_leave_types t ON t.id = b.leave_type_id
            WHERE b.company_id = @company AND b.year = @year
            ORDER BY e.employee_code, t.code
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@year", year);
        var result = new List<HrLeaveBalance>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrLeaveBalance
            {
                Id = ReadGuid(reader, 0), EmployeeId = ReadGuid(reader, 1),
                EmployeeCode = ReadString(reader, 2),
                EmployeeName = string.Join(" ", new[] { ReadString(reader, 3), ReadString(reader, 4), ReadString(reader, 5) }.Where(p => !string.IsNullOrWhiteSpace(p))),
                LeaveTypeId = ReadGuid(reader, 6), LeaveTypeCode = ReadString(reader, 7),
                LeaveTypeName = ReadString(reader, 8), Year = Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
                AllocatedDays = ReadDecimal(reader, 10), UsedDays = ReadDecimal(reader, 11)
            });
        return result;
    }

    public async Task AllocateLeaveAsync(string companyId, Guid employeeId, Guid leaveTypeId, int year, decimal allocatedDays, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Carry-forward (Dynamics/Frappe HR): a type flagged
            // IsCarryForward brings the prior year's unused balance
            // into this allocation, capped at MaxCarryForward when
            // positive (0 = no cap). Re-allocating the same year is
            // idempotent because the carry reads only the prior year.
            var carry = 0m;
            var types = await LoadLeaveTypesAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var type = types.FirstOrDefault(t => t.Id == leaveTypeId);
            if (type is { IsCarryForward: true })
            {
                var priorUnused = await ScalarDecimalAsync(connection, transaction,
                    "SELECT COALESCE(MAX(allocated_days - used_days), 0) FROM hr_leave_balances WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(employeeId)),
                    ("@type", FormatGuid(leaveTypeId)), ("@year", year - 1)).ConfigureAwait(false);
                carry = Math.Max(0m, priorUnused);
                if (type.MaxCarryForward > 0) carry = Math.Min(carry, type.MaxCarryForward);
            }
            allocatedDays += carry;
            await using var command = CreateCommand(connection, transaction, $"""
                INSERT INTO hr_leave_balances (id, company_id, employee_id, leave_type_id, year, allocated_days, used_days, created_by, updated_by, updated_at)
                VALUES (@id, @company, @emp, @type, @year, @days, 0, @actor, @actor, {NowExpr})
                ON CONFLICT(company_id, employee_id, leave_type_id, year) DO UPDATE SET
                    allocated_days = excluded.allocated_days, updated_by = excluded.updated_by, updated_at = excluded.updated_at
                """);
            Add(command, "@id", FormatGuid(Guid.NewGuid()));
            Add(command, "@company", companyId.Trim());
            Add(command, "@emp", FormatGuid(employeeId));
            Add(command, "@type", FormatGuid(leaveTypeId));
            Add(command, "@year", year);
            Add(command, "@days", allocatedDays);
            Add(command, "@actor", userId.Trim());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    private const string LeaveAppSelect = """
        SELECT a.id, a.employee_id, e.employee_code, e.first_name, e.middle_name, e.last_name,
               a.leave_type_id, t.code, t.name_en, t.is_paid, a.from_date, a.to_date, a.total_days,
               a.half_day, a.reason, a.status, a.decided_by, a.decided_at, a.decision_notes
        FROM hr_leave_applications a
        JOIN hr_employees e ON e.id = a.employee_id
        JOIN hr_leave_types t ON t.id = a.leave_type_id
        """;

    public async Task<IReadOnlyList<HrLeaveApplication>> GetLeaveApplicationsAsync(string companyId, string? status = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var statusFilter = string.IsNullOrWhiteSpace(status) ? string.Empty : " AND a.status = @status";
        await using var command = CreateCommand(connection, null,
            LeaveAppSelect + $" WHERE a.company_id = @company AND a.{NotDeleted}{statusFilter} ORDER BY a.from_date DESC, e.employee_code");
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(status)) Add(command, "@status", status.Trim());
        var result = new List<HrLeaveApplication>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadLeaveApplication(reader));
        return result;
    }

    private async Task<HrLeaveApplication?> LoadLeaveApplicationAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid applicationId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            LeaveAppSelect + $" WHERE a.company_id = @company AND a.id = @id AND a.{NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLeaveApplication(reader) : null;
    }

    private static HrLeaveApplication ReadLeaveApplication(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), EmployeeId = ReadGuid(reader, 1), EmployeeCode = ReadString(reader, 2),
        EmployeeName = string.Join(" ", new[] { ReadString(reader, 3), ReadString(reader, 4), ReadString(reader, 5) }.Where(p => !string.IsNullOrWhiteSpace(p))),
        LeaveTypeId = ReadGuid(reader, 6), LeaveTypeCode = ReadString(reader, 7), LeaveTypeName = ReadString(reader, 8),
        LeaveTypeIsPaid = ReadBool(reader, 9), FromDate = ReadString(reader, 10) ?? string.Empty,
        ToDate = ReadString(reader, 11) ?? string.Empty, TotalDays = ReadDecimal(reader, 12),
        HalfDay = ReadBool(reader, 13), Reason = ReadString(reader, 14),
        Status = ReadString(reader, 15) ?? HrLeaveStatuses.Open, DecidedBy = ReadString(reader, 16),
        DecidedAt = ReadString(reader, 17), DecisionNotes = ReadString(reader, 18)
    };

    public async Task SaveLeaveApplicationAsync(string companyId, HrLeaveApplication application, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(application);
        application.TotalDays = HrLeaveApplication.ComputeDays(application.FromDate, application.ToDate, application.HalfDay);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await LoadLeaveApplicationAsync(connection, transaction, companyId, application.Id, cancellationToken).ConfigureAwait(false);
            if (existing is not null && existing.Status != HrLeaveStatuses.Open)
                throw new AppError(ErrorCodes.HrLeaveStateInvalid,
                    $"A leave application in status '{existing.Status}' can no longer be edited.", existing.Status);
            await UpsertAsync(connection, transaction, "hr_leave_applications", application.Id, companyId, userId,
                new[]
                {
                    ("employee_id", FormatGuid(application.EmployeeId)),
                    ("leave_type_id", FormatGuid(application.LeaveTypeId)),
                    ("from_date", (object)application.FromDate.Trim()), ("to_date", (object)application.ToDate.Trim()),
                    ("total_days", (object)application.TotalDays), ("half_day", Bool(application.HalfDay)),
                    ("reason", (object?)NullIfBlank(application.Reason)),
                    ("status", (object)HrLeaveStatuses.Open)
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task ApproveLeaveAsync(string companyId, Guid applicationId, bool allowOverride, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var app = await LoadLeaveApplicationAsync(connection, transaction, companyId, applicationId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrLeaveStateInvalid, "Leave application was not found for this company.");
            if (app.Status != HrLeaveStatuses.Open)
                throw new AppError(ErrorCodes.HrLeaveStateInvalid,
                    $"Only an Open leave application can be approved (current status: '{app.Status}').", app.Status);
            await GuardAttendancePeriodOpenAsync(connection, transaction, companyId,
                LeaveDates(app), cancellationToken).ConfigureAwait(false);

            // One employee cannot be on two approved leaves at once:
            // overlapping approvals double-deducted the balance and
            // the second overwrote the first's attendance rows, so
            // cancelling it erased leave that was still approved.
            if (await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_leave_applications WHERE company_id = @company AND employee_id = @emp AND id <> @id AND status = 'Approved' AND from_date <= @to AND to_date >= @from",
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(app.EmployeeId)),
                    ("@id", FormatGuid(app.Id)), ("@to", app.ToDate), ("@from", app.FromDate)).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrLeaveOverlap,
                    $"Employee '{app.EmployeeCode}' already has approved leave overlapping {app.FromDate} to {app.ToDate}.",
                    app.EmployeeCode ?? string.Empty);

            // Deduct per calendar year: a leave crossing 31 Dec
            // checks and deducts each year's balance for that
            // year's days only.
            foreach (var (year, segmentDays) in app.DaysByYear())
            {
                var balance = await ScalarDecimalAsync(connection, transaction,
                    "SELECT COALESCE(allocated_days - used_days, 0) FROM hr_leave_balances WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(app.EmployeeId)),
                    ("@type", FormatGuid(app.LeaveTypeId)), ("@year", year)).ConfigureAwait(false);
                var hasRow = await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_leave_balances WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(app.EmployeeId)),
                    ("@type", FormatGuid(app.LeaveTypeId)), ("@year", year)).ConfigureAwait(false) > 0;
                if (!hasRow) balance = 0m;
                if (segmentDays > balance && !allowOverride)
                    throw new AppError(ErrorCodes.HrLeaveBalanceInsufficient,
                        $"Leave balance is insufficient in {year}: {segmentDays} day(s) requested against a balance of {balance} day(s). Approving beyond the balance requires the HR.LEAVE.OVERRIDE permission.", app.EmployeeCode ?? string.Empty);
                if (!hasRow)
                {
                    var annual = await ScalarDecimalAsync(connection, transaction,
                        "SELECT annual_days FROM hr_leave_types WHERE company_id = @company AND id = @type",
                        ("@company", companyId.Trim()), ("@type", FormatGuid(app.LeaveTypeId))).ConfigureAwait(false);
                    await using var create = CreateCommand(connection, transaction, $"""
                        INSERT INTO hr_leave_balances (id, company_id, employee_id, leave_type_id, year, allocated_days, used_days, created_by)
                        VALUES (@id, @company, @emp, @type, @year, @alloc, 0, @actor)
                        """);
                    Add(create, "@id", FormatGuid(Guid.NewGuid()));
                    Add(create, "@company", companyId.Trim());
                    Add(create, "@emp", FormatGuid(app.EmployeeId));
                    Add(create, "@type", FormatGuid(app.LeaveTypeId));
                    Add(create, "@year", year);
                    Add(create, "@alloc", annual);
                    Add(create, "@actor", userId.Trim());
                    await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_leave_balances SET used_days = used_days + @days, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@days", (object)segmentDays), ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                    ("@emp", FormatGuid(app.EmployeeId)), ("@type", FormatGuid(app.LeaveTypeId)), ("@year", (object)year)).ConfigureAwait(false);
            }

            // Attendance: one Leave row per application day (a half-day
            // application writes a HalfDay row), owned by the application.
            var from = DateOnly.Parse(app.FromDate, CultureInfo.InvariantCulture);
            var to = DateOnly.Parse(app.ToDate, CultureInfo.InvariantCulture);
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                await using var upsert = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_attendance (id, company_id, employee_id, attendance_date, status, leave_application_id, created_by)
                    VALUES (@id, @company, @emp, @date, @status, @app, @actor)
                    ON CONFLICT(company_id, employee_id, attendance_date) DO UPDATE SET
                        status = excluded.status, leave_application_id = excluded.leave_application_id
                    """);
                Add(upsert, "@id", FormatGuid(Guid.NewGuid()));
                Add(upsert, "@company", companyId.Trim());
                Add(upsert, "@emp", FormatGuid(app.EmployeeId));
                Add(upsert, "@date", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(upsert, "@status", app.HalfDay && from == to ? HrAttendanceStatuses.HalfDay : HrAttendanceStatuses.Leave);
                Add(upsert, "@app", FormatGuid(app.Id));
                Add(upsert, "@actor", userId.Trim());
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await ExecAsync(connection, transaction,
                $"UPDATE hr_leave_applications SET status = @status, decided_by = @actor, decided_at = {NowExpr}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@status", (object)HrLeaveStatuses.Approved), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(app.Id))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task RejectLeaveAsync(string companyId, Guid applicationId, string? notes, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var app = await LoadLeaveApplicationAsync(connection, transaction, companyId, applicationId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrLeaveStateInvalid, "Leave application was not found for this company.");
            if (app.Status != HrLeaveStatuses.Open)
                throw new AppError(ErrorCodes.HrLeaveStateInvalid,
                    $"Only an Open leave application can be rejected (current status: '{app.Status}').", app.Status);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_leave_applications SET status = @status, decided_by = @actor, decided_at = {NowExpr}, decision_notes = @notes, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@status", (object)HrLeaveStatuses.Rejected), ("@actor", (object)userId.Trim()),
                ("@notes", (object?)NullIfBlank(notes) ?? DBNull.Value), ("@company", companyId.Trim()),
                ("@id", FormatGuid(app.Id))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task CancelLeaveAsync(string companyId, Guid applicationId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var app = await LoadLeaveApplicationAsync(connection, transaction, companyId, applicationId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrLeaveStateInvalid, "Leave application was not found for this company.");
            if (app.Status is not (HrLeaveStatuses.Open or HrLeaveStatuses.Approved))
                throw new AppError(ErrorCodes.HrLeaveStateInvalid,
                    $"A leave application in status '{app.Status}' cannot be cancelled.", app.Status);
            if (app.Status == HrLeaveStatuses.Approved)
            {
                await GuardAttendancePeriodOpenAsync(connection, transaction, companyId,
                    LeaveDates(app), cancellationToken).ConfigureAwait(false);
                foreach (var (year, segmentDays) in app.DaysByYear())
                    await ExecAsync(connection, transaction,
                        $"UPDATE hr_leave_balances SET used_days = used_days - @days, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                        ("@days", (object)segmentDays), ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                        ("@emp", FormatGuid(app.EmployeeId)), ("@type", FormatGuid(app.LeaveTypeId)), ("@year", (object)year)).ConfigureAwait(false);
                await ExecAsync(connection, transaction,
                    "DELETE FROM hr_attendance WHERE company_id = @company AND leave_application_id = @app",
                    ("@company", companyId.Trim()), ("@app", FormatGuid(app.Id))).ConfigureAwait(false);
            }
            await ExecAsync(connection, transaction,
                $"UPDATE hr_leave_applications SET status = @status, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@status", (object)HrLeaveStatuses.Cancelled), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(app.Id))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    // ==================================================================
    // Salary components / structures / assignments
    // ==================================================================

    public async Task<IReadOnlyList<HrSalaryComponent>> GetComponentsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureComponentsAsync(connection, null, companyId, "system", cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, kind, default_calc_type, default_amount, default_percent, default_formula, default_slab_table_id, is_active FROM hr_salary_components WHERE company_id = @company AND {NotDeleted} ORDER BY kind, code");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrSalaryComponent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrSalaryComponent
            {
                Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                Kind = ReadString(reader, 4) ?? HrComponentKinds.Earning,
                DefaultCalcType = ReadString(reader, 5) ?? HrCalcTypes.Fixed,
                DefaultAmount = ReadDecimal(reader, 6), DefaultPercent = ReadDecimal(reader, 7),
                DefaultFormula = ReadString(reader, 8), DefaultSlabTableId = ReadGuidOrNull(reader, 9),
                IsActive = ReadBool(reader, 10)
            });
        return result;
    }

    /// <summary>Seeds the neutral starter catalog on first use — all
    /// rates ZERO in data; the company sets its own percentages
    /// (social-insurance-style deductions are configuration, not law).</summary>
    private async Task EnsureComponentsAsync(DbConnection connection, DbTransaction? outerTransaction, string companyId, string userId, CancellationToken cancellationToken)
    {
        if (await CountAsync(connection, outerTransaction,
                $"SELECT COUNT(*) FROM hr_salary_components WHERE company_id = @company AND {NotDeleted}",
                ("@company", companyId.Trim())).ConfigureAwait(false) > 0)
            return;
        var ownTransaction = outerTransaction is null;
        var transaction = outerTransaction ?? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var (code, name, kind, calc) in new[]
            {
                ("HOUSING", "Housing Allowance", HrComponentKinds.Earning, HrCalcTypes.PercentOfBase),
                ("TRANSPORT", "Transport Allowance", HrComponentKinds.Earning, HrCalcTypes.Fixed),
                ("SOCIAL", "Social Insurance (Employee)", HrComponentKinds.Deduction, HrCalcTypes.PercentOfBase),
                ("TAX", "Income Tax", HrComponentKinds.Deduction, HrCalcTypes.PercentOfGross),
                ("SOCIAL_ER", "Social Insurance (Employer)", HrComponentKinds.Employer, HrCalcTypes.PercentOfBase)
            })
            {
                await using var insert = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_salary_components (id, company_id, code, name_en, name_ar, kind, default_calc_type, default_amount, default_percent, is_active, is_deleted, created_by)
                    VALUES (@id, @company, @code, @name, @name, @kind, @calc, 0, 0, {BoolTrue}, {BoolFalse}, @actor)
                    """);
                Add(insert, "@id", FormatGuid(Guid.NewGuid()));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@code", code);
                Add(insert, "@name", name);
                Add(insert, "@kind", kind);
                Add(insert, "@calc", calc);
                Add(insert, "@actor", userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            if (ownTransaction) await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (ownTransaction) await RollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        finally { if (ownTransaction) await transaction.DisposeAsync().ConfigureAwait(false); }
    }

    public async Task SaveComponentAsync(string companyId, HrSalaryComponent component, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(component);
        ValidateCalc(component.DefaultCalcType, component.DefaultFormula, component.DefaultSlabTableId, component.Code);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_salary_components WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", component.Code.Trim()), ("@id", FormatGuid(component.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Salary component code '{component.Code.Trim()}' already exists for this company.", component.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_salary_components", component.Id, companyId, userId,
                new[]
                {
                    ("code", (object?)component.Code.Trim()), ("name_en", (object)component.NameEn.Trim()),
                    ("name_ar", (object)component.NameAr.Trim()), ("kind", (object)component.Kind.Trim()),
                    ("default_calc_type", (object)component.DefaultCalcType.Trim()),
                    ("default_amount", (object)component.DefaultAmount), ("default_percent", (object)component.DefaultPercent),
                    ("default_formula", (object?)NullIfBlank(component.DefaultFormula)),
                    ("default_slab_table_id", (object?)NullGuid(component.DefaultSlabTableId)),
                    ("is_active", Bool(component.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteComponentAsync(string companyId, Guid componentId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SoftDeleteAsync(connection, transaction, "hr_salary_components", companyId, componentId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrSalaryStructure>> GetStructuresAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, applies_to, is_active FROM hr_salary_structures WHERE company_id = @company AND {NotDeleted} ORDER BY code");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrSalaryStructure>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(new HrSalaryStructure
                {
                    Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                    NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                    AppliesTo = ReadString(reader, 4) ?? "Employee", IsActive = ReadBool(reader, 5)
                });
        }
        foreach (var structure in result)
            structure.Lines = await LoadStructureLinesAsync(connection, null, structure.Id, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<List<HrStructureLine>> LoadStructureLinesAsync(DbConnection connection, DbTransaction? transaction, Guid structureId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, """
            SELECT l.id, l.component_id, c.code, c.name_en, c.kind, l.line_no, l.calc_type, l.amount, l.percent, l.formula, l.slab_table_id, s.code, l.account_code, l.is_active
            FROM hr_salary_structure_lines l
            JOIN hr_salary_components c ON c.id = l.component_id
            LEFT JOIN hr_tax_slab_tables s ON s.id = l.slab_table_id
            WHERE l.structure_id = @structure ORDER BY l.line_no
            """);
        Add(command, "@structure", FormatGuid(structureId));
        var result = new List<HrStructureLine>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrStructureLine
            {
                Id = ReadGuid(reader, 0), ComponentId = ReadGuid(reader, 1),
                ComponentCode = ReadString(reader, 2), ComponentName = ReadString(reader, 3),
                Kind = ReadString(reader, 4) ?? HrComponentKinds.Earning,
                LineNo = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                CalcType = ReadString(reader, 6) ?? HrCalcTypes.Fixed,
                Amount = ReadDecimal(reader, 7), Percent = ReadDecimal(reader, 8),
                Formula = ReadString(reader, 9), SlabTableId = ReadGuidOrNull(reader, 10),
                SlabTableCode = ReadString(reader, 11),
                AccountCode = ReadString(reader, 12), IsActive = ReadBool(reader, 13)
            });
        return result;
    }

    public async Task SaveStructureAsync(string companyId, HrSalaryStructure structure, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(structure);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_salary_structures WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", structure.Code.Trim()), ("@id", FormatGuid(structure.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Salary structure code '{structure.Code.Trim()}' already exists for this company.", structure.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_salary_structures", structure.Id, companyId, userId,
                new[]
                {
                    ("code", (object?)structure.Code.Trim()), ("name_en", (object)structure.NameEn.Trim()),
                    ("name_ar", (object)structure.NameAr.Trim()), ("applies_to", (object)structure.AppliesTo.Trim()),
                    ("is_active", Bool(structure.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                "DELETE FROM hr_salary_structure_lines WHERE structure_id = @structure",
                ("@structure", FormatGuid(structure.Id))).ConfigureAwait(false);
            var lineNo = 0;
            foreach (var line in structure.Lines)
            {
                ValidateCalc(line.CalcType, line.Formula, line.SlabTableId, line.ComponentCode ?? line.ComponentId.ToString());
                if (line.CalcType == HrCalcTypes.Slab && line.SlabTableId is Guid slabId
                    && await CountAsync(connection, transaction,
                        $"SELECT COUNT(*) FROM hr_tax_slab_tables WHERE company_id = @company AND id = @id AND {NotDeleted}",
                        ("@company", companyId.Trim()), ("@id", FormatGuid(slabId))).ConfigureAwait(false) == 0)
                    throw new AppError(ErrorCodes.HrSlabInvalid,
                        "The slab table chosen for a structure line does not exist for this company.");
                line.LineNo = ++lineNo;
                if (line.Id == Guid.Empty) line.Id = Guid.NewGuid();
                await using var insert = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_salary_structure_lines (id, structure_id, component_id, line_no, calc_type, amount, percent, formula, slab_table_id, account_code, is_active)
                    VALUES (@id, @structure, @component, @no, @calc, @amount, @percent, @formula, @slab, @account, @active)
                    """);
                Add(insert, "@id", FormatGuid(line.Id));
                Add(insert, "@structure", FormatGuid(structure.Id));
                Add(insert, "@component", FormatGuid(line.ComponentId));
                Add(insert, "@no", line.LineNo);
                Add(insert, "@calc", line.CalcType.Trim());
                Add(insert, "@amount", line.Amount);
                Add(insert, "@percent", line.Percent);
                Add(insert, "@formula", (object?)NullIfBlank(line.Formula) ?? DBNull.Value);
                Add(insert, "@slab", (object?)NullGuid(line.SlabTableId) ?? DBNull.Value);
                Add(insert, "@account", (object?)NullIfBlank(line.AccountCode) ?? DBNull.Value);
                Add(insert, "@active", Bool(line.IsActive));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteStructureAsync(string companyId, Guid structureId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_employee_salary WHERE company_id = @company AND structure_id = @id AND is_active = {BoolTrue}",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(structureId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This salary structure still has active assignments and cannot be deleted.");
            await SoftDeleteAsync(connection, transaction, "hr_salary_structures", companyId, structureId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrSalaryAssignment>> GetAssignmentsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT a.id, a.employee_id, a.designation_id, a.structure_id, s.code, a.base_salary, a.currency_code, a.from_date, a.to_date, a.is_active
            FROM hr_employee_salary a
            JOIN hr_salary_structures s ON s.id = a.structure_id
            WHERE a.company_id = @company ORDER BY a.from_date DESC
            """);
        Add(command, "@company", companyId.Trim());
        var result = new List<HrSalaryAssignment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrSalaryAssignment
            {
                Id = ReadGuid(reader, 0), EmployeeId = ReadGuidOrNull(reader, 1),
                DesignationId = ReadGuidOrNull(reader, 2), StructureId = ReadGuid(reader, 3),
                StructureCode = ReadString(reader, 4), BaseSalary = ReadDecimal(reader, 5),
                CurrencyCode = ReadString(reader, 6) ?? string.Empty, FromDate = ReadString(reader, 7) ?? string.Empty,
                ToDate = ReadString(reader, 8), IsActive = ReadBool(reader, 9)
            });
        return result;
    }

    public async Task SaveAssignmentAsync(string companyId, HrSalaryAssignment assignment, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(assignment);
        if ((assignment.EmployeeId is null) == (assignment.DesignationId is null))
            throw new AppError(ErrorCodes.HrSalaryStructureInvalid,
                "A salary assignment targets exactly one employee or one designation.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (assignment.IsActive)
            {
                // One active assignment per target: deactivate the others.
                var targetColumn = assignment.EmployeeId is not null ? "employee_id" : "designation_id";
                var targetValue = FormatGuid((assignment.EmployeeId ?? assignment.DesignationId)!.Value);
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_employee_salary SET is_active = {BoolFalse}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND {targetColumn} = @target AND id <> @id AND is_active = {BoolTrue}",
                    ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                    ("@target", targetValue), ("@id", FormatGuid(assignment.Id))).ConfigureAwait(false);
            }
            await UpsertAsync(connection, transaction, "hr_employee_salary", assignment.Id, companyId, userId,
                new[]
                {
                    ("employee_id", (object?)NullGuid(assignment.EmployeeId)),
                    ("designation_id", (object?)NullGuid(assignment.DesignationId)),
                    ("structure_id", FormatGuid(assignment.StructureId)),
                    ("base_salary", (object)assignment.BaseSalary),
                    ("currency_code", (object)assignment.CurrencyCode.Trim().ToUpperInvariant()),
                    ("from_date", (object)assignment.FromDate.Trim()),
                    ("to_date", (object?)NullIfBlank(assignment.ToDate)),
                    ("is_active", Bool(assignment.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            if (assignment.EmployeeId is Guid employeeId && assignment.IsActive)
            {
                // The card's base/currency is a convenience copy of the
                // live assignment (design section 3.5) — keep them in sync.
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_employees SET base_salary = @base, currency_code = @currency, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @emp AND {NotDeleted}",
                    ("@base", (object)assignment.BaseSalary), ("@currency", (object)assignment.CurrencyCode.Trim().ToUpperInvariant()),
                    ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()), ("@emp", FormatGuid(employeeId))).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task DeactivateAssignmentAsync(string companyId, Guid assignmentId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employee_salary SET is_active = {BoolFalse}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()), ("@id", FormatGuid(assignmentId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    // ==================================================================
    // Payroll settings + slab tables (migration 148)
    // ==================================================================

    /// <summary>Shared calculation-kind validation for components and
    /// structure lines: known kind, parseable formula, slab chosen.</summary>
    private static void ValidateCalc(string calcType, string? formula, Guid? slabTableId, string owner)
    {
        if (!HrCalcTypes.All.Contains(calcType.Trim()))
            throw new AppError(ErrorCodes.HrFormulaInvalid,
                $"Unknown calculation type '{calcType}' for '{owner}'.", calcType);
        if (calcType.Trim() == HrCalcTypes.Formula)
        {
            var error = PayrollFormula.Validate(formula);
            if (error is not null)
                throw new AppError(ErrorCodes.HrFormulaInvalid, error, error);
        }
        if (calcType.Trim() == HrCalcTypes.Slab && slabTableId is null)
            throw new AppError(ErrorCodes.HrSlabInvalid,
                $"Component '{owner}' is slab-based but no slab table is chosen.", owner);
    }

    public async Task<HrPayrollSettings> GetPayrollSettingsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadPayrollSettingsAsync(connection, null, companyId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HrPayrollSettings> LoadPayrollSettingsAsync(DbConnection connection, DbTransaction? transaction, string companyId, CancellationToken cancellationToken)
    {
        var settings = new HrPayrollSettings();
        await using (var command = CreateCommand(connection, transaction,
            "SELECT divisor_mode, custom_divisor, eos_wage_basis, eos_expense_account, eos_payable_account FROM hr_payroll_settings WHERE company_id = @company"))
        {
            Add(command, "@company", companyId.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                settings.DivisorMode = ReadString(reader, 0) ?? HrDivisorModes.Fixed30;
                settings.CustomDivisor = ReadDecimal(reader, 1);
                settings.EosWageBasis = ReadString(reader, 2) ?? HrEosWageBases.BaseSalary;
                settings.EosExpenseAccount = ReadString(reader, 3) ?? HrGlAccounts.SalaryExpense;
                settings.EosPayableAccount = ReadString(reader, 4) ?? HrGlAccounts.SalariesPayable;
            }
        }
        // EOS tiers are company data; absent rows keep the documented
        // configurable default (see HrEosTier.Defaults).
        var tiers = new List<HrEosTier>();
        await using (var command = CreateCommand(connection, transaction,
            "SELECT from_years, to_years, days_per_year FROM hr_eos_tiers WHERE company_id = @company ORDER BY line_no"))
        {
            Add(command, "@company", companyId.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                tiers.Add(new HrEosTier
                {
                    FromYears = ReadDecimal(reader, 0),
                    ToYears = reader.IsDBNull(1) ? null : ReadDecimal(reader, 1),
                    DaysPerYear = ReadDecimal(reader, 2)
                });
        }
        if (tiers.Count > 0) settings.EosTiers = tiers;
        return settings;
    }

    public async Task SavePayrollSettingsAsync(string companyId, HrPayrollSettings settings, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(settings);
        if (!HrDivisorModes.All.Contains(settings.DivisorMode.Trim()))
            throw new AppError(ErrorCodes.HrPayrollSettingsInvalid,
                $"Unknown divisor mode '{settings.DivisorMode}'.", settings.DivisorMode);
        if (settings.DivisorMode.Trim() == HrDivisorModes.Custom && settings.CustomDivisor <= 0)
            throw new AppError(ErrorCodes.HrPayrollSettingsInvalid,
                "A custom payroll divisor must be greater than zero.");
        if (settings.ValidateEos() is string eosError)
            throw new AppError(ErrorCodes.HrPayrollSettingsInvalid, eosError, eosError);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var exists = await CountAsync(connection, transaction,
                "SELECT COUNT(*) FROM hr_payroll_settings WHERE company_id = @company",
                ("@company", companyId.Trim())).ConfigureAwait(false) > 0;
            if (exists)
            {
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_payroll_settings SET divisor_mode = @mode, custom_divisor = @divisor, eos_wage_basis = @basis, eos_expense_account = @expense, eos_payable_account = @payable, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company",
                    ("@mode", (object)settings.DivisorMode.Trim()), ("@divisor", (object)settings.CustomDivisor),
                    ("@basis", (object)settings.EosWageBasis.Trim()),
                    ("@expense", (object)settings.EosExpenseAccount.Trim()),
                    ("@payable", (object)settings.EosPayableAccount.Trim()),
                    ("@actor", (object)userId.Trim()), ("@company", (object)companyId.Trim())).ConfigureAwait(false);
            }
            else
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO hr_payroll_settings (company_id, divisor_mode, custom_divisor, eos_wage_basis, eos_expense_account, eos_payable_account, updated_by) VALUES (@company, @mode, @divisor, @basis, @expense, @payable, @actor)");
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@mode", settings.DivisorMode.Trim());
                Add(insert, "@divisor", settings.CustomDivisor);
                Add(insert, "@basis", settings.EosWageBasis.Trim());
                Add(insert, "@expense", settings.EosExpenseAccount.Trim());
                Add(insert, "@payable", settings.EosPayableAccount.Trim());
                Add(insert, "@actor", userId.Trim());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await ExecAsync(connection, transaction,
                "DELETE FROM hr_eos_tiers WHERE company_id = @company",
                ("@company", companyId.Trim())).ConfigureAwait(false);
            var lineNo = 0;
            foreach (var tier in settings.EosTiers.OrderBy(t => t.FromYears))
            {
                await using var tierInsert = CreateCommand(connection, transaction,
                    "INSERT INTO hr_eos_tiers (id, company_id, line_no, from_years, to_years, days_per_year) VALUES (@id, @company, @no, @from, @to, @days)");
                Add(tierInsert, "@id", FormatGuid(Guid.NewGuid()));
                Add(tierInsert, "@company", companyId.Trim());
                Add(tierInsert, "@no", ++lineNo);
                Add(tierInsert, "@from", tier.FromYears);
                Add(tierInsert, "@to", (object?)tier.ToYears ?? DBNull.Value);
                Add(tierInsert, "@days", tier.DaysPerYear);
                await tierInsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<HrTaxSlabTable>> GetSlabTablesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadSlabTablesAsync(connection, null, companyId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<HrTaxSlabTable>> LoadSlabTablesAsync(DbConnection connection, DbTransaction? transaction, string companyId, CancellationToken cancellationToken)
    {
        var result = new List<HrTaxSlabTable>();
        await using (var command = CreateCommand(connection, transaction,
            $"SELECT id, code, name_en, name_ar, is_active FROM hr_tax_slab_tables WHERE company_id = @company AND {NotDeleted} ORDER BY code"))
        {
            Add(command, "@company", companyId.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(new HrTaxSlabTable
                {
                    Id = ReadGuid(reader, 0), Code = ReadString(reader, 1) ?? string.Empty,
                    NameEn = ReadString(reader, 2) ?? string.Empty, NameAr = ReadString(reader, 3) ?? string.Empty,
                    IsActive = ReadBool(reader, 4)
                });
        }
        foreach (var table in result)
        {
            await using var command = CreateCommand(connection, transaction,
                "SELECT id, line_no, from_amount, to_amount, rate_percent FROM hr_tax_slab_bands WHERE slab_table_id = @table ORDER BY line_no");
            Add(command, "@table", FormatGuid(table.Id));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                table.Bands.Add(new HrTaxSlabBand
                {
                    Id = ReadGuid(reader, 0),
                    LineNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    FromAmount = ReadDecimal(reader, 2),
                    ToAmount = reader.IsDBNull(3) ? null : ReadDecimal(reader, 3),
                    RatePercent = ReadDecimal(reader, 4)
                });
        }
        return result;
    }

    public async Task SaveSlabTableAsync(string companyId, HrTaxSlabTable table, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(table);
        if (table.Validate() is string error)
            throw new AppError(ErrorCodes.HrSlabInvalid, error, error);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_tax_slab_tables WHERE company_id = @company AND code = @code AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@code", table.Code.Trim()), ("@id", FormatGuid(table.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterCodeDuplicate,
                    $"Slab table code '{table.Code.Trim()}' already exists for this company.", table.Code.Trim());
            await UpsertAsync(connection, transaction, "hr_tax_slab_tables", table.Id, companyId, userId,
                new[]
                {
                    ("code", (object?)table.Code.Trim()), ("name_en", (object)table.NameEn.Trim()),
                    ("name_ar", (object)table.NameAr.Trim()), ("is_active", Bool(table.IsActive))
                }, cancellationToken).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                "DELETE FROM hr_tax_slab_bands WHERE slab_table_id = @table",
                ("@table", FormatGuid(table.Id))).ConfigureAwait(false);
            var lineNo = 0;
            foreach (var band in table.Bands.OrderBy(b => b.FromAmount))
            {
                band.LineNo = ++lineNo;
                if (band.Id == Guid.Empty) band.Id = Guid.NewGuid();
                await using var insert = CreateCommand(connection, transaction, """
                    INSERT INTO hr_tax_slab_bands (id, slab_table_id, line_no, from_amount, to_amount, rate_percent)
                    VALUES (@id, @table, @no, @from, @to, @rate)
                    """);
                Add(insert, "@id", FormatGuid(band.Id));
                Add(insert, "@table", FormatGuid(table.Id));
                Add(insert, "@no", band.LineNo);
                Add(insert, "@from", band.FromAmount);
                Add(insert, "@to", (object?)band.ToAmount ?? DBNull.Value);
                Add(insert, "@rate", band.RatePercent);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task SoftDeleteSlabTableAsync(string companyId, Guid tableId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_salary_structure_lines WHERE slab_table_id = @id",
                    ("@id", FormatGuid(tableId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrMasterInUse,
                    "This slab table is used by a salary structure line and cannot be deleted.");
            await SoftDeleteAsync(connection, transaction, "hr_tax_slab_tables", companyId, tableId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Bank-payment rows for a POSTED run: bank-paid payslips
    /// with the employee's bank details. A draft run refuses — the
    /// file pays real money, so it reads final slips only.</summary>
    public async Task<IReadOnlyList<HrBankFileRow>> GetBankFileRowsAsync(string companyId, Guid runId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var run = await LoadRunAsync(connection, null, companyId, runId, false, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.HrBankFileInvalid, "The payroll run was not found for this company.");
        if (run.Status != HrPayrollStatuses.Posted)
            throw new AppError(ErrorCodes.HrBankFileInvalid,
                $"Payroll run {run.RunNo} is not posted; the bank file reads posted runs only.", run.RunNo);
        var result = new List<HrBankFileRow>();
        await using var command = CreateCommand(connection, null, """
            SELECT p.employee_code, p.employee_name, e.bank_name, e.bank_account_no, e.bank_iban, p.net_pay
            FROM hr_payslips p JOIN hr_employees e ON e.id = p.employee_id
            WHERE p.company_id = @company AND p.run_id = @run AND e.salary_mode = 'Bank'
            ORDER BY p.employee_code
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@run", FormatGuid(runId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new HrBankFileRow(
                ReadString(reader, 0) ?? string.Empty, ReadString(reader, 1) ?? string.Empty,
                ReadString(reader, 2), ReadString(reader, 3), ReadString(reader, 4),
                ReadDecimal(reader, 5), run.CurrencyCode, run.RunNo);
            if (string.IsNullOrWhiteSpace(row.BankAccountNo) && string.IsNullOrWhiteSpace(row.BankIban))
                throw new AppError(ErrorCodes.HrBankFileInvalid,
                    $"Employee '{row.EmployeeCode}' is bank-paid but has no bank account or IBAN.", row.EmployeeCode);
            result.Add(row);
        }
        return result;
    }

    // ==================================================================
    // Employee loans / advances (migration 152, stage 7)
    // ==================================================================

    private const string LoanSelect = """
        SELECT l.id, l.loan_no, l.employee_id, e.employee_code,
               e.first_name, e.middle_name, e.last_name, l.kind,
               l.principal, l.installment_amount,
               COALESCE((SELECT SUM(r.amount) FROM hr_loan_recoveries r
                         WHERE r.loan_id = l.id AND r.status = 'Posted'), 0),
               l.disbursement_date, l.first_recovery_date,
               l.receivable_account, l.payment_account, l.currency_code,
               l.status, l.journal_doc_no, l.notes
        FROM hr_employee_loans l
        JOIN hr_employees e ON e.id = l.employee_id
        """;

    private static HrEmployeeLoan ReadLoan(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), LoanNo = ReadString(reader, 1) ?? string.Empty,
        EmployeeId = ReadGuid(reader, 2), EmployeeCode = ReadString(reader, 3),
        EmployeeName = string.Join(" ", new[] { ReadString(reader, 4), ReadString(reader, 5), ReadString(reader, 6) }
            .Where(p => !string.IsNullOrWhiteSpace(p))),
        Kind = ReadString(reader, 7) ?? HrLoanKinds.Loan,
        Principal = ReadDecimal(reader, 8), InstallmentAmount = ReadDecimal(reader, 9),
        RecoveredAmount = ReadDecimal(reader, 10),
        DisbursementDate = ReadString(reader, 11) ?? string.Empty,
        FirstRecoveryDate = ReadString(reader, 12) ?? string.Empty,
        ReceivableAccount = ReadString(reader, 13) ?? HrGlAccounts.EmployeeAdvances,
        PaymentAccount = ReadString(reader, 14) ?? HrGlAccounts.Cash,
        CurrencyCode = ReadString(reader, 15) ?? string.Empty,
        Status = ReadString(reader, 16) ?? HrLoanStatuses.Active,
        JournalDocNo = ReadString(reader, 17), Notes = ReadString(reader, 18)
    };

    public async Task<IReadOnlyList<HrEmployeeLoan>> GetLoansAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            LoanSelect + $" WHERE l.company_id = @company AND l.{NotDeleted} ORDER BY l.disbursement_date DESC, l.loan_no");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrEmployeeLoan>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadLoan(reader));
        return result;
    }

    private async Task<HrEmployeeLoan?> LoadLoanAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid loanId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            LoanSelect + $" WHERE l.company_id = @company AND l.id = @id AND l.{NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(loanId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLoan(reader) : null;
    }

    /// <summary>Disburses one loan/advance: validation (HR-1015), the
    /// loan row and Dr receivable / Cr payment-account journal commit
    /// or roll back together, so a loan can never exist without its
    /// money movement (or the reverse).</summary>
    public async Task<string> CreateLoanAsync(string companyId, HrEmployeeLoan loan, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(loan);
        AppError Invalid(string message) => new(ErrorCodes.HrLoanInvalid, message, loan.LoanNo.Trim());
        if (string.IsNullOrWhiteSpace(loan.LoanNo)) throw Invalid("A loan number is required.");
        if (loan.EmployeeId == Guid.Empty) throw Invalid("A loan requires an employee.");
        if (!HrLoanKinds.All.Contains(loan.Kind)) throw Invalid($"Unknown loan kind '{loan.Kind}'.");
        if (loan.Principal <= 0) throw Invalid("Loan principal must be greater than zero.");
        if (loan.InstallmentAmount <= 0) throw Invalid("Loan installment must be greater than zero.");
        if (!DateOnly.TryParseExact(loan.DisbursementDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var disbursed))
            throw Invalid("A valid disbursement date is required.");
        if (!DateOnly.TryParseExact(loan.FirstRecoveryDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var firstRecovery))
            throw Invalid("A valid first recovery date is required.");
        if (firstRecovery < disbursed) throw Invalid("The first recovery cannot precede the disbursement.");
        var receivable = NullIfBlank(loan.ReceivableAccount) ?? HrGlAccounts.EmployeeAdvances;
        var payment = NullIfBlank(loan.PaymentAccount) ?? HrGlAccounts.Cash;
        if (string.Equals(receivable, payment, StringComparison.Ordinal))
            throw Invalid("The receivable and payment accounts must differ.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var employeeStatus = await ScalarStringAsync(connection, transaction,
                $"SELECT status FROM hr_employees WHERE company_id = @company AND id = @id AND {NotDeleted}",
                ("@company", companyId.Trim()), ("@id", FormatGuid(loan.EmployeeId))).ConfigureAwait(false)
                ?? throw Invalid("The loan's employee was not found for this company.");
            if (employeeStatus == HrEmployeeStatuses.Terminated)
                throw new AppError(ErrorCodes.HrEmployeeNotPayable,
                    "A terminated employee cannot receive a loan or advance.", loan.LoanNo.Trim());
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_employee_loans WHERE company_id = @company AND loan_no = @no AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@no", loan.LoanNo.Trim())).ConfigureAwait(false) > 0)
                throw Invalid($"Loan number '{loan.LoanNo.Trim()}' already exists for this company.");

            if (loan.Id == Guid.Empty) loan.Id = Guid.NewGuid();
            loan.ReceivableAccount = receivable;
            loan.PaymentAccount = payment;
            loan.Status = HrLoanStatuses.Active;
            await using (var insert = CreateCommand(connection, transaction, """
                INSERT INTO hr_employee_loans (id, company_id, loan_no, employee_id, kind, principal,
                    installment_amount, disbursement_date, first_recovery_date, receivable_account,
                    payment_account, currency_code, status, notes, created_by, updated_by)
                VALUES (@id, @company, @no, @emp, @kind, @principal, @installment, @disbursed,
                    @first, @receivable, @payment, @currency, 'Active', @notes, @actor, @actor)
                """))
            {
                Add(insert, "@id", FormatGuid(loan.Id));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@no", loan.LoanNo.Trim());
                Add(insert, "@emp", FormatGuid(loan.EmployeeId));
                Add(insert, "@kind", loan.Kind);
                Add(insert, "@principal", PayrollCalculator.Round(loan.Principal));
                Add(insert, "@installment", PayrollCalculator.Round(loan.InstallmentAmount));
                Add(insert, "@disbursed", loan.DisbursementDate.Trim());
                Add(insert, "@first", loan.FirstRecoveryDate.Trim());
                Add(insert, "@receivable", receivable);
                Add(insert, "@payment", payment);
                Add(insert, "@currency", CoCur.Normalize(loan.CurrencyCode));
                Add(insert, "@notes", (object?)NullIfBlank(loan.Notes) ?? DBNull.Value);
                Add(insert, "@actor", userId.Trim());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, disbursed,
                    $"Employee {loan.Kind.ToLowerInvariant()} {loan.LoanNo.Trim()}",
                    "HR-LOAN", loan.Id.ToString("D"), loan.LoanNo.Trim(),
                    CoCur.Normalize(loan.CurrencyCode), 0m,
                    new[]
                    {
                        new GlLineRequest(receivable, PayrollCalculator.Round(loan.Principal), 0m, null, loan.LoanNo.Trim()),
                        new GlLineRequest(payment, 0m, PayrollCalculator.Round(loan.Principal), null, loan.LoanNo.Trim())
                    }), userId.Trim());
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employee_loans SET journal_entry_id = @entry, journal_doc_no = @doc, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@entry", (object)result.JournalEntryId.ToString("D")), ("@doc", (object)result.DocumentNumber),
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(loan.Id))).ConfigureAwait(false);
            loan.JournalDocNo = result.DocumentNumber;
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Cancels a loan that has no recoveries at all (a draft
    /// recovery means a generated run already plans to collect it —
    /// regenerate that run after cancelling is impossible, so the
    /// operator reverses/regenerates first). The disbursement journal
    /// is reversed in the same transaction.</summary>
    public async Task<string> CancelLoanAsync(string companyId, Guid loanId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var loan = await LoadLoanAsync(connection, transaction, companyId, loanId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrLoanInvalid, "The loan was not found for this company.");
            if (loan.Status != HrLoanStatuses.Active)
                throw new AppError(ErrorCodes.HrLoanInvalid,
                    $"Only an Active loan can be cancelled (current status: '{loan.Status}').", loan.LoanNo);
            if (await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_loan_recoveries WHERE company_id = @company AND loan_id = @id",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(loanId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrLoanInvalid,
                    $"Loan '{loan.LoanNo}' already has payroll recoveries and cannot be cancelled.", loan.LoanNo);
            var entryId = await ScalarGuidOrNullAsync(connection, transaction,
                "SELECT journal_entry_id FROM hr_employee_loans WHERE company_id = @company AND id = @id",
                ("@company", companyId.Trim()), ("@id", FormatGuid(loanId))).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrLoanInvalid,
                    $"Loan '{loan.LoanNo}' has no disbursement journal to reverse.", loan.LoanNo);
            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider,
                entryId, userId.Trim(), $"Employee loan {loan.LoanNo} cancelled");
            var reversalDoc = await ScalarStringAsync(connection, transaction,
                "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id",
                ("@id", FormatGuid(reversalId))).ConfigureAwait(false) ?? string.Empty;
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employee_loans SET status = 'Cancelled', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(loanId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return reversalDoc;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Active loans due for recovery in a period, with the
    /// amount already committed by posted recoveries and by draft
    /// recoveries of runs up to this period (excluding this run, whose
    /// draft recoveries regeneration has just deleted).</summary>
    private async Task<List<(HrEmployeeLoan Loan, decimal Committed)>> DueLoansAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        Guid runId, string periodTo, int year, int month, CancellationToken cancellationToken)
    {
        var result = new List<(HrEmployeeLoan, decimal)>();
        await using var command = CreateCommand(connection, transaction, LoanSelect + $"""
             WHERE l.company_id = @company AND l.{NotDeleted} AND l.status = 'Active'
               AND l.first_recovery_date <= @to ORDER BY e.employee_code, l.loan_no
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@to", periodTo);
        var loans = new List<HrEmployeeLoan>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                loans.Add(ReadLoan(reader));
        foreach (var loan in loans)
        {
            var committed = await ScalarDecimalAsync(connection, transaction, """
                SELECT COALESCE(SUM(r.amount), 0) FROM hr_loan_recoveries r
                JOIN hr_payroll_runs run ON run.id = r.run_id
                WHERE r.company_id = @company AND r.loan_id = @loan AND r.run_id <> @run
                  AND r.status IN ('Posted', 'Draft')
                """,
                ("@company", companyId.Trim()), ("@loan", FormatGuid(loan.Id)),
                ("@run", FormatGuid(runId)), ("@period", (object)(year * 100 + month))).ConfigureAwait(false);
            result.Add((loan, committed));
        }
        return result;
    }

    // ==================================================================
    // Payroll runs
    // ==================================================================

    public async Task<HrPayrollRun> GenerateRunAsync(string companyId, int year, int month, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var (from, to) = PeriodBounds(year, month);
        var runNo = $"PR-{year}-{month:D2}";
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = await LoadPayrollSettingsAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var divisor = settings.DivisorFor(year, month);
            var slabTables = (await LoadSlabTablesAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false))
                .Where(t => t.IsActive).ToDictionary(t => t.Id);

            Guid runId;
            var existingId = await ScalarGuidOrNullAsync(connection, transaction,
                $"SELECT id FROM hr_payroll_runs WHERE company_id = @company AND period_year = @year AND period_month = @month AND {NotDeleted}",
                ("@company", companyId.Trim()), ("@year", (object)year), ("@month", (object)month)).ConfigureAwait(false);
            if (existingId is Guid found)
            {
                var status = await ScalarStringAsync(connection, transaction,
                    "SELECT status FROM hr_payroll_runs WHERE id = @id", ("@id", FormatGuid(found))).ConfigureAwait(false);
                if (status == HrPayrollStatuses.Posted)
                    throw new AppError(ErrorCodes.HrPayrollAlreadyPosted,
                        $"Payroll run {runNo} is already posted. Reverse it before regenerating.", runNo);
                runId = found;
                // Draft loan recoveries are plans of this run only;
                // regeneration replaces them with fresh ones below.
                await ExecAsync(connection, transaction,
                    "DELETE FROM hr_loan_recoveries WHERE company_id = @company AND run_id = @run AND status = 'Draft'",
                    ("@company", companyId.Trim()), ("@run", FormatGuid(runId))).ConfigureAwait(false);
                await ExecAsync(connection, transaction,
                    "DELETE FROM hr_payslip_lines WHERE payslip_id IN (SELECT id FROM hr_payslips WHERE run_id = @run)",
                    ("@run", FormatGuid(runId))).ConfigureAwait(false);
                await ExecAsync(connection, transaction,
                    "DELETE FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
            }
            else
            {
                runId = Guid.NewGuid();
                await using var insertRun = CreateCommand(connection, transaction, $"""
                    INSERT INTO hr_payroll_runs (id, company_id, run_no, period_year, period_month, period_from, period_to, period_divisor, status, currency_code, created_by)
                    VALUES (@id, @company, @no, @year, @month, @from, @to, @divisor, 'Draft', @currency, @actor)
                    """);
                Add(insertRun, "@id", FormatGuid(runId));
                Add(insertRun, "@company", companyId.Trim());
                Add(insertRun, "@no", runNo);
                Add(insertRun, "@year", year);
                Add(insertRun, "@month", month);
                Add(insertRun, "@from", from);
                Add(insertRun, "@to", to);
                Add(insertRun, "@divisor", divisor);
                Add(insertRun, "@currency", CoCur.Resolve(connection, transaction, _provider, companyId) ?? string.Empty);
                Add(insertRun, "@actor", userId.Trim());
                await insertRun.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Eligible employees: Active, hired by period end, not
            // terminated on/before period start (design section 4.7).
            var employees = new List<HrEmployee>();
            await using (var command = CreateCommand(connection, transaction,
                EmployeeSelect + $" WHERE e.company_id = @company AND e.{NotDeleted} AND e.status = 'Active' AND e.hire_date <= @to AND (e.termination_date IS NULL OR e.termination_date > @from) ORDER BY e.employee_code"))
            {
                Add(command, "@company", companyId.Trim());
                Add(command, "@to", to);
                Add(command, "@from", from);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    employees.Add(ReadEmployee(reader));
            }

            var assignments = new List<HrSalaryAssignment>();
            await using (var command = CreateCommand(connection, transaction,
                "SELECT id, employee_id, designation_id, structure_id, base_salary, currency_code, from_date, to_date FROM hr_employee_salary WHERE company_id = @company AND is_active = " + BoolTrue))
            {
                Add(command, "@company", companyId.Trim());
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    assignments.Add(new HrSalaryAssignment
                    {
                        Id = ReadGuid(reader, 0), EmployeeId = ReadGuidOrNull(reader, 1),
                        DesignationId = ReadGuidOrNull(reader, 2), StructureId = ReadGuid(reader, 3),
                        BaseSalary = ReadDecimal(reader, 4), CurrencyCode = ReadString(reader, 5) ?? string.Empty,
                        FromDate = ReadString(reader, 6) ?? string.Empty, ToDate = ReadString(reader, 7),
                        IsActive = true
                    });
            }

            var structures = new Dictionary<Guid, List<PayrollCalculator.CalcLine>>();
            await using (var command = CreateCommand(connection, transaction,
                $"SELECT id FROM hr_salary_structures WHERE company_id = @company AND {NotDeleted} AND is_active = {BoolTrue}"))
            {
                Add(command, "@company", companyId.Trim());
                var ids = new List<Guid>();
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        ids.Add(ReadGuid(reader, 0));
                foreach (var structureId in ids)
                {
                    var lines = await LoadStructureLinesAsync(connection, transaction, structureId, cancellationToken).ConfigureAwait(false);
                    structures[structureId] = lines.Where(l => l.IsActive).Select(l =>
                    {
                        HrTaxSlabTable? slab = null;
                        if (l.CalcType == HrCalcTypes.Slab)
                        {
                            if (l.SlabTableId is not Guid slabId || !slabTables.TryGetValue(slabId, out slab))
                                throw new AppError(ErrorCodes.HrSlabInvalid,
                                    $"Component '{l.ComponentCode}' needs an active slab table.", l.ComponentCode ?? string.Empty);
                            if (slab.Validate() is string slabError)
                                throw new AppError(ErrorCodes.HrSlabInvalid, slabError, slabError);
                        }
                        return new PayrollCalculator.CalcLine(
                            l.ComponentCode ?? string.Empty, l.ComponentName, l.Kind, l.CalcType,
                            l.Amount, l.Percent,
                            l.AccountCode ?? (l.Kind == HrComponentKinds.Deduction ? HrGlAccounts.SalariesPayable : HrGlAccounts.SalaryExpense),
                            l.Formula, slab);
                    }).ToList();
                }
            }

            HrSalaryAssignment? ResolveAssignment(HrEmployee employee)
            {
                bool Covers(HrSalaryAssignment a) =>
                    string.CompareOrdinal(a.FromDate, to) <= 0
                    && (a.ToDate is null || string.CompareOrdinal(a.ToDate, from) >= 0);
                return assignments.Where(a => a.EmployeeId == employee.Id && Covers(a))
                        .OrderByDescending(a => a.FromDate).FirstOrDefault()
                    ?? (employee.DesignationId is Guid designationId
                        ? assignments.Where(a => a.DesignationId == designationId && Covers(a))
                            .OrderByDescending(a => a.FromDate).FirstOrDefault()
                        : null);
            }

            var dueLoans = await DueLoansAsync(connection, transaction, companyId, runId, to, year, month, cancellationToken).ConfigureAwait(false);

            var totalGross = 0m; var totalDeductions = 0m; var totalNet = 0m; var totalEmployer = 0m;
            string? runCurrency = null;
            var periodFrom = DateOnly.Parse(from, CultureInfo.InvariantCulture);
            var periodTo = DateOnly.Parse(to, CultureInfo.InvariantCulture);
            var calendarDays = periodTo.DayNumber - periodFrom.DayNumber + 1;
            foreach (var employee in employees)
            {
                var assignment = ResolveAssignment(employee);
                var baseSalary = assignment?.BaseSalary ?? employee.BaseSalary;
                // P1 mid-period salary change: employee assignments
                // overlapping the period weight the base by segment
                // days instead of paying the whole month at the
                // latest rate.
                var employeeAssignments = assignments
                    .Where(a => a.EmployeeId == employee.Id
                        && string.CompareOrdinal(a.FromDate, to) <= 0
                        && (a.ToDate is null || string.CompareOrdinal(a.ToDate, from) >= 0))
                    .OrderBy(a => a.FromDate).ToList();
                if (employeeAssignments.Count > 1)
                {
                    var weighted = 0m;
                    var coveredDays = 0;
                    foreach (var segment in employeeAssignments)
                    {
                        var segFrom = DateOnly.Parse(segment.FromDate, CultureInfo.InvariantCulture);
                        var segTo = segment.ToDate is null
                            ? periodTo
                            : DateOnly.Parse(segment.ToDate, CultureInfo.InvariantCulture);
                        var clipFrom = segFrom > periodFrom ? segFrom : periodFrom;
                        var clipTo = segTo < periodTo ? segTo : periodTo;
                        if (clipTo < clipFrom) continue;
                        var days = clipTo.DayNumber - clipFrom.DayNumber + 1;
                        weighted += segment.BaseSalary * days;
                        coveredDays += days;
                    }
                    if (coveredDays > 0)
                    {
                        if (coveredDays < calendarDays)
                            weighted += employeeAssignments[0].BaseSalary * (calendarDays - coveredDays);
                        baseSalary = PayrollCalculator.Round(weighted / calendarDays);
                    }
                }
                // P1 proration: hired/terminated mid-period earns the
                // employed fraction of the calendar period.
                var employedFrom = periodFrom;
                var employedTo = periodTo;
                if (DateOnly.TryParseExact(employee.HireDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var hireDay)
                    && hireDay > employedFrom)
                    employedFrom = hireDay;
                if (!string.IsNullOrWhiteSpace(employee.TerminationDate)
                    && DateOnly.TryParseExact(employee.TerminationDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var termDay)
                    && termDay < employedTo)
                    employedTo = termDay;
                var employedDays = Math.Max(0, employedTo.DayNumber - employedFrom.DayNumber + 1);
                var prorationFactor = calendarDays > 0
                    ? Math.Min(1m, (decimal)employedDays / calendarDays)
                    : 1m;
                runCurrency ??= assignment?.CurrencyCode ?? employee.CurrencyCode;
                var calcLines = assignment is not null && structures.TryGetValue(assignment.StructureId, out var foundLines)
                    ? foundLines : new List<PayrollCalculator.CalcLine>();
                var unpaid = await UnpaidLeaveDaysAsync(connection, transaction, companyId, employee.Id, from, to, cancellationToken).ConfigureAwait(false);
                var absent = await AbsentDaysAsync(connection, transaction, companyId, employee.Id, from, to, cancellationToken).ConfigureAwait(false);
                var overtime = await OvertimeHoursAsync(connection, transaction, companyId, employee.Id, from, to, cancellationToken).ConfigureAwait(false);
                PayrollCalculator.CalcResult calc;
                try
                {
                    calc = PayrollCalculator.Calculate(baseSalary, calcLines, unpaid, absent, divisor, overtime, prorationFactor);
                }
                catch (PayrollFormula.FormulaException ex)
                {
                    throw new AppError(ErrorCodes.HrFormulaInvalid, ex.Message, ex.Message);
                }

                // Loan/advance recoveries due this period: explicit
                // system deduction lines credited to each loan's
                // receivable account at posting (never silent, never
                // editable on the slip — fix the loan and regenerate).
                var slipLines = calc.Lines.ToList();
                var loanRecoveries = new List<(HrEmployeeLoan Loan, decimal Amount)>();
                var netAvailable = Math.Max(0m, calc.NetPay);
                foreach (var (loan, committed) in dueLoans.Where(d => d.Loan.EmployeeId == employee.Id))
                {
                    var due = HrEmployeeLoan.RecoveryDue(loan.Principal, committed, loan.InstallmentAmount);
                    // P1: recovery can never take the employee below
                    // zero net — the remainder stays outstanding for
                    // later periods instead of over-recovering now.
                    due = Math.Min(due, netAvailable);
                    if (due <= 0) continue;
                    netAvailable -= due;
                    loanRecoveries.Add((loan, due));
                    slipLines.Add(new HrPayslipLine
                    {
                        LineNo = slipLines.Count + 1,
                        ComponentCode = PayrollCalculator.LoanRecoveryComponentCode,
                        ComponentName = "Loan Recovery",
                        Kind = HrComponentKinds.Deduction, CalcType = HrCalcTypes.Fixed,
                        Amount = due, IsSystem = true, AccountCode = loan.ReceivableAccount,
                        Notes = loan.LoanNo
                    });
                }
                var loanDeductions = loanRecoveries.Sum(r => r.Amount);

                var slip = new HrPayslip
                {
                    Id = Guid.NewGuid(), RunId = runId, EmployeeId = employee.Id,
                    EmployeeCode = employee.EmployeeCode, EmployeeName = employee.FullName,
                    DepartmentName = employee.DepartmentName, DesignationName = employee.DesignationName,
                    CostCenter = employee.CostCenter, BaseSalary = baseSalary,
                    PeriodDays = divisor, PaidDays = calc.PaidDays,
                    UnpaidLeaveDays = unpaid, AbsentDays = absent, OvertimeHours = overtime,
                    GrossPay = calc.GrossPay, TotalDeductions = calc.TotalDeductions + loanDeductions,
                    NetPay = calc.NetPay - loanDeductions, EmployerCost = calc.EmployerCost,
                    Status = HrPayrollStatuses.Draft, Lines = slipLines
                };
                await InsertPayslipAsync(connection, transaction, companyId, slip, userId, cancellationToken).ConfigureAwait(false);
                foreach (var (loan, amount) in loanRecoveries)
                {
                    await using var recovery = CreateCommand(connection, transaction, """
                        INSERT INTO hr_loan_recoveries (id, company_id, loan_id, run_id, payslip_id, amount, status, created_by, updated_by)
                        VALUES (@id, @company, @loan, @run, @slip, @amount, 'Draft', @actor, @actor)
                        """);
                    Add(recovery, "@id", FormatGuid(Guid.NewGuid()));
                    Add(recovery, "@company", companyId.Trim());
                    Add(recovery, "@loan", FormatGuid(loan.Id));
                    Add(recovery, "@run", FormatGuid(runId));
                    Add(recovery, "@slip", FormatGuid(slip.Id));
                    Add(recovery, "@amount", amount);
                    Add(recovery, "@actor", userId.Trim());
                    await recovery.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                totalGross += slip.GrossPay; totalDeductions += slip.TotalDeductions;
                totalNet += slip.NetPay; totalEmployer += slip.EmployerCost;
            }

            await ExecAsync(connection, transaction,
                $"UPDATE hr_payroll_runs SET total_gross = @gross, total_deductions = @ded, total_net = @net, total_employer = @er, employee_count = @count, currency_code = @currency, period_divisor = @divisor, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@gross", (object)totalGross), ("@ded", (object)totalDeductions), ("@net", (object)totalNet),
                ("@divisor", (object)divisor),
                ("@er", (object)totalEmployer), ("@count", (object)employees.Count),
                ("@currency", (object)CoCur.OrCompany(runCurrency, CoCur.Resolve(connection, transaction, _provider, companyId))), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(runId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }

        return await GetRunAsync(companyId, await RunIdByPeriodAsync(companyId, year, month, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The generated payroll run could not be reloaded.");
    }

    private async Task<Guid> RunIdByPeriodAsync(string companyId, int year, int month, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ScalarGuidOrNullAsync(connection, null,
            $"SELECT id FROM hr_payroll_runs WHERE company_id = @company AND period_year = @year AND period_month = @month AND {NotDeleted}",
            ("@company", companyId.Trim()), ("@year", (object)year), ("@month", (object)month)).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Payroll run was not found after generation.");
    }

    /// <summary>Approved UNPAID leave overlapping the period, in days
    /// (an application's overlap is its calendar overlap; a half-day
    /// application contributes 0.5 when its day falls inside).</summary>
    private async Task<decimal> UnpaidLeaveDaysAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid employeeId, string from, string to, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, """
            SELECT a.from_date, a.to_date, a.total_days, a.half_day
            FROM hr_leave_applications a
            JOIN hr_leave_types t ON t.id = a.leave_type_id
            WHERE a.company_id = @company AND a.employee_id = @emp AND a.status = 'Approved'
              AND t.is_paid = @unpaid AND a.from_date <= @to AND a.to_date >= @from
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@emp", FormatGuid(employeeId));
        Add(command, "@unpaid", Bool(false));
        Add(command, "@from", from);
        Add(command, "@to", to);
        var periodFrom = DateOnly.Parse(from, CultureInfo.InvariantCulture);
        var periodTo = DateOnly.Parse(to, CultureInfo.InvariantCulture);
        var total = 0m;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var appFrom = DateOnly.Parse(ReadString(reader, 0)!, CultureInfo.InvariantCulture);
            var appTo = DateOnly.Parse(ReadString(reader, 1)!, CultureInfo.InvariantCulture);
            var half = ReadBool(reader, 3);
            if (half && appFrom == appTo)
            {
                if (appFrom >= periodFrom && appFrom <= periodTo) total += 0.5m;
                continue;
            }
            var overlapFrom = appFrom > periodFrom ? appFrom : periodFrom;
            var overlapTo = appTo < periodTo ? appTo : periodTo;
            if (overlapTo >= overlapFrom) total += overlapTo.DayNumber - overlapFrom.DayNumber + 1;
        }
        return total;
    }

    /// <summary>Total recorded overtime hours in the period — the
    /// overtime_hours formula variable's source.</summary>
    private async Task<decimal> OvertimeHoursAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid employeeId, string from, string to, CancellationToken cancellationToken)
        => await ScalarDecimalAsync(connection, transaction,
            "SELECT COALESCE(SUM(overtime_hours), 0) FROM hr_attendance WHERE company_id = @company AND employee_id = @emp AND attendance_date >= @from AND attendance_date <= @to",
            ("@company", companyId.Trim()), ("@emp", FormatGuid(employeeId)), ("@from", from), ("@to", to)).ConfigureAwait(false);

    /// <summary>Absence weight in the period: Absent = 1, HalfDay = 0.5.
    /// Rows owned by a leave application never count (they are leave).</summary>
    private async Task<decimal> AbsentDaysAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid employeeId, string from, string to, CancellationToken cancellationToken)
    {
        var absent = await ScalarDecimalAsync(connection, transaction,
            "SELECT COUNT(*) FROM hr_attendance WHERE company_id = @company AND employee_id = @emp AND attendance_date >= @from AND attendance_date <= @to AND status = 'Absent'",
            ("@company", companyId.Trim()), ("@emp", FormatGuid(employeeId)), ("@from", from), ("@to", to)).ConfigureAwait(false);
        var half = await ScalarDecimalAsync(connection, transaction,
            "SELECT COUNT(*) FROM hr_attendance WHERE company_id = @company AND employee_id = @emp AND attendance_date >= @from AND attendance_date <= @to AND status = 'HalfDay' AND leave_application_id IS NULL",
            ("@company", companyId.Trim()), ("@emp", FormatGuid(employeeId)), ("@from", from), ("@to", to)).ConfigureAwait(false);
        return absent + half * 0.5m;
    }

    private async Task InsertPayslipAsync(DbConnection connection, DbTransaction transaction, string companyId, HrPayslip slip, string userId, CancellationToken cancellationToken)
    {
        await using (var insert = CreateCommand(connection, transaction, """
            INSERT INTO hr_payslips (id, company_id, run_id, employee_id, employee_code, employee_name, department_name, designation_name, base_salary, period_days, paid_days, unpaid_leave_days, absent_days, overtime_hours, gross_pay, total_deductions, net_pay, employer_cost, status, notes, created_by)
            VALUES (@id, @company, @run, @emp, @code, @name, @dept, @desig, @base, @pdays, @paid, @unpaid, @absent, @overtime, @gross, @ded, @net, @er, @status, @notes, @actor)
            """))
        {
            Add(insert, "@id", FormatGuid(slip.Id));
            Add(insert, "@company", companyId.Trim());
            Add(insert, "@run", FormatGuid(slip.RunId));
            Add(insert, "@emp", FormatGuid(slip.EmployeeId));
            Add(insert, "@code", slip.EmployeeCode);
            Add(insert, "@name", slip.EmployeeName);
            Add(insert, "@dept", (object?)slip.DepartmentName ?? DBNull.Value);
            Add(insert, "@desig", (object?)slip.DesignationName ?? DBNull.Value);
            Add(insert, "@base", slip.BaseSalary);
            Add(insert, "@pdays", slip.PeriodDays);
            Add(insert, "@paid", slip.PaidDays);
            Add(insert, "@unpaid", slip.UnpaidLeaveDays);
            Add(insert, "@absent", slip.AbsentDays);
            Add(insert, "@overtime", slip.OvertimeHours);
            Add(insert, "@gross", slip.GrossPay);
            Add(insert, "@ded", slip.TotalDeductions);
            Add(insert, "@net", slip.NetPay);
            Add(insert, "@er", slip.EmployerCost);
            Add(insert, "@status", slip.Status);
            Add(insert, "@notes", (object?)NullIfBlank(slip.Notes) ?? DBNull.Value);
            Add(insert, "@actor", userId.Trim());
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var line in slip.Lines)
            await InsertPayslipLineAsync(connection, transaction, slip.Id, line, cancellationToken).ConfigureAwait(false);
    }

    private async Task InsertPayslipLineAsync(DbConnection connection, DbTransaction transaction, Guid payslipId, HrPayslipLine line, CancellationToken cancellationToken)
    {
        if (line.Id == Guid.Empty) line.Id = Guid.NewGuid();
        await using var insert = CreateCommand(connection, transaction, """
            INSERT INTO hr_payslip_lines (id, payslip_id, line_no, component_code, component_name, kind, calc_type, amount, is_system, account_code, notes)
            VALUES (@id, @slip, @no, @code, @name, @kind, @calc, @amount, @system, @account, @notes)
            """);
        Add(insert, "@id", FormatGuid(line.Id));
        Add(insert, "@slip", FormatGuid(payslipId));
        Add(insert, "@no", line.LineNo);
        Add(insert, "@code", line.ComponentCode);
        Add(insert, "@name", (object?)line.ComponentName ?? DBNull.Value);
        Add(insert, "@kind", line.Kind);
        Add(insert, "@calc", line.CalcType);
        Add(insert, "@amount", line.Amount);
        Add(insert, "@system", Bool(line.IsSystem));
        Add(insert, "@account", (object?)NullIfBlank(line.AccountCode) ?? DBNull.Value);
        Add(insert, "@notes", (object?)NullIfBlank(line.Notes) ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private const string RunSelect = """
        SELECT id, run_no, period_year, period_month, period_from, period_to, status,
               total_gross, total_deductions, total_net, total_employer, employee_count,
               currency_code, journal_entry_id, journal_doc_no, reversed_journal_doc_no,
               notes, posted_by, posted_at, period_divisor
        FROM hr_payroll_runs
        """;

    private static HrPayrollRun ReadRun(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), RunNo = ReadString(reader, 1) ?? string.Empty,
        PeriodYear = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
        PeriodMonth = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
        PeriodFrom = ReadString(reader, 4) ?? string.Empty, PeriodTo = ReadString(reader, 5) ?? string.Empty,
        Status = ReadString(reader, 6) ?? HrPayrollStatuses.Draft,
        TotalGross = ReadDecimal(reader, 7), TotalDeductions = ReadDecimal(reader, 8),
        TotalNet = ReadDecimal(reader, 9), TotalEmployer = ReadDecimal(reader, 10),
        EmployeeCount = Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture),
        CurrencyCode = ReadString(reader, 12) ?? string.Empty,
        JournalEntryId = ReadGuidOrNull(reader, 13), JournalDocNo = ReadString(reader, 14),
        ReversedJournalDocNo = ReadString(reader, 15), Notes = ReadString(reader, 16),
        PostedBy = ReadString(reader, 17), PostedAt = ReadString(reader, 18),
        PeriodDivisor = ReadDecimal(reader, 19)
    };

    public async Task<IReadOnlyList<HrPayrollRun>> GetRunsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            RunSelect + $" WHERE company_id = @company AND {NotDeleted} ORDER BY period_year DESC, period_month DESC");
        Add(command, "@company", companyId.Trim());
        var result = new List<HrPayrollRun>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadRun(reader));
        return result;
    }

    public async Task<HrPayrollRun?> GetRunAsync(string companyId, Guid runId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadRunAsync(connection, null, companyId, runId, withPayslips: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HrPayrollRun?> LoadRunAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid runId, bool withPayslips, CancellationToken cancellationToken)
    {
        HrPayrollRun? run;
        await using (var command = CreateCommand(connection, transaction,
            RunSelect + $" WHERE company_id = @company AND id = @id AND {NotDeleted}"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(runId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            run = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRun(reader) : null;
        }
        if (run is null || !withPayslips) return run;

        await using (var command = CreateCommand(connection, transaction, """
            SELECT p.id, p.employee_id, p.employee_code, p.employee_name, p.department_name, p.designation_name,
                   e.cost_center, p.base_salary, p.period_days, p.paid_days, p.unpaid_leave_days, p.absent_days,
                   p.gross_pay, p.total_deductions, p.net_pay, p.employer_cost, p.status, p.notes, p.overtime_hours
            FROM hr_payslips p JOIN hr_employees e ON e.id = p.employee_id
            WHERE p.company_id = @company AND p.run_id = @run ORDER BY p.employee_code
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@run", FormatGuid(runId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                run.Payslips.Add(new HrPayslip
                {
                    Id = ReadGuid(reader, 0), RunId = runId, EmployeeId = ReadGuid(reader, 1),
                    EmployeeCode = ReadString(reader, 2) ?? string.Empty, EmployeeName = ReadString(reader, 3) ?? string.Empty,
                    DepartmentName = ReadString(reader, 4), DesignationName = ReadString(reader, 5),
                    CostCenter = ReadString(reader, 6), BaseSalary = ReadDecimal(reader, 7),
                    PeriodDays = ReadDecimal(reader, 8), PaidDays = ReadDecimal(reader, 9),
                    UnpaidLeaveDays = ReadDecimal(reader, 10), AbsentDays = ReadDecimal(reader, 11),
                    GrossPay = ReadDecimal(reader, 12), TotalDeductions = ReadDecimal(reader, 13),
                    NetPay = ReadDecimal(reader, 14), EmployerCost = ReadDecimal(reader, 15),
                    Status = ReadString(reader, 16) ?? HrPayrollStatuses.Draft, Notes = ReadString(reader, 17),
                    OvertimeHours = ReadDecimal(reader, 18)
                });
        }
        foreach (var slip in run.Payslips)
        {
            await using var command = CreateCommand(connection, transaction,
                "SELECT id, line_no, component_code, component_name, kind, calc_type, amount, is_system, account_code, notes FROM hr_payslip_lines WHERE payslip_id = @slip ORDER BY line_no");
            Add(command, "@slip", FormatGuid(slip.Id));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                slip.Lines.Add(new HrPayslipLine
                {
                    Id = ReadGuid(reader, 0), LineNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ComponentCode = ReadString(reader, 2) ?? string.Empty, ComponentName = ReadString(reader, 3),
                    Kind = ReadString(reader, 4) ?? HrComponentKinds.Earning, CalcType = ReadString(reader, 5) ?? HrCalcTypes.Fixed,
                    Amount = ReadDecimal(reader, 6), IsSystem = ReadBool(reader, 7),
                    AccountCode = ReadString(reader, 8), Notes = ReadString(reader, 9)
                });
        }
        return run;
    }

    public async Task UpdatePayslipLinesAsync(string companyId, Guid payslipId, IReadOnlyList<HrPayslipLine> lines, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(lines);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runId = await ScalarGuidOrNullAsync(connection, transaction,
                "SELECT run_id FROM hr_payslips WHERE company_id = @company AND id = @id",
                ("@company", companyId.Trim()), ("@id", FormatGuid(payslipId))).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrPayrollStateInvalid, "Payslip was not found for this company.");
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrPayrollRunsTable, runId.ToString("D"));
            var run = await LoadRunAsync(connection, transaction, companyId, runId, withPayslips: true, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrPayrollStateInvalid, "The payslip's payroll run was not found.");
            if (run.Status != HrPayrollStatuses.Draft)
                throw new AppError(ErrorCodes.HrPayrollAlreadyPosted,
                    $"Payroll run {run.RunNo} is posted; its payslips are final and cannot be edited.", run.RunNo);
            var slip = run.Payslips.Single(p => p.Id == payslipId);
            // Multiset match: several system lines may share a code
            // (two loan recoveries), so each stored line must consume
            // one identical incoming line.
            var incomingSystem = lines.Where(l => l.IsSystem).ToList();
            foreach (var systemLine in slip.Lines.Where(l => l.IsSystem))
            {
                var match = incomingSystem.FirstOrDefault(l =>
                    l.ComponentCode == systemLine.ComponentCode && l.Amount == systemLine.Amount);
                if (match is null)
                    throw new AppError(ErrorCodes.HrPayrollStateInvalid,
                        $"System line '{systemLine.ComponentCode}' is computed from attendance/leave/loans and cannot be edited on the payslip; fix the source record and regenerate.", systemLine.ComponentCode);
                incomingSystem.Remove(match);
            }

            await ExecAsync(connection, transaction,
                "DELETE FROM hr_payslip_lines WHERE payslip_id = @slip", ("@slip", FormatGuid(payslipId))).ConfigureAwait(false);
            var lineNo = 0;
            foreach (var line in lines)
            {
                line.LineNo = ++lineNo;
                line.Id = Guid.NewGuid();
                await InsertPayslipLineAsync(connection, transaction, payslipId, line, cancellationToken).ConfigureAwait(false);
            }
            var gross = lines.Where(l => l.Kind == HrComponentKinds.Earning).Sum(l => l.Amount);
            var deductions = lines.Where(l => l.Kind == HrComponentKinds.Deduction).Sum(l => l.Amount);
            var employer = lines.Where(l => l.Kind == HrComponentKinds.Employer).Sum(l => l.Amount);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_payslips SET gross_pay = @gross, total_deductions = @ded, net_pay = @net, employer_cost = @er, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@gross", (object)gross), ("@ded", (object)deductions), ("@net", (object)(gross - deductions)),
                ("@er", (object)employer), ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(payslipId))).ConfigureAwait(false);
            await RefreshRunTotalsAsync(connection, transaction, companyId, runId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    private async Task RefreshRunTotalsAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid runId, string userId, CancellationToken cancellationToken)
    {
        var gross = await ScalarDecimalAsync(connection, transaction,
            "SELECT COALESCE(SUM(gross_pay), 0) FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
        var ded = await ScalarDecimalAsync(connection, transaction,
            "SELECT COALESCE(SUM(total_deductions), 0) FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
        var net = await ScalarDecimalAsync(connection, transaction,
            "SELECT COALESCE(SUM(net_pay), 0) FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
        var er = await ScalarDecimalAsync(connection, transaction,
            "SELECT COALESCE(SUM(employer_cost), 0) FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
        var count = await CountAsync(connection, transaction,
            "SELECT COUNT(*) FROM hr_payslips WHERE run_id = @run", ("@run", FormatGuid(runId))).ConfigureAwait(false);
        await ExecAsync(connection, transaction,
            $"UPDATE hr_payroll_runs SET total_gross = @gross, total_deductions = @ded, total_net = @net, total_employer = @er, employee_count = @count, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
            ("@gross", (object)gross), ("@ded", (object)ded), ("@net", (object)net), ("@er", (object)er),
            ("@count", (object)count), ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
            ("@id", FormatGuid(runId))).ConfigureAwait(false);
    }

    public async Task<string> PostRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrPayrollRunsTable, runId.ToString("D"));
            var run = await LoadRunAsync(connection, transaction, companyId, runId, withPayslips: true, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrPayrollStateInvalid, "Payroll run was not found for this company.");
            if (run.Status == HrPayrollStatuses.Posted)
                throw new AppError(ErrorCodes.HrPayrollAlreadyPosted, $"Payroll run {run.RunNo} is already posted.", run.RunNo);
            if (run.Payslips.Count == 0)
                throw new AppError(ErrorCodes.HrPayrollStateInvalid, $"Payroll run {run.RunNo} has no payslips to post.", run.RunNo);
            if (run.TotalGross + run.TotalEmployer <= 0)
                throw new AppError(ErrorCodes.HrPayrollStateInvalid, $"Payroll run {run.RunNo} totals zero and cannot be posted.", run.RunNo);

            // P1 loan over-recovery guard at posting: another run or
            // a final settlement may have collected against the same
            // loan since this draft was generated. The posted total
            // plus this run's recoveries can never exceed principal.
            await using (var loanCheck = CreateCommand(connection, transaction, """
                SELECT l.loan_no, l.principal,
                       COALESCE((SELECT SUM(r.amount) FROM hr_loan_recoveries r
                                 WHERE r.loan_id = l.id AND r.status = 'Posted'), 0),
                       COALESCE((SELECT SUM(r.amount) FROM hr_loan_recoveries r
                                 WHERE r.loan_id = l.id AND r.run_id = @run AND r.status = 'Draft'), 0)
                FROM hr_employee_loans l
                WHERE l.company_id = @company
                  AND l.id IN (SELECT loan_id FROM hr_loan_recoveries
                               WHERE company_id = @company AND run_id = @run AND status = 'Draft')
                """))
            {
                Add(loanCheck, "@company", companyId.Trim());
                Add(loanCheck, "@run", FormatGuid(runId));
                await using var reader = await loanCheck.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var loanNo = ReadString(reader, 0) ?? string.Empty;
                    var principal = ReadDecimal(reader, 1);
                    var posted = ReadDecimal(reader, 2);
                    var planned = ReadDecimal(reader, 3);
                    if (posted + planned > principal + 0.005m)
                        throw new AppError(ErrorCodes.HrLoanOverRecovery,
                            $"Loan recovery for '{loanNo}' would exceed the outstanding principal ({posted + planned:N2} > {principal:N2}). Regenerate the payroll run.",
                            loanNo);
                }
            }

            // GL lines per the design section 5 mapping: Dr earning /
            // employer expense accounts (employee cost center when set),
            // Cr deduction payables per component mapping, Cr net pay to
            // Salaries Payable. A negative net (deductions above gross)
            // becomes a Dr to Salaries Payable (amount owed back), which
            // keeps the entry balanced and explicit.
            // Deductions WITHOUT an account mapping are the never-owed
            // amounts (the UNPAID_LEAVE / ABSENCE system lines): nobody
            // is owed them, so they are not a payable — they reduce the
            // salary-expense debit instead (the amount was never
            // earned). Crediting them to Salaries Payable would
            // overstate the payable by exactly the unpaid amount.
            var glLines = new List<GlLineRequest>();
            var unowedDeductions = 0m;
            foreach (var slip in run.Payslips)
            {
                foreach (var line in slip.Lines)
                {
                    if (line.Amount == 0) continue;
                    if (line.Kind == HrComponentKinds.Deduction && string.IsNullOrWhiteSpace(line.AccountCode))
                    {
                        unowedDeductions += line.Amount;
                        continue;
                    }
                    var account = string.IsNullOrWhiteSpace(line.AccountCode)
                        ? HrGlAccounts.SalaryExpense
                        : line.AccountCode.Trim();
                    if (line.Kind == HrComponentKinds.Deduction)
                        glLines.Add(new GlLineRequest(account, 0m, line.Amount, null, $"{slip.EmployeeCode} {line.ComponentCode}"));
                    else
                        glLines.Add(new GlLineRequest(account, line.Amount, 0m,
                            string.IsNullOrWhiteSpace(slip.CostCenter) ? null : slip.CostCenter,
                            $"{slip.EmployeeCode} {line.ComponentCode}"));
                }
            }
            if (unowedDeductions > 0)
            {
                // Absorb into expense debits: the salary expense account
                // first, then the remaining debits largest-first.
                var order = glLines
                    .Select((line, index) => (line, index))
                    .Where(x => x.line.Debit > 0)
                    .OrderBy(x => x.line.AccountCode == HrGlAccounts.SalaryExpense ? 0 : 1)
                    .ThenByDescending(x => x.line.Debit)
                    .ToList();
                var remaining = unowedDeductions;
                foreach (var (line, index) in order)
                {
                    if (remaining <= 0) break;
                    var reduce = Math.Min(line.Debit, remaining);
                    remaining -= reduce;
                    glLines[index] = new GlLineRequest(line.AccountCode, line.Debit - reduce, line.Credit,
                        line.CostCenter, $"{line.Note} (net of unpaid-leave/absence deductions)");
                }
                glLines.RemoveAll(l => l.Debit == 0 && l.Credit == 0);
                if (remaining > 0)
                    throw new AppError(ErrorCodes.HrPayrollStateInvalid,
                        $"Payroll run {run.RunNo}: unpaid deductions exceed the expense debits and cannot be absorbed.", run.RunNo);
            }
            if (run.TotalNet > 0)
                glLines.Add(new GlLineRequest(HrGlAccounts.SalariesPayable, 0m, run.TotalNet, null, $"Net pay {run.RunNo}"));
            else if (run.TotalNet < 0)
                glLines.Add(new GlLineRequest(HrGlAccounts.SalariesPayable, -run.TotalNet, 0m, null, $"Net pay {run.RunNo}"));

            var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid,
                    DateOnly.Parse(run.PeriodTo, CultureInfo.InvariantCulture),
                    $"Payroll run {run.RunNo} ({run.PeriodYear}-{run.PeriodMonth:D2})",
                    "PAYROLL", run.Id.ToString("D"), run.RunNo,
                    run.CurrencyCode, 0m, glLines), userId.Trim());

            await ExecAsync(connection, transaction,
                $"UPDATE hr_payroll_runs SET status = 'Posted', journal_entry_id = @entry, journal_doc_no = @doc, posted_by = @actor, posted_at = {NowExpr}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@entry", (object)result.JournalEntryId.ToString("D")), ("@doc", (object)result.DocumentNumber),
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()), ("@id", FormatGuid(runId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                "UPDATE hr_payslips SET status = 'Final' WHERE company_id = @company AND run_id = @run",
                ("@company", companyId.Trim()), ("@run", FormatGuid(runId))).ConfigureAwait(false);
            // Loan recoveries become money only now, with the journal:
            // Draft plans turn Posted and fully-recovered loans settle.
            await ExecAsync(connection, transaction,
                $"UPDATE hr_loan_recoveries SET status = 'Posted', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @run AND status = 'Draft'",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@run", FormatGuid(runId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction, $"""
                UPDATE hr_employee_loans SET status = 'Settled', updated_by = @actor, updated_at = {NowExpr}
                WHERE company_id = @company AND status = 'Active'
                  AND id IN (SELECT loan_id FROM hr_loan_recoveries WHERE company_id = @company AND run_id = @run)
                  AND principal <= COALESCE((SELECT SUM(amount) FROM hr_loan_recoveries
                      WHERE loan_id = hr_employee_loans.id AND status = 'Posted'), 0)
                """,
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@run", FormatGuid(runId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<string> ReverseRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrPayrollRunsTable, runId.ToString("D"));
            var run = await LoadRunAsync(connection, transaction, companyId, runId, withPayslips: false, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrPayrollStateInvalid, "Payroll run was not found for this company.");
            if (run.Status != HrPayrollStatuses.Posted || run.JournalEntryId is not Guid entryId)
                throw new AppError(ErrorCodes.HrPayrollStateInvalid,
                    $"Only a posted payroll run can be reversed (run {run.RunNo} status: '{run.Status}').", run.RunNo);

            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider,
                entryId, userId.Trim(), $"Payroll run {run.RunNo} reversed");
            var reversalDoc = await ScalarStringAsync(connection, transaction,
                "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id",
                ("@id", FormatGuid(reversalId))).ConfigureAwait(false) ?? string.Empty;

            await ExecAsync(connection, transaction,
                $"UPDATE hr_payroll_runs SET status = 'Draft', journal_entry_id = NULL, reversed_journal_doc_no = @old, journal_doc_no = NULL, posted_by = NULL, posted_at = NULL, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@old", (object)(run.JournalDocNo ?? string.Empty)), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(runId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                "UPDATE hr_payslips SET status = 'Draft' WHERE company_id = @company AND run_id = @run",
                ("@company", companyId.Trim()), ("@run", FormatGuid(runId))).ConfigureAwait(false);
            // The reversal un-collects this run's loan recoveries:
            // they return to Draft plans and settled loans re-open.
            await ExecAsync(connection, transaction,
                $"UPDATE hr_loan_recoveries SET status = 'Draft', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @run AND status = 'Posted'",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@run", FormatGuid(runId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employee_loans SET status = 'Active', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND status = 'Settled' AND id IN (SELECT loan_id FROM hr_loan_recoveries WHERE company_id = @company AND run_id = @run)",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@run", FormatGuid(runId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return reversalDoc;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    private async Task<Guid> ResolveCompanyGuidAsync(DbConnection connection, DbTransaction transaction, string companyId)
    {
        var value = await ScalarStringAsync(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code", ("@code", companyId.Trim())).ConfigureAwait(false);
        if (value is null || !Guid.TryParse(value, out var guid))
            throw new AppError(ErrorCodes.HrPayrollStateInvalid,
                $"Company '{companyId.Trim()}' has no Guid identity in the companies registry; payroll cannot post to GL.", companyId.Trim());
        return guid;
    }

    // ==================================================================
    // End-of-service / final settlement (migration 173)
    // ==================================================================

    private const string SettlementSelect = """
        SELECT s.id, s.settlement_no, s.employee_id, e.employee_code,
               e.first_name, e.middle_name, e.last_name, s.hire_date,
               s.termination_date, s.termination_reason, s.previous_status,
               s.service_years, s.monthly_wage, s.wage_basis, s.divisor,
               s.eos_factor_percent, s.eos_days, s.eos_amount, s.leave_days,
               s.leave_amount, s.unpaid_salary_days, s.unpaid_salary_amount,
               s.other_earnings, s.loan_deductions, s.other_deductions,
               s.other_deduction_account, s.net_amount, s.expense_account,
               s.payable_account, s.currency_code, s.status,
               s.journal_doc_no, s.reversed_journal_doc_no, s.notes,
               s.posted_by, s.posted_at
        FROM hr_final_settlements s
        JOIN hr_employees e ON e.id = s.employee_id
        """;

    private static HrFinalSettlement ReadSettlement(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), SettlementNo = ReadString(reader, 1) ?? string.Empty,
        EmployeeId = ReadGuid(reader, 2), EmployeeCode = ReadString(reader, 3),
        EmployeeName = string.Join(" ", new[] { ReadString(reader, 4), ReadString(reader, 5), ReadString(reader, 6) }
            .Where(p => !string.IsNullOrWhiteSpace(p))),
        HireDate = ReadString(reader, 7) ?? string.Empty,
        TerminationDate = ReadString(reader, 8) ?? string.Empty,
        TerminationReason = ReadString(reader, 9),
        PreviousStatus = ReadString(reader, 10) ?? HrEmployeeStatuses.Active,
        ServiceYears = ReadDecimal(reader, 11), MonthlyWage = ReadDecimal(reader, 12),
        WageBasis = ReadString(reader, 13) ?? HrEosWageBases.BaseSalary,
        Divisor = ReadDecimal(reader, 14), EosFactorPercent = ReadDecimal(reader, 15),
        EosDays = ReadDecimal(reader, 16), EosAmount = ReadDecimal(reader, 17),
        LeaveDays = ReadDecimal(reader, 18), LeaveAmount = ReadDecimal(reader, 19),
        UnpaidSalaryDays = ReadDecimal(reader, 20), UnpaidSalaryAmount = ReadDecimal(reader, 21),
        OtherEarnings = ReadDecimal(reader, 22), LoanDeductions = ReadDecimal(reader, 23),
        OtherDeductions = ReadDecimal(reader, 24), OtherDeductionAccount = ReadString(reader, 25),
        NetAmount = ReadDecimal(reader, 26),
        ExpenseAccount = ReadString(reader, 27) ?? HrGlAccounts.SalaryExpense,
        PayableAccount = ReadString(reader, 28) ?? HrGlAccounts.SalariesPayable,
        CurrencyCode = ReadString(reader, 29) ?? string.Empty,
        Status = ReadString(reader, 30) ?? HrSettlementStatuses.Draft,
        JournalDocNo = ReadString(reader, 31), ReversedJournalDocNo = ReadString(reader, 32),
        Notes = ReadString(reader, 33), PostedBy = ReadString(reader, 34),
        PostedAt = ReadString(reader, 35)
    };

    private async Task LoadSettlementLinesAsync(DbConnection connection, DbTransaction? transaction,
        string companyId, HrFinalSettlement settlement, CancellationToken cancellationToken)
    {
        await using (var command = CreateCommand(connection, transaction, """
            SELECT leave_type_id, leave_type_code, year, days, amount
            FROM hr_settlement_leave_lines WHERE settlement_id = @id ORDER BY leave_type_code
            """))
        {
            Add(command, "@id", FormatGuid(settlement.Id));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                settlement.LeaveLines.Add(new HrSettlementLeaveLine
                {
                    LeaveTypeId = ReadGuid(reader, 0), LeaveTypeCode = ReadString(reader, 1) ?? string.Empty,
                    Year = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Days = ReadDecimal(reader, 3), Amount = ReadDecimal(reader, 4)
                });
        }
        // Loan lines are the settlement's recoveries once posted; a
        // draft snapshots them from the live outstanding balances at
        // creation time into the same shape via its stored total, so
        // draft loan detail is re-read from active loans for display
        // only when no recovery rows exist yet.
        await using (var command = CreateCommand(connection, transaction, """
            SELECT r.loan_id, l.loan_no, l.receivable_account, r.amount
            FROM hr_loan_recoveries r JOIN hr_employee_loans l ON l.id = r.loan_id
            WHERE r.settlement_id = @id AND r.status = 'Posted' ORDER BY l.loan_no
            """))
        {
            Add(command, "@id", FormatGuid(settlement.Id));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                settlement.LoanLines.Add(new HrSettlementLoanLine
                {
                    LoanId = ReadGuid(reader, 0), LoanNo = ReadString(reader, 1) ?? string.Empty,
                    ReceivableAccount = ReadString(reader, 2) ?? HrGlAccounts.EmployeeAdvances,
                    Amount = ReadDecimal(reader, 3)
                });
        }
        if (settlement.LoanLines.Count == 0 && settlement.Status == HrSettlementStatuses.Draft)
        {
            var loans = await OutstandingLoansAsync(connection, transaction, companyId,
                settlement.EmployeeId, cancellationToken).ConfigureAwait(false);
            settlement.LoanLines = loans.Select(l => new HrSettlementLoanLine
            {
                LoanId = l.Id, LoanNo = l.LoanNo, ReceivableAccount = l.ReceivableAccount,
                Amount = PayrollCalculator.Round(l.Outstanding)
            }).ToList();
        }
    }

    private async Task<HrFinalSettlement?> LoadSettlementAsync(DbConnection connection, DbTransaction? transaction,
        string companyId, Guid settlementId, CancellationToken cancellationToken)
    {
        HrFinalSettlement? settlement;
        await using (var command = CreateCommand(connection, transaction,
            SettlementSelect + $" WHERE s.company_id = @company AND s.id = @id AND s.{NotDeleted}"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(settlementId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            settlement = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? ReadSettlement(reader) : null;
        }
        if (settlement is not null)
            await LoadSettlementLinesAsync(connection, transaction, companyId, settlement, cancellationToken).ConfigureAwait(false);
        return settlement;
    }

    public async Task<IReadOnlyList<HrFinalSettlement>> GetSettlementsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<HrFinalSettlement>();
        await using (var command = CreateCommand(connection, null,
            SettlementSelect + $" WHERE s.company_id = @company AND s.{NotDeleted} ORDER BY s.termination_date DESC, s.settlement_no"))
        {
            Add(command, "@company", companyId.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(ReadSettlement(reader));
        }
        foreach (var settlement in result)
            await LoadSettlementLinesAsync(connection, null, companyId, settlement, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Active loans of one employee with posted-recovery
    /// outstanding resolved (the settlement deducts them in full).</summary>
    private async Task<List<HrEmployeeLoan>> OutstandingLoansAsync(DbConnection connection, DbTransaction? transaction,
        string companyId, Guid employeeId, CancellationToken cancellationToken)
    {
        var loans = new List<HrEmployeeLoan>();
        await using var command = CreateCommand(connection, transaction, LoanSelect +
            $" WHERE l.company_id = @company AND l.employee_id = @emp AND l.{NotDeleted} AND l.status = 'Active' ORDER BY l.loan_no");
        Add(command, "@company", companyId.Trim());
        Add(command, "@emp", FormatGuid(employeeId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var loan = ReadLoan(reader);
            if (loan.Outstanding > 0) loans.Add(loan);
        }
        return loans;
    }

    /// <summary>Computes and stores a DRAFT final settlement. All money
    /// is computed here from stored data: EOS from the settings tiers,
    /// unused PAID leave of the termination year at the daily wage,
    /// unpaid salary for the final month up to termination when no
    /// final payslip covers that month (less unpaid-leave/absence
    /// days), minus every outstanding loan/advance in full. Draft
    /// payroll recoveries for the employee block creation — a planned
    /// recovery and a settlement deduction must never collect twice.</summary>
    public async Task<HrFinalSettlement> CreateSettlementAsync(string companyId, HrFinalSettlement settlement, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(settlement);
        AppError Invalid(string message) => new(ErrorCodes.HrSettlementInvalid, message, settlement.SettlementNo.Trim());
        if (settlement.EmployeeId == Guid.Empty) throw Invalid("A final settlement requires an employee.");
        if (!DateOnly.TryParseExact(settlement.TerminationDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var termination))
            throw Invalid("A valid termination date is required.");
        if (settlement.EosFactorPercent < 0 || settlement.EosFactorPercent > 100)
            throw Invalid("The EOS factor percent must be between 0 and 100.");
        if (settlement.OtherEarnings < 0) throw Invalid("Other earnings cannot be negative.");
        if (settlement.OtherDeductions < 0) throw Invalid("Other deductions cannot be negative.");
        if (settlement.OtherDeductions > 0 && string.IsNullOrWhiteSpace(settlement.OtherDeductionAccount))
            throw Invalid("Other deductions require the account they are credited to.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HrEmployee employee;
            await using (var command = CreateCommand(connection, transaction,
                EmployeeSelect + $" WHERE e.company_id = @company AND e.id = @id AND e.{NotDeleted}"))
            {
                Add(command, "@company", companyId.Trim());
                Add(command, "@id", FormatGuid(settlement.EmployeeId));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw Invalid("The settlement's employee was not found for this company.");
                employee = ReadEmployee(reader);
            }
            if (!DateOnly.TryParseExact(employee.HireDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var hire))
                throw Invalid($"Employee '{employee.EmployeeCode}' has no valid hire date.");
            if (termination < hire)
                throw Invalid("The termination date cannot precede the hire date.");
            if (employee.Status == HrEmployeeStatuses.Terminated
                && !string.Equals(employee.TerminationDate?.Trim(), settlement.TerminationDate.Trim(), StringComparison.Ordinal))
                throw Invalid($"Employee '{employee.EmployeeCode}' is already terminated on {employee.TerminationDate}; the settlement date must match.");
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_final_settlements WHERE company_id = @company AND employee_id = @emp AND status IN ('Draft','Posted') AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(employee.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Employee '{employee.EmployeeCode}' already has a live final settlement.", employee.EmployeeCode);
            if (await CountAsync(connection, transaction, """
                    SELECT COUNT(*) FROM hr_loan_recoveries r
                    JOIN hr_employee_loans l ON l.id = r.loan_id
                    WHERE r.company_id = @company AND l.employee_id = @emp AND r.status = 'Draft'
                    """,
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(employee.Id))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    "Draft payroll runs already plan loan recoveries for this employee; regenerate or reverse them before the final settlement.",
                    employee.EmployeeCode);

            var settings = await LoadPayrollSettingsAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            if (settings.ValidateEos() is string settingsError)
                throw new AppError(ErrorCodes.HrPayrollSettingsInvalid, settingsError, settingsError);
            var divisor = settings.DivisorFor(termination.Year, termination.Month);

            // Contractual base: active employee assignment wins over the card copy.
            var baseSalary = employee.BaseSalary;
            var assignmentBase = await ScalarDecimalAsync(connection, transaction,
                $"SELECT COALESCE(MAX(base_salary), -1) FROM hr_employee_salary WHERE company_id = @company AND employee_id = @emp AND is_active = {BoolTrue}",
                ("@company", companyId.Trim()), ("@emp", FormatGuid(employee.Id))).ConfigureAwait(false);
            if (assignmentBase >= 0) baseSalary = assignmentBase;

            var monthlyWage = baseSalary;
            if (settings.EosWageBasis.Trim() == HrEosWageBases.LastGross)
            {
                var lastGross = await ScalarDecimalAsync(connection, transaction, """
                    SELECT COALESCE((SELECT p.gross_pay FROM hr_payslips p
                        JOIN hr_payroll_runs r ON r.id = p.run_id
                        WHERE p.company_id = @company AND p.employee_id = @emp AND p.status = 'Final'
                        ORDER BY r.period_year DESC, r.period_month DESC LIMIT 1), -1)
                    """,
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(employee.Id))).ConfigureAwait(false);
                if (lastGross >= 0) monthlyWage = lastGross;
            }

            var eos = EosCalculator.Calculate(hire, termination, monthlyWage, divisor,
                settings.EosTiers, settlement.EosFactorPercent);
            var dailyWage = monthlyWage / divisor;

            // Unused paid leave of the termination year, per type.
            var leaveLines = new List<HrSettlementLeaveLine>();
            await using (var command = CreateCommand(connection, transaction, $"""
                SELECT b.leave_type_id, t.code, b.allocated_days, b.used_days
                FROM hr_leave_balances b JOIN hr_leave_types t ON t.id = b.leave_type_id
                WHERE b.company_id = @company AND b.employee_id = @emp AND b.year = @year
                  AND t.is_paid = {BoolTrue} AND t.{NotDeleted}
                ORDER BY t.code
                """))
            {
                Add(command, "@company", companyId.Trim());
                Add(command, "@emp", FormatGuid(employee.Id));
                Add(command, "@year", termination.Year);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var balance = ReadDecimal(reader, 2) - ReadDecimal(reader, 3);
                    if (balance <= 0) continue;
                    leaveLines.Add(new HrSettlementLeaveLine
                    {
                        LeaveTypeId = ReadGuid(reader, 0),
                        LeaveTypeCode = ReadString(reader, 1) ?? string.Empty,
                        Year = termination.Year, Days = balance,
                        Amount = PayrollCalculator.Round(balance * dailyWage)
                    });
                }
            }

            // Unpaid final-month salary, only when no final payslip
            // already paid that month (otherwise it would double-pay).
            var unpaidDays = 0m;
            var finalSlips = await CountAsync(connection, transaction, """
                SELECT COUNT(*) FROM hr_payslips p JOIN hr_payroll_runs r ON r.id = p.run_id
                WHERE p.company_id = @company AND p.employee_id = @emp AND p.status = 'Final'
                  AND r.period_year = @year AND r.period_month = @month
                """,
                ("@company", companyId.Trim()), ("@emp", FormatGuid(employee.Id)),
                ("@year", (object)termination.Year), ("@month", (object)termination.Month)).ConfigureAwait(false);
            if (finalSlips == 0)
            {
                var monthStart = new DateOnly(termination.Year, termination.Month, 1);
                var from = hire > monthStart ? hire : monthStart;
                var calendarDays = termination.DayNumber - from.DayNumber + 1;
                var fromText = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var toText = termination.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var unpaidLeave = await UnpaidLeaveDaysAsync(connection, transaction, companyId, employee.Id, fromText, toText, cancellationToken).ConfigureAwait(false);
                var absent = await AbsentDaysAsync(connection, transaction, companyId, employee.Id, fromText, toText, cancellationToken).ConfigureAwait(false);
                unpaidDays = Math.Min(divisor, Math.Max(0m, calendarDays - unpaidLeave - absent));
            }
            var unpaidAmount = PayrollCalculator.Round(baseSalary / divisor * unpaidDays);

            var loans = await OutstandingLoansAsync(connection, transaction, companyId, employee.Id, cancellationToken).ConfigureAwait(false);
            var loanTotal = PayrollCalculator.Round(loans.Sum(l => PayrollCalculator.Round(l.Outstanding)));

            if (settlement.Id == Guid.Empty) settlement.Id = Guid.NewGuid();
            if (string.IsNullOrWhiteSpace(settlement.SettlementNo))
            {
                var count = await CountAsync(connection, transaction,
                    "SELECT COUNT(*) FROM hr_final_settlements WHERE company_id = @company",
                    ("@company", companyId.Trim())).ConfigureAwait(false);
                settlement.SettlementNo = $"EOS-{termination.Year}-{(count + 1):D4}";
            }
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM hr_final_settlements WHERE company_id = @company AND settlement_no = @no AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@no", settlement.SettlementNo.Trim())).ConfigureAwait(false) > 0)
                throw Invalid($"Settlement number '{settlement.SettlementNo.Trim()}' already exists for this company.");

            settlement.EmployeeCode = employee.EmployeeCode;
            settlement.EmployeeName = employee.FullName;
            settlement.HireDate = employee.HireDate.Trim();
            settlement.TerminationDate = termination.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            settlement.PreviousStatus = employee.Status;
            settlement.ServiceYears = eos.ServiceYears;
            settlement.MonthlyWage = PayrollCalculator.Round(monthlyWage);
            settlement.WageBasis = settings.EosWageBasis.Trim();
            settlement.Divisor = divisor;
            settlement.EosDays = eos.EntitledDays;
            settlement.EosAmount = eos.Amount;
            settlement.LeaveLines = leaveLines;
            settlement.LeaveDays = leaveLines.Sum(l => l.Days);
            settlement.LeaveAmount = leaveLines.Sum(l => l.Amount);
            settlement.UnpaidSalaryDays = unpaidDays;
            settlement.UnpaidSalaryAmount = unpaidAmount;
            settlement.OtherEarnings = PayrollCalculator.Round(settlement.OtherEarnings);
            settlement.OtherDeductions = PayrollCalculator.Round(settlement.OtherDeductions);
            settlement.LoanLines = loans.Select(l => new HrSettlementLoanLine
            {
                LoanId = l.Id, LoanNo = l.LoanNo, ReceivableAccount = l.ReceivableAccount,
                Amount = PayrollCalculator.Round(l.Outstanding)
            }).ToList();
            settlement.LoanDeductions = loanTotal;
            settlement.NetAmount = PayrollCalculator.Round(
                settlement.EosAmount + settlement.LeaveAmount + settlement.UnpaidSalaryAmount
                + settlement.OtherEarnings - settlement.LoanDeductions - settlement.OtherDeductions);
            settlement.ExpenseAccount = settings.EosExpenseAccount.Trim();
            settlement.PayableAccount = settings.EosPayableAccount.Trim();
            settlement.CurrencyCode = CoCur.Normalize(employee.CurrencyCode);
            settlement.Status = HrSettlementStatuses.Draft;
            settlement.JournalDocNo = null;
            settlement.ReversedJournalDocNo = null;

            await using (var insert = CreateCommand(connection, transaction, """
                INSERT INTO hr_final_settlements (id, company_id, settlement_no, employee_id, hire_date,
                    termination_date, termination_reason, previous_status, service_years, monthly_wage,
                    wage_basis, divisor, eos_factor_percent, eos_days, eos_amount, leave_days, leave_amount,
                    unpaid_salary_days, unpaid_salary_amount, other_earnings, loan_deductions,
                    other_deductions, other_deduction_account, net_amount, expense_account, payable_account,
                    currency_code, status, notes, created_by, updated_by)
                VALUES (@id, @company, @no, @emp, @hire, @term, @reason, @prev, @years, @wage,
                    @basis, @divisor, @factor, @eosDays, @eosAmount, @leaveDays, @leaveAmount,
                    @unpaidDays, @unpaidAmount, @otherEarn, @loanDed,
                    @otherDed, @otherDedAccount, @net, @expense, @payable,
                    @currency, 'Draft', @notes, @actor, @actor)
                """))
            {
                Add(insert, "@id", FormatGuid(settlement.Id));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@no", settlement.SettlementNo.Trim());
                Add(insert, "@emp", FormatGuid(employee.Id));
                Add(insert, "@hire", settlement.HireDate);
                Add(insert, "@term", settlement.TerminationDate);
                Add(insert, "@reason", (object?)NullIfBlank(settlement.TerminationReason) ?? DBNull.Value);
                Add(insert, "@prev", settlement.PreviousStatus);
                Add(insert, "@years", settlement.ServiceYears);
                Add(insert, "@wage", settlement.MonthlyWage);
                Add(insert, "@basis", settlement.WageBasis);
                Add(insert, "@divisor", settlement.Divisor);
                Add(insert, "@factor", settlement.EosFactorPercent);
                Add(insert, "@eosDays", settlement.EosDays);
                Add(insert, "@eosAmount", settlement.EosAmount);
                Add(insert, "@leaveDays", settlement.LeaveDays);
                Add(insert, "@leaveAmount", settlement.LeaveAmount);
                Add(insert, "@unpaidDays", settlement.UnpaidSalaryDays);
                Add(insert, "@unpaidAmount", settlement.UnpaidSalaryAmount);
                Add(insert, "@otherEarn", settlement.OtherEarnings);
                Add(insert, "@loanDed", settlement.LoanDeductions);
                Add(insert, "@otherDed", settlement.OtherDeductions);
                Add(insert, "@otherDedAccount", (object?)NullIfBlank(settlement.OtherDeductionAccount) ?? DBNull.Value);
                Add(insert, "@net", settlement.NetAmount);
                Add(insert, "@expense", settlement.ExpenseAccount);
                Add(insert, "@payable", settlement.PayableAccount);
                Add(insert, "@currency", settlement.CurrencyCode);
                Add(insert, "@notes", (object?)NullIfBlank(settlement.Notes) ?? DBNull.Value);
                Add(insert, "@actor", userId.Trim());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var line in leaveLines)
            {
                await using var lineInsert = CreateCommand(connection, transaction, """
                    INSERT INTO hr_settlement_leave_lines (id, company_id, settlement_id, leave_type_id, leave_type_code, year, days, amount)
                    VALUES (@id, @company, @settlement, @type, @code, @year, @days, @amount)
                    """);
                Add(lineInsert, "@id", FormatGuid(Guid.NewGuid()));
                Add(lineInsert, "@company", companyId.Trim());
                Add(lineInsert, "@settlement", FormatGuid(settlement.Id));
                Add(lineInsert, "@type", FormatGuid(line.LeaveTypeId));
                Add(lineInsert, "@code", line.LeaveTypeCode);
                Add(lineInsert, "@year", line.Year);
                Add(lineInsert, "@days", line.Days);
                Add(lineInsert, "@amount", line.Amount);
                await lineInsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return settlement;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Posts a Draft settlement in ONE transaction: the GL
    /// journal (Dr expense per earning part, Cr each loan receivable,
    /// Cr other-deduction account, Cr/Dr net payable), Posted loan
    /// recoveries settling the loans, paid-leave balances consumed by
    /// the encashed days, and the employee marked Terminated. A stale
    /// draft (loan or leave balances moved since creation) refuses —
    /// delete and recreate it so the snapshot is honest.</summary>
    public async Task<string> PostSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrSettlementsTable, settlementId.ToString("D"));
            var settlement = await LoadSettlementAsync(connection, transaction, companyId, settlementId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrSettlementStateInvalid, "The final settlement was not found for this company.");
            if (settlement.Status != HrSettlementStatuses.Draft)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Only a Draft final settlement can be posted (current status: '{settlement.Status}').", settlement.SettlementNo);

            var loans = await OutstandingLoansAsync(connection, transaction, companyId, settlement.EmployeeId, cancellationToken).ConfigureAwait(false);
            var loanTotal = PayrollCalculator.Round(loans.Sum(l => PayrollCalculator.Round(l.Outstanding)));
            if (loanTotal != settlement.LoanDeductions)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Loan balances changed since settlement {settlement.SettlementNo} was drafted; delete and recreate it.",
                    settlement.SettlementNo);
            foreach (var line in settlement.LeaveLines)
            {
                var balance = await ScalarDecimalAsync(connection, transaction, """
                    SELECT COALESCE(MAX(allocated_days - used_days), -1) FROM hr_leave_balances
                    WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year
                    """,
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(settlement.EmployeeId)),
                    ("@type", FormatGuid(line.LeaveTypeId)), ("@year", (object)line.Year)).ConfigureAwait(false);
                if (balance < line.Days)
                    throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                        $"Leave balance for '{line.LeaveTypeCode}' changed since settlement {settlement.SettlementNo} was drafted; delete and recreate it.",
                        settlement.SettlementNo);
            }

            var glLines = new List<GlLineRequest>();
            void Earn(decimal amount, string note)
            {
                if (amount > 0) glLines.Add(new GlLineRequest(settlement.ExpenseAccount, amount, 0m, null, note));
            }
            Earn(settlement.EosAmount, $"{settlement.EmployeeCode} EOS");
            Earn(settlement.LeaveAmount, $"{settlement.EmployeeCode} leave encashment");
            Earn(settlement.UnpaidSalaryAmount, $"{settlement.EmployeeCode} final salary");
            Earn(settlement.OtherEarnings, $"{settlement.EmployeeCode} other earnings");
            foreach (var loan in loans)
                glLines.Add(new GlLineRequest(loan.ReceivableAccount, 0m,
                    PayrollCalculator.Round(loan.Outstanding), null, $"Loan {loan.LoanNo} settled"));
            if (settlement.OtherDeductions > 0)
                glLines.Add(new GlLineRequest(settlement.OtherDeductionAccount!.Trim(), 0m,
                    settlement.OtherDeductions, null, $"{settlement.EmployeeCode} other deductions"));
            if (settlement.NetAmount > 0)
                glLines.Add(new GlLineRequest(settlement.PayableAccount, 0m, settlement.NetAmount, null,
                    $"Final settlement {settlement.SettlementNo} net payable"));
            else if (settlement.NetAmount < 0)
                glLines.Add(new GlLineRequest(settlement.PayableAccount, -settlement.NetAmount, 0m, null,
                    $"Final settlement {settlement.SettlementNo} amount owed by employee"));
            if (glLines.Count == 0)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Final settlement {settlement.SettlementNo} totals zero; there is nothing to post.",
                    settlement.SettlementNo);

            var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid,
                    DateOnly.Parse(settlement.TerminationDate, CultureInfo.InvariantCulture),
                    $"Final settlement {settlement.SettlementNo} ({settlement.EmployeeCode})",
                    "HR-EOS", settlement.Id.ToString("D"), settlement.SettlementNo,
                    settlement.CurrencyCode, 0m, glLines), userId.Trim());

            foreach (var loan in loans)
            {
                await using var recovery = CreateCommand(connection, transaction, """
                    INSERT INTO hr_loan_recoveries (id, company_id, loan_id, run_id, payslip_id, settlement_id, amount, status, created_by, updated_by)
                    VALUES (@id, @company, @loan, NULL, NULL, @settlement, @amount, 'Posted', @actor, @actor)
                    """);
                Add(recovery, "@id", FormatGuid(Guid.NewGuid()));
                Add(recovery, "@company", companyId.Trim());
                Add(recovery, "@loan", FormatGuid(loan.Id));
                Add(recovery, "@settlement", FormatGuid(settlement.Id));
                Add(recovery, "@amount", PayrollCalculator.Round(loan.Outstanding));
                Add(recovery, "@actor", userId.Trim());
                await recovery.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_employee_loans SET status = 'Settled', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                    ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                    ("@id", FormatGuid(loan.Id))).ConfigureAwait(false);
            }
            foreach (var line in settlement.LeaveLines)
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_leave_balances SET used_days = used_days + @days, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@days", (object)line.Days), ("@actor", (object)userId.Trim()),
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(settlement.EmployeeId)),
                    ("@type", FormatGuid(line.LeaveTypeId)), ("@year", (object)line.Year)).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employees SET status = 'Terminated', termination_date = @term, termination_reason = @reason, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@term", (object)settlement.TerminationDate),
                ("@reason", (object?)NullIfBlank(settlement.TerminationReason) ?? DBNull.Value),
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(settlement.EmployeeId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_final_settlements SET status = 'Posted', journal_entry_id = @entry, journal_doc_no = @doc, posted_by = @actor, posted_at = {NowExpr}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@entry", (object)result.JournalEntryId.ToString("D")), ("@doc", (object)result.DocumentNumber),
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(settlement.Id))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Reverses a Posted settlement in ONE transaction: GL
    /// reversal through GlPosting, recoveries marked Reversed (audit
    /// retained, loans re-open), encashed leave restored, and the
    /// employee status restored to its pre-settlement value when it
    /// still carries this settlement's termination.</summary>
    public async Task<string> ReverseSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrSettlementsTable, settlementId.ToString("D"));
            var settlement = await LoadSettlementAsync(connection, transaction, companyId, settlementId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrSettlementStateInvalid, "The final settlement was not found for this company.");
            if (settlement.Status != HrSettlementStatuses.Posted)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Only a Posted final settlement can be reversed (current status: '{settlement.Status}').", settlement.SettlementNo);
            var entryId = await ScalarGuidOrNullAsync(connection, transaction,
                "SELECT journal_entry_id FROM hr_final_settlements WHERE company_id = @company AND id = @id",
                ("@company", companyId.Trim()), ("@id", FormatGuid(settlementId))).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Final settlement {settlement.SettlementNo} has no journal to reverse.", settlement.SettlementNo);

            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider,
                entryId, userId.Trim(), $"Final settlement {settlement.SettlementNo} reversed");
            var reversalDoc = await ScalarStringAsync(connection, transaction,
                "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id",
                ("@id", FormatGuid(reversalId))).ConfigureAwait(false) ?? string.Empty;

            await ExecAsync(connection, transaction,
                $"UPDATE hr_loan_recoveries SET status = 'Reversed', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND settlement_id = @id AND status = 'Posted'",
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(settlementId))).ConfigureAwait(false);
            await ExecAsync(connection, transaction, $"""
                UPDATE hr_employee_loans SET status = 'Active', updated_by = @actor, updated_at = {NowExpr}
                WHERE company_id = @company AND status = 'Settled'
                  AND id IN (SELECT loan_id FROM hr_loan_recoveries WHERE settlement_id = @id)
                """,
                ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()),
                ("@id", FormatGuid(settlementId))).ConfigureAwait(false);
            foreach (var line in settlement.LeaveLines)
                await ExecAsync(connection, transaction,
                    $"UPDATE hr_leave_balances SET used_days = used_days - @days, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND employee_id = @emp AND leave_type_id = @type AND year = @year",
                    ("@days", (object)line.Days), ("@actor", (object)userId.Trim()),
                    ("@company", companyId.Trim()), ("@emp", FormatGuid(settlement.EmployeeId)),
                    ("@type", FormatGuid(line.LeaveTypeId)), ("@year", (object)line.Year)).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_employees SET status = @prev, termination_date = NULL, termination_reason = NULL, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'Terminated' AND termination_date = @term",
                ("@prev", (object)settlement.PreviousStatus), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(settlement.EmployeeId)),
                ("@term", (object)settlement.TerminationDate)).ConfigureAwait(false);
            await ExecAsync(connection, transaction,
                $"UPDATE hr_final_settlements SET status = 'Reversed', reversed_journal_doc_no = @doc, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
                ("@doc", (object)reversalDoc), ("@actor", (object)userId.Trim()),
                ("@company", companyId.Trim()), ("@id", FormatGuid(settlementId))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return reversalDoc;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task DeleteDraftSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.HrSettlementsTable, settlementId.ToString("D"));
            var settlement = await LoadSettlementAsync(connection, transaction, companyId, settlementId, cancellationToken).ConfigureAwait(false)
                ?? throw new AppError(ErrorCodes.HrSettlementStateInvalid, "The final settlement was not found for this company.");
            if (settlement.Status != HrSettlementStatuses.Draft)
                throw new AppError(ErrorCodes.HrSettlementStateInvalid,
                    $"Only a Draft final settlement can be deleted (current status: '{settlement.Status}').", settlement.SettlementNo);
            await ExecAsync(connection, transaction,
                "DELETE FROM hr_settlement_leave_lines WHERE settlement_id = @id",
                ("@id", FormatGuid(settlementId))).ConfigureAwait(false);
            await SoftDeleteAsync(connection, transaction, "hr_final_settlements", companyId, settlementId, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    // ==================================================================
    // Reports
    // ==================================================================

    public async Task<IReadOnlyList<HrPayrollDeptRow>> GetPayrollSummaryByDeptAsync(string companyId, Guid runId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT COALESCE(department_name, '') AS dept, COUNT(*), COALESCE(SUM(gross_pay), 0),
                   COALESCE(SUM(total_deductions), 0), COALESCE(SUM(net_pay), 0), COALESCE(SUM(employer_cost), 0)
            FROM hr_payslips WHERE company_id = @company AND run_id = @run
            GROUP BY department_name ORDER BY dept
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@run", FormatGuid(runId));
        var result = new List<HrPayrollDeptRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new HrPayrollDeptRow(ReadString(reader, 0) ?? string.Empty,
                Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                ReadDecimal(reader, 2), ReadDecimal(reader, 3), ReadDecimal(reader, 4), ReadDecimal(reader, 5)));
        return result;
    }

    // ==================================================================
    // Shared helpers (BomRepository conventions)
    // ==================================================================

    private async Task UpsertAsync(DbConnection connection, DbTransaction transaction, string table, Guid id,
        string companyId, string userId, (string Column, object? Value)[] columns, CancellationToken cancellationToken)
    {
        var exists = await CountAsync(connection, transaction,
            $"SELECT COUNT(*) FROM {table} WHERE company_id = @company AND id = @id",
            ("@company", companyId.Trim()), ("@id", FormatGuid(id))).ConfigureAwait(false) > 0;
        if (exists)
        {
            var sets = string.Join(", ", columns.Select((c, i) => $"{c.Column} = @p{i}"));
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE {table} SET {sets}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id");
            for (var i = 0; i < columns.Length; i++) Add(update, $"@p{i}", columns[i].Value ?? DBNull.Value);
            Add(update, "@actor", userId.Trim());
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(id));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var cols = string.Join(", ", columns.Select(c => c.Column));
            var pars = string.Join(", ", columns.Select((c, i) => $"@p{i}"));
            await using var insert = CreateCommand(connection, transaction,
                $"INSERT INTO {table} (id, company_id, {cols}, created_by, updated_by) VALUES (@id, @company, {pars}, @actor, @actor)");
            Add(insert, "@id", FormatGuid(id));
            Add(insert, "@company", companyId.Trim());
            for (var i = 0; i < columns.Length; i++) Add(insert, $"@p{i}", columns[i].Value ?? DBNull.Value);
            Add(insert, "@actor", userId.Trim());
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SoftDeleteAsync(DbConnection connection, DbTransaction transaction, string table,
        string companyId, Guid id, string userId, CancellationToken cancellationToken)
    {
        // Legal hold (migration 186): held HR records (employee,
        // payroll run, final settlement) cannot be binned/deleted.
        if (DocArchive.IsSubject(table))
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, table, id.ToString("D"));
        await ExecAsync(connection, transaction,
            $"UPDATE {table} SET is_deleted = {BoolTrue}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id",
            ("@actor", (object)userId.Trim()), ("@company", companyId.Trim()), ("@id", FormatGuid(id))).ConfigureAwait(false);
    }

    private static async Task<long> CountAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? 0 : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task<decimal> ScalarDecimalAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? 0m : Convert.ToDecimal(result, CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarStringAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task<Guid?> ScalarGuidOrNullAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        var value = await ScalarStringAsync(connection, transaction, sql, parameters).ConfigureAwait(false);
        return value is not null && Guid.TryParse(value, out var guid) ? guid : null;
    }

    private static async Task ExecAsync(DbConnection connection, DbTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task RollbackAsync(DbTransaction transaction)
    {
        try { await transaction.RollbackAsync().ConfigureAwait(false); }
        catch (InvalidOperationException) { /* already completed */ }
    }

    private static (string From, string To) PeriodBounds(int year, int month)
    {
        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        return (from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private object? NullGuid(Guid? value) => value is Guid guid ? FormatGuid(guid) : null;

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null) command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString("D");

    private static Guid ReadGuidValue(object value) => value switch
    {
        Guid g => g,
        string s when Guid.TryParse(s, out var parsed) => parsed,
        _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
    };

    private static Guid ReadGuid(DbDataReader reader, int ordinal) => ReadGuidValue(reader.GetValue(ordinal));

    private static Guid? ReadGuidOrNull(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : ReadGuidValue(reader.GetValue(ordinal));

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(DbDataReader reader, int ordinal)
        => !reader.IsDBNull(ordinal) && Convert.ToBoolean(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
