using System.Data.Common;
using System.Globalization;

namespace ShouTech.Infrastructure;

/// <summary>
/// THE company-currency source (Man 2026-12-30, Ultimate 2.11).
///
/// The currency chosen when the company was created
/// (companies.currency_code of the OPEN company) is the default in
/// every window, document, voucher, POS, report, print and
/// amount-in-words. Blank currency anywhere means "the company
/// currency" and is resolved HERE, at the boundary \u2014 never a
/// hardcoded SAR/SYP, never a user preference, company option or app
/// config overriding the company. A missing company currency is a
/// declared fail-closed error, not a silent currency. Foreign
/// currency stays an explicit document/party choice.
///
/// Research/comparison: docs/ULTIMATE_S1_RESEARCH.md (Dynamics LCY,
/// Odoo main currency, ERPNext company base currency).
/// </summary>
public static class CoCur
{
    /// <summary>Upper-cased code, or empty when blank (= company).</summary>
    public static string Normalize(string? code)
        => string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim().ToUpperInvariant();

    /// <summary>Explicit code wins; blank resolves to the company
    /// currency; both blank is fail-closed.</summary>
    public static string OrCompany(string? code, string? companyCode)
    {
        var explicitCode = Normalize(code);
        if (explicitCode.Length > 0) return explicitCode;
        var company = Normalize(companyCode);
        if (company.Length > 0) return company;
        throw Missing();
    }

    public static InvalidOperationException Missing() => new(
        "The open company has no currency (companies.currency_code is blank). " +
        "Set the company currency; no default currency is assumed.");

    /// <summary>Company currency by company code or Guid text; null
    /// when the row/column/value is absent (hand-built fixtures).</summary>
    public static string? Resolve(
        DbConnection connection, DbTransaction? transaction, string provider, string? companyKey)
    {
        if (string.IsNullOrWhiteSpace(companyKey)) return null;
        var byCode = FxRates.ResolveBaseCurrencyByCode(
            connection, transaction, provider, companyKey.Trim());
        if (byCode is not null) return byCode;
        return Guid.TryParse(companyKey.Trim(), out var guid)
            ? FxRates.ResolveBaseCurrency(connection, transaction, provider, guid)
            : null;
    }

    /// <summary>Resolve or fail closed with the declared error.</summary>
    public static string Require(
        DbConnection connection, DbTransaction? transaction, string provider, string? companyKey)
        => Resolve(connection, transaction, provider, companyKey) ?? throw Missing();

    /// <summary>Blank code resolved against the company row on this
    /// connection; explicit code returned normalized.</summary>
    public static string ResolveOrCompany(
        DbConnection connection, DbTransaction? transaction, string provider,
        string? companyKey, string? code)
        => OrCompany(code, Normalize(code).Length > 0
            ? null
            : Resolve(connection, transaction, provider, companyKey));

    /// <summary>Catalog defaults (name, symbol, fraction) so a known
    /// currency never opens or rolls over with empty fields. This is
    /// a catalog, not a default: it only describes a chosen code.</summary>
    public static (string NameEn, string NameAr, string Symbol, string Fraction) Catalog(string code)
        => Normalize(code) switch
        {
            "KWD" => ("Kuwaiti Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0643\u0648\u064a\u062a\u064a", "\u062f.\u0643", "\u0641\u0644\u0633"),
            "SAR" => ("Saudi Riyal", "\u0631\u064a\u0627\u0644 \u0633\u0639\u0648\u062f\u064a", "\u0631.\u0633", "\u0647\u0644\u0644\u0629"),
            "AED" => ("UAE Dirham", "\u062f\u0631\u0647\u0645 \u0625\u0645\u0627\u0631\u0627\u062a\u064a", "\u062f.\u0625", "\u0641\u0644\u0633"),
            "QAR" => ("Qatari Riyal", "\u0631\u064a\u0627\u0644 \u0642\u0637\u0631\u064a", "\u0631.\u0642", "\u062f\u0631\u0647\u0645"),
            "BHD" => ("Bahraini Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0628\u062d\u0631\u064a\u0646\u064a", "\u062f.\u0628", "\u0641\u0644\u0633"),
            "OMR" => ("Omani Rial", "\u0631\u064a\u0627\u0644 \u0639\u0645\u0627\u0646\u064a", "\u0631.\u0639", "\u0628\u064a\u0633\u0629"),
            "JOD" => ("Jordanian Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0623\u0631\u062f\u0646\u064a", "\u062f.\u0623", "\u0641\u0644\u0633"),
            "EGP" => ("Egyptian Pound", "\u062c\u0646\u064a\u0647 \u0645\u0635\u0631\u064a", "\u062c.\u0645", "\u0642\u0631\u0634"),
            "SYP" => ("Syrian Pound", "\u0644\u064a\u0631\u0629 \u0633\u0648\u0631\u064a\u0629", "\u0644.\u0633", "\u0642\u0631\u0634"),
            "IQD" => ("Iraqi Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0639\u0631\u0627\u0642\u064a", "\u062f.\u0639", "\u0641\u0644\u0633"),
            "LBP" => ("Lebanese Pound", "\u0644\u064a\u0631\u0629 \u0644\u0628\u0646\u0627\u0646\u064a\u0629", "\u0644.\u0644", "\u0642\u0631\u0634"),
            "USD" => ("US Dollar", "\u062f\u0648\u0644\u0627\u0631 \u0623\u0645\u0631\u064a\u0643\u064a", "$", "\u0633\u0646\u062a"),
            "EUR" => ("Euro", "\u064a\u0648\u0631\u0648", "\u20ac", "\u0633\u0646\u062a"),
            "GBP" => ("Pound Sterling", "\u062c\u0646\u064a\u0647 \u0625\u0633\u062a\u0631\u0644\u064a\u0646\u064a", "\u00a3", "\u0628\u0646\u0633"),
            "TRY" => ("Turkish Lira", "\u0644\u064a\u0631\u0629 \u062a\u0631\u0643\u064a\u0629", "\u20ba", "\u0642\u0631\u0634"),
            var other => (other, string.Empty, other, string.Empty)
        };

    /// <summary>
    /// Guarantees the company currency DEFINITION travels complete:
    /// a currencies row (code, names, symbol, fraction, active) and a
    /// currency_rates row at rate 1 on/before the given date. Used by
    /// rollover so the new database opens with its currency defined,
    /// never reseeded with another currency. Existing user-edited
    /// symbol/fraction are kept; only blanks are filled from catalog.
    /// No-op when the tables do not exist (hand-built fixtures).
    /// </summary>
    public static void EnsureDefinition(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, string currencyCode, string userId, DateOnly rateDate)
    {
        var code = Normalize(currencyCode);
        if (code.Length == 0) throw Missing();
        if (!PartyLedger.TableExists(connection, transaction, provider, "currencies"))
            return;
        var catalog = Catalog(code);
        string? existingId = null;
        string? symbol = null, fraction = null;
        using (var find = GlPosting.CreateCommand(connection, transaction,
            "SELECT id, symbol, fraction_name FROM currencies " +
            "WHERE company_id = @company AND UPPER(code) = @code"))
        {
            GlPosting.Add(find, "@company", companyCode);
            GlPosting.Add(find, "@code", code);
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                existingId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                symbol = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                fraction = reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture);
            }
        }
        if (existingId is null)
        {
            using var insert = GlPosting.CreateCommand(connection, transaction,
                "INSERT INTO currencies (id, company_id, code, name_en, name_ar, symbol, fraction_name, is_active, created_by) " +
                "VALUES (@id, @company, @code, @nameEn, @nameAr, @symbol, @fraction, @active, @user)");
            GlPosting.Add(insert, "@id", Guid.NewGuid().ToString("D"));
            GlPosting.Add(insert, "@company", companyCode);
            GlPosting.Add(insert, "@code", code);
            GlPosting.Add(insert, "@nameEn", catalog.NameEn);
            GlPosting.Add(insert, "@nameAr", catalog.NameAr);
            GlPosting.Add(insert, "@symbol", catalog.Symbol);
            GlPosting.Add(insert, "@fraction", catalog.Fraction);
            GlPosting.Add(insert, "@active", provider.Contains("postgres", StringComparison.OrdinalIgnoreCase) ? true : 1);
            GlPosting.Add(insert, "@user", userId);
            insert.ExecuteNonQuery();
        }
        else if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(fraction))
        {
            using var update = GlPosting.CreateCommand(connection, transaction,
                "UPDATE currencies SET symbol = @symbol, fraction_name = @fraction WHERE id = @id");
            GlPosting.Add(update, "@symbol", string.IsNullOrWhiteSpace(symbol) ? catalog.Symbol : symbol);
            GlPosting.Add(update, "@fraction", string.IsNullOrWhiteSpace(fraction) ? catalog.Fraction : fraction);
            GlPosting.Add(update, "@id", existingId);
            update.ExecuteNonQuery();
        }

        if (!PartyLedger.TableExists(connection, transaction, provider, "currency_rates"))
            return;
        // The base currency's own rate is 1 by definition; pin a row
        // at the opening date so equivalence resolution never hunts.
        using var delete = GlPosting.CreateCommand(connection, transaction,
            "DELETE FROM currency_rates WHERE company_id = @company AND UPPER(currency_code) = @code AND CAST(rate_date AS TEXT) = @date");
        GlPosting.Add(delete, "@company", companyCode);
        GlPosting.Add(delete, "@code", code);
        GlPosting.Add(delete, "@date", rateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        delete.ExecuteNonQuery();
        using var rate = GlPosting.CreateCommand(connection, transaction,
            "INSERT INTO currency_rates (id, company_id, currency_code, rate_date, rate, created_by) " +
            "VALUES (@id, @company, @code, @date, 1, @user)");
        GlPosting.Add(rate, "@id", Guid.NewGuid().ToString("D"));
        GlPosting.Add(rate, "@company", companyCode);
        GlPosting.Add(rate, "@code", code);
        GlPosting.Add(rate, "@date", rateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        GlPosting.Add(rate, "@user", userId);
        rate.ExecuteNonQuery();
    }
}
