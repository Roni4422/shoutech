using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Views;

using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services;

/// <summary>
/// Resolves tax settings and effective-dated rules for the active company.

/// </summary>
public static class TaxSvc
{
    // Tax is opt-in per company. Country selection alone never enables taxation.
    // Country rates are stored as effective-dated company rules, not hard-coded here.

    public sealed record TaxCodeRec(string Code, string Name, decimal Rate, string Country, string CalculationMode, string ProgramCode = "DEFAULT");

    public sealed record TaxSettingsRec(string CountryCode, bool Enabled, string Scheme, string RegistrationNumber);

    public sealed record TaxRuleRec(
        string Code, string Name, string TaxType, string Treatment, decimal Rate,
        string CalculationMode, bool IsCompound, bool IsRecoverable,
        string OutputAccountCode, string InputAccountCode,
        DateTime EffectiveFrom, DateTime? EffectiveTo,
        bool IsDefault, bool IsActive, string DataStatus, string SourceUrl, string SourceReference,
        // Withholding (W1, migration 114): a rule may be a withholding
        // class rule with its own payable account + threshold.
        bool IsWithholding = false, string WithholdingAccountCode = "",
        decimal? WithholdingThresholdAmount = null, string WithholdingThresholdMode = "PerDocument",
        string ProgramCode = "DEFAULT");

    public sealed record TaxRuleDraft(
        string Code,
        string Name,
        string TaxType,
        string Treatment,
        decimal Rate,
        DateTime EffectiveFrom,
        DateTime? EffectiveTo,
        bool IsRecoverable,
        bool IsCompound,
        bool IsDefault,
        string OutputAccountCode,
        string InputAccountCode,
        string CalculationMode = "Exclusive",
        string SourceUrl = "",
        string SourceReference = "",
        bool IsWithholding = false,
        string WithholdingAccountCode = "",
        decimal? WithholdingThresholdAmount = null,
        string WithholdingThresholdMode = "PerDocument",
        string ProgramCode = "DEFAULT");

    public static bool IsEnabled
    {
        get
        {
            try { return ReadTaxEnabled(); }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.IsEnabled");
                return false;
            }
        }
    }

    /// <summary>
    /// The company-chosen tax system code. An empty request means the
    /// company's default active tax program; a named request is kept
    /// (upper-cased) so a document's per-document choice survives.
    /// </summary>
    public static string NormalizeProgramCode(string? programCode)
    {
        var code = (programCode ?? string.Empty).Trim().ToUpperInvariant();
        return code.Length == 0 ? GetDefaultProgramCode() : code;
    }

    /// <summary>The company's chosen tax system record, or null when
    /// no active program exists yet.</summary>
    public static TaxProgramRec? GetDefaultProgram()
    {
        var programs = LoadPrograms().Where(p => p.IsActive).ToList();
        return programs.FirstOrDefault(p => p.IsDefault) ?? programs.FirstOrDefault();
    }

    /// <summary>
    /// The default rate of the chosen tax system (the company system
    /// when no program is named), effective on the given date.
    /// </summary>
    public static decimal GetDefaultRate(string? programCode = null, DateTime? asOf = null)
    {
        if (!IsEnabled) return 0m;

        try
        {
            var codes = LoadCodes(asOf, NormalizeProgramCode(programCode));
            return codes.Count > 0 ? codes[0].Rate : 0m;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.GetDefaultRate");
            return 0m;
        }
    }

    /// <summary>
    /// The default tax code of the chosen tax system matching
    /// <see cref="GetDefaultRate"/>, or empty when tax is disabled or
    /// the system has no usable code. POS checkout needs the code,
    /// not only the rate: the tax register rejects a taxed line with
    /// no code, which rolled back every taxed POS sale.
    /// </summary>
    public static string GetDefaultCode(string? programCode = null, DateTime? asOf = null)
    {
        if (!IsEnabled) return string.Empty;
        try
        {
            var codes = LoadCodes(asOf, NormalizeProgramCode(programCode));
            return codes.Count > 0 ? codes[0].Code : string.Empty;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.GetDefaultCode");
            return string.Empty;
        }
    }

    /// <summary>The code of the chosen system whose approved rate
    /// matches, or empty when the system has no such code.</summary>
    public static string GetCodeForRate(decimal rate, string? programCode = null, DateTime? asOf = null)
    {
        if (!IsEnabled) return string.Empty;
        var codes = LoadCodes(asOf, NormalizeProgramCode(programCode));
        return codes.FirstOrDefault(x => x.Rate == rate)?.Code ?? string.Empty;
    }

    /// <summary>
    /// Resolves a item's tax classification INSIDE the chosen tax
    /// system: the item's tax code when that code belongs to the
    /// system, else the system code matching the item rate, else
    /// the system default. A item rate/code from another system
    /// therefore never leaks into a document governed by this system.
    /// </summary>
    public static (decimal Rate, string Code, string CalculationMode) ResolveItemTax(
        string? itemTaxCode, decimal itemTaxRate, string? programCode = null, DateTime? asOf = null)
    {
        if (!IsEnabled) return (0m, string.Empty, "Exclusive");
        var codes = LoadCodes(asOf, NormalizeProgramCode(programCode));
        if (codes.Count == 0) return (0m, string.Empty, "Exclusive");

        var code = (itemTaxCode ?? string.Empty).Trim();
        var byCode = code.Length == 0
            ? null
            : codes.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
        if (byCode is not null) return (byCode.Rate, byCode.Code, byCode.CalculationMode);

        var byRate = codes.FirstOrDefault(x => x.Rate == itemTaxRate);
        if (byRate is not null) return (byRate.Rate, byRate.Code, byRate.CalculationMode);

        var fallback = codes[0];
        return (fallback.Rate, fallback.Code, fallback.CalculationMode);
    }

    /// <summary>Resolves a bare item rate inside the chosen tax
    /// system (see <see cref="ResolveItemTax"/>).</summary>
    public static (decimal Rate, string Code, string CalculationMode) ResolveRateForItem(
        decimal itemTaxRate, string? programCode = null, DateTime? asOf = null)
        => ResolveItemTax(null, itemTaxRate, programCode, asOf);

    /// <summary>
    /// Persists the explicit company decision. A false value disables tax
    /// calculations without deleting historical tax rules or posted tax data.
    /// </summary>
    public static void SetTaxEnabled(string countryCode, bool enabled, string taxScheme = "", string registrationNumber = "")
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new UnauthorizedAccessException("The current user is not authorized to change company tax settings.");

        var code = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!TaxCountryPackCatalog.TryGet(code, out _))
            throw new ArgumentException("A supported country or jurisdiction code is required.", nameof(countryCode));

        var companyCode = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new AppError(ErrorCodes.PartyBlacklisted,"An active company is required to configure taxation.");

        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("The active company database is unavailable.");

        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO company_tax_settings
                    (company_code, country_code, tax_enabled, tax_scheme, registration_number,
                     effective_from, updated_by, updated_at)
                VALUES ($company, $country, $enabled, $scheme, $registration,
                        CURRENT_DATE, $updatedBy, CURRENT_TIMESTAMP)
                ON CONFLICT(company_code) DO UPDATE SET
                    country_code = excluded.country_code,
                    tax_enabled = excluded.tax_enabled,
                    tax_scheme = excluded.tax_scheme,
                    registration_number = excluded.registration_number,
                    effective_from = excluded.effective_from,
                    updated_by = excluded.updated_by,
                    updated_at = CURRENT_TIMESTAMP;
                """;
            Add(command, "$company", companyCode);
            Add(command, "$country", code);
            Add(command, "$enabled", enabled);
            Add(command, "$scheme", string.IsNullOrWhiteSpace(taxScheme) &&
                TaxCountryPackCatalog.TryGet(code, out var pack) ? pack.Regime.ToString() : taxScheme ?? string.Empty);
            Add(command, "$registration", registrationNumber ?? string.Empty);
            Add(command, "$updatedBy", AppState.CurrentUser?.Username ?? Environment.UserName);
            command.ExecuteNonQuery();

            if (enabled)
            {
                using (var program = connection.CreateCommand())
                {
                    program.Transaction = transaction;
                    program.CommandText = $"""
                        INSERT INTO tax_programs
                            (company_code, program_code, program_name, program_kind, calculation_basis,
                             compounding_order, effective_from, is_default, is_active, created_by, country_code)
                        VALUES
                            ($company, 'DEFAULT', $programName, 'VAT', 'Exclusive',
                             0, CURRENT_DATE, {(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")},
                             {(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")}, $createdBy, $country)
                        ON CONFLICT(company_code, program_code) DO NOTHING;
                        """;
                    Add(program, "$company", companyCode);
                    Add(program, "$programName", TaxCountryPackCatalog.TryGet(code, out var seedPack) ? seedPack.CountryName + " tax" : "Default tax program");
                    Add(program, "$createdBy", Environment.UserName);
                    Add(program, "$country", code);
                    program.ExecuteNonQuery();
                    using var programCountry = connection.CreateCommand();
                    programCountry.Transaction = transaction;
                    programCountry.CommandText = "UPDATE tax_programs SET country_code=$country WHERE company_code=$company AND program_code='DEFAULT' AND COALESCE(country_code, '')='';";
                    Add(programCountry, "$company", companyCode);
                    Add(programCountry, "$country", code);
                    programCountry.ExecuteNonQuery();
                }

                var dateExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($effectiveFrom AS date)" : "$effectiveFrom";
                var verifiedExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($verifiedOn AS date)" : "$verifiedOn";
                foreach (var rule in TaxCountryPackCatalog.GetInitialRules(code))
                {
                    using var insert = connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = $"""
                        INSERT INTO company_tax_rules
                            (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                             rate, calculation_mode, is_compound, is_recoverable, output_account_code,
                             input_account_code, effective_from, is_default, is_active, created_by,
                             source_url, source_reference, verified_on, data_status)
                        VALUES
                            ($company, $country, $taxCode, $taxName, $taxType, $treatment,
                             $rate, 'Exclusive', {(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")},
                             $recoverable, $outputAccount, $inputAccount, {dateExpression},
                             $isDefault, {(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")},
                             $createdBy, $sourceUrl, $sourceReference, {verifiedExpression},
                             'BASELINE_REVIEW_REQUIRED')
                        ON CONFLICT(company_code, tax_code, effective_from) DO NOTHING;
                        """;
                    Add(insert, "$company", companyCode);
                    Add(insert, "$country", code);
                    Add(insert, "$taxCode", rule.Code);
                    Add(insert, "$taxName", rule.Name);
                    Add(insert, "$taxType", rule.TaxType);
                    Add(insert, "$treatment", rule.Treatment);
                    Add(insert, "$rate", rule.Rate);
                    Add(insert, "$recoverable", rule.IsRecoverable);
                    Add(insert, "$outputAccount", rule.OutputAccountCode);
                    Add(insert, "$inputAccount", rule.InputAccountCode);
                    Add(insert, "$effectiveFrom", rule.EffectiveFrom);
                    Add(insert, "$isDefault", rule.IsDefault);
                    Add(insert, "$createdBy", Environment.UserName);
                    Add(insert, "$sourceUrl", rule.SourceUrl);
                    Add(insert, "$sourceReference", rule.SourceReference);
                    Add(insert, "$verifiedOn", DBNull.Value);
                    insert.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception rbEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, rbEx, "TaxSvc.Rollback"); }
            throw;
        }

        var user = AppState.CurrentUser;
        SecurityAuditLog.Write(companyCode, user?.Id, user?.Username ?? Environment.UserName,
            enabled ? SecurityAuditLog.TaxSettingsEnabled : SecurityAuditLog.TaxSettingsDisabled,
            $"Country={code}; Scheme={taxScheme ?? string.Empty}");
    }

    /// <summary>
    /// Saves a company-specific, effective-dated tax rule. This is the
    /// configuration path for jurisdictions that require state, local,
    /// schedule, or other non-uniform rates. Posted tax snapshots are never
    /// rewritten when a rule is changed.
    /// </summary>
    public static void SaveRule(TaxRuleDraft rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var code = (rule.Code ?? string.Empty).Trim().ToUpperInvariant();
        var name = (rule.Name ?? string.Empty).Trim();
        var taxType = (rule.TaxType ?? string.Empty).Trim().ToUpperInvariant();
        var treatment = (rule.Treatment ?? string.Empty).Trim();
        var outputAccount = (rule.OutputAccountCode ?? string.Empty).Trim();
        var inputAccount = (rule.InputAccountCode ?? string.Empty).Trim();
        var calculationMode = (rule.CalculationMode ?? string.Empty).Trim();
        var programCode = string.IsNullOrWhiteSpace(rule.ProgramCode) ? "DEFAULT" : rule.ProgramCode.Trim().ToUpperInvariant();
        if (programCode.Length > 50)
            throw new ArgumentException("Tax program code cannot exceed 50 characters.", nameof(rule));

        if (code.Length is < 1 or > 50 || name.Length is < 1 or > 200 ||
            taxType.Length is < 1 or > 40 || treatment.Length is < 1 or > 40)
            throw new ArgumentException("Tax code, name, type, and treatment are required and must fit the schema.", nameof(rule));
        if (rule.Rate < 0m || rule.Rate > 100000m)
            throw new ArgumentOutOfRangeException(nameof(rule), "Tax rate must be between 0 and 100000 percent.");
        if (calculationMode is not ("Exclusive" or "Inclusive"))
            throw new ArgumentException("Calculation mode must be Exclusive or Inclusive.", nameof(rule));
        if (rule.EffectiveTo.HasValue && rule.EffectiveTo.Value.Date < rule.EffectiveFrom.Date)
            throw new ArgumentException("Tax rule end date cannot precede its effective date.", nameof(rule));
        if (outputAccount.Length > 50 || inputAccount.Length > 50)
            throw new ArgumentException("Tax account codes cannot exceed 50 characters.", nameof(rule));
        // Withholding (W1): a withholding rule must name its payable
        // (liability) account, carry a rate in (0, 100], and a sane
        // threshold — catalogued PUR-1014, never a silent default.
        var withholdingAccount = (rule.WithholdingAccountCode ?? string.Empty).Trim();
        var thresholdMode = (rule.WithholdingThresholdMode ?? string.Empty).Trim();
        if (rule.IsWithholding)
        {
            if (withholdingAccount.Length is < 1 or > 50 || rule.Rate <= 0m || rule.Rate > 100m
                || thresholdMode is not ("PerDocument" or "Cumulative")
                || (rule.WithholdingThresholdAmount is decimal th && th < 0m))
                throw new AppError(ErrorCodes.WithholdingConfigurationInvalid,
                    $"Withholding rule '{code}' requires a payable account, a rate between 0 and 100, a PerDocument/Cumulative threshold mode and a non-negative threshold.", code);
        }

        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new UnauthorizedAccessException("The current user is not authorized to manage tax rules.");
        if (!IsEnabled)
            throw new InvalidOperationException("Enable the company's tax system before adding tax rules.");

        var companyCode = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("An active company database is required to save tax rules.");

        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        var countryCode = string.Empty;
        try
        {
            using (var settings = connection.CreateCommand())
            {
                settings.Transaction = transaction;
                settings.CommandText = "SELECT country_code FROM company_tax_settings WHERE company_code=$company AND tax_enabled = " +
                    (DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1") + " LIMIT 1;";
                Add(settings, "$company", companyCode);
                countryCode = Convert.ToString(settings.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(countryCode))
                throw new InvalidOperationException("The active company has no enabled tax jurisdiction.");

            using (var programCheck = connection.CreateCommand())
            {
                programCheck.Transaction = transaction;
                programCheck.CommandText = "SELECT COALESCE(country_code, '') FROM tax_programs WHERE company_code=$company AND program_code=$programCode AND is_active = " +
                    (DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1") + " LIMIT 1;";
                Add(programCheck, "$company", companyCode);
                Add(programCheck, "$programCode", programCode);
                var programCountry = Convert.ToString(programCheck.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (programCountry is null)
                    throw new InvalidOperationException(
                        $"Tax program '{programCode}' does not exist or is inactive for this company. Create the program before assigning tax rules to it.");
                // A country program's rules belong to that country even
                // when the company's home tax country is another one.
                if (!string.IsNullOrWhiteSpace(programCountry))
                    countryCode = programCountry.Trim().ToUpperInvariant();
            }

            // No invented rates: a Gulf country whose own pack has no
            // VAT in force (Kuwait, Qatar) accepts a future VAT rule
            // only as preparation - future effective date plus the
            // official source it rests on - and LoadCodes still will
            // not charge it until an updated pack says VAT is in force.
            if (!GulfTaxLawCatalog.VatChargeable(countryCode)
                && string.Equals(taxType, "VAT", StringComparison.OrdinalIgnoreCase)
                && rule.Rate > 0m
                && (rule.EffectiveFrom.Date <= AppClock.Today
                    || string.IsNullOrWhiteSpace(rule.SourceUrl)))
                throw new InvalidOperationException(
                    "VAT is not in force in this jurisdiction: a VAT rate may only be prepared with a future effective date and its official government source, and it charges nothing until the country pack is updated from the official law.");

            var dateExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($effectiveFrom AS date)" : "$effectiveFrom";
            var endExpression = rule.EffectiveTo.HasValue
                ? (DatabaseRuntime.IsPostgreSql() ? "CAST($effectiveTo AS date)" : "$effectiveTo")
                : "NULL";
            var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
            var inactiveValue = DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0";

            if (rule.IsDefault)
            {
                using var clearDefault = connection.CreateCommand();
                clearDefault.Transaction = transaction;
                clearDefault.CommandText = $"""
                    UPDATE company_tax_rules
                    SET is_default = {inactiveValue}
                    WHERE company_code=$company AND country_code=$country
                      AND COALESCE(program_code, 'DEFAULT') = $programCode
                      AND effective_from = {dateExpression}
                      AND is_default = {activeValue}
                      AND tax_code <> $taxCode;
                    """;
                Add(clearDefault, "$company", companyCode);
                Add(clearDefault, "$country", countryCode);
                Add(clearDefault, "$programCode", programCode);
                Add(clearDefault, "$effectiveFrom", rule.EffectiveFrom.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(clearDefault, "$taxCode", code);
                clearDefault.ExecuteNonQuery();
            }

            using (var save = connection.CreateCommand())
            {
                save.Transaction = transaction;
                save.CommandText = $"""
                    INSERT INTO company_tax_rules
                        (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                         rate, calculation_mode, is_compound, is_recoverable, output_account_code,
                         input_account_code, effective_from, effective_to, is_default, is_active,
                         created_by, source_url, source_reference, verified_on, data_status,
                         is_withholding, withholding_account_code, withholding_threshold_amount,
                         withholding_threshold_mode, program_code)
                    VALUES
                        ($company, $country, $taxCode, $taxName, $taxType, $treatment,
                         $rate, $calculationMode, $isCompound, $isRecoverable, $outputAccount,
                         $inputAccount, {dateExpression}, {endExpression}, $isDefault, {activeValue},
                         $createdBy, $sourceUrl, $sourceReference, NULL, 'USER_CONFIGURED',
                         $isWithholding, $withholdingAccount, $withholdingThreshold, $withholdingMode,
                         $programCode)
                    ON CONFLICT(company_code, tax_code, effective_from) DO UPDATE SET
                        country_code=excluded.country_code,
                        tax_name=excluded.tax_name,
                        tax_type=excluded.tax_type,
                        tax_treatment=excluded.tax_treatment,
                        rate=excluded.rate,
                        calculation_mode=excluded.calculation_mode,
                        is_compound=excluded.is_compound,
                        is_recoverable=excluded.is_recoverable,
                        output_account_code=excluded.output_account_code,
                        input_account_code=excluded.input_account_code,
                        effective_to=excluded.effective_to,
                        is_default=excluded.is_default,
                        is_active=excluded.is_active,
                        created_by=excluded.created_by,
                        source_url=CASE WHEN excluded.source_url='' THEN company_tax_rules.source_url ELSE excluded.source_url END,
                        source_reference=CASE WHEN excluded.source_reference='' THEN company_tax_rules.source_reference ELSE excluded.source_reference END,
                        is_withholding=excluded.is_withholding,
                        withholding_account_code=excluded.withholding_account_code,
                        withholding_threshold_amount=excluded.withholding_threshold_amount,
                        withholding_threshold_mode=excluded.withholding_threshold_mode,
                        program_code=excluded.program_code,
                        data_status='USER_CONFIGURED';
                    """;
                Add(save, "$company", companyCode);
                Add(save, "$country", countryCode);
                Add(save, "$taxCode", code);
                Add(save, "$taxName", name);
                Add(save, "$taxType", taxType);
                Add(save, "$treatment", treatment);
                Add(save, "$rate", rule.Rate);
                Add(save, "$calculationMode", calculationMode);
                Add(save, "$isCompound", rule.IsCompound);
                Add(save, "$isRecoverable", rule.IsRecoverable);
                Add(save, "$outputAccount", outputAccount);
                Add(save, "$inputAccount", inputAccount);
                Add(save, "$effectiveFrom", rule.EffectiveFrom.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (rule.EffectiveTo.HasValue)
                    Add(save, "$effectiveTo", rule.EffectiveTo.Value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(save, "$isDefault", rule.IsDefault);
                Add(save, "$createdBy", Environment.UserName);
                Add(save, "$sourceUrl", rule.SourceUrl ?? string.Empty);
                Add(save, "$sourceReference", rule.SourceReference ?? string.Empty);
                Add(save, "$isWithholding", rule.IsWithholding);
                Add(save, "$withholdingAccount", withholdingAccount);
                Add(save, "$withholdingThreshold", (object?)rule.WithholdingThresholdAmount ?? DBNull.Value);
                Add(save, "$withholdingMode", string.IsNullOrWhiteSpace(thresholdMode) ? "PerDocument" : thresholdMode);
                Add(save, "$programCode", programCode);
                save.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception rbEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, rbEx, "TaxSvc.Rollback"); }
            throw;
        }

        var user = AppState.CurrentUser;
        SecurityAuditLog.Write(companyCode, user?.Id, user?.Username ?? Environment.UserName,
            SecurityAuditLog.TaxRuleSaved,
            $"Code={code}; Program={programCode}; Country={countryCode}; Rate={rule.Rate.ToString(CultureInfo.InvariantCulture)}; Treatment={treatment}; EffectiveFrom={rule.EffectiveFrom:yyyy-MM-dd}");
    }

    private static bool ReadTaxEnabled()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        var companyCode = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(companyCode)) return false;

        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT tax_enabled FROM company_tax_settings WHERE company_code = $company LIMIT 1;";
        Add(command, "$company", companyCode);
        var value = command.ExecuteScalar();
        return value is not null and not DBNull &&
            (value is bool flag ? flag : Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1);
    }

    /// <summary>Deactivates one tax rule (history and posted tax
    /// snapshots are retained; the rule simply stops resolving).</summary>
    public static void DeleteRule(string code, DateTime effectiveFrom)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new UnauthorizedAccessException("The current user is not authorized to manage tax rules.");
        var companyCode = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("An active company database is required to delete tax rules.");
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE company_tax_rules SET is_active = " +
            (DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0") +
            " WHERE company_code=$company AND tax_code=$code AND effective_from=" +
            (DatabaseRuntime.IsPostgreSql() ? "CAST($from AS date)" : "$from") + ";";
        Add(command, "$company", companyCode);
        Add(command, "$code", (code ?? string.Empty).Trim().ToUpperInvariant());
        Add(command, "$from", effectiveFrom.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (command.ExecuteNonQuery() == 0)
            throw new InvalidOperationException("The selected tax rule no longer exists.");
        var user = AppState.CurrentUser;
        SecurityAuditLog.Write(companyCode, user?.Id, user?.Username ?? Environment.UserName,
            SecurityAuditLog.TaxRuleSaved, $"Deleted code={code}; EffectiveFrom={effectiveFrom:yyyy-MM-dd}");
    }

    /// <summary>A detected change on an official government tax
    /// source of the company's country. A change is a prompt to
    /// review the official law - it never changes a rate by itself.</summary>
    public sealed record TaxLawNotice(string CountryCode, string SourceUrl, string DetectedOn);

    private static string TaxWatchScope() =>
        $"{AppState.CurrentCompanyCode ?? "no-company"}/{AppState.CurrentUser?.Username ?? "anonymous"}/TaxWatch";

    /// <summary>The stored, not-yet-superseded tax-law notice for a
    /// country, or null. Shown in the main window day information.</summary>
    public static TaxLawNotice? LoadTaxLawNotice(string countryCode)
    {
        var code = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        var raw = WinPref.LoadValue(TaxWatchScope(), $"Notice.{code}");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Split('|', 2);
        return parts.Length == 2 ? new TaxLawNotice(code, parts[1], parts[0]) : null;
    }

    /// <summary>
    /// Permanent tax-law watch: at most once a day, fetch the
    /// official government sources of this country's own pack and
    /// compare a content fingerprint with the stored baseline.
    /// First sight only baselines; a later change stores a notice
    /// for the day information. Offline or unreachable sources are
    /// graceful: the stored notice (if any) is returned and nothing
    /// is shown or changed. Rates never change from this check -
    /// a pack update reviewed against the official law does that.
    /// </summary>
    public static async Task<TaxLawNotice?> CheckTaxLawUpdatesAsync(
        string countryCode, bool force = false)
    {
        var code = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!GulfTaxLawCatalog.TryGet(code, out var law))
            return null;
        var scope = TaxWatchScope();
        var today = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!force && WinPref.LoadValue(scope, $"Checked.{code}") == today)
            return LoadTaxLawNotice(code);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShouTech-ERP tax-law watch");
            foreach (var url in law.OfficialSourceUrls)
            {
                var bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);
                var fingerprint = Convert.ToHexString(
                    SHA256.HashData(bytes.AsSpan(0, Math.Min(bytes.Length, 512 * 1024))));
                var key = $"Hash.{code}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16]}";
                var baseline = WinPref.LoadValue(scope, key);
                WinPref.SaveValue(scope, key, fingerprint);
                if (baseline is not null && baseline != fingerprint)
                    WinPref.SaveValue(scope, $"Notice.{code}", $"{today}|{url}");
            }
            WinPref.SaveValue(scope, $"Checked.{code}", today);
            // A pack reviewed after the notice supersedes it.
            var notice = LoadTaxLawNotice(code);
            if (notice is not null
                && string.CompareOrdinal(law.ReviewedOn, notice.DetectedOn) > 0)
            {
                WinPref.SaveValue(scope, $"Notice.{code}", string.Empty);
                return null;
            }
            return notice;
        }
        catch (Exception ex)
        {
            // Offline-first: no dialog, no state change, stored
            // notice still shows in the day information.
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.CheckTaxLawUpdates");
            return LoadTaxLawNotice(code);
        }
    }

    public static TaxSettingsRec? LoadSettings()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(company))
            return null;

        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT country_code, tax_enabled, COALESCE(tax_scheme, ''), COALESCE(registration_number, '')
            FROM company_tax_settings
            WHERE company_code=$company
            LIMIT 1;
            """;
        Add(command, "$company", company);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new TaxSettingsRec(
            Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
            ToBoolean(reader.GetValue(1)),
            Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
            Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty);
    }

    public static IReadOnlyList<TaxRuleRec> LoadRules()
    {
        var list = new List<TaxRuleRec>();
        var cs = DatabaseRuntime.GetConnectionString();
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(company))
            return list;

        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT tax_code, COALESCE(tax_name, tax_code), COALESCE(tax_type, ''),
                   COALESCE(tax_treatment, ''), COALESCE(rate, 0), COALESCE(calculation_mode, 'Exclusive'),
                   is_compound, is_recoverable,
                   COALESCE(output_account_code, ''), COALESCE(input_account_code, ''),
                   effective_from, effective_to, is_default, is_active,
                   COALESCE(data_status, 'USER_CONFIGURED'),
                   COALESCE(source_url, ''), COALESCE(source_reference, ''),
                   COALESCE(is_withholding, FALSE), COALESCE(withholding_account_code, ''),
                   withholding_threshold_amount, COALESCE(withholding_threshold_mode, 'PerDocument'),
                   COALESCE(program_code, 'DEFAULT')
            FROM company_tax_rules
            WHERE company_code=$company
            ORDER BY COALESCE(program_code, 'DEFAULT'), tax_code, effective_from DESC;
            """;
        Add(command, "$company", company);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var effectiveFrom = Convert.ToDateTime(reader.GetValue(10), CultureInfo.InvariantCulture);
            var effectiveTo = reader.IsDBNull(11)
                ? (DateTime?)null
                : Convert.ToDateTime(reader.GetValue(11), CultureInfo.InvariantCulture);
            list.Add(new TaxRuleRec(
                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "Exclusive",
                ToBoolean(reader.GetValue(6)),
                ToBoolean(reader.GetValue(7)),
                Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture) ?? string.Empty,
                effectiveFrom,
                effectiveTo,
                ToBoolean(reader.GetValue(12)),
                ToBoolean(reader.GetValue(13)),
                Convert.ToString(reader.GetValue(14), CultureInfo.InvariantCulture) ?? "USER_CONFIGURED",
                Convert.ToString(reader.GetValue(15), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(16), CultureInfo.InvariantCulture) ?? string.Empty,
                ToBoolean(reader.GetValue(17)),
                Convert.ToString(reader.GetValue(18), CultureInfo.InvariantCulture) ?? string.Empty,
                reader.IsDBNull(19) ? (decimal?)null : Convert.ToDecimal(reader.GetValue(19), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(20), CultureInfo.InvariantCulture) ?? "PerDocument",
                Convert.ToString(reader.GetValue(21), CultureInfo.InvariantCulture) ?? "DEFAULT"));
        }
        return list.AsReadOnly();
    }

    public sealed record TaxProgramRec(
        string ProgramCode, string ProgramName, string ProgramKind,
        string CalculationBasis, int CompoundingOrder,
        string LiabilityAccountCode, string RecoverableAccountCode,
        DateTime EffectiveFrom, bool IsDefault, bool IsActive, string CountryCode = "");

    public sealed record TaxProgramDraft(
        string ProgramCode, string ProgramName, string ProgramKind,
        string CalculationBasis = "Exclusive", int CompoundingOrder = 0,
        string LiabilityAccountCode = "", string RecoverableAccountCode = "",
        bool IsDefault = false, bool IsActive = true, string CountryCode = "");

    /// <summary>All tax programs of the active company, in compounding order.</summary>
    public static IReadOnlyList<TaxProgramRec> LoadPrograms()
    {
        var list = new List<TaxProgramRec>();
        var cs = DatabaseRuntime.GetConnectionString();
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(company))
            return list;

        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT program_code, program_name, program_kind, calculation_basis,
                   compounding_order, COALESCE(liability_account_code, ''),
                   COALESCE(recoverable_account_code, ''), effective_from,
                   is_default, is_active, COALESCE(country_code, '')
            FROM tax_programs
            WHERE company_code=$company
            ORDER BY compounding_order, program_code;
            """;
        Add(command, "$company", company);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new TaxProgramRec(
                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "Exclusive",
                Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToDateTime(reader.GetValue(7), CultureInfo.InvariantCulture),
                ToBoolean(reader.GetValue(8)),
                ToBoolean(reader.GetValue(9)),
                Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? string.Empty));
        }
        return list.AsReadOnly();
    }

    /// <summary>The company's default tax system: the default active
    /// program, else the first active program, else DEFAULT.</summary>
    public static string GetDefaultProgramCode()
    {
        var programs = LoadPrograms().Where(p => p.IsActive).ToList();
        return programs.FirstOrDefault(p => p.IsDefault)?.ProgramCode
            ?? programs.FirstOrDefault()?.ProgramCode
            ?? "DEFAULT";
    }

    /// <summary>
    /// Saves one tax program of the active company. Programs group tax
    /// codes into named regimes; posted tax snapshots are never rewritten
    /// when a program changes.
    /// </summary>
    public static void SaveProgram(TaxProgramDraft program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var code = (program.ProgramCode ?? string.Empty).Trim().ToUpperInvariant();
        var name = (program.ProgramName ?? string.Empty).Trim();
        var kind = (program.ProgramKind ?? string.Empty).Trim().ToUpperInvariant();
        var basis = (program.CalculationBasis ?? string.Empty).Trim();
        var liability = (program.LiabilityAccountCode ?? string.Empty).Trim();
        var recoverable = (program.RecoverableAccountCode ?? string.Empty).Trim();

        if (code.Length is < 1 or > 50 || name.Length is < 1 or > 200)
            throw new ArgumentException("Tax program code and name are required and must fit the schema.", nameof(program));
        if (kind is not ("VAT" or "SALES" or "WITHHOLDING" or "EXCISE" or "OTHER"))
            throw new ArgumentException("Tax program kind must be VAT, SALES, WITHHOLDING, EXCISE, or OTHER.", nameof(program));
        if (basis is not ("Exclusive" or "Inclusive"))
            throw new ArgumentException("Calculation basis must be Exclusive or Inclusive.", nameof(program));
        if (liability.Length > 50 || recoverable.Length > 50)
            throw new ArgumentException("Tax program account codes cannot exceed 50 characters.", nameof(program));
        var country = (program.CountryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (country.Length > 0 && !TaxCountryPackCatalog.TryGet(country, out _))
            throw new ArgumentException("Tax program country must be a supported country code or empty.", nameof(program));
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new UnauthorizedAccessException("The current user is not authorized to manage tax programs.");

        var companyCode = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("An active company database is required to save tax programs.");

        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            if (program.IsDefault)
            {
                using var clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = "UPDATE tax_programs SET is_default = " +
                    (DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0") +
                    " WHERE company_code=$company AND program_code <> $programCode;";
                Add(clear, "$company", companyCode);
                Add(clear, "$programCode", code);
                clear.ExecuteNonQuery();
            }

            using var save = connection.CreateCommand();
            save.Transaction = transaction;
            save.CommandText = """
                INSERT INTO tax_programs
                    (company_code, program_code, program_name, program_kind, calculation_basis,
                     compounding_order, liability_account_code, recoverable_account_code,
                     effective_from, is_default, is_active, created_by, updated_by, updated_at, country_code)
                VALUES
                    ($company, $programCode, $programName, $programKind, $basis,
                     $compoundingOrder, $liability, $recoverable,
                     CURRENT_DATE, $isDefault, $isActive, $createdBy, $createdBy, CURRENT_TIMESTAMP, $countryCode)
                ON CONFLICT(company_code, program_code) DO UPDATE SET
                    program_name=excluded.program_name,
                    program_kind=excluded.program_kind,
                    calculation_basis=excluded.calculation_basis,
                    compounding_order=excluded.compounding_order,
                    liability_account_code=excluded.liability_account_code,
                    recoverable_account_code=excluded.recoverable_account_code,
                    is_default=excluded.is_default,
                    is_active=excluded.is_active,
                    updated_by=excluded.updated_by,
                    updated_at=CURRENT_TIMESTAMP,
                    country_code=excluded.country_code;
                """;
            Add(save, "$company", companyCode);
            Add(save, "$programCode", code);
            Add(save, "$programName", name);
            Add(save, "$programKind", kind);
            Add(save, "$basis", basis);
            Add(save, "$compoundingOrder", program.CompoundingOrder);
            Add(save, "$liability", liability.Length == 0 ? DBNull.Value : liability);
            Add(save, "$recoverable", recoverable.Length == 0 ? DBNull.Value : recoverable);
            Add(save, "$isDefault", program.IsDefault);
            Add(save, "$isActive", program.IsActive);
            Add(save, "$createdBy", Environment.UserName);
            Add(save, "$countryCode", country);
            save.ExecuteNonQuery();
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception rbEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, rbEx, "TaxSvc.Rollback"); }
            throw;
        }

        var user = AppState.CurrentUser;
        SecurityAuditLog.Write(companyCode, user?.Id, user?.Username ?? Environment.UserName,
            SecurityAuditLog.TaxProgramSaved,
            $"Program={code}; Kind={kind}; Basis={basis}; Order={program.CompoundingOrder.ToString(CultureInfo.InvariantCulture)}; Active={program.IsActive}");
    }

    /// <summary>Adds a country tax pack as its own tax program with the
    /// pack's starter rules (review-required data, editable and
    /// effective-dated). The company's home country pack targets the
    /// DEFAULT program; other countries get a program named by country
    /// code so invoices can choose that tax system.</summary>
    public static string ApplyCountryPack(string countryCode)
    {
        var country = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!TaxCountryPackCatalog.TryGet(country, out var pack))
            throw new ArgumentException("A supported country code is required.", nameof(countryCode));
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new UnauthorizedAccessException("The current user is not authorized to manage tax programs.");
        if (!IsEnabled)
            throw new InvalidOperationException("Enable the company's tax system before adding country tax programs.");

        var companyCode = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        var settings = LoadSettings();
        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(cs) || settings is null)
            throw new InvalidOperationException("An active company database is required to add country tax programs.");

        var programCode = string.Equals(settings.CountryCode, country, StringComparison.OrdinalIgnoreCase)
            ? "DEFAULT"
            : country;
        var kind = pack.Regime switch
        {
            TaxRegimeKind.GeneralSalesTax or TaxRegimeKind.SalesAndUseTax => "SALES",
            TaxRegimeKind.LocalConfigurationRequired => "OTHER",
            _ => "VAT"
        };
        var rules = TaxCountryPackCatalog.GetInitialRules(country);
        var first = rules.Count > 0 ? rules[0] : null;

        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        try
        {
            var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
            using (var program = connection.CreateCommand())
            {
                program.Transaction = transaction;
                program.CommandText = $"""
                    INSERT INTO tax_programs
                        (company_code, program_code, program_name, program_kind, calculation_basis,
                         compounding_order, liability_account_code, recoverable_account_code,
                         effective_from, is_default, is_active, created_by, updated_by, updated_at, country_code)
                    VALUES
                        ($company, $programCode, $programName, $kind, 'Exclusive',
                         0, $liability, $recoverable, CURRENT_DATE,
                         {(programCode == "DEFAULT" ? activeValue : (DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0"))},
                         {activeValue}, $createdBy, $createdBy, CURRENT_TIMESTAMP, $country)
                    ON CONFLICT(company_code, program_code) DO UPDATE SET
                        program_name=excluded.program_name,
                        program_kind=excluded.program_kind,
                        liability_account_code=CASE WHEN COALESCE(tax_programs.liability_account_code, '')='' THEN excluded.liability_account_code ELSE tax_programs.liability_account_code END,
                        recoverable_account_code=CASE WHEN COALESCE(tax_programs.recoverable_account_code, '')='' THEN excluded.recoverable_account_code ELSE tax_programs.recoverable_account_code END,
                        is_active=excluded.is_active,
                        updated_by=excluded.updated_by,
                        updated_at=CURRENT_TIMESTAMP,
                        country_code=excluded.country_code;
                    """;
                Add(program, "$company", companyCode);
                Add(program, "$programCode", programCode);
                Add(program, "$programName", pack.CountryName + " tax");
                Add(program, "$kind", kind);
                Add(program, "$liability", first is null || first.OutputAccountCode.Length == 0 ? DBNull.Value : first.OutputAccountCode);
                Add(program, "$recoverable", first is null || first.InputAccountCode.Length == 0 ? DBNull.Value : first.InputAccountCode);
                Add(program, "$createdBy", Environment.UserName);
                Add(program, "$country", country);
                program.ExecuteNonQuery();
            }

            var dateExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($effectiveFrom AS date)" : "$effectiveFrom";
            foreach (var rule in rules)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO company_tax_rules
                        (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                         rate, calculation_mode, is_compound, is_recoverable, output_account_code,
                         input_account_code, effective_from, is_default, is_active, created_by,
                         source_url, source_reference, verified_on, data_status, program_code)
                    VALUES
                        ($company, $country, $taxCode, $taxName, $taxType, $treatment,
                         $rate, 'Exclusive', {(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")},
                         $recoverable, $outputAccount, $inputAccount, {dateExpression},
                         $isDefault, {activeValue}, $createdBy, $sourceUrl, $sourceReference,
                         NULL, 'BASELINE_REVIEW_REQUIRED', $programCode)
                    ON CONFLICT(company_code, tax_code, effective_from) DO NOTHING;
                    """;
                Add(insert, "$company", companyCode);
                Add(insert, "$country", country);
                Add(insert, "$taxCode", rule.Code);
                Add(insert, "$taxName", rule.Name);
                Add(insert, "$taxType", rule.TaxType);
                Add(insert, "$treatment", rule.Treatment);
                Add(insert, "$rate", rule.Rate);
                Add(insert, "$recoverable", rule.IsRecoverable);
                Add(insert, "$outputAccount", rule.OutputAccountCode);
                Add(insert, "$inputAccount", rule.InputAccountCode);
                Add(insert, "$effectiveFrom", rule.EffectiveFrom);
                Add(insert, "$isDefault", rule.IsDefault);
                Add(insert, "$createdBy", Environment.UserName);
                Add(insert, "$sourceUrl", rule.SourceUrl);
                Add(insert, "$sourceReference", rule.SourceReference);
                Add(insert, "$programCode", programCode);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception rbEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, rbEx, "TaxSvc.Rollback"); }
            throw;
        }

        var user = AppState.CurrentUser;
        SecurityAuditLog.Write(companyCode, user?.Id, user?.Username ?? Environment.UserName,
            SecurityAuditLog.TaxProgramSaved,
            $"Program={programCode}; CountryPack={country}; Rules={rules.Count.ToString(CultureInfo.InvariantCulture)}");
        return programCode;
    }

    private static bool ToBoolean(object value)
        => value is bool flag
            ? flag
            : value is not null and not DBNull &&
              Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1;

    public static IReadOnlyList<TaxCodeRec> LoadCodes(DateTime? asOfDate = null, string? programCode = null)
    {
        var list = new List<TaxCodeRec>();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return list;

        try
        {
            if (!IsEnabled) return list;
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
            var asOfExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($asOf AS date)" : "$asOf";
            cmd.CommandText = $"""
                SELECT r.tax_code, COALESCE(r.tax_name, r.tax_code), COALESCE(r.rate, 0), COALESCE(r.country_code, ''), COALESCE(r.calculation_mode, 'Exclusive'), COALESCE(r.program_code, 'DEFAULT'), COALESCE(r.tax_type, '')
                FROM company_tax_rules r
                INNER JOIN company_tax_settings s ON s.company_code = r.company_code
                LEFT JOIN tax_programs p ON p.company_code = r.company_code
                  AND p.program_code = COALESCE(r.program_code, 'DEFAULT') AND p.is_active = {activeValue}
                WHERE r.company_code = $company
                  AND r.country_code = CASE WHEN COALESCE(p.country_code, '') = '' THEN s.country_code ELSE p.country_code END
                  AND s.tax_enabled = {activeValue}
                  AND r.is_active = {activeValue}
                  AND COALESCE(r.is_withholding, FALSE) = FALSE
                  AND COALESCE(r.program_code, 'DEFAULT') = $programCode
                  AND COALESCE(r.data_status, 'USER_CONFIGURED') IN ('USER_CONFIGURED', 'VERIFIED', 'APPROVED')
                  AND r.effective_from <= {asOfExpression}
                  AND (r.effective_to IS NULL OR r.effective_to >= {asOfExpression})
                  AND NOT EXISTS (
                      SELECT 1
                      FROM company_tax_rules newer
                      WHERE newer.company_code = r.company_code
                        AND newer.country_code = r.country_code
                        AND newer.tax_code = r.tax_code
                        AND newer.is_active = {activeValue}
                        AND newer.effective_from <= {asOfExpression}
                        AND (newer.effective_to IS NULL OR newer.effective_to >= {asOfExpression})
                        AND newer.effective_from > r.effective_from
                  )
                ORDER BY r.is_default DESC, r.tax_code;
                """;
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? "");
            Add(cmd, "$programCode", NormalizeProgramCode(programCode));
            Add(cmd, "$asOf", (asOfDate ?? AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var ruleCountry = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "";
                var ruleType = Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? "";
                // Pack gate: VAT never charges in a Gulf country whose
                // own pack has no VAT in force (Kuwait, Qatar), even
                // for a prepared future-dated rule whose date arrived.
                if (string.Equals(ruleType, "VAT", StringComparison.OrdinalIgnoreCase)
                    && !GulfTaxLawCatalog.VatChargeable(ruleCountry))
                    continue;
                list.Add(new TaxCodeRec(
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                    Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                    ruleCountry,
                    Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "Exclusive",
                    Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "DEFAULT"));
            }
        }
        catch (Exception exL77)
        {
            // Fail loud: silently returning no tax codes would post
            // documents at zero tax. IsEnabled / no-connection above
            // remain the only empty-result paths.
            throw new AppError(ErrorCodes.DatabaseQueryFailed,
                "Tax codes could not be loaded; refusing to continue with zero tax.", exL77);
        }
        return list;
    }

    /// <summary>
    /// Resolves a party code against the ONE canonical party master
    /// (parties, migration 061) in the current company. The returned Id is
    /// the party's ledger_id — the identity party_ledger and the document
    /// party_id columns carry. Inactive parties do not resolve (sweep
    /// L-8: they must not keep accruing postings), and the display name
    /// follows the card's English name with the Arabic name as fallback
    /// (sweep RP-5). A code is matched exactly; it is never parsed as a
    /// number (sweep C-2).
    /// </summary>
    public static (long? Id, string Name)? ResolveParty(string code, bool customer)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        var company = AppState.CurrentCompanyCode ?? "";

        // W1 (migration 095): a BLACKLISTED party must not resolve onto
        // a NEW sales document even though it is active. Checked first
        // and thrown directly (the resolution catch below would
        // otherwise swallow it); callers surface the message.
        // NOTE: no catalogued error code exists for this rejection yet
        // (ACC-5020 requested — see W1 report).
        try
        {
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            var deletedPredicate = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "is_deleted = 0";
            var blacklistedPredicate = DatabaseRuntime.IsPostgreSql() ? "is_blacklisted = TRUE" : "COALESCE(is_blacklisted, 0) = 1";
            cmd.CommandText = $"""
                SELECT blacklist_reason
                FROM parties
                WHERE company_id=$c AND kind=$kind AND code=$code AND {deletedPredicate} AND {blacklistedPredicate}
                LIMIT 1;
                """;
            Add(cmd, "$c", company);
            Add(cmd, "$kind", customer ? "C" : "S");
            Add(cmd, "$code", code.Trim());
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                var reason = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                throw new AppError(ErrorCodes.PartyBlacklisted,
                    $"Party '{code.Trim()}' is blacklisted and cannot be used on new sales documents." +
                    (string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Reason: {reason}"));
            }
        }
        catch (AppError)
        {
            throw;
        }
        catch (Exception exBlk)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exBlk, "TaxSvc.ResolveParty.Blacklist");
        }

        try
        {
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            var deletedPredicate = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "is_deleted = 0";
            var activePredicate = DatabaseRuntime.IsPostgreSql() ? "is_active = TRUE" : "is_active = 1";
            cmd.CommandText = $"""
                SELECT ledger_id, COALESCE(NULLIF(name_en, ''), name_ar, '')
                FROM parties
                WHERE company_id=$c AND kind=$kind AND code=$code AND {deletedPredicate} AND {activePredicate}
                LIMIT 1;
                """;
            Add(cmd, "$c", company);
            Add(cmd, "$kind", customer ? "C" : "S");
            Add(cmd, "$code", code.Trim());
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            if (reader.IsDBNull(0)) return null;
            return (Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "");
        }
        catch (Exception exL116)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL116, "TaxSvc.static");
            return null;
        }
    }

    // Unlimited units (owner 2026-12-18): units beyond the legacy
    // unit1..unit5 columns live only in items.units_json, so a
    // barcode scan must search there too. The SQL side matches the
    // serialized "Barcode":"<value>" pair exactly (both spacings
    // the card/import serializers emit); MatRepo.UnitsOf then
    // verifies the hit and supplies the matched unit and its own
    // price, so scanning unit 20's barcode inserts unit 20 at
    // unit 20's price, never the default unit at the card price.
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string UnitBarcodeJsonPattern(string needle, bool spaced) =>
        spaced
            ? "%\"barcode\": \"" + EscapeLike(needle.ToLowerInvariant()) + "\"%"
            : "%\"barcode\":\"" + EscapeLike(needle.ToLowerInvariant()) + "\"%";

    private static string UnitBarcodeJsonPartialPattern(string needle, bool spaced) =>
        spaced
            ? "%\"barcode\": \"%" + EscapeLike(needle.ToLowerInvariant()) + "%\"%"
            : "%\"barcode\":\"%" + EscapeLike(needle.ToLowerInvariant()) + "%\"%";

    // Extra SELECT columns both item matchers append after their
    // base columns: units_json then unitN/unitN_barcode pairs.
    private const string UnitColumns = """
        COALESCE(units_json, ''),
        COALESCE(unit1, ''), COALESCE(unit1_barcode, ''),
        COALESCE(unit2, ''), COALESCE(unit2_barcode, ''),
        COALESCE(unit3, ''), COALESCE(unit3_barcode, ''),
        COALESCE(unit4, ''), COALESCE(unit4_barcode, ''),
        COALESCE(unit5, ''), COALESCE(unit5_barcode, '')
        """;

    private static (string Unit, decimal Price) MatchedUnit(
        DbDataReader reader, int offset, string needle,
        string fallbackUnit, decimal fallbackPrice)
    {
        string Str(int i) => reader.IsDBNull(i)
            ? string.Empty
            : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
        var item = new MatRepo.MatRec
        {
            UnitsJson = Str(offset),
            Unit1 = Str(offset + 1), Unit1Barcode = Str(offset + 2),
            Unit2 = Str(offset + 3), Unit2Barcode = Str(offset + 4),
            Unit3 = Str(offset + 5), Unit3Barcode = Str(offset + 6),
            Unit4 = Str(offset + 7), Unit4Barcode = Str(offset + 8),
            Unit5 = Str(offset + 9), Unit5Barcode = Str(offset + 10)
        };
        foreach (var unit in MatRepo.UnitsOf(item))
        {
            if (!string.Equals(unit.Barcode?.Trim(), needle.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                continue;
            var price = unit.PriceSale;
            return (unit.UnitName.Trim(),
                price is > 0m ? price.Value : fallbackPrice);
        }
        return (fallbackUnit, fallbackPrice);
    }

    public static (long? Id, string Name, decimal Price, string Unit, decimal TaxRate)? ResolveItem(
        string code, string? programCode = null, DateTime? asOf = null)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        var company = AppState.CurrentCompanyCode ?? "";

        try
        {
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            var activeItemPredicate = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "COALESCE(is_deleted,0)=0";
            cmd.CommandText = $"""
                SELECT item_id,
                       COALESCE(NULLIF(pos_name,''), NULLIF(name,''), code),
                       COALESCE(price_list, 0),
                       COALESCE(default_unit, unit1, ''),
                       COALESCE(tax_rate, 0),
                       COALESCE(tax_code, ''),
                       {UnitColumns}
                FROM items
                WHERE company_id=$c
                  AND {activeItemPredicate}
                  AND (
                    code=$code OR alt_code=$code OR old_code=$code OR gtin=$code OR sku_external=$code
                    OR unit1_barcode=$code OR unit2_barcode=$code OR unit3_barcode=$code
                    OR unit4_barcode=$code OR unit5_barcode=$code
                    OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcode ESCAPE '\'
                    OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcodeSpaced ESCAPE '\'
                    OR name=$code OR pos_name=$code OR short_name=$code
                    OR search_name=$code OR name LIKE $like
                    OR pos_name LIKE $like OR short_name LIKE $like OR search_name LIKE $like
                  )
                ORDER BY CASE WHEN code=$code OR alt_code=$code OR old_code=$code OR gtin=$code
                    OR unit1_barcode=$code OR unit2_barcode=$code OR unit3_barcode=$code
                    OR unit4_barcode=$code OR unit5_barcode=$code
                    OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcode ESCAPE '\'
                    OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcodeSpaced ESCAPE '\'
                    THEN 0 ELSE 1 END,
                    COALESCE(name, code)
                LIMIT 1;
                """;
            Add(cmd, "$c", company);
            Add(cmd, "$code", code.Trim());
            Add(cmd, "$like", "%" + code.Trim() + "%");
            Add(cmd, "$unitBarcode", UnitBarcodeJsonPattern(code.Trim(), spaced: false));
            Add(cmd, "$unitBarcodeSpaced", UnitBarcodeJsonPattern(code.Trim(), spaced: true));
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var itemTaxRate = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
            var itemTaxCode = Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "";
            var (unit, price) = MatchedUnit(reader, 6, code.Trim(),
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture));
            return (
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                price,
                unit,
                ResolveItemTax(itemTaxCode, itemTaxRate, programCode, asOf).Rate);
        }
        catch (Exception exL168)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL168, "TaxSvc.static");
            return null;
        }
    }

    /// <summary>How a typed item text matched the catalog
    /// (owner grid spec 2026-11-24 15:07 item 3).</summary>
    public enum ItemMatchKind
    {
        /// <summary>No item matches the typed text.</summary>
        None,
        /// <summary>Exactly one exact hit (code, any barcode, or exact name).</summary>
        Exact,
        /// <summary>Exactly one name-contains hit.</summary>
        UniquePartial,
        /// <summary>Several candidates — the search window must decide.</summary>
        Ambiguous
    }

    /// <summary>One item match candidate with the data a document
    /// line needs (default unit, card price, tax rate, canonical code
    /// and name).</summary>
    public sealed record ItemMatch(
        long Id, string Code, string Name, string Unit, decimal Price, decimal TaxRate,
        ItemMatchKind Kind, int CandidateCount,
        string TaxCode = "", string TaxCalculationMode = "Exclusive");

    /// <summary>
    /// The item-entry matcher for document grids: typing a code,
    /// a barcode (item or any unit barcode), an exact name, or
    /// PART of a name resolves the item when the match is
    /// unambiguous — Exact for code/barcode/exact-name hits,
    /// UniquePartial when exactly one name contains the text. When
    /// several items match (Ambiguous) or none do (None), the
    /// caller opens the item search (MatDirWin picker) with the
    /// <summary>
    /// Quantity-prefix entry ("3*barcode", "2.5*item name"): the
    /// keyboard-first till technique shown across POS/ERP training
    /// videos — type the quantity, an asterisk, then scan or type
    /// the code/name, and one Enter adds that many units instead of
    /// scanning the same item repeatedly or editing the line after.
    /// Pure and strict so ordinary codes/names are never mangled:
    /// the part before the first '*' (or '×') must be a plain
    /// positive number (Western or Arabic-Indic digits, '.' or ','
    /// decimal separator), the quantity must be sane, and something
    /// must follow the asterisk. Anything else is not a prefix.
    /// </summary>
    public static bool TryParseQuantityPrefix(string? text, out string code, out decimal qty)
    {
        code = string.Empty;
        qty = 0m;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        var star = trimmed.IndexOf('*');
        var times = trimmed.IndexOf('\u00D7');
        if (times >= 0 && (star < 0 || times < star)) star = times;
        if (star <= 0 || star == trimmed.Length - 1) return false;
        var head = trimmed[..star].Trim();
        var tail = trimmed[(star + 1)..].Trim();
        if (tail.Length == 0 || head.Length == 0 || head.Length > 12) return false;
        var normalized = new System.Text.StringBuilder(head.Length);
        var seenDigit = false;
        var seenSeparator = false;
        foreach (var ch in head)
        {
            if (ch is >= '0' and <= '9') { normalized.Append(ch); seenDigit = true; }
            else if (ch is >= '\u0660' and <= '\u0669') { normalized.Append((char)('0' + (ch - '\u0660'))); seenDigit = true; }
            else if (ch is >= '\u06F0' and <= '\u06F9') { normalized.Append((char)('0' + (ch - '\u06F0'))); seenDigit = true; }
            else if ((ch is '.' or ',') && seenDigit && !seenSeparator) { normalized.Append('.'); seenSeparator = true; }
            else return false;
        }
        if (!seenDigit || normalized[^1] == '.') return false;
        if (!decimal.TryParse(normalized.ToString(), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out qty)
            || qty <= 0m || qty > 100000m)
        {
            qty = 0m;
            return false;
        }
        code = tail;
        return true;
    }

    /// <summary>
    /// Scan-entry pre-pass shared by both scan consumers (POS scan
    /// box, invoice grid entry), so entry resolves identically
    /// everywhere: first the quantity prefix above ("3*code"), then
    /// the composite scale-label template (OPTWIN_SECTIONS §3.4) on
    /// what remains — "2*&lt;weighed label&gt;" therefore means two
    /// labels of the embedded weight. With neither, the input is
    /// returned unchanged with no quantity.
    /// </summary>
    public static (string Code, decimal? Qty, decimal? EmbeddedTotal) ParseScan(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (text, null, null);
        var hasPrefix = TryParseQuantityPrefix(text, out var prefixedCode, out var prefixQty);
        var candidate = hasPrefix ? prefixedCode : text;
        try
        {
            var template = BcdTplSvc.Load();
            if (template is not null && template.TryParse(candidate, out var code, out var value))
            {
                // Price-embedded: printed total stays the line total
                // exactly (qty 1 per label, price = embedded total,
                // no second rounding). Weight: qty = embedded weight.
                if (template.Mode == "Price")
                    return (code, hasPrefix ? prefixQty : 1m, value);
                return (code, hasPrefix ? prefixQty * value : value, null);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.ParseScan");
        }
        return hasPrefix ? (candidate, prefixQty, null) : (text, null, null);
    }

    /// typed text instead of guessing. Same predicates as
    /// ResolveItem; failures are reported, never thrown.
    /// </summary>
    public static ItemMatch? MatchItem(string text, string? programCode = null, DateTime? asOf = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        var company = AppState.CurrentCompanyCode ?? "";
        var needle = text.Trim();

        var columns = $"""
            item_id, code,
            COALESCE(NULLIF(pos_name,''), NULLIF(name,''), code),
            COALESCE(default_unit, unit1, ''),
            COALESCE(price_list, 0),
            COALESCE(tax_rate, 0),
            COALESCE(tax_code, ''),
            {UnitColumns}
            """;
        const string exactPredicate = """
            LOWER(COALESCE(code,''))=LOWER($code)
            OR LOWER(COALESCE(alt_code,''))=LOWER($code)
            OR LOWER(COALESCE(old_code,''))=LOWER($code)
            OR LOWER(COALESCE(supplier_code,''))=LOWER($code)
            OR LOWER(COALESCE(customer_code,''))=LOWER($code)
            OR LOWER(COALESCE(manufacturer_code,''))=LOWER($code)
            OR LOWER(COALESCE(hs_code,''))=LOWER($code)
            OR LOWER(COALESCE(gtin,''))=LOWER($code)
            OR LOWER(COALESCE(sku_external,''))=LOWER($code)
            OR CAST(item_id AS TEXT)=LOWER($code)
            OR LOWER(COALESCE(name,''))=LOWER($code)
            OR LOWER(COALESCE(pos_name,''))=LOWER($code)
            OR LOWER(COALESCE(short_name,''))=LOWER($code)
            OR LOWER(COALESCE(search_name,''))=LOWER($code)
            OR LOWER(COALESCE(group_code,''))=LOWER($code)
            OR LOWER(COALESCE(class_code,''))=LOWER($code)
            OR LOWER(COALESCE(sub_class,''))=LOWER($code)
            OR LOWER(COALESCE(brand,''))=LOWER($code)
            OR LOWER(COALESCE(model,''))=LOWER($code)
            OR LOWER(COALESCE(color,''))=LOWER($code)
            OR LOWER(COALESCE(size_spec,''))=LOWER($code)
            OR LOWER(COALESCE(grade,''))=LOWER($code)
            OR LOWER(COALESCE(product_line,''))=LOWER($code)
            OR LOWER(COALESCE(tags,''))=LOWER($code)
            OR LOWER(COALESCE(label_text,''))=LOWER($code)
            OR LOWER(COALESCE(description,''))=LOWER($code)
            OR LOWER(COALESCE(notes,''))=LOWER($code)
            OR LOWER(COALESCE(internal_notes,''))=LOWER($code)
            OR LOWER(COALESCE(spec_sheet,''))=LOWER($code)
            OR LOWER(COALESCE(manufacturer,''))=LOWER($code)
            OR LOWER(COALESCE(brand_owner,''))=LOWER($code)
            OR LOWER(COALESCE(origin_country,''))=LOWER($code)
            OR LOWER(COALESCE(source,''))=LOWER($code)
            OR LOWER(COALESCE(catalogue_ref,''))=LOWER($code)
            OR LOWER(COALESCE(web_url,''))=LOWER($code)
            OR LOWER(COALESCE(class1,''))=LOWER($code)
            OR LOWER(COALESCE(class2,''))=LOWER($code)
            OR LOWER(COALESCE(class3,''))=LOWER($code)
            OR LOWER(COALESCE(class4,''))=LOWER($code)
            OR LOWER(COALESCE(class5,''))=LOWER($code)
            OR LOWER(COALESCE(unit1,''))=LOWER($code)
            OR LOWER(COALESCE(unit2,''))=LOWER($code)
            OR LOWER(COALESCE(unit3,''))=LOWER($code)
            OR LOWER(COALESCE(unit4,''))=LOWER($code)
            OR LOWER(COALESCE(unit5,''))=LOWER($code)
            OR LOWER(COALESCE(default_unit,''))=LOWER($code)
            OR LOWER(COALESCE(purchase_unit,''))=LOWER($code)
            OR LOWER(COALESCE(sales_unit,''))=LOWER($code)
            OR LOWER(COALESCE(unit1_barcode,''))=LOWER($code)
            OR LOWER(COALESCE(unit2_barcode,''))=LOWER($code)
            OR LOWER(COALESCE(unit3_barcode,''))=LOWER($code)
            OR LOWER(COALESCE(unit4_barcode,''))=LOWER($code)
            OR LOWER(COALESCE(unit5_barcode,''))=LOWER($code)
            OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcode ESCAPE '\'
            OR LOWER(COALESCE(units_json,'')) LIKE $unitBarcodeSpaced ESCAPE '\'
            OR EXISTS (
                SELECT 1 FROM item_extra_barcodes eb
                WHERE eb.company_id=items.company_id
                  AND eb.item_id=items.item_id
                  AND LOWER(eb.barcode)=LOWER($code))
            OR EXISTS (
                SELECT 1 FROM item_suppliers ms
                WHERE ms.company_id=items.company_id
                  AND ms.item_id=items.item_id
                  AND LOWER(COALESCE(ms.supplier_item_code,''))=LOWER($code))
            OR EXISTS (
                SELECT 1 FROM item_attributes ma
                WHERE ma.company_id=items.company_id
                  AND ma.item_id=items.item_id
                  AND (LOWER(ma.attr_value)=LOWER($code)
                       OR LOWER(ma.attr_key)=LOWER($code)
                       OR LOWER(ma.attr_group)=LOWER($code)))
            """;
        // Options -> Display: search by word beginnings narrows
        // the partial match to name starts / word starts; the
        // default stays Man's contains rule. The same search covers
        // identifiers, product descriptors, unit barcodes, supplier
        // item codes, extra barcodes and user-defined attributes.
        var wordBeginnings = SearchMatch.CurrentWordBeginnings;
        var partialPredicate = wordBeginnings
            ? """
              (LOWER(COALESCE(name,'')) LIKE LOWER($like) OR LOWER(COALESCE(name,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(pos_name,'')) LIKE LOWER($like) OR LOWER(COALESCE(pos_name,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(short_name,'')) LIKE LOWER($like) OR LOWER(COALESCE(short_name,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(search_name,'')) LIKE LOWER($like) OR LOWER(COALESCE(search_name,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(code,'')) LIKE LOWER($like) OR LOWER(COALESCE(code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(alt_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(alt_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(old_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(old_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(supplier_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(supplier_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(customer_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(customer_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(manufacturer_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(manufacturer_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(hs_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(hs_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(gtin,'')) LIKE LOWER($like) OR LOWER(COALESCE(gtin,'')) LIKE LOWER($likeWord))
              OR (CAST(item_id AS TEXT) LIKE LOWER($like) OR CAST(item_id AS TEXT) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(label_text,'')) LIKE LOWER($like) OR LOWER(COALESCE(label_text,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(description,'')) LIKE LOWER($like) OR LOWER(COALESCE(description,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(notes,'')) LIKE LOWER($like) OR LOWER(COALESCE(notes,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(internal_notes,'')) LIKE LOWER($like) OR LOWER(COALESCE(internal_notes,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(spec_sheet,'')) LIKE LOWER($like) OR LOWER(COALESCE(spec_sheet,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(manufacturer,'')) LIKE LOWER($like) OR LOWER(COALESCE(manufacturer,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(brand_owner,'')) LIKE LOWER($like) OR LOWER(COALESCE(brand_owner,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(origin_country,'')) LIKE LOWER($like) OR LOWER(COALESCE(origin_country,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(source,'')) LIKE LOWER($like) OR LOWER(COALESCE(source,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(catalogue_ref,'')) LIKE LOWER($like) OR LOWER(COALESCE(catalogue_ref,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(web_url,'')) LIKE LOWER($like) OR LOWER(COALESCE(web_url,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class1,'')) LIKE LOWER($like) OR LOWER(COALESCE(class1,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class2,'')) LIKE LOWER($like) OR LOWER(COALESCE(class2,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class3,'')) LIKE LOWER($like) OR LOWER(COALESCE(class3,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class4,'')) LIKE LOWER($like) OR LOWER(COALESCE(class4,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class5,'')) LIKE LOWER($like) OR LOWER(COALESCE(class5,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit1,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit1,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit2,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit2,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit3,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit3,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit4,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit4,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit5,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit5,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(default_unit,'')) LIKE LOWER($like) OR LOWER(COALESCE(default_unit,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(purchase_unit,'')) LIKE LOWER($like) OR LOWER(COALESCE(purchase_unit,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(sales_unit,'')) LIKE LOWER($like) OR LOWER(COALESCE(sales_unit,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(sku_external,'')) LIKE LOWER($like) OR LOWER(COALESCE(sku_external,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(group_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(group_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(class_code,'')) LIKE LOWER($like) OR LOWER(COALESCE(class_code,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(sub_class,'')) LIKE LOWER($like) OR LOWER(COALESCE(sub_class,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(brand,'')) LIKE LOWER($like) OR LOWER(COALESCE(brand,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(model,'')) LIKE LOWER($like) OR LOWER(COALESCE(model,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(color,'')) LIKE LOWER($like) OR LOWER(COALESCE(color,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(size_spec,'')) LIKE LOWER($like) OR LOWER(COALESCE(size_spec,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(grade,'')) LIKE LOWER($like) OR LOWER(COALESCE(grade,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(product_line,'')) LIKE LOWER($like) OR LOWER(COALESCE(product_line,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(tags,'')) LIKE LOWER($like) OR LOWER(COALESCE(tags,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit1_barcode,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit1_barcode,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit2_barcode,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit2_barcode,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit3_barcode,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit3_barcode,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit4_barcode,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit4_barcode,'')) LIKE LOWER($likeWord))
              OR (LOWER(COALESCE(unit5_barcode,'')) LIKE LOWER($like) OR LOWER(COALESCE(unit5_barcode,'')) LIKE LOWER($likeWord))
              OR EXISTS (
                  SELECT 1 FROM item_extra_barcodes eb
                  WHERE eb.company_id=items.company_id AND eb.item_id=items.item_id
                    AND (LOWER(eb.barcode) LIKE LOWER($like) OR LOWER(eb.barcode) LIKE LOWER($likeWord)))
              OR EXISTS (
                  SELECT 1 FROM item_suppliers ms
                  WHERE ms.company_id=items.company_id AND ms.item_id=items.item_id
                    AND (LOWER(COALESCE(ms.supplier_item_code,'')) LIKE LOWER($like)
                         OR LOWER(COALESCE(ms.supplier_item_code,'')) LIKE LOWER($likeWord)))
              OR EXISTS (
                  SELECT 1 FROM item_attributes ma
                  WHERE ma.company_id=items.company_id AND ma.item_id=items.item_id
                    AND (LOWER(ma.attr_value) LIKE LOWER($like) OR LOWER(ma.attr_value) LIKE LOWER($likeWord)
                         OR LOWER(ma.attr_key) LIKE LOWER($like) OR LOWER(ma.attr_key) LIKE LOWER($likeWord)
                         OR LOWER(ma.attr_group) LIKE LOWER($like) OR LOWER(ma.attr_group) LIKE LOWER($likeWord)))
              OR LOWER(COALESCE(units_json,'')) LIKE $likeUnitBarcode ESCAPE '\'
              OR LOWER(COALESCE(units_json,'')) LIKE $likeUnitBarcodeSpaced ESCAPE '\'
              """
            : """
              LOWER(COALESCE(name,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(pos_name,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(short_name,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(search_name,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(alt_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(old_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(supplier_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(customer_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(manufacturer_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(hs_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(gtin,'')) LIKE LOWER($like)
              OR CAST(item_id AS TEXT) LIKE LOWER($like)
              OR LOWER(COALESCE(label_text,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(description,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(notes,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(internal_notes,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(spec_sheet,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(manufacturer,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(brand_owner,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(origin_country,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(source,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(catalogue_ref,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(web_url,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class1,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class2,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class3,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class4,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class5,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit1,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit2,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit3,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit4,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit5,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(default_unit,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(purchase_unit,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(sales_unit,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(group_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(class_code,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(sub_class,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(brand,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(model,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(color,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(size_spec,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(grade,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(product_line,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(tags,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit1_barcode,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit2_barcode,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit3_barcode,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit4_barcode,'')) LIKE LOWER($like)
              OR LOWER(COALESCE(unit5_barcode,'')) LIKE LOWER($like)
              OR EXISTS (
                  SELECT 1 FROM item_extra_barcodes eb
                  WHERE eb.company_id=items.company_id AND eb.item_id=items.item_id
                    AND LOWER(eb.barcode) LIKE LOWER($like))
              OR EXISTS (
                  SELECT 1 FROM item_suppliers ms
                  WHERE ms.company_id=items.company_id AND ms.item_id=items.item_id
                    AND LOWER(COALESCE(ms.supplier_item_code,'')) LIKE LOWER($like))
              OR EXISTS (
                  SELECT 1 FROM item_attributes ma
                  WHERE ma.company_id=items.company_id AND ma.item_id=items.item_id
                    AND (LOWER(ma.attr_value) LIKE LOWER($like)
                         OR LOWER(ma.attr_key) LIKE LOWER($like)
                         OR LOWER(ma.attr_group) LIKE LOWER($like)))
              OR LOWER(COALESCE(units_json,'')) LIKE $likeUnitBarcode ESCAPE '\'
              OR LOWER(COALESCE(units_json,'')) LIKE $likeUnitBarcodeSpaced ESCAPE '\'
              """;


        try
        {
            using var connection = Open(cs);
            var activeItemPredicate = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "COALESCE(is_deleted,0)=0";

            ItemMatch? ReadMatch(System.Data.Common.DbCommand cmd, ItemMatchKind kind, int count)
            {
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                var itemTaxRate = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture);
                var itemTaxCode = Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? "";
                var tax = ResolveItemTax(itemTaxCode, itemTaxRate, programCode, asOf);
                var (unit, price) = MatchedUnit(reader, 7, needle,
                    Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture));
                return new ItemMatch(
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                    unit,
                    price,
                    tax.Rate,
                    kind, count, tax.Code, tax.CalculationMode);
            }

            // 1) Exact hits (code / barcode / exact name).
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"""
                    SELECT {columns} FROM items
                    WHERE company_id=$c AND {activeItemPredicate} AND ({exactPredicate})
                    ORDER BY COALESCE(name, code) LIMIT 2
                    """;
                Add(cmd, "$c", company);
                Add(cmd, "$code", needle);
                Add(cmd, "$unitBarcode", UnitBarcodeJsonPattern(needle, spaced: false));
                Add(cmd, "$unitBarcodeSpaced", UnitBarcodeJsonPattern(needle, spaced: true));
                var first = ReadMatch(cmd, ItemMatchKind.Exact, 1);
                if (first is not null)
                {
                    // A second exact row means the text is not a
                    // unique identifier — let the search decide.
                    using var countCmd = connection.CreateCommand();
                    countCmd.CommandText = $"""
                        SELECT COUNT(*) FROM items
                        WHERE company_id=$c AND {activeItemPredicate} AND ({exactPredicate})
                        """;
                    Add(countCmd, "$c", company);
                    Add(countCmd, "$code", needle);
                    Add(countCmd, "$unitBarcode", UnitBarcodeJsonPattern(needle, spaced: false));
                    Add(countCmd, "$unitBarcodeSpaced", UnitBarcodeJsonPattern(needle, spaced: true));
                    var exactCount = Convert.ToInt32(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                    return exactCount == 1
                        ? first
                        : first with { Kind = ItemMatchKind.Ambiguous, CandidateCount = exactCount };
                }
            }

            // 2) Name-contains hits: unique inserts, several search.
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"""
                    SELECT COUNT(*) FROM items
                    WHERE company_id=$c AND {activeItemPredicate} AND ({partialPredicate})
                    """;
                Add(cmd, "$c", company);
                Add(cmd, "$like", wordBeginnings ? needle + "%" : "%" + needle + "%");
                Add(cmd, "$likeUnitBarcode", UnitBarcodeJsonPartialPattern(needle, spaced: false));
                Add(cmd, "$likeUnitBarcodeSpaced", UnitBarcodeJsonPartialPattern(needle, spaced: true));
                if (wordBeginnings) Add(cmd, "$likeWord", "% " + needle + "%");
                var count = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (count == 0)
                    return new ItemMatch(0, "", "", "", 0m, 0m, ItemMatchKind.None, 0);
                if (count > 1)
                    return new ItemMatch(0, "", "", "", 0m, 0m, ItemMatchKind.Ambiguous, count);
            }

            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"""
                    SELECT {columns} FROM items
                    WHERE company_id=$c AND {activeItemPredicate} AND ({partialPredicate})
                    ORDER BY COALESCE(name, code) LIMIT 1
                    """;
                Add(cmd, "$c", company);
                Add(cmd, "$like", wordBeginnings ? needle + "%" : "%" + needle + "%");
                Add(cmd, "$likeUnitBarcode", UnitBarcodeJsonPartialPattern(needle, spaced: false));
                Add(cmd, "$likeUnitBarcodeSpaced", UnitBarcodeJsonPartialPattern(needle, spaced: true));
                if (wordBeginnings) Add(cmd, "$likeWord", "% " + needle + "%");
                return ReadMatch(cmd, ItemMatchKind.UniquePartial, 1);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.MatchItem");
            return null;
        }
    }

    /// <summary>
    /// W7a price resolution for window line entry (InvoiceWin / OrdWin /
    /// PosWin): the ONE resolver (contract hook → customer_prices →
    /// price list by party tier → tier column → item card) plus the
    /// automatic discount % and BXGY free quantity. Returns null when
    /// the item cannot be identified or no database is connected;
    /// failures are reported through the error catalog, never thrown
    /// into line entry.
    /// </summary>
    public static PriceResolution? ResolveSalesPrice(
        string? partyCode, long? itemId, string? itemCode,
        decimal qty, string? unit = null, string? currency = null, DateTime? asOfDate = null,
        string channel = "ALL",
        System.Collections.Generic.IReadOnlyList<(long ItemId, decimal Qty)>? documentLines = null)
    {
        if (itemId is not > 0 && string.IsNullOrWhiteSpace(itemCode))
            return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return null;
        var company = AppState.CurrentCompanyCode ?? "";
        if (string.IsNullOrWhiteSpace(company))
            return null;
        try
        {
            using var connection = Open(cs);
            using var tx = connection.BeginTransaction();
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            return SalesPriceResolver.Default.Resolve(
                connection, tx, provider, company, partyCode,
                itemId ?? 0, itemCode, qty <= 0 ? 1m : qty, unit, currency,
                (asOfDate ?? AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                channel, documentLines);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.ResolveSalesPrice");
            return null;
        }
    }

    /// <summary>Reads a specifically requested item/customer price tier.</summary>
    public static decimal? ResolveExplicitPrice(
        string? partyCode, long? itemId, string? itemCode,
        string priceLevel, string? unit = null, string? currency = null,
        DateTime? asOfDate = null)
    {
        if (itemId is not > 0 && string.IsNullOrWhiteSpace(itemCode))
            return null;
        var cs = DatabaseRuntime.GetConnectionString();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(company))
            return null;
        try
        {
            using var connection = Open(cs);
            using var tx = connection.BeginTransaction();
            return SalesPriceResolver.Default.ResolveExplicitPrice(
                connection, tx,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                company, partyCode, itemId ?? 0, itemCode,
                priceLevel, unit, currency,
                (asOfDate ?? AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.ResolveExplicitPrice");
            return null;
        }
    }

    /// <summary>
    /// W5 live margin: the item's current valuation cost through
    /// the SAME fallback chain the pricing guard's margin rule uses
    /// (SalesPriceGuard.GetCurrentCost). Fail-soft by design — margin
    /// display must never block line entry: any failure is reported
    /// through the error catalog and surfaced as null ("cost
    /// unavailable", shown as —), as is a item with no cost
    /// anywhere (the guard's chain returns 0 there).
    /// </summary>
    public static decimal? GetItemCost(long? itemId)
    {
        if (itemId is not > 0) return null;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        var company = AppState.CurrentCompanyCode ?? "";
        if (string.IsNullOrWhiteSpace(company)) return null;
        try
        {
            using var connection = Open(cs);
            using var tx = connection.BeginTransaction();
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            var cost = SalesPriceGuard.GetCurrentCost(connection, tx, provider, company, itemId.Value);
            return cost > 0m ? cost : null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxSvc.GetItemCost");
            return null;
        }
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }
}
