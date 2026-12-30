#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Print settings + company logo (OPTWIN_SECTIONS §3.3, Landing 2;
/// migration 125). The Options -> Printing section governs the
/// whole program's paper identity through this one service:
///   * <see cref="Compose"/> builds the ordered header lines from
///     the company profile + the per-field switches — consumed by
///     the invoice print pipeline (InvPrn) and the report renderer
///     (RptRend via XptServ) alike;
///   * the company logo lives on the companies row so it travels
///     with the company database on both providers;
///   * <see cref="PartyBalances"/> serves the previous/current
///     balance lines from the same party_ledger the Information
///     Window reads;
///   * <see cref="ApplyDialogSettings"/> applies the stored
///     default printer + the per-user copy counts to a print
///     dialog (invoice and voucher print paths).
/// All database access follows the PosTermRepo pattern (sync ADO
/// over DatabaseRuntime, company = AppState.CurrentCompanyCode).
/// </summary>
public static class PrintSetSvc
{
    /// <summary>Owner defect 2026-12-23: PrintVisual makes the
    /// Windows 11 print dialog say "This app doesn't support
    /// print preview". Always print a FixedDocument paginator so
    /// the dialog previews the actual labels/pages.</summary>
    public static void PrintElement(PrintDialog dialog, UIElement element, string title)
    {
        // Root cause of blank prints (Man 2026-12-23/24): the
        // element was placed unscaled on a FixedPage sized to the
        // element, not to the printer's printable area, so on a
        // label roll / different paper it fell outside the
        // printable area and the label came out blank; and a live
        // window content element was reparented into the page.
        // Now: snapshot live content through a VisualBrush (never
        // reparent), scale to fit the printable area, centre, and
        // size the document page to the printable area.
        var printableW = dialog.PrintableAreaWidth > 0 ? dialog.PrintableAreaWidth : 794;
        var printableH = dialog.PrintableAreaHeight > 0 ? dialog.PrintableAreaHeight : 1123;
        UIElement printable = element;
        double naturalW = printableW, naturalH = printableH;
        if (element is FrameworkElement fe)
        {
            fe.Measure(new Size(1200, 1600));
            naturalW = Math.Clamp(
                fe.ActualWidth > 0 ? fe.ActualWidth : fe.DesiredSize.Width, 1, 1200);
            naturalH = Math.Clamp(
                fe.ActualHeight > 0 ? fe.ActualHeight : fe.DesiredSize.Height, 1, 1600);
            if (fe.Parent is not null)
            {
                printable = new System.Windows.Shapes.Rectangle
                {
                    Width = naturalW,
                    Height = naturalH,
                    Fill = new System.Windows.Media.VisualBrush(fe)
                    { Stretch = System.Windows.Media.Stretch.Fill }
                };
            }
            else
            {
                fe.Width = naturalW;
                fe.Height = naturalH;
            }
        }
        var scale = Math.Min(printableW / naturalW, printableH / naturalH);
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale))
            scale = 1;
        var host = new System.Windows.Controls.Border
        {
            Width = printableW,
            Height = printableH,
            Background = System.Windows.Media.Brushes.White,
            Child = new System.Windows.Controls.Viewbox
            {
                Stretch = System.Windows.Media.Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = printable
            }
        };
        var page = new FixedPage { Width = printableW, Height = printableH };
        page.Children.Add(host);
        page.Measure(new Size(printableW, printableH));
        page.Arrange(new Rect(0, 0, printableW, printableH));
        page.UpdateLayout();
        var content = new PageContent();
        ((IAddChild)content).AddChild(page);
        var doc = new FixedDocument
        {
            DocumentPaginator = { PageSize = new Size(printableW, printableH) }
        };
        doc.Pages.Add(content);
        dialog.PrintDocument(doc.DocumentPaginator, title);
    }

    /// <summary>Bumped on every settings/logo write so cached
    /// resolutions (the report pipeline's per-company header) can
    /// re-resolve after an Options save without a restart.</summary>
    public static int HeaderVersion { get; private set; }
    /// <summary>The stored printing switches for one company.
    /// Defaults follow the owner's evidenced Options states
    /// (defaults ruling 2026-11-24): company name + address in the
    /// header, and the previous party balance printed on invoices
    /// (the one evidenced ✓ among the balance/user switches);
    /// every other switch off.</summary>
    public sealed record PrintSettingsRec(
        bool HeaderName,
        bool HeaderAddress,
        bool HeaderPhone,
        bool HeaderMobile,
        bool HeaderEmail,
        bool HeaderWebsite,
        bool HeaderLicense,
        bool HeaderTaxNumber,
        string? HeaderText,
        bool PrintPreviousBalance,
        bool PrintCurrentBalance,
        bool PrintUserOnInvoice,
        string? DefaultPrinter)
    {
        public static PrintSettingsRec Defaults { get; } = new(
            true, true, false, false, false, false, false, false,
            null, true, false, false, null);
    }

    /// <summary>The company-profile values the header can carry,
    /// assembled from the program's company profile (CoLocalStore —
    /// the same source the print address resolution already uses).
    /// License is the profile's licence value (stored in the DB as
    /// commercial_registration by the company create/update paths,
    /// Company.cs — one value, one switch).</summary>
    public sealed record CompanyProfileRec(
        string Name,
        string? Address,
        string? Phone,
        string? Mobile,
        string? Email,
        string? Website,
        string? License,
        string? TaxNumber);

    /// <summary>A resolved print header: ordered text lines plus
    /// the optional logo image bytes.</summary>
    public sealed record PrintHeader(IReadOnlyList<string> Lines, byte[]? LogoData);

    /// <summary>The optional party-band / footer extras for one
    /// document print, resolved from the settings: previous and/or
    /// current party balance, and the posting user line.</summary>
    public sealed record PrintExtras(
        decimal? PreviousBalance, decimal? CurrentBalance, string? PostedBy,
        IReadOnlyList<string>? InstallmentLines = null);

    // ---------------------------------------------------------------
    // Settings persistence
    // ---------------------------------------------------------------

    public static PrintSettingsRec Load()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT header_name, header_address, header_phone, header_mobile,
                   header_email, header_website, header_license, header_tax_number,
                   header_text, print_previous_balance, print_current_balance,
                   print_user_on_invoice, default_printer
            FROM print_settings WHERE company_id = @company;
            """;
        Add(command, "@company", company);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return PrintSettingsRec.Defaults;
        return new PrintSettingsRec(
            Truthy(reader.GetValue(0)), Truthy(reader.GetValue(1)),
            Truthy(reader.GetValue(2)), Truthy(reader.GetValue(3)),
            Truthy(reader.GetValue(4)), Truthy(reader.GetValue(5)),
            Truthy(reader.GetValue(6)), Truthy(reader.GetValue(7)),
            Str(reader.GetValue(8)),
            Truthy(reader.GetValue(9)), Truthy(reader.GetValue(10)),
            Truthy(reader.GetValue(11)),
            Str(reader.GetValue(12)));
    }

    public static void Save(PrintSettingsRec rec, string actor)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO print_settings
                (company_id, header_name, header_address, header_phone, header_mobile,
                 header_email, header_website, header_license, header_tax_number,
                 header_text, print_previous_balance, print_current_balance,
                 print_user_on_invoice, default_printer, updated_by, updated_at)
            VALUES
                (@company, @name, @address, @phone, @mobile,
                 @email, @website, @license, @tax,
                 @text, @prev, @curr, @user, @printer, @actor, CURRENT_TIMESTAMP)
            ON CONFLICT(company_id) DO UPDATE SET
                header_name = excluded.header_name,
                header_address = excluded.header_address,
                header_phone = excluded.header_phone,
                header_mobile = excluded.header_mobile,
                header_email = excluded.header_email,
                header_website = excluded.header_website,
                header_license = excluded.header_license,
                header_tax_number = excluded.header_tax_number,
                header_text = excluded.header_text,
                print_previous_balance = excluded.print_previous_balance,
                print_current_balance = excluded.print_current_balance,
                print_user_on_invoice = excluded.print_user_on_invoice,
                default_printer = excluded.default_printer,
                updated_by = excluded.updated_by,
                updated_at = excluded.updated_at;
            """;
        Add(command, "@company", company);
        Add(command, "@name", rec.HeaderName ? 1 : 0);
        Add(command, "@address", rec.HeaderAddress ? 1 : 0);
        Add(command, "@phone", rec.HeaderPhone ? 1 : 0);
        Add(command, "@mobile", rec.HeaderMobile ? 1 : 0);
        Add(command, "@email", rec.HeaderEmail ? 1 : 0);
        Add(command, "@website", rec.HeaderWebsite ? 1 : 0);
        Add(command, "@license", rec.HeaderLicense ? 1 : 0);
        Add(command, "@tax", rec.HeaderTaxNumber ? 1 : 0);
        Add(command, "@text", string.IsNullOrWhiteSpace(rec.HeaderText) ? null : rec.HeaderText.Trim());
        Add(command, "@prev", rec.PrintPreviousBalance ? 1 : 0);
        Add(command, "@curr", rec.PrintCurrentBalance ? 1 : 0);
        Add(command, "@user", rec.PrintUserOnInvoice ? 1 : 0);
        Add(command, "@printer", string.IsNullOrWhiteSpace(rec.DefaultPrinter) ? null : rec.DefaultPrinter.Trim());
        Add(command, "@actor", actor);
        command.ExecuteNonQuery();
        HeaderVersion++;
    }

    // ---------------------------------------------------------------
    // Company logo (companies row)
    // ---------------------------------------------------------------

    public static (byte[] Data, string? MediaType)? LoadLogo()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT logo_data, logo_media_type FROM companies
            WHERE company_code = @company AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@company", company);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0))
            return null;
        var data = (byte[])reader.GetValue(0);
        return data.Length == 0 ? null : (data, Str(reader.GetValue(1)));
    }

    public static void SaveLogo(byte[] data, string? mediaType)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE companies SET logo_data = @data, logo_media_type = @media
            WHERE company_code = @company AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@data", data);
        Add(command, "@media", mediaType);
        Add(command, "@company", company);
        command.ExecuteNonQuery();
        HeaderVersion++;
    }

    public static void ClearLogo()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE companies SET logo_data = NULL, logo_media_type = NULL
            WHERE company_code = @company AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@company", company);
        command.ExecuteNonQuery();
        HeaderVersion++;
    }

    // ---------------------------------------------------------------
    // Header composition (the pure core — harness-proven)
    // ---------------------------------------------------------------

    /// <summary>Builds the ordered header lines: exactly the
    /// profile fields the settings switch on, in a fixed order
    /// (name, address, phone, mobile, email, website, licence,
    /// tax number), then the free-text header line. Pure: labels
    /// resolve through <paramref name="translate"/> with English
    /// fallbacks, so the logic is headless-testable.</summary>
    public static IReadOnlyList<string> Compose(
        CompanyProfileRec profile, PrintSettingsRec settings, Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(translate);
        string L(string key, string fallback)
        {
            var value = translate(key);
            return string.IsNullOrWhiteSpace(value) || value == key ? fallback : value;
        }
        static string? Clean(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        var lines = new List<string>();
        if (settings.HeaderName && Clean(profile.Name) is { } name)
            lines.Add(name);
        if (settings.HeaderAddress && Clean(profile.Address) is { } address)
            foreach (var part in address.Split('\n'))
                if (Clean(part) is { } line)
                    lines.Add(line);
        if (settings.HeaderPhone && Clean(profile.Phone) is { } phone)
            lines.Add($"{L("Print.Tel", "Tel")}: {phone}");
        if (settings.HeaderMobile && Clean(profile.Mobile) is { } mobile)
            lines.Add($"{L("Print.Mobile", "Mobile")}: {mobile}");
        if (settings.HeaderEmail && Clean(profile.Email) is { } email)
            lines.Add($"{L("Print.Email", "Email")}: {email}");
        if (settings.HeaderWebsite && Clean(profile.Website) is { } website)
            lines.Add($"{L("Print.Website", "Website")}: {website}");
        if (settings.HeaderLicense && Clean(profile.License) is { } license)
            lines.Add($"{L("Print.License", "Commercial register / licence")}: {license}");
        if (settings.HeaderTaxNumber && Clean(profile.TaxNumber) is { } tax)
            lines.Add($"{L("Print.TaxNo", "Tax number")}: {tax}");
        if (Clean(settings.HeaderText) is { } text)
            lines.Add(text);
        return lines;
    }

    /// <summary>Assembles the current company's profile from the
    /// local company store (the print pipeline's existing source).</summary>
    public static CompanyProfileRec? LoadProfile()
    {
        var code = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(code))
            return null;
        var companies = CoLocalStore.LoadAsync().GetAwaiter().GetResult();
        var rec = companies.FirstOrDefault(c =>
            string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
        if (rec is null)
            return null;
        var lang = AppHost.Localization.GetCurrentLanguage();
        var name = string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase) &&
                   !string.IsNullOrWhiteSpace(rec.Name)
            ? rec.Name
            : !string.IsNullOrWhiteSpace(rec.NameEn) ? rec.NameEn : rec.Name;
        var cityCountry = string.Join(", ",
            new[] { rec.City, rec.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var addressParts = new[] { rec.AddressLine1, rec.AddressLine2, cityCountry }
            .Where(s => !string.IsNullOrWhiteSpace(s));
        var address = string.Join("\n", addressParts);
        return new CompanyProfileRec(
            name,
            address.Length == 0 ? null : address,
            rec.Phone, rec.Mobile, rec.Email, rec.Website, rec.License, rec.TaxNumber);
    }

    /// <summary>Resolves the full print header (lines + logo) for
    /// the current company. Any failure is reported centrally and
    /// degrades to null — callers fall back to the historic header,
    /// so printing never breaks because settings could not load.</summary>
    public static PrintHeader? ResolveHeader()
    {
        try
        {
            var profile = LoadProfile();
            if (profile is null)
                return null;
            var settings = Load();
            var lines = Compose(profile, settings,
                key => AppHost.Localization.GetString(key));
            byte[]? logo = null;
            try { logo = LoadLogo()?.Data; }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.ResolveHeader.Logo");
            }
            return new PrintHeader(lines, logo);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.ResolveHeader");
            return null;
        }
    }

    // ---------------------------------------------------------------
    // Party balances for the printed balance lines
    // ---------------------------------------------------------------

    /// <summary>Current = the party's full party_ledger balance
    /// (base amounts, debit − credit — the Information Window's
    /// convention). Previous = the same sum EXCLUDING the rows the
    /// given document itself wrote, i.e. the balance before this
    /// document. Both from posted ledger rows only.</summary>
    public static (decimal Current, decimal Previous) PartyBalances(
        string partyKind, long partyId, string docKind, long docId)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        decimal Sum(bool excludeDoc)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COALESCE(SUM(COALESCE(base_debit, debit) - COALESCE(base_credit, credit)), 0)
                FROM party_ledger
                WHERE company_id = @company AND party_kind = @kind AND party_id = @party
                """ + (excludeDoc
                    ? " AND NOT (COALESCE(doc_kind, '') = @docKind AND COALESCE(doc_id, 0) = @docId);"
                    : ";");
            Add(command, "@company", company);
            Add(command, "@kind", partyKind);
            Add(command, "@party", partyId);
            if (excludeDoc)
            {
                Add(command, "@docKind", docKind);
                Add(command, "@docId", docId);
            }
            var value = command.ExecuteScalar();
            return value is null or DBNull ? 0m : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        return (Sum(false), Sum(true));
    }

    /// <summary>Advanced installment schedule lines for the invoice
    /// print (migration 217): mode, down-payment state and every
    /// schedule row with paid/remaining, Western digits. Empty when
    /// the invoice carries no advanced plan; old designs without
    /// extras print exactly as before.</summary>
    public static IReadOnlyList<string> InstallmentPrintLines(
        string docTable, long docId, string currencyCode)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        var deleted = DatabaseRuntime.IsPostgreSql() ? "i.is_deleted = FALSE" : "i.is_deleted = 0";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT i.down_payment, i.down_payment_covered,
                   COALESCE((SELECT SUM(c.amount - c.released_amount) FROM installment_collections c
                             WHERE c.company_id = i.company_id AND c.installment_id = i.id
                               AND c.allocation_target = 'DownPayment' AND c.status = 'Posted'), 0),
                   s.seq, s.due_date, s.amount, s.paid_amount, s.status
            FROM installments i
            JOIN installment_schedule s
              ON s.company_id = i.company_id AND s.installment_id = i.id
            WHERE i.company_id = @company AND i.mode = 'Advanced' AND {deleted}
              AND i.source_doc_table = @table AND i.source_doc_id = @doc
            ORDER BY s.seq;
            """;
        Add(command, "@company", company);
        Add(command, "@table", docTable);
        Add(command, "@doc", docId);
        var lines = new List<string>();
        using var reader = command.ExecuteReader();
        var headerWritten = false;
        while (reader.Read())
        {
            decimal Dec(int i) => reader.IsDBNull(i) ? 0m
                : Convert.ToDecimal(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
            if (!headerWritten)
            {
                headerWritten = true;
                var down = Dec(0);
                var covered = !reader.IsDBNull(1)
                    && Convert.ToBoolean(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                var coveredAmount = Dec(2);
                lines.Add(down > 0
                    ? $"Installments · Down payment: {NumFmt.FormatMoney(down)} {currencyCode} ({(covered || coveredAmount >= down ? "paid" : $"remaining {NumFmt.FormatMoney(down - coveredAmount)}")})"
                    : "Installments · No down payment");
            }
            var seq = Convert.ToInt64(reader.GetValue(3), System.Globalization.CultureInfo.InvariantCulture);
            var due = Convert.ToString(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            var amount = Dec(5);
            var paid = Dec(6);
            var status = Convert.ToString(reader.GetValue(7), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            lines.Add(
                $"{seq} · {due[..Math.Min(10, due.Length)]} · {NumFmt.FormatMoney(amount)} · "
                + $"Paid {NumFmt.FormatMoney(paid)} · Remaining {NumFmt.FormatMoney(amount - paid)} {currencyCode} · {status}");
        }
        return lines;
    }

    /// <summary>Bulk party balances (same base-amount convention
    /// as <see cref="PartyBalances"/>) keyed by (kind, ledger id),
    /// for search windows showing balance beside the party
    /// (POS layout 2026-12-17). One grouped query.</summary>
    public static Dictionary<(string Kind, long LedgerId), decimal> PartyBalanceMap()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT party_kind, party_id,
                   COALESCE(SUM(COALESCE(base_debit, debit) - COALESCE(base_credit, credit)), 0)
            FROM party_ledger
            WHERE company_id = @company
            GROUP BY party_kind, party_id;
            """;
        Add(command, "@company", company);
        var result = new Dictionary<(string, long), decimal>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var kind = reader.IsDBNull(0) ? string.Empty : Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            var id = reader.IsDBNull(1) ? 0L : Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
            result[(kind, id)] = reader.IsDBNull(2) ? 0m
                : Convert.ToDecimal(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
        }
        return result;
    }

    // ---------------------------------------------------------------
    // Print dialog application
    // ---------------------------------------------------------------

    /// <summary>Applies the stored default printer (when set and
    /// still installed) and the copy count to a print dialog.
    /// Failures are reported and leave the dialog untouched — the
    /// user can still pick a printer manually.</summary>
    public static void ApplyDialogSettings(PrintDialog dialog, int copies)
    {
        ApplyDefaultPrinter(dialog);
        try
        {
            if (copies > 1)
            {
                var ticket = dialog.PrintTicket;
                if (ticket is not null)
                {
                    ticket.CopyCount = copies;
                    dialog.PrintTicket = ticket;
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.ApplyDialogSettings.Copies");
        }
    }

    /// <summary>Applies only the stored default printer (report
    /// printing uses this without the invoice/voucher copy
    /// counts).</summary>
    public static void ApplyDefaultPrinter(PrintDialog dialog)
    {
        try
        {
            var settings = Load();
            if (!string.IsNullOrWhiteSpace(settings.DefaultPrinter))
                SelectPrinter(dialog, settings.DefaultPrinter);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.ApplyDialogSettings.Printer");
        }
    }

    /// <summary>Selects the named installed printer queue on a
    /// dialog; false (dialog untouched) when it is not installed.</summary>
    public static bool SelectPrinter(PrintDialog dialog, string? printerName)
    {
        if (string.IsNullOrWhiteSpace(printerName))
            return false;
        using var server = new LocalPrintServer();
        PrintQueue? match = null;
        foreach (var queue in server.GetPrintQueues(new[]
                 {
                     EnumeratedPrintQueueTypes.Local,
                     EnumeratedPrintQueueTypes.Connections
                 }))
        {
            if (match is null && string.Equals(queue.Name, printerName.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                match = queue;
            else
                queue.Dispose();
        }
        if (match is null)
            return false;
        dialog.PrintQueue = match;
        return true;
    }

    /// <summary>Applies a unified-designer page setup to a print
    /// dialog ticket: custom media size (sheet, thermal roll or
    /// label roll), orientation and copies. Failures are reported
    /// and leave the dialog usable.</summary>
    public static void ApplyPageSetup(PrintDialog dialog, PageSetup setup)
    {
        try
        {
            setup = (setup ?? PageSetup.Default()).Normalized();
            // The design's chosen printer wins over the program
            // default when it is still installed.
            if (!string.IsNullOrWhiteSpace(setup.PrinterName))
                SelectPrinter(dialog, setup.PrinterName);
            var ticket = dialog.PrintTicket;
            if (ticket is null)
                return;
            var size = setup.SizeDip();
            ticket.PageMediaSize = new PageMediaSize(size.Width, size.Height);
            ticket.PageOrientation = setup.Landscape && !setup.IsThermal && !setup.IsLabelRoll
                ? PageOrientation.Landscape
                : PageOrientation.Portrait;
            // Separate-job-per-copy is driven by the caller
            // looping PrintDocument; the ticket then carries 1.
            ticket.CopyCount = setup.SeparateJobPerCopy ? 1 : Math.Max(1, setup.Copies);
            ticket.Collation = setup.Collate ? Collation.Collated : Collation.Uncollated;
            dialog.PrintTicket = ticket;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.ApplyPageSetup");
        }
    }

    /// <summary>Loads the stored page setup for a print target
    /// (doc_designs row keyed by the target: vouchers/forms and
    /// POS receipt/reports). Null = no stored setup; failures are
    /// reported and degrade to the caller's historic layout.</summary>
    public static PageSetup? LoadTargetPageSetup(string targetKey)
    {
        try
        {
            var company = RequireCompany();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT d.PayloadJson FROM doc_designs d
                JOIN companies c ON c.company_id = d.CompanyID
                WHERE c.company_code = @company AND d.DocKind = @target
                  AND d.IsDeleted = 0 AND d.IsDefault = 1
                ORDER BY d.DesignID DESC
                """;
            Add(command, "@company", company);
            Add(command, "@target", targetKey);
            return PageSetup.FromJson(Str(command.ExecuteScalar()));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.LoadTargetPageSetup");
            return null;
        }
    }

    public sealed record SavedDesignChoice(
        string Name, bool IsDefault, PageSetup? Setup);

    /// <summary>Saved designs for ONE window type (Print dropdown /
    /// designer combo): the company's named doc_designs for that
    /// target only, default first. Another type's designs are
    /// never listed.</summary>
    public static IReadOnlyList<SavedDesignChoice> ListTargetDesigns(string targetKey)
    {
        try
        {
            var company = RequireCompany();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT d.DesignName, d.IsDefault, d.PayloadJson
                FROM doc_designs d
                JOIN companies c ON c.company_id = d.CompanyID
                WHERE c.company_code = @company AND d.DocKind = @target
                  AND d.IsDeleted = 0
                ORDER BY d.IsDefault DESC, d.DesignName
                """;
            Add(command, "@company", company);
            Add(command, "@target", targetKey);
            var result = new List<SavedDesignChoice>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new SavedDesignChoice(
                    Str(reader.GetValue(0)) ?? string.Empty,
                    Convert.ToInt32(reader.GetValue(1),
                        System.Globalization.CultureInfo.InvariantCulture) != 0,
                    PageSetup.FromJson(Str(reader.GetValue(2)))));
            }
            return result;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "PrintSetSvc.ListTargetDesigns");
            return Array.Empty<SavedDesignChoice>();
        }
    }

    /// <summary>Loads the stored POS receipt design (page setup +
    /// elements) for the current company. Legacy bare page-setup
    /// payloads load with default elements. Null = no stored
    /// design; failures degrade to the historic receipt.</summary>
    public static RcptDes? LoadTargetReceiptDesign(string? designName = null)
    {
        try
        {
            var company = RequireCompany();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT d.PayloadJson FROM doc_designs d
                JOIN companies c ON c.company_id = d.CompanyID
                WHERE c.company_code = @company AND d.DocKind = @target
                  AND d.IsDeleted = 0
                  AND (@name = '' OR d.DesignName = @name)
                ORDER BY CASE WHEN @name <> '' THEN 0
                              WHEN d.IsDefault = 1 THEN 0 ELSE 1 END,
                         d.DesignID DESC
                """;
            Add(command, "@company", company);
            Add(command, "@target", PrnTgts.PosReceipt.Key);
            Add(command, "@name", designName?.Trim() ?? string.Empty);
            return RcptDes.FromJson(Str(command.ExecuteScalar()));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.LoadTargetReceiptDesign");
            return null;
        }
    }

    /// <summary>The party's mobile (falling back to phone) for the
    /// receipt account/mobile lines; null when unknown.</summary>
    public static string? PartyMobile(long partyId)
    {
        try
        {
            var company = RequireCompany();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            var deleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "is_deleted = 0";
            command.CommandText = $"""
                SELECT COALESCE(NULLIF(mobile, ''), phone) FROM parties
                WHERE company_id = @company AND ledger_id = @party AND {deleted}
                """;
            Add(command, "@company", company);
            Add(command, "@party", partyId);
            return Str(command.ExecuteScalar());
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "PrintSetSvc.PartyMobile");
            return null;
        }
    }

    /// <summary>Loads and applies the stored page setup for a
    /// voucher/form print target. No stored setup = the dialog
    /// keeps its defaults.</summary>
    public static void ApplyTargetPageSetup(PrintDialog dialog, string targetKey)
    {
        var setup = LoadTargetPageSetup(targetKey);
        if (setup is not null)
            ApplyPageSetup(dialog, setup);
    }

    // ---------------------------------------------------------------
    // ADO helpers (PosTermRepo pattern)
    // ---------------------------------------------------------------

    private static string RequireCompany()
    {
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("The active company is not configured.");
        return company;
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active company database connection is not configured.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static bool Truthy(object? value) => value switch
    {
        null or DBNull => false,
        bool b => b,
        long l => l != 0,
        int i => i != 0,
        _ => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) != 0
    };

    private static string? Str(object? value) => value switch
    {
        null or DBNull => null,
        string s => string.IsNullOrWhiteSpace(s) ? null : s,
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
    };
}
