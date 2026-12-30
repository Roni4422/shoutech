using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShouTech.App.Services;

/// <summary>
/// English amount-in-words for printed vouchers (Chunk C). Currency-aware:
/// the major/minor unit names follow the ISO code (SAR Riyal/Halala,
/// USD Dollar/Cent, EUR Euro/Cent, GBP Pound/Penny, AED Dirham/Fils,
/// KWD Dinar/Fils, EGP Pound/Piaster); unknown codes fall back to the code
/// itself with "Minor" as the minor unit name. All four UI languages
/// have real wording (en/ar tafqeet/fr/tr) — no language falls back
/// to another language's legal text.
/// </summary>
public static class NumWords
{
    private static readonly string[] Ones =
    {
        "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine",
        "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen",
        "Seventeen", "Eighteen", "Nineteen"
    };

    private static readonly string[] Tens =
    {
        "", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"
    };

    private static readonly (string Major, string Minor) DefaultUnits = ("", "Minor");

    private static readonly Dictionary<string, (string Major, string Minor)> Units =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SAR"] = ("Riyal", "Halala"),
            ["USD"] = ("Dollar", "Cent"),
            ["EUR"] = ("Euro", "Cent"),
            ["GBP"] = ("Pound", "Penny"),
            ["AED"] = ("Dirham", "Fils"),
            ["KWD"] = ("Dinar", "Fils"),
            ["EGP"] = ("Pound", "Piaster"),
            ["JOD"] = ("Dinar", "Fils"),
            ["TRY"] = ("Lira", "Kurus"),
        };

    /// <summary>Currency decimal places: KWD/BHD/OMR/JOD divide
    /// into 1000 subunits (3 decimals); most others 100 (2).</summary>
    public static int CurrencyDecimals(string currencyCode)
        => currencyCode?.Trim().ToUpperInvariant() is
            "KWD" or "BHD" or "OMR" or "JOD" or "LYD" or "TND" or "IQD" ? 3 : 2;

    /// <summary>e.g. ToWords(1234.50m, "SAR") = "One Thousand Two Hundred Thirty-Four Riyals and Fifty Halalas Only".
    /// Arabic UI language gives tafqeet: فقط ... لا غير.</summary>
    public static string ToWords(decimal amount, string currencyCode, string? language = null)
    {
        var code = CoCcy.OrCompany(currencyCode); // blank = company currency (2.11);
        if (string.Equals(language, "ar", StringComparison.OrdinalIgnoreCase))
            return ArabicToWords(amount, code);
        if (string.Equals(language, "fr", StringComparison.OrdinalIgnoreCase))
            return FrenchToWords(amount, code);
        if (string.Equals(language, "tr", StringComparison.OrdinalIgnoreCase))
            return TurkishToWords(amount, code);
        var (major, minor) = Units.TryGetValue(code, out var units) ? units : (code, DefaultUnits.Item2);
        var decimals = CurrencyDecimals(code);
        var factor = decimals == 3 ? 1000m : 100m;
        var rounded = decimal.Round(Math.Abs(amount), decimals, MidpointRounding.AwayFromZero);
        var whole = (long)decimal.Truncate(rounded);
        var fraction = (int)decimal.Round((rounded - whole) * factor, 0, MidpointRounding.AwayFromZero);
        if (fraction == (int)factor) { whole += 1; fraction = 0; }

        var words = IntegerToWords(whole) + " " + Plural(major, whole);
        if (fraction > 0)
            words += " and " + IntegerToWords(fraction) + " " + Plural(minor, fraction);
        return (amount < 0 ? "Minus " : string.Empty) + words + " Only";
    }

    public static string IntegerToWords(long value)
    {
        if (value == 0) return Ones[0];
        if (value < 0) return "Minus " + IntegerToWords(-value);
        var parts = new List<string>();
        var scales = new[] { (1_000_000_000L, "Billion"), (1_000_000L, "Million"), (1_000L, "Thousand") };
        var remaining = value;
        foreach (var (scale, name) in scales)
        {
            if (remaining < scale) continue;
            parts.Add(ThreeDigits((int)(remaining / scale)) + " " + name);
            remaining %= scale;
        }
        if (remaining > 0)
            parts.Add(ThreeDigits((int)remaining));
        return string.Join(" ", parts);
    }

    private static string ThreeDigits(int value)
    {
        var parts = new List<string>();
        if (value >= 100)
        {
            parts.Add(Ones[value / 100] + " Hundred");
            value %= 100;
        }
        if (value >= 20)
        {
            var ten = Tens[value / 10];
            var rest = value % 10;
            parts.Add(rest == 0 ? ten : ten + "-" + Ones[rest]);
        }
        else if (value > 0)
        {
            parts.Add(Ones[value]);
        }
        return string.Join(" ", parts);
    }

    private static string Plural(string unit, long value)
        => value == 1 || unit is "Fils" or "Baisa" ? unit : unit + "s";

    // ---- Arabic tafqeet (تفقيط) ----
    // Rules researched 2026-12-18 (docs/TAFQEET_RESEARCH_2026-12-18.md):
    // 1/2 noun first (دينار واحد، ديناران); 3-10 opposite gender +
    // plural noun; 11-99 singular accusative; hundreds/thousands/
    // millions singular genitive; dual loses nun before noun
    // (مائتا/ألفا); فقط ... لا غير seals the amount.
    private sealed record ArUnit(string One, string Dual, string Plural,
        string Accusative, bool Feminine);
    private static readonly Dictionary<string, (ArUnit Major, ArUnit Minor)> ArUnits =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["KWD"] = (new("دينار", "ديناران", "دنانير", "دينارًا", false),
                       new("فلس", "فلسان", "فلوس", "فلسًا", false)),
            ["BHD"] = (new("دينار", "ديناران", "دنانير", "دينارًا", false),
                       new("فلس", "فلسان", "فلوس", "فلسًا", false)),
            ["JOD"] = (new("دينار", "ديناران", "دنانير", "دينارًا", false),
                       new("فلس", "فلسان", "فلوس", "فلسًا", false)),
            ["OMR"] = (new("ريال", "ريالان", "ريالات", "ريالًا", false),
                       new("بيسة", "بيستان", "بيسات", "بيسة", true)),
            ["SAR"] = (new("ريال", "ريالان", "ريالات", "ريالًا", false),
                       new("هللة", "هللتان", "هللات", "هللة", true)),
            ["QAR"] = (new("ريال", "ريالان", "ريالات", "ريالًا", false),
                       new("درهم", "درهمان", "دراهم", "درهمًا", false)),
            ["AED"] = (new("درهم", "درهمان", "دراهم", "درهمًا", false),
                       new("فلس", "فلسان", "فلوس", "فلسًا", false)),
            ["USD"] = (new("دولار", "دولاران", "دولارات", "دولارًا", false),
                       new("سنت", "سنتان", "سنتات", "سنتًا", false)),
            ["EUR"] = (new("يورو", "يوروان", "يورو", "يورو", false),
                       new("سنت", "سنتان", "سنتات", "سنتًا", false)),
            ["GBP"] = (new("جنيه", "جنيهان", "جنيهات", "جنيهًا", false),
                       new("بنس", "بنسا", "بنسات", "بنسًا", false)),
            ["EGP"] = (new("جنيه", "جنيهان", "جنيهات", "جنيهًا", false),
                       new("قرش", "قرشان", "قروش", "قرشًا", false)),
            ["TRY"] = (new("ليرة", "ليرتان", "ليرات", "ليرة", true),
                       new("قرش", "قرشان", "قروش", "قرشًا", false)),
        };

    public static string ArabicToWords(decimal amount, string currencyCode)
    {
        var code = string.IsNullOrWhiteSpace(currencyCode)
            ? CoCcy.Require() : currencyCode.Trim().ToUpperInvariant();
        var (major, minor) = ArUnits.TryGetValue(code, out var units)
            ? units
            : (new ArUnit(code, code, code, code, false),
               new ArUnit("فلس", "فلسان", "فلوس", "فلسًا", false));
        var decimals = CurrencyDecimals(code);
        var factor = decimals == 3 ? 1000m : 100m;
        var rounded = decimal.Round(Math.Abs(amount), decimals,
            MidpointRounding.AwayFromZero);
        var whole = (long)decimal.Truncate(rounded);
        var fraction = (int)decimal.Round((rounded - whole) * factor, 0,
            MidpointRounding.AwayFromZero);
        if (fraction == (int)factor) { whole += 1; fraction = 0; }
        var parts = new List<string>();
        if (whole > 0 || fraction == 0)
            parts.Add(ArPhrase(whole, major));
        if (fraction > 0)
            parts.Add(ArPhrase(fraction, minor));
        return "فقط " + (amount < 0 ? "سالب " : string.Empty)
            + string.Join(" و", parts) + " لا غير";
    }

    private static string ArPhrase(long value, ArUnit unit)
    {
        if (value == 0) return "صفر " + unit.One;
        if (value == 1) return unit.One + (unit.Feminine ? " واحدة" : " واحد");
        if (value == 2) return unit.Dual;
        var words = ArNumber(value, unit.Feminine);
        var lastTwo = value % 100;
        var noun = lastTwo is >= 3 and <= 10 ? unit.Plural
            : lastTwo is >= 11 and <= 99 ? unit.Accusative
            : unit.One;
        // Dual scale/hundred directly before the noun loses nun:
        // مائتا دينار، ألفا دينار، مليونا دينار.
        if (words.EndsWith("ان", StringComparison.Ordinal)
            && noun == unit.One && lastTwo == 0)
            words = words[..^1];
        return words + " " + noun;
    }

    private static string ArNumber(long value, bool feminine)
    {
        var parts = new List<string>();
        var scales = new[]
        {
            (1_000_000_000L, "مليار", "ملياران", "مليارات", "مليارًا"),
            (1_000_000L, "مليون", "مليونان", "ملايين", "مليونًا"),
            (1_000L, "ألف", "ألفان", "آلاف", "ألفًا")
        };
        var remaining = value;
        foreach (var (scale, one, dual, plural, accusative) in scales)
        {
            if (remaining < scale) continue;
            var group = remaining / scale;
            remaining %= scale;
            parts.Add(group switch
            {
                1 => one,
                2 => dual,
                >= 3 and <= 10 => ArUnder1000((int)group, false) + " " + plural,
                >= 11 and <= 99 => ArUnder1000((int)group, false) + " " + accusative,
                _ => ArUnder1000((int)group, false) + " " + one
            });
        }
        if (remaining > 0)
            parts.Add(ArUnder1000((int)remaining, feminine));
        return string.Join(" و", parts);
    }

    private static string ArUnder1000(int value, bool feminine)
    {
        var parts = new List<string>();
        var hundreds = new[]
        {
            "", "مائة", "مائتان", "ثلاثمائة", "أربعمائة", "خمسمائة",
            "ستمائة", "سبعمائة", "ثمانمائة", "تسعمائة"
        };
        if (value >= 100)
        {
            parts.Add(hundreds[value / 100]);
            value %= 100;
        }
        if (value > 0)
            parts.Add(ArUnder100(value, feminine));
        return string.Join(" و", parts);
    }

    private static string ArUnder100(int value, bool feminine)
    {
        string[] masc =
        {
            "", "واحد", "اثنان", "ثلاثة", "أربعة", "خمسة", "ستة",
            "سبعة", "ثمانية", "تسعة", "عشرة"
        };
        string[] fem =
        {
            "", "واحدة", "اثنتان", "ثلاث", "أربع", "خمس", "ست",
            "سبع", "ثماني", "تسع", "عشر"
        };
        // 3-10 opposite gender to the noun.
        var ones = feminine ? masc : fem;
        if (value <= 10)
            return value == 1 ? (feminine ? "واحدة" : "واحد")
                : value == 2 ? (feminine ? "اثنتان" : "اثنان")
                : ones[value];
        if (value < 20)
        {
            if (value == 11) return feminine ? "إحدى عشرة" : "أحد عشر";
            if (value == 12) return feminine ? "اثنتا عشرة" : "اثنا عشر";
            return ones[value - 10] + (feminine ? " عشرة" : " عشر");
        }
        var tens = new[]
        {
            "", "", "عشرون", "ثلاثون", "أربعون", "خمسون", "ستون",
            "سبعون", "ثمانون", "تسعون"
        };
        var rest = value % 10;
        return rest == 0
            ? tens[value / 10]
            : ArUnder100(rest, feminine) + " و" + tens[value / 10];
    }

    // ---- French amount-in-words (France rules: soixante-dix,
    // quatre-vingts, cent/vingt take an s only when multiplied and
    // not followed by another numeral; mille is invariable;
    // million/milliard are nouns taking "de" before the unit when
    // the amount ends exactly on them). ----
    private static readonly Dictionary<string, (string Major, string Minor)> FrUnits =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["EUR"] = ("euro", "centime"), ["USD"] = ("dollar", "cent"),
            ["KWD"] = ("dinar", "fils"), ["BHD"] = ("dinar", "fils"),
            ["JOD"] = ("dinar", "fils"), ["SAR"] = ("riyal", "halala"),
            ["QAR"] = ("riyal", "dirham"), ["OMR"] = ("riyal", "baisa"),
            ["AED"] = ("dirham", "fils"), ["GBP"] = ("livre", "penny"),
            ["EGP"] = ("livre", "piastre"), ["TRY"] = ("lire", "kurus"),
        };

    public static string FrenchToWords(decimal amount, string currencyCode)
    {
        var code = string.IsNullOrWhiteSpace(currencyCode)
            ? CoCcy.Require() : currencyCode.Trim().ToUpperInvariant();
        var (major, minor) = FrUnits.TryGetValue(code, out var units)
            ? units : (code, "centime");
        var (whole, fraction) = SplitAmount(amount, code);
        var words = FrPhrase(whole, major);
        if (fraction > 0)
            words += " et " + FrPhrase(fraction, minor);
        return (amount < 0 ? "moins " : string.Empty) + words + " seulement";
    }

    private static string FrPhrase(long value, string unit)
    {
        var plural = value > 1 && unit != "fils" ? unit + "s" : unit;
        var link = value >= 1_000_000 && value % 1_000_000 == 0 ? " de " : " ";
        return FrNumber(value) + link + plural;
    }

    private static string FrNumber(long value)
    {
        if (value == 0) return "zéro";
        var parts = new List<string>();
        var scales = new[]
        {
            (1_000_000_000L, "milliard"), (1_000_000L, "million")
        };
        var remaining = value;
        foreach (var (scale, name) in scales)
        {
            if (remaining < scale) continue;
            var group = remaining / scale;
            remaining %= scale;
            parts.Add(group == 1
                ? "un " + name
                : FrUnder1000((int)group, followedByNumeral: false)
                    + " " + name + "s");
        }
        if (remaining >= 1000)
        {
            var group = remaining / 1000;
            remaining %= 1000;
            parts.Add(group == 1
                ? "mille"
                : FrUnder1000((int)group, followedByNumeral: true) + " mille");
        }
        if (remaining > 0)
            parts.Add(FrUnder1000((int)remaining, followedByNumeral: false));
        return string.Join(" ", parts);
    }

    private static string FrUnder1000(int value, bool followedByNumeral)
    {
        var parts = new List<string>();
        if (value >= 100)
        {
            var hundreds = value / 100;
            var rest = value % 100;
            // "deux cents" but "deux cent un" / "deux cent mille".
            var s = hundreds > 1 && rest == 0 && !followedByNumeral
                ? "s" : string.Empty;
            parts.Add(hundreds == 1 ? "cent" : FrUnder100(hundreds, true)
                + " cent" + s);
            value = rest;
        }
        if (value > 0)
            parts.Add(FrUnder100(value, followedByNumeral));
        return string.Join(" ", parts);
    }

    private static string FrUnder100(int value, bool followedByNumeral)
    {
        string[] ones =
        {
            "", "un", "deux", "trois", "quatre", "cinq", "six", "sept",
            "huit", "neuf", "dix", "onze", "douze", "treize", "quatorze",
            "quinze", "seize", "dix-sept", "dix-huit", "dix-neuf"
        };
        if (value < 20) return ones[value];
        if (value < 70)
        {
            string[] tens =
                { "", "", "vingt", "trente", "quarante", "cinquante", "soixante" };
            var rest = value % 10;
            return rest == 0 ? tens[value / 10]
                : rest == 1 ? tens[value / 10] + " et un"
                : tens[value / 10] + "-" + ones[rest];
        }
        if (value < 80)
        {
            var rest = value - 60;
            return rest == 11 ? "soixante et onze"
                : "soixante-" + ones[rest];
        }
        var tail = value - 80;
        if (tail == 0)
            return followedByNumeral ? "quatre-vingt" : "quatre-vingts";
        return "quatre-vingt-" + ones[tail];
    }

    // ---- Turkish amount-in-words (yüz/bin without "bir";
    // "Yalnız" seals the amount like فقط/Only). ----
    private static readonly Dictionary<string, (string Major, string Minor)> TrUnits =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["TRY"] = ("lira", "kuruş"), ["EUR"] = ("avro", "sent"),
            ["USD"] = ("dolar", "sent"), ["KWD"] = ("dinar", "fils"),
            ["BHD"] = ("dinar", "fils"), ["JOD"] = ("dinar", "fils"),
            ["SAR"] = ("riyal", "halala"), ["QAR"] = ("riyal", "dirhem"),
            ["OMR"] = ("riyal", "baysa"), ["AED"] = ("dirhem", "fils"),
            ["GBP"] = ("sterlin", "peni"), ["EGP"] = ("lira", "kuruş"),
        };

    public static string TurkishToWords(decimal amount, string currencyCode)
    {
        var code = string.IsNullOrWhiteSpace(currencyCode)
            ? CoCcy.Require() : currencyCode.Trim().ToUpperInvariant();
        var (major, minor) = TrUnits.TryGetValue(code, out var units)
            ? units : (code, "kuruş");
        var (whole, fraction) = SplitAmount(amount, code);
        var words = TrNumber(whole) + " " + major;
        if (fraction > 0)
            words += " " + TrNumber(fraction) + " " + minor;
        return "Yalnız " + (amount < 0 ? "eksi " : string.Empty) + words;
    }

    private static string TrNumber(long value)
    {
        if (value == 0) return "sıfır";
        var parts = new List<string>();
        var scales = new[]
        {
            (1_000_000_000L, "milyar"), (1_000_000L, "milyon"),
            (1_000L, "bin")
        };
        var remaining = value;
        foreach (var (scale, name) in scales)
        {
            if (remaining < scale) continue;
            var group = remaining / scale;
            remaining %= scale;
            parts.Add(group == 1 && name == "bin"
                ? "bin"
                : TrUnder1000((int)group) + " " + name);
        }
        if (remaining > 0)
            parts.Add(TrUnder1000((int)remaining));
        return string.Join(" ", parts);
    }

    private static string TrUnder1000(int value)
    {
        string[] ones =
            { "", "bir", "iki", "üç", "dört", "beş", "altı", "yedi",
              "sekiz", "dokuz" };
        string[] tens =
            { "", "on", "yirmi", "otuz", "kırk", "elli", "altmış",
              "yetmiş", "seksen", "doksan" };
        var parts = new List<string>();
        if (value >= 100)
        {
            parts.Add(value / 100 == 1
                ? "yüz" : ones[value / 100] + " yüz");
            value %= 100;
        }
        if (value >= 10) parts.Add(tens[value / 10]);
        if (value % 10 > 0) parts.Add(ones[value % 10]);
        return string.Join(" ", parts);
    }

    private static (long Whole, int Fraction) SplitAmount(
        decimal amount, string code)
    {
        var decimals = CurrencyDecimals(code);
        var factor = decimals == 3 ? 1000m : 100m;
        var rounded = decimal.Round(Math.Abs(amount), decimals,
            MidpointRounding.AwayFromZero);
        var whole = (long)decimal.Truncate(rounded);
        var fraction = (int)decimal.Round((rounded - whole) * factor, 0,
            MidpointRounding.AwayFromZero);
        if (fraction == (int)factor) { whole += 1; fraction = 0; }
        return (whole, fraction);
    }

    /// <summary>Owner 2026-12-18: amount-in-words carries the
    /// debit/credit context of the party — «العميل مدين بمبلغ كذا»,
    /// «المورد دائن بمبلغ كذا», and the opposite cases (customer
    /// credit, supplier debit). partyKind: C customer, S supplier,
    /// cash/bank voucher received/paid via isDebit on the party
    /// account. Localized ar/en/fr/tr.</summary>
    public static string WithPartyContext(
        string partyKind, bool partyIsDebit,
        decimal amount, string currencyCode, string? language = null)
    {
        var words = ToWords(amount, currencyCode, language);
        var prefix = (language?.ToLowerInvariant(), partyKind, partyIsDebit) switch
        {
            ("ar", "C", true) => "العميل مدين بمبلغ ",
            ("ar", "C", false) => "العميل دائن بمبلغ ",
            ("ar", "S", true) => "المورد مدين بمبلغ ",
            ("ar", "S", false) => "المورد دائن بمبلغ ",
            ("ar", _, true) => "مدين بمبلغ ",
            ("ar", _, false) => "دائن بمبلغ ",
            ("fr", "C", true) => "Le client est débiteur de ",
            ("fr", "C", false) => "Le client est créditeur de ",
            ("fr", "S", true) => "Le fournisseur est débiteur de ",
            ("fr", "S", false) => "Le fournisseur est créditeur de ",
            ("fr", _, true) => "Débiteur de ",
            ("fr", _, false) => "Créditeur de ",
            ("tr", "C", true) => "Müşteri borçludur: ",
            ("tr", "C", false) => "Müşteri alacaklıdır: ",
            ("tr", "S", true) => "Tedarikçi borçludur: ",
            ("tr", "S", false) => "Tedarikçi alacaklıdır: ",
            ("tr", _, true) => "Borçlu: ",
            ("tr", _, false) => "Alacaklı: ",
            (_, "C", true) => "The customer is debit by ",
            (_, "C", false) => "The customer is credit by ",
            (_, "S", true) => "The supplier is debit by ",
            (_, "S", false) => "The supplier is credit by ",
            (_, _, true) => "Debit by ",
            _ => "Credit by "
        };
        return prefix + words;
    }
}
