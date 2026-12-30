using System.Data.Common;
using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>Per-company Gulf e-invoice configuration (migration 142).
/// Secrets never live here: <see cref="CertRef"/> only names the
/// secure-store entry holding the certificate/CSID item.</summary>
public sealed record EinvConfig(
    string CountryCode,
    string VatNumber,
    string LegalName,
    string Street,
    string BuildingNo,
    string District,
    string City,
    string PostalZone,
    string Environment,
    bool Enabled,
    string CsidStatus,
    string CertRef);

/// <summary>One stored e-invoice generation/submission record.</summary>
public sealed record EinvRecord(
    long SubmissionId,
    string DocKind,
    long DocId,
    string DocNo,
    string CountryCode,
    string Environment,
    string Uuid,
    string Hash,
    long Icv,
    string QrPayload,
    string Status,
    int? HttpStatus,
    string ResponseText,
    string ErrorCode,
    DateTime CreatedAt)
{
    public string XmlText { get; init; } = string.Empty;
}

/// <summary>Resolves e-invoice secret item by reference. The
/// production implementation reads DPAPI-protected files from the app
/// data folder; tests inject an in-memory provider.</summary>
public interface IEinvSecretStore
{
    X509Certificate2? LoadCertificate(string certRef);
    (string Token, string Secret)? LoadCsid(string certRef);
    void SavePrivateKey(string certRef, byte[] pkcs8);
    byte[]? LoadPrivateKey(string certRef);
    void SaveCertificate(string certRef, byte[] pfx);
    void SaveCsid(string certRef, string token, string secret);
}

/// <summary>DPAPI-backed secret store: one protected PFX per cert_ref
/// under the app data einvoice folder, plus a protected CSID pair file.
/// Nothing secret is ever written to the database or source tree.</summary>
public sealed class EinvFileSecretStore : IEinvSecretStore
{
    private readonly string _folder;
    private readonly string? _legacyFolder;

    public EinvFileSecretStore(string? folder = null)
    {
        _folder = folder ?? AppPaths.Data; // eiv-<ref> files in Data root, no folder
        // Pre-consolidation folder, read as a fallback if the
        // startup layout migration could not move a secret yet.
        _legacyFolder = folder is null
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShouTech", "einvoice")
            : null;
    }

    public X509Certificate2? LoadCertificate(string certRef)
    {
        var path = ResolveExisting(Safe(certRef) + ".pfx.protected");
        if (path is null) return null;
        var bytes = Unprotect(File.ReadAllBytes(path));
        return bytes is null ? null : X509CertificateLoader.LoadPkcs12(bytes, null);
    }

    public (string Token, string Secret)? LoadCsid(string certRef)
    {
        var path = ResolveExisting(Safe(certRef) + ".csid.protected");
        if (path is null) return null;
        var bytes = Unprotect(File.ReadAllBytes(path));
        if (bytes is null) return null;
        var text = Encoding.UTF8.GetString(bytes);
        var parts = text.Split('\n', 2);
        return parts.Length == 2 ? (parts[0], parts[1]) : null;
    }

    public void SavePrivateKey(string certRef, byte[] pkcs8)
        => WriteProtected(Safe(certRef) + ".key.protected", pkcs8);

    public byte[]? LoadPrivateKey(string certRef)
    {
        var path = ResolveExisting(Safe(certRef) + ".key.protected");
        return path is null ? null : Unprotect(File.ReadAllBytes(path));
    }

    private string? ResolveExisting(string fileName)
    {
        var path = Path.Combine(_folder,
            _legacyFolder is null ? fileName : "eiv-" + fileName);
        if (File.Exists(path))
            return path;
        if (_legacyFolder is not null)
        {
            var legacy = Path.Combine(_legacyFolder, fileName);
            if (!File.Exists(legacy))
                legacy = Path.Combine(AppPaths.Data, "eiv", fileName);
            if (File.Exists(legacy))
                return legacy;
        }
        return null;
    }

    public void SaveCertificate(string certRef, byte[] pfx)
        => WriteProtected(Safe(certRef) + ".pfx.protected", pfx);

    public void SaveCsid(string certRef, string token, string secret)
        => WriteProtected(Safe(certRef) + ".csid.protected",
            Encoding.UTF8.GetBytes(token + "\n" + secret));

    private void WriteProtected(string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(_folder);
        var protectedBytes = System.Security.Cryptography.ProtectedData.Protect(
            bytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(_folder,
            _legacyFolder is null ? fileName : "eiv-" + fileName), protectedBytes);
    }

    private static byte[]? Unprotect(byte[] protectedBytes)
    {
        try
        {
            return System.Security.Cryptography.ProtectedData.Unprotect(
                protectedBytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or CryptographicException)
        {
            return null;
        }
    }

    private static string Safe(string value)
        => new(value.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
}

/// <summary>
/// Gulf e-invoicing service: generates Saudi (ZATCA) and UAE (PINT-AE)
/// e-invoices from posted sales documents, validates them locally,
/// stores one record per generation/submission, and submits Saudi
/// invoices to the ZATCA sandbox/simulation/production endpoints when
/// the company has completed onboarding. Country selection follows the
/// company's tax program (the multi-tax KSA/UAE packs), so e-invoicing
/// is a per-company template each company enables with its own VAT
/// registration and onboarding credentials.
/// </summary>
public static class EinvSvc
{
    public static IEinvSecretStore Secrets { get; set; } = new EinvFileSecretStore();

    /// <summary>Test seam: replaces the HTTP transport for sandbox calls.</summary>
    public static HttpMessageHandler? TransportOverride { get; set; }

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;

    private static void RequireSubmitPermission()
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.EinvoiceSubmit))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{PermCat.Accounting.EinvoiceSubmit}' permission.",
                PermCat.Accounting.EinvoiceSubmit);
    }

    private static void RequireConfigPermission()
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxManage))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{PermCat.Accounting.TaxManage}' permission.",
                PermCat.Accounting.TaxManage);
    }

    private static void Audit(string eventType, string details, string userId)
        => SecurityAuditLog.Write(Company, userId, userId, eventType, details);

    /// <summary>Write transaction that serializes chain/claim
    /// updates: BEGIN IMMEDIATE on SQLite (the deferred default lets
    /// two generators read the same ICV/PIH before either writes),
    /// plain transaction on PostgreSQL where the chain row lock
    /// (SELECT ... FOR UPDATE in ReadChain) does the serializing.</summary>
    private static DbTransaction BeginWriteTransaction(DbConnection connection)
        => connection is SqliteConnection sqlite
            ? sqlite.BeginTransaction(deferred: false)
            : connection.BeginTransaction();

    // ------------------------------------------------------------ config

    public static EinvConfig? LoadConfig()
    {
        using var connection = Open();
        if (connection is null) return null;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT country_code, vat_number, legal_name, street, building_no,
                   district, city, postal_zone, environment, enabled,
                   csid_status, cert_ref
            FROM einvoice_config WHERE company_id = $company;
            """;
        Add(cmd, "$company", CompanyKey(connection));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new EinvConfig(
            Read(reader, "country_code"), Read(reader, "vat_number"), Read(reader, "legal_name"),
            Read(reader, "street"), Read(reader, "building_no"), Read(reader, "district"),
            Read(reader, "city"), Read(reader, "postal_zone"), Read(reader, "environment"),
            Convert.ToInt32(reader.GetValue(reader.GetOrdinal("enabled")), CultureInfo.InvariantCulture) != 0,
            Read(reader, "csid_status"), Read(reader, "cert_ref"));
    }

    public static void SaveConfig(EinvConfig config, string userId)
    {
        RequireConfigPermission();
        SaveConfigCore(config, userId);
        // Never audit the cert reference value beyond its presence:
        // it names secret item in the secure store.
        Audit(SecurityAuditLog.EinvoiceConfigSaved,
            $"country={config.CountryCode} environment={config.Environment} enabled={config.Enabled} csidStatus={config.CsidStatus} certRefSet={!string.IsNullOrWhiteSpace(config.CertRef)}",
            userId);
    }

    private static void SaveConfigCore(EinvConfig config, string userId)
    {
        using var connection = Open()
            ?? throw new AppError(ErrorCodes.DatabaseConnectionFailed, "Database connection failed.");
        using var tx = connection.BeginTransaction();
        var key = CompanyKey(connection, tx);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO einvoice_config (company_id, company_code, country_code, vat_number,
                legal_name, street, building_no, district, city, postal_zone, environment,
                enabled, csid_status, cert_ref, created_by, updated_by, updated_at)
            VALUES ($id, $code, $country, $vat, $legal, $street, $building, $district,
                $city, $postal, $env, $enabled, $csid, $cert, $user, $user, $now)
            ON CONFLICT(company_id) DO UPDATE SET
                country_code = excluded.country_code, vat_number = excluded.vat_number,
                legal_name = excluded.legal_name, street = excluded.street,
                building_no = excluded.building_no, district = excluded.district,
                city = excluded.city, postal_zone = excluded.postal_zone,
                environment = excluded.environment, enabled = excluded.enabled,
                csid_status = excluded.csid_status, cert_ref = excluded.cert_ref,
                updated_by = excluded.updated_by, updated_at = excluded.updated_at;
            """;
        Add(cmd, "$id", key);
        Add(cmd, "$code", Company);
        Add(cmd, "$country", config.CountryCode);
        Add(cmd, "$vat", config.VatNumber.Trim());
        Add(cmd, "$legal", config.LegalName);
        Add(cmd, "$street", config.Street);
        Add(cmd, "$building", config.BuildingNo);
        Add(cmd, "$district", config.District);
        Add(cmd, "$city", config.City);
        Add(cmd, "$postal", config.PostalZone);
        Add(cmd, "$env", config.Environment);
        Add(cmd, "$enabled", config.Enabled ? 1 : 0);
        Add(cmd, "$csid", config.CsidStatus);
        Add(cmd, "$cert", config.CertRef);
        Add(cmd, "$user", userId);
        Add(cmd, "$now", AppClock.UtcNow);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Pure country decision, fail-closed. A document taxed under a
    /// known non-SA/AE program (Bahrain, Kuwait, Qatar, Oman, ...)
    /// keeps that country so the caller refuses it: it must never
    /// fall through to the company configuration and e-invoice as
    /// Saudi/UAE. With no document country, the configured country
    /// governs; with neither, only an SA/AE default tax program
    /// counts. Anything else is unconfigured (empty) — a Saudi
    /// document is never invented by default.
    /// </summary>
    public static string DecideCountry(
        string? configCountry, string? docProgramCountry, string? defaultProgramCountry)
    {
        var doc = (docProgramCountry ?? string.Empty).Trim().ToUpperInvariant();
        if (doc.Length > 0) return doc;
        var config = (configCountry ?? string.Empty).Trim().ToUpperInvariant();
        if (config.Length > 0) return config;
        var fallback = (defaultProgramCountry ?? string.Empty).Trim().ToUpperInvariant();
        return fallback is "SA" or "AE" ? fallback : string.Empty;
    }

    private static string ProgramCountry(string programCode)
    {
        using var connection = Open();
        if (connection is null) return string.Empty;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(country_code, '') FROM tax_programs
            WHERE company_code = $company AND program_code = $program AND is_active = TRUE;
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$program", programCode);
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>The e-invoice country for the current company: the
    /// configured country, else the default tax program's country
    /// when SA/AE, else unconfigured (empty).</summary>
    public static string ResolveCountry(EinvConfig? config)
        => DecideCountry(config?.CountryCode, null,
            string.IsNullOrWhiteSpace(config?.CountryCode)
                ? ProgramCountry(TaxSvc.GetDefaultProgramCode())
                : null);

    /// <summary>The e-invoice country for one document: its tax
    /// program's country when known (the per-document tax-field
    /// choice is preserved, including a refusal for other Gulf
    /// countries), else the company configuration.</summary>
    private static string ResolveCountryForDoc(InvDoc doc, EinvConfig config)
    {
        var docCountry = string.IsNullOrWhiteSpace(doc.TaxProgramCode)
            ? string.Empty
            : ProgramCountry(doc.TaxProgramCode.Trim());
        return DecideCountry(config.CountryCode, docCountry,
            string.IsNullOrWhiteSpace(config.CountryCode) && docCountry.Length == 0
                ? ProgramCountry(TaxSvc.GetDefaultProgramCode())
                : null);
    }

    /// <summary>Saudi subtype for a document: credit notes inherit
    /// the standard/simplified subtype of the original invoice.</summary>
    private static bool? StandardSubtypeFor(InvDoc doc, EinvParty buyer)
    {
        if (doc.Kind != InvDocKind.SalesReturn || doc.OriginalDocId is not long originalId)
            return null;
        var original = InvRepo.Load(originalId, doc.OriginalDocKind ?? InvDocKind.SalesInvoice);
        if (original is null) return null;
        return EinvXml.IsSaudiBusinessBuyer(BuyerParty(original, "SA"));
    }

    // ---------------------------------------------------------- generate

    /// <summary>
    /// Generates (and stores) the e-invoice for a posted sales invoice
    /// or sales return. Refuses duplicates of an already cleared or
    /// reported invoice. Saudi generation advances the ICV/PIH chain
    /// inside the same transaction as the stored record.
    /// </summary>
    public static EinvRecord Generate(long docId, InvDocKind kind, string userId)
    {
        RequireSubmitPermission();
        var config = LoadConfig();
        if (config is null || !config.Enabled)
            throw new AppError(ErrorCodes.EinvoiceNotConfigured,
                "E-invoicing is not configured for this company.");

        var doc = InvRepo.Load(docId, kind)
            ?? throw new AppError(ErrorCodes.EinvoiceInvoiceNotPosted,
                "Only a posted sales invoice can be sent as an e-invoice.");
        if (doc.Status != InvDocStatus.Posted
            || kind is not (InvDocKind.SalesInvoice or InvDocKind.SalesReturn))
        {
            throw new AppError(ErrorCodes.EinvoiceInvoiceNotPosted,
                "Only a posted sales invoice can be sent as an e-invoice.");
        }

        // The document's own tax system governs: a document taxed
        // under the KSA pack e-invoices as Saudi, under the UAE pack
        // as UAE; the company configuration is the fallback.
        var country = ResolveCountryForDoc(doc, config);
        // Only Saudi Fatoora and UAE Peppol generation exist. A
        // company configured for another Gulf country (Bahrain,
        // Kuwait, Qatar, Oman) must never fall through to a Saudi
        // document: each country has its own system and dates.
        if (country is not ("SA" or "AE"))
            throw new AppError(ErrorCodes.EinvoiceNotConfigured,
                "E-invoicing is not configured for this company.");
        var requiredCurrency = country == "AE" ? "AED" : "SAR";
        if (!string.Equals(doc.CurrencyCode, requiredCurrency, StringComparison.OrdinalIgnoreCase))
            throw new AppError(ErrorCodes.EinvoiceCurrencyUnsupported,
                "E-invoicing requires invoices in {0}.", requiredCurrency);

        var seller = SellerParty(config);
        var buyer = BuyerParty(doc, country);
        var uuid = Guid.NewGuid().ToString("D");
        var now = AppClock.LocalNow;

        using var connection = Open()
            ?? throw new AppError(ErrorCodes.DatabaseConnectionFailed, "Database connection failed.");
        using var tx = BeginWriteTransaction(connection);
        var key = CompanyKey(connection, tx);
        if (DatabaseRuntime.IsPostgreSql())
        {
            // Serialize generation per company even before the chain
            // row exists for ReadChain to lock.
            using var lockCmd = connection.CreateCommand();
            lockCmd.Transaction = tx;
            lockCmd.CommandText = "SELECT pg_advisory_xact_lock(hashtext($company));";
            Add(lockCmd, "$company", "einvoice:" + key);
            lockCmd.ExecuteScalar();
        }

        // Duplicate guard INSIDE the write transaction (it was a
        // pre-transaction read, so two concurrent generations could
        // both pass and fork the ICV/PIH chain): a cleared, reported
        // or in-flight (submitted) e-invoice for this document
        // blocks generating another.
        using (var dup = connection.CreateCommand())
        {
            dup.Transaction = tx;
            dup.CommandText = """
                SELECT COUNT(*) FROM einvoice_submissions
                WHERE company_id = $company AND doc_kind = $kind AND doc_id = $doc
                  AND status IN ('submitted', 'cleared', 'reported');
                """;
            Add(dup, "$company", key);
            Add(dup, "$kind", KindCode(kind));
            Add(dup, "$doc", docId);
            if (Convert.ToInt64(dup.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                throw new AppError(ErrorCodes.EinvoiceAlreadySubmitted,
                    "This invoice already has a cleared or reported e-invoice.");
        }

        EinvDocument generated;
        long icv = 0;
        if (country == "AE")
        {
            generated = EinvXml.BuildUae(doc, seller, buyer, uuid);
        }
        else
        {
            var (lastIcv, lastHash) = ReadChain(connection, tx, key);
            icv = lastIcv + 1;
            generated = EinvXml.BuildSaudi(doc, seller, buyer, uuid, icv, lastHash, now,
                StandardSubtypeFor(doc, buyer));
            if (generated.IsValid)
                WriteChain(connection, tx, key, icv, generated.Hash);
        }

        var status = generated.IsValid ? "validated" : "generated";
        var recordId = InsertRecord(connection, tx, key, doc, kind, country,
            config.Environment, generated, status, userId);
        tx.Commit();
        Audit(SecurityAuditLog.EinvoiceGenerated,
            $"doc={doc.DocNo} kind={KindCode(kind)} country={country} environment={config.Environment} status={status} icv={icv} uuid={uuid}",
            userId);

        if (!generated.IsValid)
        {
            var first = generated.Issues[0];
            throw new AppError(first.Code,
                first.Code == ErrorCodes.EinvoiceValidationFailed
                    ? "The e-invoice did not pass validation: {0}"
                    : CatalogMessage(first.Code),
                first.Detail);
        }

        return GetRecord(recordId)
            ?? throw new AppError(ErrorCodes.EinvoiceSubmissionFailed,
                "The e-invoice submission failed: {0}", "record missing after insert");
    }

    // ------------------------------------------------------------ submit

    /// <summary>
    /// Signs and submits a generated Saudi e-invoice: standard invoices
    /// to clearance, simplified invoices to reporting. Requires a CSID
    /// from onboarding; without one the call refuses with
    /// <see cref="ErrorCodes.EinvoiceOnboardingRequired"/> and the
    /// stored record stays at "validated".
    /// </summary>
    public static async Task<EinvRecord> SubmitSaudiAsync(long submissionId, string userId)
    {
        RequireSubmitPermission();
        var config = LoadConfig();
        if (config is null || !config.Enabled)
            throw new AppError(ErrorCodes.EinvoiceNotConfigured,
                "E-invoicing is not configured for this company.");
        var record = GetRecord(submissionId)
            ?? throw new AppError(ErrorCodes.EinvoiceSubmissionFailed,
                "The e-invoice submission failed: {0}", "record not found");
        // Fail closed in the service, not only in callers: a UAE (or
        // any non-Saudi) record must never be submitted to ZATCA.
        if (!string.Equals(record.CountryCode, "SA", StringComparison.OrdinalIgnoreCase))
            throw new AppError(ErrorCodes.EinvoiceNotConfigured,
                "E-invoicing is not configured for this company.");
        if (record.Status is "cleared" or "reported")
            throw new AppError(ErrorCodes.EinvoiceAlreadySubmitted,
                "This invoice already has a cleared or reported e-invoice.");
        if (record.Status is "submitted")
            throw new AppError(ErrorCodes.EinvoiceAlreadySubmitted,
                "This e-invoice submission is already in flight or its outcome is unknown; check the authority portal before any resubmission.");

        var csid = Secrets.LoadCsid(config.CertRef);
        var certificate = Secrets.LoadCertificate(config.CertRef);
        if (csid is null || config.CsidStatus == "none")
            throw new AppError(ErrorCodes.EinvoiceOnboardingRequired,
                "E-invoice onboarding (CSID) is required before submission.");

        var doc = InvRepo.Load(record.DocId, ParseKind(record.DocKind))
            ?? throw new AppError(ErrorCodes.EinvoiceInvoiceNotPosted,
                "Only a posted sales invoice can be sent as an e-invoice.");
        var seller = SellerParty(config);
        var buyer = BuyerParty(doc, "SA");
        var isStandard = StandardSubtypeFor(doc, buyer) ?? EinvXml.IsSaudiBusinessBuyer(buyer);

        // Standard invoices are stamped by ZATCA during clearance, so
        // the generated document is submitted as generated. Simplified
        // invoices are stamped here (signature + 9-tag QR) and then
        // reported.
        string finalXml;
        string qr;
        if (isStandard)
        {
            finalXml = record.XmlText;
            qr = record.QrPayload;
        }
        else
        {
            if (certificate is null)
                throw new AppError(ErrorCodes.EinvoiceSigningUnavailable,
                    "No e-invoice signing certificate is configured.");
            var signed = EinvXml.SignSaudi(record.XmlText, record.Hash, certificate);
            qr = EinvXml.BuildQrPayload(seller, doc,
                doc.StoredGrandTotal ?? 0m, doc.StoredTaxAmount ?? 0m, AppClock.LocalNow, record.Hash,
                (signed.Signature, signed.PublicKey, signed.CertSignature), simplified: true);
            finalXml = EinvXml.AddQrReference(signed.SignedXml, qr);
        }

        var baseUrl = EnvironmentBaseUrl(config.Environment);
        var path = isStandard ? "/invoices/clearance/single" : "/invoices/reporting/single";
        var payload = JsonSerializer.Serialize(new
        {
            invoiceHash = record.Hash,
            uuid = record.Uuid,
            invoice = Convert.ToBase64String(Encoding.UTF8.GetBytes(finalXml))
        });

        // Idempotency claim (migration 179): atomically flip this
        // record to 'submitted' — only from a claimable status and
        // only while no other record for the same document is
        // submitted/cleared/reported (partial unique index backs the
        // in-flight half on both providers). Whoever loses the claim
        // never reaches the authority, so a double click, a second
        // window, or a retry cannot clear the same invoice twice.
        if (!TryClaimSubmission(submissionId, userId))
            throw new AppError(ErrorCodes.EinvoiceAlreadySubmitted,
                "This invoice already has a cleared or reported e-invoice.");
        Audit(SecurityAuditLog.EinvoiceSubmitClaimed,
            $"doc={record.DocNo} kind={record.DocKind} submission={submissionId} standard={isStandard} environment={config.Environment}",
            userId);

        string responseText;
        int httpStatus;
        try
        {
            using var http = CreateHttp();
            using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + path);
            request.Headers.Add("Accept-Version", "V2");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{csid.Value.Token}:{csid.Value.Secret}")));
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request);
            httpStatus = (int)response.StatusCode;
            responseText = await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The request may have reached ZATCA and cleared before
            // the response was lost. Marking this 'failed' (the old
            // behavior) invited a retry that could clear the same
            // invoice a second time, so the record stays 'submitted'
            // (outcome unknown): the claim guard blocks resubmission
            // until an operator reconciles it against the portal.
            Audit(SecurityAuditLog.EinvoiceOutcomeUnknown,
                $"doc={record.DocNo} submission={submissionId} error={ex.GetType().Name}",
                userId);
            throw new AppError(ErrorCodes.EinvoiceSubmissionFailed,
                "The e-invoice submission failed: {0}", ex,
                ex.Message + " The outcome is unknown; the submission stays claimed and must be reconciled with the authority before any resubmission.");
        }

        var outcome = ParseZatcaOutcome(responseText, isStandard);
        UpdateRecord(submissionId, outcome.Status, httpStatus, responseText,
            outcome.Status == "rejected" ? ErrorCodes.EinvoiceRejected : string.Empty, finalXml, qr);
        Audit(SecurityAuditLog.EinvoiceSubmitted,
            $"doc={record.DocNo} submission={submissionId} status={outcome.Status} http={httpStatus}",
            userId);
        if (outcome.Status == "rejected")
            throw new AppError(ErrorCodes.EinvoiceRejected,
                "The tax authority rejected the e-invoice: {0}", outcome.Detail);
        return GetRecord(submissionId)!;
    }

    private static (string Status, string Detail) ParseZatcaOutcome(string responseText, bool isStandard)
    {
        try
        {
            using var json = JsonDocument.Parse(responseText);
            var root = json.RootElement;
            var status = root.TryGetProperty("clearanceStatus", out var c) ? c.GetString()
                : root.TryGetProperty("reportingStatus", out var r) ? r.GetString()
                : null;
            // Only an explicit authority rejection may free resubmission.
            // A 5xx, unparseable body, or missing status is UNKNOWN: the
            // invoice may already be cleared, so it stays "submitted"
            // (in-flight) and blocks regeneration until reconciled.
            return status?.ToUpperInvariant() switch
            {
                "CLEARED" => ("cleared", string.Empty),
                "REPORTED" => ("reported", string.Empty),
                "NOT_CLEARED" or "NOT_REPORTED" or "REJECTED" => ("rejected", status ?? responseText),
                _ => ("submitted", status ?? responseText)
            };
        }
        catch (JsonException)
        {
            return ("submitted", responseText);
        }
    }

    public static string EnvironmentBaseUrl(string environment) => environment switch
    {
        "production" => "https://gw-fatoora.zatca.gov.sa/e-invoicing/core",
        "simulation" => "https://gw-fatoora.zatca.gov.sa/e-invoicing/simulation",
        _ => "https://gw-fatoora.zatca.gov.sa/e-invoicing/developer-portal"
    };

    // ---------------------------------------------------------- onboarding

    /// <summary>
    /// Builds the ZATCA onboarding CSR (ECDSA secp256k1) for the
    /// configured company. The CSR is submitted with the one-time
    /// password from the Fatoora portal during onboarding; the private
    /// key stays in secure storage and is never written to the database.
    /// </summary>
    public static string BuildOnboardingCsr(EinvConfig config, string serialNumber, string solutionName)
    {
        RequireSubmitPermission();
        using var ecdsa = ECDsa.Create(ECCurve.CreateFromOid(new Oid("1.3.132.0.10")));
        // ZATCA CSR subject: CN = asset tracking number, O = legal
        // name, OU = branch, organizationIdentifier (2.5.4.97) = VAT
        // number, C = SA. The EGS serial / invoice-type / location /
        // industry values ride in ZATCA's CSR template fields whose
        // exact encoding is unverified from primary sources (see
        // docs/GULF_EINVOICE_STUDY.md); the asset serial is carried in
        // the CN and the solution name is recorded by the caller.
        var asset = string.IsNullOrWhiteSpace(serialNumber) ? config.VatNumber.Trim() : serialNumber.Trim();
        var branch = string.IsNullOrWhiteSpace(config.City) ? "Main" : config.City.Trim();
        var subject = new X500DistinguishedName(
            $"C=SA, O={Dn(config.LegalName)}, OU={Dn(branch)}, CN={Dn(asset)}, 2.5.4.97={config.VatNumber.Trim()}");
        var request = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        var template = string.Equals(config.Environment, "simulation", StringComparison.OrdinalIgnoreCase)
            ? "PREZATCACode-Signing"
            : "ZATCA-Code-Signing";
        request.CertificateExtensions.Add(new X509Extension(
            new Oid("1.3.6.1.4.1.311.20.2"), Encoding.UTF8.GetBytes(template), false));
        // The private key never leaves secure storage: it is saved
        // under the config's cert reference for the CSID exchange.
        Secrets.SavePrivateKey(CertRefOf(config), ecdsa.ExportPkcs8PrivateKey());
        var csr = request.CreateSigningRequest();
        var pem = "-----BEGIN CERTIFICATE REQUEST-----\n"
            + Convert.ToBase64String(csr, Base64FormattingOptions.InsertLineBreaks)
            + "\n-----END CERTIFICATE REQUEST-----";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(pem));
    }

    private static string Dn(string value)
        => value.Replace(",", " ").Replace("\"", " ").Trim();

    private static string CertRefOf(EinvConfig config)
        => string.IsNullOrWhiteSpace(config.CertRef) ? "zatca" : config.CertRef.Trim();

    /// <summary>Requests a compliance CSID from the sandbox/simulation
    /// onboarding endpoint using the portal one-time password. On
    /// success the returned certificate is combined with the stored
    /// private key and both the certificate and the CSID pair are
    /// saved to secure storage; the configuration records the new
    /// CSID status. Response field names are parsed defensively (the
    /// exact current schema is unverified from primary sources).</summary>
    public static async Task<string> RequestComplianceCsidAsync(
        EinvConfig config, string csrBase64, string otp, string userId)
    {
        RequireSubmitPermission();
        using var http = CreateHttp();
        using var request = new HttpRequestMessage(HttpMethod.Post,
            EnvironmentBaseUrl(config.Environment) + "/compliance");
        request.Headers.Add("Accept-Version", "V2");
        request.Headers.Add("OTP", otp);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { csr = csrBase64 }), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new AppError(ErrorCodes.EinvoiceSubmissionFailed,
                "The e-invoice submission failed: {0}", text);
        PersistCsid(config, text, "compliance", userId);
        Audit(SecurityAuditLog.EinvoiceOnboarding,
            $"step=compliance environment={config.Environment}", userId);
        return text;
    }

    /// <summary>Requests the production CSID after the compliance
    /// checks pass, using the compliance CSID credentials. Same
    /// defensive persistence as the compliance step.</summary>
    public static async Task<string> RequestProductionCsidAsync(
        EinvConfig config, string complianceRequestId, string userId)
    {
        RequireSubmitPermission();
        var csid = Secrets.LoadCsid(CertRefOf(config))
            ?? throw new AppError(ErrorCodes.EinvoiceOnboardingRequired,
                "E-invoice onboarding (CSID) is required before submission.");
        using var http = CreateHttp();
        using var request = new HttpRequestMessage(HttpMethod.Post,
            EnvironmentBaseUrl(config.Environment) + "/production/csids");
        request.Headers.Add("Accept-Version", "V2");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{csid.Token}:{csid.Secret}")));
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { compliance_request_id = complianceRequestId }),
            Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new AppError(ErrorCodes.EinvoiceSubmissionFailed,
                "The e-invoice submission failed: {0}", text);
        PersistCsid(config, text, "production", userId);
        Audit(SecurityAuditLog.EinvoiceOnboarding,
            $"step=production environment={config.Environment}", userId);
        return text;
    }

    private static void PersistCsid(EinvConfig config, string responseText, string status, string userId)
    {
        string? token = null, secret = null;
        try
        {
            using var json = JsonDocument.Parse(responseText);
            var root = json.RootElement;
            token = FirstString(root, "binarySecurityToken", "token", "csid");
            secret = FirstString(root, "secret");
        }
        catch (JsonException)
        {
            // An unparseable body leaves the stored credentials as
            // they were; the caller still sees the raw response.
            return;
        }
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(secret))
            return;
        var certRef = CertRefOf(config);
        Secrets.SaveCsid(certRef, token, secret);
        // The CSID token is the issued certificate (base64 DER);
        // combine it with the onboarding private key into the stored
        // signing certificate.
        var keyBytes = Secrets.LoadPrivateKey(certRef);
        if (keyBytes is not null)
        {
            try
            {
                using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(token));
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportPkcs8PrivateKey(keyBytes, out _);
                using var withKey = cert.CopyWithPrivateKey(ecdsa);
                Secrets.SaveCertificate(certRef, withKey.Export(X509ContentType.Pfx));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                // Certificate item that does not parse leaves the
                // signing certificate unset; submission then refuses
                // with the signing-unavailable catalog error.
                AppHost.Errors.Report(ErrorCodes.EinvoiceSigningUnavailable, ex, "EinvSvc.PersistCsid");
            }
        }
        SaveConfigCore(config with { CsidStatus = status, CertRef = certRef }, userId);
    }

    private static string? FirstString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        return null;
    }

    // ------------------------------------------------------------- records

    public static EinvRecord? LatestRecord(long docId, InvDocKind kind)
    {
        using var connection = Open();
        if (connection is null) return null;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RecordColumns} FROM einvoice_submissions
            WHERE company_id = $company AND doc_kind = $kind AND doc_id = $doc
            ORDER BY submission_id DESC LIMIT 1;
            """;
        Add(cmd, "$company", CompanyKey(connection));
        Add(cmd, "$kind", KindCode(kind));
        Add(cmd, "$doc", docId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    public static EinvRecord? GetRecord(long submissionId)
    {
        using var connection = Open();
        if (connection is null) return null;
        using var cmd = connection.CreateCommand();
        // Company-scoped: a submission id from another company must
        // read as not-found, never as this company's record.
        cmd.CommandText = $"SELECT {RecordColumns} FROM einvoice_submissions WHERE submission_id = $id AND company_id = $company;";
        Add(cmd, "$id", submissionId);
        Add(cmd, "$company", CompanyKey(connection));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    private const string RecordColumns =
        "submission_id, doc_kind, doc_id, doc_no, country_code, environment, invoice_uuid, " +
        "invoice_hash, icv, qr_payload, status, http_status, response_text, error_code, created_at, xml_text";

    private static EinvRecord ReadRecord(DbDataReader reader)
        => new(
            Convert.ToInt64(reader.GetValue(reader.GetOrdinal("submission_id")), CultureInfo.InvariantCulture),
            Read(reader, "doc_kind"),
            Convert.ToInt64(reader.GetValue(reader.GetOrdinal("doc_id")), CultureInfo.InvariantCulture),
            Read(reader, "doc_no"), Read(reader, "country_code"), Read(reader, "environment"),
            Read(reader, "invoice_uuid"), Read(reader, "invoice_hash"),
            Convert.ToInt64(reader.GetValue(reader.GetOrdinal("icv")), CultureInfo.InvariantCulture),
            Read(reader, "qr_payload"), Read(reader, "status"),
            reader.IsDBNull(reader.GetOrdinal("http_status")) ? null
                : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("http_status")), CultureInfo.InvariantCulture),
            Read(reader, "response_text"), Read(reader, "error_code"),
            DateTime.TryParse(Read(reader, "created_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var created) ? created : DateTime.MinValue)
        { XmlText = Read(reader, "xml_text") };

    private static long InsertRecord(
        DbConnection connection, DbTransaction tx, string key, InvDoc doc, InvDocKind kind,
        string country, string environment, EinvDocument generated, string status, string userId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO einvoice_submissions (company_id, doc_kind, doc_id, doc_no,
                country_code, environment, invoice_uuid, invoice_hash, icv, qr_payload,
                xml_text, status, error_code, created_by)
            VALUES ($company, $kind, $doc, $no, $country, $env, $uuid, $hash, $icv,
                $qr, $xml, $status, $error, $user);
            """;
        Add(cmd, "$company", key);
        Add(cmd, "$kind", KindCode(kind));
        Add(cmd, "$doc", doc.DocId);
        Add(cmd, "$no", doc.DocNo);
        Add(cmd, "$country", country);
        Add(cmd, "$env", environment);
        Add(cmd, "$uuid", generated.Uuid);
        Add(cmd, "$hash", generated.Hash);
        Add(cmd, "$icv", generated.Icv);
        Add(cmd, "$qr", generated.QrPayload);
        Add(cmd, "$xml", generated.Xml);
        Add(cmd, "$status", status);
        Add(cmd, "$error", generated.IsValid ? string.Empty : generated.Issues[0].Code);
        Add(cmd, "$user", userId);
        cmd.ExecuteNonQuery();

        using var idCmd = connection.CreateCommand();
        idCmd.Transaction = tx;
        idCmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT currval(pg_get_serial_sequence('einvoice_submissions','submission_id'));"
            : "SELECT last_insert_rowid();";
        return Convert.ToInt64(idCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }


    /// <summary>
    /// Atomic submission claim: one UPDATE flips the record to
    /// 'submitted' only from a claimable status and only while no
    /// sibling record for the same document is in flight or already
    /// cleared/reported. The partial unique index
    /// ux_einvoice_one_submitted (migration 179) makes the in-flight
    /// half hold under concurrency on PostgreSQL, where two claims
    /// on different rows could otherwise both pass the NOT EXISTS.
    /// A lost claim (0 rows or the unique index) returns false and
    /// the caller never calls the authority.
    /// </summary>
    private static bool TryClaimSubmission(long submissionId, string userId)
    {
        using var connection = Open()
            ?? throw new AppError(ErrorCodes.DatabaseConnectionFailed, "Database connection failed.");
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE einvoice_submissions
            SET status = 'submitted', submitted_at = $now, submitted_by = $user
            WHERE submission_id = $id AND company_id = $company
              AND status IN ('generated', 'validated', 'failed', 'rejected')
              AND NOT EXISTS (
                  SELECT 1 FROM einvoice_submissions other
                  WHERE other.company_id = einvoice_submissions.company_id
                    AND other.doc_kind = einvoice_submissions.doc_kind
                    AND other.doc_id = einvoice_submissions.doc_id
                    AND other.submission_id <> einvoice_submissions.submission_id
                    AND other.status IN ('submitted', 'cleared', 'reported'));
            """;
        Add(cmd, "$now", AppClock.UtcNow);
        Add(cmd, "$user", userId);
        Add(cmd, "$id", submissionId);
        Add(cmd, "$company", CompanyKey(connection));
        try
        {
            return cmd.ExecuteNonQuery() == 1;
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            return false;
        }
    }

    private static bool IsUniqueViolation(Exception ex)
        => ex is PostgresException { SqlState: "23505" }
           || ex is SqliteException { SqliteErrorCode: 19 }
           || ex.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);

    private static void UpdateRecord(long submissionId, string status, int? httpStatus,
        string responseText, string errorCode, string xml, string qr)
    {
        using var connection = Open();
        if (connection is null) return;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE einvoice_submissions
            SET status = $status, http_status = $http, response_text = $response,
                error_code = $error, xml_text = $xml, qr_payload = $qr,
                submitted_at = $now
            WHERE submission_id = $id AND company_id = $company;
            """;
        Add(cmd, "$company", CompanyKey(connection));
        Add(cmd, "$status", status);
        Add(cmd, "$http", httpStatus);
        Add(cmd, "$response", responseText);
        Add(cmd, "$error", errorCode);
        Add(cmd, "$xml", xml);
        Add(cmd, "$qr", qr);
        Add(cmd, "$now", AppClock.UtcNow);
        Add(cmd, "$id", submissionId);
        cmd.ExecuteNonQuery();
    }

    // --------------------------------------------------------------- chain

    private static (long Icv, string Hash) ReadChain(DbConnection connection, DbTransaction tx, string key)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT last_icv, last_hash FROM einvoice_chain WHERE company_id = $company FOR UPDATE;"
            : "SELECT last_icv, last_hash FROM einvoice_chain WHERE company_id = $company;";
        Add(cmd, "$company", key);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return (0, EinvXml.FirstPih);
        return (Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), Read(reader, "last_hash"));
    }

    private static void WriteChain(DbConnection connection, DbTransaction tx, string key, long icv, string hash)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO einvoice_chain (company_id, last_icv, last_hash, updated_at)
            VALUES ($company, $icv, $hash, $now)
            ON CONFLICT(company_id) DO UPDATE SET
                last_icv = excluded.last_icv, last_hash = excluded.last_hash,
                updated_at = excluded.updated_at;
            """;
        Add(cmd, "$company", key);
        Add(cmd, "$icv", icv);
        Add(cmd, "$hash", hash);
        Add(cmd, "$now", AppClock.UtcNow);
        cmd.ExecuteNonQuery();
    }

    // -------------------------------------------------------------- parties

    private static EinvParty SellerParty(EinvConfig config)
    {
        var name = config.LegalName;
        var reg = string.Empty;
        using var connection = Open();
        if (connection is not null)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT company_name_en, company_name_ar, commercial_registration
                FROM companies WHERE company_code = $code;
                """;
            Add(cmd, "$code", Company);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                if (string.IsNullOrWhiteSpace(name))
                    name = Read(reader, "company_name_en");
                if (string.IsNullOrWhiteSpace(name))
                    name = Read(reader, "company_name_ar");
                reg = Read(reader, "commercial_registration");
            }
        }
        return new EinvParty(name, config.VatNumber, reg, config.Street,
            config.BuildingNo, config.District, config.City, config.PostalZone, config.CountryCode);
    }

    private static EinvParty BuyerParty(InvDoc doc, string country)
    {
        var vat = string.Empty;
        var reg = string.Empty;
        var street = string.Empty;
        var building = string.Empty;
        var district = string.Empty;
        var city = string.Empty;
        var postal = string.Empty;
        var buyerCountry = country;
        using var connection = Open();
        if (connection is not null && !string.IsNullOrWhiteSpace(doc.PartyCode))
        {
            string? partyId = null;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, tax_no, commercial_reg_no, address FROM parties
                    WHERE company_id = $company AND code = $code AND is_deleted = FALSE;
                    """;
                Add(cmd, "$company", Company);
                Add(cmd, "$code", doc.PartyCode);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    partyId = Read(reader, "id");
                    vat = Read(reader, "tax_no");
                    reg = Read(reader, "commercial_reg_no");
                    street = Read(reader, "address");
                }
            }
            if (!string.IsNullOrWhiteSpace(partyId))
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    SELECT address, building_no, district, city, postal_code, country
                    FROM party_addresses
                    WHERE company_id = $company AND party_id = $party AND is_deleted = FALSE
                    ORDER BY is_default DESC LIMIT 1;
                    """;
                Add(cmd, "$company", Company);
                Add(cmd, "$party", partyId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var addr = Read(reader, "address");
                    if (!string.IsNullOrWhiteSpace(addr)) street = addr;
                    building = Read(reader, "building_no");
                    district = Read(reader, "district");
                    city = Read(reader, "city");
                    postal = Read(reader, "postal_code");
                    var ctry = Read(reader, "country");
                    if (!string.IsNullOrWhiteSpace(ctry)) buyerCountry = ctry.Trim().ToUpperInvariant();
                }
            }
        }
        return new EinvParty(doc.PartyName, vat, reg, street,
            building, district, city, postal, buyerCountry);
    }

    // -------------------------------------------------------------- helpers

    private static HttpClient CreateHttp()
        => TransportOverride is null ? new HttpClient() : new HttpClient(TransportOverride, disposeHandler: false);

    private static string CatalogMessage(string code) => code switch
    {
        ErrorCodes.EinvoiceSellerVatInvalid => "The company VAT number is missing or invalid for e-invoicing.",
        ErrorCodes.EinvoiceBuyerVatInvalid => "The customer VAT number is invalid for a standard e-invoice.",
        ErrorCodes.EinvoiceTotalsMismatch => "E-invoice totals do not reconcile with the invoice totals.",
        _ => "The e-invoice did not pass validation: {0}"
    };

    private static string KindCode(InvDocKind kind) => new InvDoc { Kind = kind }.KindCode;

    private static InvDocKind ParseKind(string code) => code switch
    {
        "SRT" => InvDocKind.SalesReturn,
        _ => InvDocKind.SalesInvoice
    };

    private static string CompanyKey(DbConnection connection, DbTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT company_id FROM companies WHERE company_code = $code;";
        Add(cmd, "$code", Company);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? Company : Convert.ToString(value, CultureInfo.InvariantCulture) ?? Company;
    }

    private static DbConnection? Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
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

    private static string Read(DbDataReader reader, string column)
    {
        var ord = reader.GetOrdinal(column);
        return reader.IsDBNull(ord) ? string.Empty : reader.GetString(ord);
    }
}
