using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// designs (.rpt), invoice designs (.inv) and barcode label designs
/// (.lbl) export from their designer windows and import back ONLY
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
/// type is bound to its own window/target: a barcode design (.lbl,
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
        Kind.Report => ".rpt",
        Kind.Invoice => ".inv",
        Kind.Label => ".lbl",
        _ => ".rpt"
    };

    public static string FilterFor(Kind kind) => kind switch
    {
        Kind.Report => "ShouTech report design (*.rpt)|*.rpt",
        Kind.Invoice => "ShouTech invoice design (*.inv)|*.inv",
        Kind.Label => "ShouTech label design (*.lbl)|*.lbl",
        _ => "ShouTech design (*.rpt)|*.rpt"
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
            File.WriteAllBytes(path, Build(kind, envelope));
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Export");
            return false;
        }
    }

    internal static byte[] Build(Kind kind, string envelopeJson)
    {
        var plain = Encoding.UTF8.GetBytes(envelopeJson);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(Key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var output = new byte[Magic.Length + 1 + nonce.Length + cipher.Length + tag.Length];
        Magic.CopyTo(output, 0);
        output[Magic.Length] = (byte)kind;
        nonce.CopyTo(output, Magic.Length + 1);
        cipher.CopyTo(output, Magic.Length + 1 + nonce.Length);
        tag.CopyTo(output, Magic.Length + 1 + nonce.Length + cipher.Length);
        return output;
    }

    internal static byte[] BuildForTarget(PrnTgt target, string name, string payload)
        => Build(target.Family, JsonSerializer.Serialize(new Envelope
        {
            Version = 2, Name = name ?? string.Empty,
            Payload = payload ?? string.Empty, TargetKey = target.Key
        }));

    /// <summary>Reads and decrypts a design file of the expected kind. On any
    /// failure the cataloged error is reported and null is returned.
    /// On success, outputs the design's stored name and payload JSON.
    /// </summary>
    public static string? Import(string path, Kind expectedKind, out string designName)
    {
        designName = string.Empty;
        byte[] all;
        try { all = File.ReadAllBytes(path); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Import.Read");
            return null;
        }
        return ImportBytes(all, expectedKind, out designName);
    }

    internal static string? ImportBytes(byte[] all, Kind expectedKind, out string designName)
    {
        designName = string.Empty;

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
            File.WriteAllBytes(path, Build(target.Family, envelope));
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
/// Ready/user designs (owner 2026-12-18, storage corrected
/// 2026-12-30): designs live in ONE opaque encrypted container
/// (Settings/dsg.stc, AES-256-GCM via SecSt) keyed by window
/// type and design name — no visible per-window folders for the
/// customer to see. Each entry is the same encrypted,
/// type-bound design file bytes used by explicit export/import
/// (three-letter suffix), so export/import by user action is
/// unchanged. Legacy Settings/Designs/** and Settings/dsg/**
/// folders migrate into the container once and are deleted.
/// </summary>
public static class DesignFolderSvc
{
    public static string RootPath => AppPaths.Settings;

    public static string ContainerPath(string? root = null)
        => Path.Combine(root ?? RootPath, "dsg.stc");

    /// <summary>Explicit export/import dialogs start in Settings;
    /// there is no per-window folder any more.</summary>
    public static string FolderFor(PrnTgt target, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return root ?? RootPath;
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
        "ITEM_CARD" => "itemCard",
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

    public static string DefaultDesignPath(PrnTgt target, string? root = null)
        => EntryPath(target, SampleNameFor(target), root);

    private static string EntryPath(PrnTgt target, string name, string? root)
        => ContainerPath(root) + "#" + target.Key + "/" + name + target.Extension;

    private static Dictionary<string, Dictionary<string, string>> Load(string? root)
    {
        MigrateLegacy(root);
        var json = SecSt.Read(ContainerPath(root));
        return json is null
            ? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json)
              ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    }

    private static void Save(string? root,
        Dictionary<string, Dictionary<string, string>> store)
        => SecSt.Write(ContainerPath(root), JsonSerializer.Serialize(store));

    private static bool _migrating;

    /// <summary>One-time migration of the visible legacy folders
    /// into the container, then deletion of those folders.</summary>
    public static void MigrateLegacy(string? root = null)
    {
        if (_migrating) return;
        var baseDir = root ?? RootPath;
        var legacyDirs = new[]
        {
            Path.Combine(baseDir, "Designs"),
            Path.Combine(baseDir, "dsg")
        }.Where(Directory.Exists).ToList();
        if (legacyDirs.Count == 0) return;
        _migrating = true;
        try
        {
            var json = SecSt.Read(ContainerPath(root));
            var store = json is null
                ? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
                : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json)
                  ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in legacyDirs)
            {
                foreach (var file in Directory.EnumerateFiles(
                             dir, "*", SearchOption.AllDirectories))
                {
                    var targetKey = Path.GetFileName(Path.GetDirectoryName(file)!);
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!store.TryGetValue(targetKey, out var byName))
                        store[targetKey] = byName =
                            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    byName.TryAdd(name,
                        Convert.ToBase64String(File.ReadAllBytes(file)));
                }
            }
            Save(root, store);
            foreach (var dir in legacyDirs)
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFolderSvc.MigrateLegacy");
        }
        finally { _migrating = false; }
    }

    /// <summary>Seeds the shipped ready design for every window
    /// type that has none yet. Existing entries (user-edited
    /// defaults included) are never overwritten.</summary>
    public static int EnsureSeeded(string? root = null)
    {
        var store = Load(root);
        var seeded = 0;
        void SeedOne(PrnTgt target, PageSetup setup)
        {
            var name = SampleNameFor(target, setup);
            if (!store.TryGetValue(target.Key, out var byName))
                store[target.Key] = byName =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (byName.ContainsKey(name)) return;
            byName[name] = Convert.ToBase64String(DesignFileSvc.BuildForTarget(
                target, name, DefaultPayloadFor(target, setup)));
            seeded++;
        }
        foreach (var target in PrnTgts.All)
        {
            SeedOne(target, DefaultSetupFor(target));
            if (target.Key == PrnTgts.SalesInvoice.Key)
                SeedOne(target, PageSetup.ForPaper(PageSetup.PaperThermal80));
            if (target.Key == PrnTgts.PosReceipt.Key)
                SeedOne(target, PageSetup.ForPaper(PageSetup.PaperThermal58));
            if (target.Key == PrnTgts.PosInvoice.Key)
                SeedOne(target, PageSetup.ForPaper(PageSetup.PaperThermal80));
        }
        if (seeded > 0) Save(root, store);
        return seeded;
    }

    /// <summary>Saves a user design into the container.</summary>
    public static bool SaveDesign(PrnTgt target, string name, string payload,
        string? root = null)
    {
        try
        {
            var store = Load(root);
            if (!store.TryGetValue(target.Key, out var byName))
                store[target.Key] = byName =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            byName[name] = Convert.ToBase64String(
                DesignFileSvc.BuildForTarget(target, name, payload));
            Save(root, store);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFolderSvc.SaveDesign");
            return false;
        }
    }

    /// <summary>Imports one legacy backup entry
    /// (designs/&lt;TARGET&gt;/&lt;name&gt;&lt;ext&gt;) into the container.</summary>
    public static void ImportLegacyEntry(string relative, byte[] bytes)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length < 3) return;
        var store = Load(null);
        if (!store.TryGetValue(parts[1], out var byName))
            store[parts[1]] = byName =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byName[Path.GetFileNameWithoutExtension(parts[^1])] =
            Convert.ToBase64String(bytes);
        Save(null, store);
    }

    public sealed record DesignFileChoice(string Name, string Path, bool IsShippedDefault);

    /// <summary>Designs for ONE window type only.</summary>
    public static IReadOnlyList<DesignFileChoice> ListDesigns(
        PrnTgt target, string? root = null)
    {
        var store = Load(root);
        if (!store.TryGetValue(target.Key, out var byName))
            return Array.Empty<DesignFileChoice>();
        return byName.Keys
            .Select(name => new DesignFileChoice(name,
                EntryPath(target, name, root),
                name.StartsWith(SampleBaseName(target), StringComparison.Ordinal)))
            .OrderByDescending(c => c.IsShippedDefault)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Loads a chosen design's page setup for printing.
    /// Type-bound: another window type's entry is refused.</summary>
    public static PageSetup? LoadSetupForPrint(PrnTgt target, string path)
    {
        string? json;
        var hash = path.IndexOf('#');
        if (hash >= 0)
        {
            var entry = path[(hash + 1)..];
            var slash = entry.IndexOf('/');
            if (slash <= 0) return null;
            var targetKey = entry[..slash];
            var name = Path.GetFileNameWithoutExtension(entry[(slash + 1)..]);
            if (!string.Equals(targetKey, target.Key, StringComparison.OrdinalIgnoreCase))
                return null;
            var root = Path.GetDirectoryName(path[..hash]);
            var store = Load(root);
            if (!store.TryGetValue(target.Key, out var byName)
                || !byName.TryGetValue(name, out var b64))
                return null;
            json = DesignFileSvc.ImportBytes(
                Convert.FromBase64String(b64), target.Family, out _);
        }
        else
        {
            json = DesignFileSvc.ImportForTarget(path, target, out _);
        }
        return json is null ? null : PageSetup.FromJson(json) ?? DefaultSetupFor(target);
    }
}
