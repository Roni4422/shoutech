using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Encrypted proprietary design files (services phase B0): report
/// designs (.strd), invoice designs (.stid) and barcode label designs
/// (.stld) export from their designer windows and import back ONLY
/// through this service.
///
/// Format: magic "STDF" + 1 kind byte + 12-byte random nonce +
/// AES-256-GCM ciphertext (tag appended by the algorithm). The GCM
/// authentication tag is the integrity check: a tampered, truncated
/// or foreign file fails decryption and is rejected with the
/// cataloged error DSG-8101; a valid file of another designer kind is
/// rejected with DSG-8102; a decrypted but unusable payload with
/// DSG-8103. The encryption key is the product key below (SHA-256):
/// application-bound, never device-bound or version-locked, so a
/// design file works in any ShouTech version on any device and is
/// unreadable outside ShouTech (owner rule 2026-12-18). Each design
/// type is bound to its own window/target: a barcode design (.stld,
/// BARCODE_LABEL) opens only through the barcode designer, an
/// invoice design only through its invoice window, and so on.
/// </summary>
public static class DesignFileSvc
{
    public enum Kind : byte
    {
        Report = 1,
        Invoice = 2,
        Label = 3
    }

    public static string ExtensionFor(Kind kind) => kind switch
    {
        Kind.Report => ".strd",
        Kind.Invoice => ".stid",
        Kind.Label => ".stld",
        _ => ".strd"
    };

    public static string FilterFor(Kind kind) => kind switch
    {
        Kind.Report => "ShouTech report design (*.strd)|*.strd",
        Kind.Invoice => "ShouTech invoice design (*.stid)|*.stid",
        Kind.Label => "ShouTech label design (*.stld)|*.stld",
        _ => "ShouTech design (*.strd)|*.strd"
    };

    /// <summary>File-dialog filter for one unified-designer target:
    /// only that window's own extension is offered.</summary>
    public static string FilterForTarget(PrnTgt target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Filter;
    }

    private static readonly byte[] Magic = "STDF"u8.ToArray();

    private static byte[] Key => SHA256.HashData(
        Encoding.UTF8.GetBytes("ShouTech-Design-File-Key-v1"));

    private sealed class Envelope
    {
        public int Version { get; set; } = 1;
        public string Name { get; set; } = string.Empty;
        public string Payload { get; set; } = string.Empty;

        /// <summary>Unified print designer (v2): the exact
        /// window/document target this design belongs to. Import
        /// for a window requires this to match that window.</summary>
        public string TargetKey { get; set; } = string.Empty;
    }

    /// <summary>Encrypts and writes a design file. Reports failures
    /// through the central error catalog; returns false on failure.</summary>
    public static bool Export(string path, Kind kind, string designName, string payloadJson)
    {
        try
        {
            var envelope = JsonSerializer.Serialize(new Envelope
            {
                Version = 1,
                Name = designName ?? string.Empty,
                Payload = payloadJson ?? string.Empty
            });
            var plain = Encoding.UTF8.GetBytes(envelope);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(Key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);

            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(Magic, 0, Magic.Length);
            fs.WriteByte((byte)kind);
            fs.Write(nonce, 0, nonce.Length);
            fs.Write(cipher, 0, cipher.Length);
            fs.Write(tag, 0, tag.Length);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Export");
            return false;
        }
    }

    /// <summary>
    /// Reads and decrypts a design file of the expected kind. On any
    /// failure the cataloged error is reported and null is returned.
    /// On success, outputs the design's stored name and payload JSON.
    /// </summary>
    public static string? Import(string path, Kind expectedKind, out string designName)
    {
        designName = string.Empty;
        byte[] all;
        try
        {
            all = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Import.Read");
            return null;
        }

        try
        {
            // Header: 4 magic + 1 kind + 12 nonce; trailer: 16 tag.
            if (all.Length < 4 + 1 + 12 + 16 ||
                !all.AsSpan(0, 4).SequenceEqual(Magic))
            {
                AppHost.Errors.Report(ErrorCodes.DesignFileInvalid,
                    new InvalidDataException("Bad design-file header."), "DesignFileSvc.Import.Header");
                return null;
            }

            var fileKind = (Kind)all[4];
            if (fileKind != expectedKind)
            {
                AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                    new InvalidDataException($"Design file kind {fileKind} != {expectedKind}."),
                    "DesignFileSvc.Import.Kind");
                return null;
            }

            var nonce = all.AsSpan(5, 12).ToArray();
            var cipher = all.AsSpan(17, all.Length - 17 - 16).ToArray();
            var tag = all.AsSpan(all.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);

            var envelope = JsonSerializer.Deserialize<Envelope>(
                Encoding.UTF8.GetString(plain));
            // Application-bound, NOT device-bound and NOT
            // version-locked (owner 2026-12-18): a design written
            // by any ShouTech version on any device imports here.
            // The version field is carried for forward
            // compatibility; unknown newer versions still import
            // when the payload is usable, older ones always do.
            if (envelope == null || envelope.Version < 1 ||
                string.IsNullOrWhiteSpace(envelope.Payload))
            {
                AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid,
                    new InvalidDataException("Design payload missing or unsupported version."),
                    "DesignFileSvc.Import.Payload");
                return null;
            }

            designName = envelope.Name ?? string.Empty;
            return envelope.Payload;
        }
        catch (CryptographicException ex)
        {
            // GCM tag mismatch: tampered or foreign file.
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Import.Decrypt");
            return null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid, ex, "DesignFileSvc.Import.Parse");
            return null;
        }
    }

    /// <summary>
    /// Exports a design for ONE window/document target. The file
    /// must carry that target's own extension; the encrypted
    /// envelope embeds the target key so import can prove the file
    /// belongs to the window being adjusted.
    /// </summary>
    public static bool ExportForTarget(string path, PrnTgt target, string designName, string payloadJson)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(Path.GetExtension(path), target.Extension, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file extension must be {target.Extension} for {target.Key}."),
                "DesignFileSvc.ExportForTarget.Extension");
            return false;
        }

        try
        {
            var envelope = JsonSerializer.Serialize(new Envelope
            {
                Version = 2,
                Name = designName ?? string.Empty,
                Payload = payloadJson ?? string.Empty,
                TargetKey = target.Key
            });
            var plain = Encoding.UTF8.GetBytes(envelope);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(Key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);

            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(Magic, 0, Magic.Length);
            fs.WriteByte((byte)target.Family);
            fs.Write(nonce, 0, nonce.Length);
            fs.Write(cipher, 0, cipher.Length);
            fs.Write(tag, 0, tag.Length);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.ExportForTarget");
            return false;
        }
    }

    /// <summary>
    /// Imports a design ONLY for the expected window/document
    /// target: the extension must be that target's extension, the
    /// family byte must match, the GCM tag must verify, and the
    /// embedded target key must equal the expected target. Another
    /// window's file (including a legacy family file with no
    /// embedded target) is refused with DSG-8102.
    /// </summary>
    public static string? ImportForTarget(string path, PrnTgt expectedTarget, out string designName)
        => ImportForTarget(path, expectedTarget, out designName, out _);

    /// <summary>Why an import was refused, so the window can show
    /// a clear localized message (wrong design type vs tampered).</summary>
    public enum Refusal
    {
        None,
        WrongType,
        TamperedOrForeign,
        InvalidPayload
    }

    /// <summary>ImportForTarget with the refusal reason.</summary>
    public static string? ImportForTarget(
        string path, PrnTgt expectedTarget, out string designName, out Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(expectedTarget);
        designName = string.Empty;
        refusal = Refusal.None;
        if (!string.Equals(Path.GetExtension(path), expectedTarget.Extension, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file extension is not {expectedTarget.Extension} for {expectedTarget.Key}."),
                "DesignFileSvc.ImportForTarget.Extension");
            refusal = Refusal.WrongType;
            return null;
        }
        var payload = Import(path, expectedTarget.Family, out designName);
        if (payload is null)
        {
            // Distinguish another design type from tampering: a
            // well-formed file whose family byte differs is a
            // wrong-type refusal, everything else is tamper/foreign.
            refusal = HasForeignFamily(path, expectedTarget.Family)
                ? Refusal.WrongType
                : Refusal.TamperedOrForeign;
            return null;
        }
        var targetKey = ReadEmbeddedTargetKey(path);
        if (!string.Equals(targetKey, expectedTarget.Key, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file target {targetKey} != {expectedTarget.Key}."),
                "DesignFileSvc.ImportForTarget.Target");
            designName = string.Empty;
            refusal = Refusal.WrongType;
            return null;
        }
        return payload;
    }

    private static bool HasForeignFamily(string path, Kind expected)
    {
        try
        {
            var all = File.ReadAllBytes(path);
            return all.Length >= 5
                && all.AsSpan(0, 4).SequenceEqual(Magic)
                && (Kind)all[4] != expected;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFileSvc.HasForeignFamily");
            return false;
        }
    }

    // ------------------------------------------------------------------
    // Encryption at rest for stored design payloads (DB column and
    // the designer's local working file). Same application-bound
    // key; the target key is the GCM associated data, so a payload
    // protected for one design type cannot be read as another.
    // Legacy plain payloads (older ShouTech versions) still read;
    // every new write is encrypted.
    // ------------------------------------------------------------------

    private const string AtRestPrefix = "STENC1:";

    public static string ProtectPayload(string payload, string targetKey)
    {
        var plain = Encoding.UTF8.GetBytes(payload ?? string.Empty);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(Key, 16);
        aes.Encrypt(nonce, plain, cipher, tag,
            Encoding.UTF8.GetBytes(targetKey ?? string.Empty));
        var blob = new byte[nonce.Length + cipher.Length + tag.Length];
        nonce.CopyTo(blob, 0);
        cipher.CopyTo(blob, nonce.Length);
        tag.CopyTo(blob, nonce.Length + cipher.Length);
        return AtRestPrefix + Convert.ToBase64String(blob);
    }

    /// <summary>Decrypts an at-rest payload. Null when tampered,
    /// foreign, or protected for another design type; legacy plain
    /// payloads pass through so any version's designs still open.</summary>
    public static string? UnprotectPayload(string? stored, string targetKey)
    {
        if (string.IsNullOrEmpty(stored))
            return stored;
        if (!stored.StartsWith(AtRestPrefix, StringComparison.Ordinal))
            return stored;
        try
        {
            var blob = Convert.FromBase64String(stored[AtRestPrefix.Length..]);
            if (blob.Length < 12 + 16)
                throw new InvalidDataException("Protected design payload too short.");
            var nonce = blob.AsSpan(0, 12).ToArray();
            var cipher = blob.AsSpan(12, blob.Length - 12 - 16).ToArray();
            var tag = blob.AsSpan(blob.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain,
                Encoding.UTF8.GetBytes(targetKey ?? string.Empty));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFileSvc.UnprotectPayload");
            return null;
        }
    }

    private static string? ReadEmbeddedTargetKey(string path)
    {
        try
        {
            var all = File.ReadAllBytes(path);
            if (all.Length < 4 + 1 + 12 + 16 || !all.AsSpan(0, 4).SequenceEqual(Magic))
                return null;
            var nonce = all.AsSpan(5, 12).ToArray();
            var cipher = all.AsSpan(17, all.Length - 17 - 16).ToArray();
            var tag = all.AsSpan(all.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            var envelope = JsonSerializer.Deserialize<Envelope>(Encoding.UTF8.GetString(plain));
            return envelope is { Version: >= 2 } ? envelope.TargetKey : null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid, ex, "DesignFileSvc.ReadEmbeddedTargetKey");
            return null;
        }
    }
}

/// <summary>
/// The Designs folder (owner 2026-12-18): ready designs for most
/// printable window types — reports, invoices, vouchers, cards,
/// tables/schedules — seeded on first use, one encrypted file per
/// window type with that type's OWN extension, portable between
/// devices/versions and readable only by ShouTech. User designs
/// are saved alongside in the same per-type subfolder.
///
/// Layout (barcode defaults align into the same scheme):
///   %LocalAppData%/ShouTech/ERP/Settings/Designs/&lt;TARGET_KEY&gt;/
///       salesA4&lt;per-type extension&gt;   (shipped ready design, English window+paper name)
///       &lt;user design name&gt;&lt;per-type extension&gt;
/// Settings/ keeps the owner's exactly-three-folders app-data
/// rule. The Print dropdown and the designer combo list these
/// files plus the company's saved (database) designs.
/// </summary>
public static class DesignFolderSvc
{
    public static string RootPath => Path.Combine(AppPaths.Root, "Settings", "Designs");

    public static string FolderFor(PrnTgt target, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Path.Combine(root ?? RootPath, target.Key.Replace(':', '_'));
    }

    /// <summary>Shipped sample names are exclusively English and
    /// encode window + paper (owner 2026-12-18): salesA4 is the
    /// A4 sales-invoice design, salesRoll80 its thermal-roll
    /// sibling — never a localized or ambiguous name.</summary>
    public static string SampleNameFor(PrnTgt target, PageSetup? setup = null)
    {
        var paper = (setup ?? DefaultSetupFor(target)).PaperKey switch
        {
            PageSetup.PaperA4 => "A4",
            PageSetup.PaperA5 => "A5",
            PageSetup.PaperA3 => "A3",
            PageSetup.PaperLetter => "Letter",
            PageSetup.PaperLegal => "Legal",
            PageSetup.PaperThermal58 => "Roll58",
            PageSetup.PaperThermal80 => "Roll80",
            PageSetup.PaperRoll72 => "Roll72",
            PageSetup.PaperRoll48 => "Roll48",
            PageSetup.PaperLabelRoll => "LabelRoll",
            _ => "Custom"
        };
        return SampleBaseName(target) + paper;
    }

    private static string SampleBaseName(PrnTgt target) => target.Key switch
    {
        "SALES_INVOICE" => "sales",
        "PURCHASE_INVOICE" => "purchase",
        "SALES_RETURN" => "salesReturn",
        "PURCHASE_RETURN" => "purchaseReturn",
        "STOCK_ENTRY" => "stockEntry",
        "STOCK_EXIT" => "stockExit",
        "JOURNAL_VOUCHER" => "voucher",
        "CASH_VOUCHER" => "cashVoucher",
        "RECEIPT_VOUCHER" => "receipt",
        "PAYMENT_VOUCHER" => "payment",
        "CHEQUE_FORM" => "cheque",
        "POS_RECEIPT" => "posReceipt",
        "POS_INVOICE" => "pos",
        "POS_CASH_REPORT" => "posCashReport",
        "POS_PERFORMANCE_REPORT" => "posPerformance",
        "POS_SESSION_REPORT" => "posSession",
        "CUSTOM_REPORT" => "report",
        "BARCODE_LABEL" => "barcode",
        "MATERIAL_CARD" => "materialCard",
        "CUSTOMER_CARD" => "customerCard",
        "SUPPLIER_CARD" => "supplierCard",
        "ACCOUNT_CARD" => "accountCard",
        "WAREHOUSE_CARD" => "warehouseCard",
        "CLASS_CARD" => "classCard",
        "ITEMS_GROUP_CARD" => "itemsGroupCard",
        "ASSET_CARD" => "assetCard",
        "EMPLOYEE_CARD" => "employeeCard",
        "COST_CENTER_CARD" => "costCenterCard",
        "BANK_CARD" => "bankCard",
        "CURRENCY_CARD" => "currencyCard",
        "REP_CARD" => "repCard",
        "SALES_ORDER" => "salesOrder",
        "PURCHASE_ORDER" => "purchaseOrder",
        "QUOTATION" => "quotation",
        "DELIVERY_NOTE" => "delivery",
        "GOODS_RECEIPT" => "goodsReceipt",
        "MANUFACTURING_ORDER" => "manufacturingOrder",
        "STOCK_TRANSFER" => "stockTransfer",
        "STOCKTAKING" => "stocktaking",
        "CUSTOMER_STATEMENT" => "customerStatement",
        "SUPPLIER_STATEMENT" => "supplierStatement",
        "ACCOUNT_STATEMENT" => "accountStatement",
        "TRIAL_BALANCE" => "trialBalance",
        "BALANCE_SHEET" => "balanceSheet",
        "INCOME_STATEMENT" => "incomeStatement",
        "TAX_REPORT" => "taxReport",
        "PAYSLIP" => "payslip",
        "PRICE_LIST" => "priceList",
        _ => "window"
    };

    public static string DefaultDesignPath(PrnTgt target, string? root = null)
        => Path.Combine(FolderFor(target, root),
            SampleNameFor(target) + target.Extension);

    /// <summary>Ready page setup shipped for a window type.</summary>
    public static PageSetup DefaultSetupFor(PrnTgt target) => target.Category switch
    {
        "Card" => PageSetup.ForPaper(PageSetup.PaperA5),
        "Voucher" => PageSetup.ForPaper(PageSetup.PaperA5),
        "Label" => PageSetup.ForPaper(PageSetup.PaperLabelRoll),
        "Invoice" when target.Key == PrnTgts.PosReceipt.Key =>
            PageSetup.ForPaper(PageSetup.PaperThermal80),
        "Report" or "Statement" => new PageSetup { Landscape = true },
        _ => PageSetup.Default()
    };

    /// <summary>Payload of the shipped ready design: the real
    /// design document for that type, so it opens in the designer
    /// exactly like a user design.</summary>
    public static string DefaultPayloadFor(PrnTgt target, PageSetup? chosenSetup = null)
    {
        var setup = chosenSetup ?? DefaultSetupFor(target);
        var sampleName = SampleNameFor(target, setup);
        if (target.DocKindKey is not null)
        {
            var design = DocDesign.BuiltInDefault();
            design.Name = sampleName;
            design.PageSetup = setup;
            return design.ToJson();
        }
        if (target.Key == PrnTgts.BarcodeLabel.Key)
            return new LabelDesign { Name = sampleName }.ToJson();
        if (target.Key == PrnTgts.PosReceipt.Key)
            return new RcptDes { Name = sampleName, PageSetup = setup }.ToJson();
        return setup.ToJson();
    }

    /// <summary>Seeds the shipped ready design for every window
    /// type that has none yet. Existing files (user-edited
    /// defaults included) are never overwritten.</summary>
    public static int EnsureSeeded(string? root = null)
    {
        var seeded = 0;
        foreach (var target in PrnTgts.All)
        {
            seeded += SeedOne(target, DefaultSetupFor(target), root);
            // Sales invoice also ships its thermal-roll sample
            // (salesRoll80 beside salesA4).
            if (target.Key == PrnTgts.SalesInvoice.Key)
                seeded += SeedOne(target,
                    PageSetup.ForPaper(PageSetup.PaperThermal80), root);
            if (target.Key == PrnTgts.PosReceipt.Key)
                seeded += SeedOne(target,
                    PageSetup.ForPaper(PageSetup.PaperThermal58), root);
            // POS invoice ships posA4 + posRoll80.
            if (target.Key == PrnTgts.PosInvoice.Key)
                seeded += SeedOne(target,
                    PageSetup.ForPaper(PageSetup.PaperThermal80), root);
        }
        return seeded;

        static int SeedOne(PrnTgt target, PageSetup setup, string? root)
        {
            var name = SampleNameFor(target, setup);
            var path = Path.Combine(FolderFor(target, root), name + target.Extension);
            if (File.Exists(path))
                return 0;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return DesignFileSvc.ExportForTarget(path, target, name,
                DefaultPayloadFor(target, setup)) ? 1 : 0;
        }
    }

    public sealed record DesignFileChoice(string Name, string Path, bool IsShippedDefault);

    /// <summary>Design files for ONE window type only: its own
    /// subfolder, its own extension. Another type's files are
    /// never listed here.</summary>
    public static IReadOnlyList<DesignFileChoice> ListDesigns(
        PrnTgt target, string? root = null)
    {
        var folder = FolderFor(target, root);
        if (!Directory.Exists(folder))
            return Array.Empty<DesignFileChoice>();
        return Directory.GetFiles(folder, "*" + target.Extension)
            .Select(path => new DesignFileChoice(
                Path.GetFileNameWithoutExtension(path), path,
                Path.GetFileNameWithoutExtension(path).StartsWith(
                    SampleBaseName(target), StringComparison.Ordinal)))
            .OrderByDescending(c => c.IsShippedDefault)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Loads a chosen design file's page setup for
    /// printing. Import is type-bound: another window type's file
    /// (or a renamed one) is refused and yields null.</summary>
    public static PageSetup? LoadSetupForPrint(PrnTgt target, string path)
    {
        var json = DesignFileSvc.ImportForTarget(path, target, out _);
        return json is null ? null : PageSetup.FromJson(json) ?? DefaultSetupFor(target);
    }
}
