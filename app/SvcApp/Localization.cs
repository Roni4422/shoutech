// ========================================================================
// FILE: Services/Localization.cs
// PROJECT: SHOUTECH ERP — Localization & language direction
// Merged: LangDirSv + ILocSvc/LocSvc
// Future modules can stay separate; this domain is one file.
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows.Markup;
using System.Windows;
using System.Windows.Media;
using System;

using ShouTech.Domain;
namespace ShouTech.App.Services
{
    // ---- Language direction (RTL/LTR) ----
public static class LangDirSv
    {
        private static readonly HashSet<string> RtlLanguageCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "ar", "ku", "he", "fa", "ur"
        };

        public const string DefaultLanguageCode = "en";

        public static bool IsRtl(string? languageCode)
            => RtlLanguageCodes.Contains(NormalizeLanguageCode(languageCode));

        public static string ResolveLanguageCode(
            string? liveLanguageCode,
            string? commandedLanguageCode,
            string? preferenceLanguageCode)
        {
            if (!string.IsNullOrWhiteSpace(liveLanguageCode))
                return NormalizeLanguageCode(liveLanguageCode);
            if (!string.IsNullOrWhiteSpace(commandedLanguageCode))
                return NormalizeLanguageCode(commandedLanguageCode);
            if (!string.IsNullOrWhiteSpace(preferenceLanguageCode))
                return NormalizeLanguageCode(preferenceLanguageCode);
            return DefaultLanguageCode;
        }

        public static string ResolveStartupLanguageCode(
            bool hasExplicitPreference,
            string? savedLanguageCode,
            string? configuredDefaultLanguageCode)
            => ResolveLanguageCode(
                null,
                hasExplicitPreference ? savedLanguageCode : configuredDefaultLanguageCode,
                null);

        public static FlowDirection GetFlowDirection(string? languageCode)
            => IsRtl(languageCode) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        public static TextAlignment GetFieldLabelTextAlignment()
            => TextAlignment.Right;

        public static void ApplyCulture(string languageCode)
        {
            var normalized = NormalizeLanguageCode(languageCode);
            var culture = CultureInfo.GetCultureInfo(normalized);

            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }

        public static void ApplyToWindow(Window window, string? languageCode = null)
		{
			if (window == null)
				return;

			var code = NormalizeLanguageCode(languageCode ?? App.CurrentLanguageCode);
			var isRtl = IsRtl(code);

			// Update application-wide alignment resources first.
			// These are consumed via DynamicResource by every open window
			// and by any window opened afterwards.
			UpdateApplicationAlignmentResources(isRtl);

			// Window flow direction only (Arabic => RTL). Children inherit; do not
			// force FlowDirection on every control (that breaks label/field grids).
			window.FlowDirection = GetFlowDirection(code);

			try
			{
				// Western digits (0-9) always — does not force LTR layout
				window.Language = XmlLanguage.GetLanguage("en-US");
				NumberSubstitution.SetCultureSource(window, NumberCultureSource.Override);
				NumberSubstitution.SetCultureOverride(window, CultureInfo.GetCultureInfo("en-US"));
				NumberSubstitution.SetSubstitution(window, NumberSubstitutionMethod.European);
			}
			catch (CultureNotFoundException exL80)
			{
				AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL80, "Localization.ApplyToWindow");
			}
		}

		/// <summary>
		/// Updates the alignment and margin resources consumed by the central
		/// styles (grid headers, grid cells, text boxes, labels) according to
		/// the current language direction.
		/// </summary>
		private static void UpdateApplicationAlignmentResources(bool isRtl)
		{
			var app = System.Windows.Application.Current;
			if (app == null) return;

			var alignment = isRtl ? TextAlignment.Right : TextAlignment.Left;
			var contentAlignment = isRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;

			SetAlignmentResource(app.Resources, "FieldTextAlignment", alignment);
			SetAlignmentResource(app.Resources, "FormLabelTextAlignment", GetFieldLabelTextAlignment());
			SetAlignmentResource(app.Resources, "GridHeaderTextAlignment", alignment);
			SetAlignmentResource(app.Resources, "GridCellTextAlignment", alignment);
			// Content alignment for controls that place content rather
			// than text (PasswordBox, ComboBox, check/radio captions,
			// list/grid headers): same reading-start edge, so content
			// sticks right in Arabic and left in en/fr/tr. Consumed via
			// DynamicResource, which also resolves inside popups and
			// dialogs where a Window-ancestor trigger cannot.
			SetAlignmentResource(app.Resources, "FieldContentAlignment", contentAlignment);

			SetAlignmentResource(app.Resources, "LblMargin", isRtl
				? new Thickness(5, 0, 0, 0)
				: new Thickness(0, 0, 5, 0));

			SetAlignmentResource(app.Resources, "FieldMargin", isRtl
				? new Thickness(12, 2, 0, 2)
				: new Thickness(0, 2, 12, 2));
		}

		private static void SetAlignmentResource(ResourceDictionary dictionary, string key, object value)
		{
			// The central theme dictionary carries LTR defaults for these
			// keys. Write the live value into the application dictionary
			// AND into every merged dictionary that defines the key, so a
			// DynamicResource lookup can never resolve a stale Left value
			// from the theme while the window itself is RTL (the
			// direction/alignment conflict reported 2026-12-04).
			dictionary[key] = value;
			foreach (var merged in dictionary.MergedDictionaries)
				SetAlignmentResource(merged, key, value);
		}

        public static void ApplyToAllWindows(string languageCode)
        {
            if (System.Windows.Application.Current is null)
                return;

            foreach (Window window in System.Windows.Application.Current.Windows)
                ApplyToWindow(window, languageCode);
        }

        public static string NormalizeLanguageCode(string? languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
                return DefaultLanguageCode;

            var normalized = languageCode.Trim().Replace('_', '-');
            var separator = normalized.IndexOf('-');
            if (separator >= 0)
                normalized = normalized[..separator];

            return string.IsNullOrWhiteSpace(normalized)
                ? DefaultLanguageCode
                : normalized.ToLowerInvariant();
        }
    }

    // ---- Localization service (ILocSvc / LocSvc) ----
/// <summary>
    /// </summary>
    public interface ILocSvc
    {
        /// <summary>
        /// Gets the localized value for a resource key.
        /// </summary>
        string GetString(string key);
        
        /// <summary>
        /// Gets the localized value or the supplied fallback value.
        /// </summary>
        string GetString(string key, string defaultValue);

        string GetString(string key, string languageCode, string defaultValue);
        
        /// <summary>
        /// Sets the current application language.
        /// </summary>
        void SetLanguage(string languageCode);
        
        /// <summary>
        /// Gets the current application language.
        /// </summary>
        string GetCurrentLanguage();
        
        /// <summary>
        /// Raised when the application language changes.
        /// </summary>
        event EventHandler? LanguageChanged;
        
        /// <summary>
        /// Gets the list of available language codes.
        /// </summary>
        List<string> GetAvailableLanguages();
        
        /// <summary>
        /// Loads localization resources for compatibility with existing callers.
        /// </summary>
        void LoadResources();
    }

    /// <summary>
    /// Loads and resolves localized resources from language JSON files.
    /// </summary>
    public class LocSvc : ILocSvc
    {
        private Dictionary<string, string> _resources = new();
        private readonly Dictionary<string, Dictionary<string, string>> _languageResources = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _labelToKey = new(StringComparer.Ordinal);
        private string _currentLanguage = "en";
        private readonly string _resourcesPath;
        private readonly List<string> _availableLanguages = new() { "ar", "en", "fr", "tr" };

        // Lazy-load state (docs/STARTUP_PERF_STUDY.md L3): the
        // constructor used to parse all four catalogs for the label
        // index plus the active resources — ~190ms per instance, and
        // startup constructs two instances. Both loads now happen on
        // first use; results are identical, only their timing moves.
        private readonly object _loadGate = new();
        private bool _resourcesLoaded;
        private bool _labelIndexBuilt;

        public event EventHandler? LanguageChanged;

        public LocSvc()
        {
            _resourcesPath = ResolveResourcesPath();
        }

        private void EnsureResourcesLoaded()
        {
            if (_resourcesLoaded)
                return;
            LoadResources();
        }

        private void EnsureLabelIndex()
        {
            if (_labelIndexBuilt)
                return;

            lock (_loadGate)
            {
                if (_labelIndexBuilt)
                    return;
                BuildLabelIndex();
                _labelIndexBuilt = true;
            }
        }

        public bool TryResolveKeyFromLabel(string? label, out string key)
        {
            key = string.Empty;
            if (string.IsNullOrWhiteSpace(label))
                return false;

            EnsureLabelIndex();

            var trimmed = label.Trim();
            if (_labelToKey.TryGetValue(trimmed, out key!))
                return true;

            var stripped = StripLeadingEmoji(trimmed);
            if (!string.IsNullOrWhiteSpace(stripped) && _labelToKey.TryGetValue(stripped.Trim(), out key!))
                return true;

            foreach (var prefix in ReportLabelPrefixes)
            {
                if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                var withoutPrefix = trimmed[prefix.Length..].Trim();
                if (_labelToKey.TryGetValue(withoutPrefix, out key!))
                    return true;
            }

            return false;
        }

        private static readonly string[] ReportLabelPrefixes = { "Report ", "Reports " };

        private static string ResolveResourcesPath()
        {
            var basePath = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(basePath, "Resources", "Lang"),
                Path.GetFullPath(Path.Combine(basePath, "..", "..", "..", "Resources", "Lang")),
                Path.GetFullPath(Path.Combine(basePath, "..", "..", "Resources", "Lang"))
            };

            foreach (var path in candidates)
            {
                if (Directory.Exists(path))
                    return path;
            }

            var fallback = candidates[0];
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        private void BuildLabelIndex()
        {
            _labelToKey.Clear();
            foreach (var filePath in Directory.EnumerateFiles(_resourcesPath, "*.json"))
            {
                try
                {
                    var data = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(filePath));
                    if (data == null)
                        continue;

                    var flat = new Dictionary<string, string>();
                    FlattenToDictionary(data, string.Empty, flat);
                    foreach (var pair in flat)
                    {
                        if (!string.IsNullOrWhiteSpace(pair.Value) && !_labelToKey.ContainsKey(pair.Value))
                            _labelToKey[pair.Value] = pair.Key;
                    }
                }
                catch (JsonException exL259)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL259, "Localization.BuildLabelIndex");
                    // A malformed optional language file must not prevent startup.
                }
            }
        }

        private static string StripLeadingEmoji(string value)
        {
            var i = 0;
            while (i < value.Length && !char.IsLetter(value[i]) && !char.IsDigit(value[i]))
                i++;

            return i < value.Length ? value[i..].Trim() : value.Trim();
        }

        private static void FlattenToDictionary(Dictionary<string, object> dict, string prefix, Dictionary<string, string> target)
        {
            foreach (var kvp in dict)
            {
                var key = string.IsNullOrEmpty(prefix) ? kvp.Key : $"{prefix}.{kvp.Key}";

                if (kvp.Value is JsonElement jsonElement)
                {
                    if (jsonElement.ValueKind == JsonValueKind.Object)
                    {
                        var nested = JsonSerializer.Deserialize<Dictionary<string, object>>(jsonElement.GetRawText());
                        if (nested != null)
                            FlattenToDictionary(nested, key, target);
                    }
                    else if (jsonElement.ValueKind == JsonValueKind.String)
                    {
                        target[key] = jsonElement.GetString() ?? key;
                    }
                }
                else if (kvp.Value is string str)
                {
                    target[key] = str;
                }
                else if (kvp.Value is Dictionary<string, object> nestedDict)
                {
                    FlattenToDictionary(nestedDict, key, target);
                }
            }
        }

        public string GetString(string key)
        {
            EnsureResourcesLoaded();
            return _resources.TryGetValue(key, out var value) ? value : key;
        }

        public string GetString(string key, string defaultValue)
        {
            EnsureResourcesLoaded();
            return _resources.TryGetValue(key, out var value) ? value : defaultValue;
        }

        public string GetString(string key, string languageCode, string defaultValue)
        {
            var language = string.IsNullOrWhiteSpace(languageCode) ? _currentLanguage : languageCode.Trim().ToLowerInvariant();
            if (language.Length > 2)
                language = language[..2];

            if (!_languageResources.TryGetValue(language, out var resources))
            {
                resources = LoadLanguageResources(language);
                _languageResources[language] = resources;
            }

            if (resources.TryGetValue(key, out var value))
                return value;

            // Per-key fallback: a key missing from the selected language
            // resolves to the canonical English catalog before the caller default.
            if (!string.Equals(language, LangDirSv.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase)
                && GetEnglishResources().TryGetValue(key, out var englishValue))
                return englishValue;

            return defaultValue;
        }

        private Dictionary<string, string> GetEnglishResources()
        {
            if (!_languageResources.TryGetValue(LangDirSv.DefaultLanguageCode, out var english))
            {
                english = LoadLanguageResources(LangDirSv.DefaultLanguageCode);
                _languageResources[LangDirSv.DefaultLanguageCode] = english;
            }

            return english;
        }

        private Dictionary<string, string> LoadLanguageResources(string languageCode)
        {
            var resources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fileName = languageCode switch
                {
                    "ar" => "Ar.json",
                    "en" => "En.json",
                    "fr" => "Fr.json",
                    "tr" => "Tr.json",
                    _ => $"{char.ToUpper(languageCode[0], CultureInfo.InvariantCulture)}{languageCode[1..]}.json"
                };
                var filePath = Path.Combine(_resourcesPath, fileName);
                if (!File.Exists(filePath))
                    return resources;

                var data = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(filePath));
                if (data != null)
                    FlattenToDictionary(data, string.Empty, resources);
            }
            catch (Exception exL371)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL371, "Localization.LoadLanguageResources");
                // A missing optional language resource falls back to the English source text.
            }
            return resources;
        }

        public void SetLanguage(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
                return;

            var normalized = languageCode.Trim().ToLowerInvariant();
            if (normalized.Length > 2)
                normalized = normalized[..2];

            if (!_availableLanguages.Contains(normalized))
                return;

            if (normalized == _currentLanguage)
            {
                LanguageChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            _currentLanguage = normalized;
            LoadResources();
            
            try
            {
                var culture = new System.Globalization.CultureInfo(languageCode);
                Thread.CurrentThread.CurrentCulture = culture;
                Thread.CurrentThread.CurrentUICulture = culture;
                System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
            }
            catch (Exception exL407)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL407, "Localization.SetLanguage");
                // Keep current culture if the requested code is invalid.
            }

            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        public string GetCurrentLanguage() => _currentLanguage;

        public List<string> GetAvailableLanguages() => _availableLanguages;

        public void LoadResources()
        {
            lock (_loadGate)
            {
                LoadLanguage(_currentLanguage);
                _resourcesLoaded = true;
            }
        }

        private void LoadLanguage(string languageCode)
        {
            try
            {
                // English is the base layer: the active resource set starts as a
                // copy of the canonical English catalog, then the selected
                // language overlays its translations key by key. A key that is
                // missing (or not yet translated) in ar/fr/tr therefore resolves
                // to English instead of surfacing as a raw key.
                EnsureLanguageFile(LangDirSv.DefaultLanguageCode);
                var merged = new Dictionary<string, string>(GetEnglishResources(), StringComparer.OrdinalIgnoreCase);

                if (!string.Equals(languageCode, LangDirSv.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
                {
                    EnsureLanguageFile(languageCode);
                    foreach (var pair in LoadLanguageResources(languageCode))
                        merged[pair.Key] = pair.Value;
                }

                _resources = merged;
            }
            catch (Exception exL445)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL445, "Localization.LoadLanguage");
                // Keep previously loaded resources if reload fails.
            }
        }

        private void EnsureLanguageFile(string languageCode)
        {
            var fileName = languageCode switch
            {
                "ar" => "Ar.json",
                "en" => "En.json",
                "fr" => "Fr.json",
                "tr" => "Tr.json",
                _ => $"{char.ToUpper(languageCode[0], CultureInfo.InvariantCulture)}{languageCode.Substring(1)}.json"
            };

            var filePath = Path.Combine(_resourcesPath, fileName);
            if (!File.Exists(filePath))
                CreateDefaultLanguageFile(filePath, languageCode);
        }

        private static void CreateDefaultLanguageFile(string filePath, string languageCode)
        {
            try
            {
                var defaultContent = languageCode switch
                {
                    // English is the canonical source language: a missing Arabic
                    // catalog is seeded with the English content, never with
                    // embedded Arabic text (Arabic lives only in Ar.json).
                    "ar" => @"{
  ""Application"": {
    ""Title"": ""ShouTech ERP"",
    ""Subtitle"": ""Integrated Enterprise Management Platform"",
    ""Version"": ""Version"",
    ""Ready"": ""Ready""
  },
  ""Menu"": {
    ""File"": ""File"",
    ""Inventory"": ""Inventory"",
    ""Accounts"": ""Accounts"",
    ""Reports"": ""Reports"",
    ""Tools"": ""Tools"",
    ""Help"": ""Help"",
    ""Exit"": ""Exit""
  },
  ""Dashboard"": {
    ""Title"": ""Dashboard"",
    ""Welcome"": ""Welcome""
  },
  ""Status"": {
    ""Ready"": ""Ready"",
    ""Connected"": ""Connected""
  },
  ""Buttons"": {
    ""Save"": ""Save"",
    ""Cancel"": ""Cancel"",
    ""Delete"": ""Delete"",
    ""Edit"": ""Edit"",
    ""Add"": ""Add"",
    ""Search"": ""Search""
  }
}",
                    "en" => @"{
  ""Application"": {
    ""Title"": ""ShouTech ERP"",
    ""Subtitle"": ""Integrated Enterprise Management Platform"",
    ""Version"": ""Version"",
    ""Ready"": ""Ready""
  },
  ""Menu"": {
    ""File"": ""File"",
    ""Inventory"": ""Inventory"",
    ""Accounts"": ""Accounts"",
    ""Reports"": ""Reports"",
    ""Tools"": ""Tools"",
    ""Help"": ""Help"",
    ""Exit"": ""Exit""
  },
  ""Dashboard"": {
    ""Title"": ""Dashboard"",
    ""Welcome"": ""Welcome""
  },
  ""Status"": {
    ""Ready"": ""Ready"",
    ""Connected"": ""Connected""
  },
  ""Buttons"": {
    ""Save"": ""Save"",
    ""Cancel"": ""Cancel"",
    ""Delete"": ""Delete"",
    ""Edit"": ""Edit"",
    ""Add"": ""Add"",
    ""Search"": ""Search""
  }
}",
                    "fr" => @"{
  ""Application"": {
    ""Title"": ""ShouTech ERP"",
    ""Subtitle"": ""Plateforme de Gestion d'Entreprise Intégrée"",
    ""Version"": ""Version"",
    ""Ready"": ""Prêt""
  },
  ""Menu"": {
    ""File"": ""Fichier"",
    ""Inventory"": ""Inventaire"",
    ""Accounts"": ""Comptes"",
    ""Reports"": ""Rapports"",
    ""Tools"": ""Outils"",
    ""Help"": ""Aide"",
    ""Exit"": ""Quitter""
  },
  ""Dashboard"": {
    ""Title"": ""Tableau de Bord"",
    ""Welcome"": ""Bienvenue""
  },
  ""Status"": {
    ""Ready"": ""Prêt"",
    ""Connected"": ""Connecté""
  },
  ""Buttons"": {
    ""Save"": ""Enregistrer"",
    ""Cancel"": ""Annuler"",
    ""Delete"": ""Supprimer"",
    ""Edit"": ""Modifier"",
    ""Add"": ""Ajouter"",
    ""Search"": ""Rechercher""
  }
}",
                    "tr" => @"{
  ""Application"": {
    ""Title"": ""ShouTech ERP"",
    ""Subtitle"": ""Entegre Kurumsal Yönetim Platformu"",
    ""Version"": ""Sürüm"",
    ""Ready"": ""Hazır""
  },
  ""Menu"": {
    ""File"": ""Dosya"",
    ""Inventory"": ""Envanter"",
    ""Accounts"": ""Hesaplar"",
    ""Reports"": ""Raporlar"",
    ""Tools"": ""Araçlar"",
    ""Help"": ""Yardım"",
    ""Exit"": ""Çıkış""
  },
  ""Dashboard"": {
    ""Title"": ""Yönetici Paneli"",
    ""Welcome"": ""Hoş Geldiniz""
  },
  ""Status"": {
    ""Ready"": ""Hazır"",
    ""Connected"": ""Bağlı""
  },
  ""Buttons"": {
    ""Save"": ""Kaydet"",
    ""Cancel"": ""İptal"",
    ""Delete"": ""Sil"",
    ""Edit"": ""Düzenle"",
    ""Add"": ""Ekle"",
    ""Search"": ""Ara""
  }
}",
                    _ => @"{
  ""Application"": {
    ""Title"": ""ShouTech ERP""
  },
  ""Menu"": {
    ""File"": ""File"",
    ""Exit"": ""Exit""
  }
}"
                };
                
                File.WriteAllText(filePath, defaultContent);
            }
            catch (Exception exL621)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL621, "Localization.CreateDefaultLanguageFile");
                // Non-fatal: caller will retry with empty resources.
            }
        }

    }
}
