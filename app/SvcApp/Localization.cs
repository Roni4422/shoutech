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
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows;
using System.Windows.Media;
using System;

using ShouTech.App.Views;
using ShouTech.App.Configuration;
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

        public static FlowDirection GetFlowDirection(string? languageCode)
            => IsRtl(languageCode) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        // The logical end edge of a paired label is always the field-facing edge.
        // WPF mirrors this alignment together with the containing RTL grid.
        public static TextAlignment GetFieldLabelTextAlignment()
            => TextAlignment.Right;

        /// <summary>
        /// Resolves the one active language used by localization, window direction,
        /// and alignment. Live catalog state wins; the application command and
        /// persisted preference are bootstrap fallbacks only.
        /// </summary>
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

        /// <summary>
        /// Resolves first-run language. An explicit user choice wins;
        /// otherwise the application configuration supplies the default.
        /// </summary>
        public static string ResolveStartupLanguageCode(
            bool hasExplicitPreference,
            string? savedLanguageCode,
            string? configuredDefaultLanguageCode)
            => ResolveLanguageCode(
                null,
                hasExplicitPreference ? savedLanguageCode : configuredDefaultLanguageCode,
                null);

        public static string GetEffectiveLanguageCode()
        {
            string? live = null;
            try
            {
                if (System.Windows.Application.Current is App)
                    live = AppHost.Localization.GetCurrentLanguage();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.GetEffectiveLanguageCode");
            }

            string? preference = null;
            if (string.IsNullOrWhiteSpace(live) && string.IsNullOrWhiteSpace(App.CurrentLanguageCode))
            {
                try { preference = UsrPref.Load().Lang; }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.GetEffectiveLanguageCode.Preference");
                }
            }

            return ResolveLanguageCode(live, App.CurrentLanguageCode, preference);
        }

        /// <summary>
        /// Owner rule: every number in the program uses Western
        /// digits 1234567890, never Arabic-Indic digits. The UI
        /// language, month/day names and RTL/LTR direction stay
        /// localized; only digit shaping is pinned, so code that
        /// formats through CurrentCulture (fields, grids, reports,
        /// exports, clock) can never embed Arabic-Indic digits.
        /// </summary>
        public static CultureInfo CreateCulture(string? languageCode)
        {
            var normalized = NormalizeLanguageCode(languageCode);
            var culture = (CultureInfo)CultureInfo.GetCultureInfo(normalized).Clone();
            culture.NumberFormat.NativeDigits =
                new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
            culture.NumberFormat.DigitSubstitution = DigitShapes.None;
            return culture;
        }

        /// <summary>Converts any Arabic-Indic digits already stored
        /// in a code/label to Western digits for display. Stored
        /// values are never rewritten by this display helper.</summary>
        public static string WesternDigits(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return value ?? string.Empty;
            var chars = value.ToCharArray();
            var changed = false;
            for (var i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= '\u0660' && chars[i] <= '\u0669')
                {
                    chars[i] = (char)('0' + chars[i] - '\u0660');
                    changed = true;
                }
                else if (chars[i] >= '\u06F0' && chars[i] <= '\u06F9')
                {
                    chars[i] = (char)('0' + chars[i] - '\u06F0');
                    changed = true;
                }
            }
            return changed ? new string(chars) : value;
        }

        public static void ApplyCulture(string languageCode)
        {
            var culture = CreateCulture(languageCode);

            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }

        public static void ApplyToWindow(Window window, string? languageCode = null, bool updateApplicationResources = true)
		{
			if (window == null)
				return;

			var code = NormalizeLanguageCode(languageCode ?? GetEffectiveLanguageCode());
			var isRtl = IsRtl(code);

			// Update application-wide alignment resources first.
			// These are consumed via DynamicResource by every open window
			// and by any window opened afterwards.
			UpdateApplicationAlignmentResources(isRtl);

			// Window flow direction only (Arabic => RTL). Children inherit; do not
			// force FlowDirection on every control (that breaks label/field grids).
			window.FlowDirection = GetFlowDirection(code);
			ApplyNativeCaptionDirection(window, isRtl);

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

			// General text, grid cells and headers use reading-start alignment.
			// Paired form labels use the logical end edge so they stay adjacent
			// to their fields when the whole form is mirrored for RTL.
			const TextAlignment alignment = TextAlignment.Left;
			var fieldLabelAlignment = LangDirSv.GetFieldLabelTextAlignment();
			const HorizontalAlignment contentAlignment = HorizontalAlignment.Left;

			SetAlignmentResource(app.Resources, "AppFlowDirection",
				isRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight);
			SetAlignmentResource(app.Resources, "FieldTextAlignment", alignment);
			SetAlignmentResource(app.Resources, "FormLabelTextAlignment", fieldLabelAlignment);
			SetAlignmentResource(app.Resources, "GridHeaderTextAlignment", alignment);
			SetAlignmentResource(app.Resources, "GridCellTextAlignment", alignment);
			SetAlignmentResource(app.Resources, "FieldContentAlignment", contentAlignment);

			SetAlignmentResource(app.Resources, "LblMargin", new Thickness(0, 0, 2, 2));
			SetAlignmentResource(app.Resources, "FieldMargin", new Thickness(0, 0, 2, 2));
		}

		private static void SetAlignmentResource(ResourceDictionary dictionary, string key, object value)
		{
			// The central theme dictionary carries LTR defaults for these
			// keys. Write the live value into the application dictionary
			// AND into every merged dictionary that defines the key, so a
			// DynamicResource lookup can never resolve a stale value
			// from the theme while the window itself is RTL.
			dictionary[key] = value;
			foreach (var merged in dictionary.MergedDictionaries)
				SetAlignmentResource(merged, key, value);
		}

        public static readonly DependencyProperty PreserveLtrProperty =
            DependencyProperty.RegisterAttached(
                "PreserveLtr",
                typeof(bool),
                typeof(LangDirSv),
                new PropertyMetadata(false));

        public static bool GetPreserveLtr(DependencyObject obj) =>
            (bool)obj.GetValue(PreserveLtrProperty);

        public static void SetPreserveLtr(DependencyObject obj, bool value) =>
            obj.SetValue(PreserveLtrProperty, value);

        public sealed class RtlSenseReport
        {
            public required string WindowType { get; init; }
            public required string LanguageCode { get; init; }
            public required FlowDirection TargetFlowDirection { get; init; }
            public required FlowDirection WindowFlowDirection { get; init; }
            public int FlippedSubtreeCount { get; init; }
            public int AlignedPopupCount { get; init; }
            public int ExemptedLtrCount { get; init; }
            public string NativeExStyleHex { get; init; } = "0x0";
            public bool NativeLayoutRtlActive { get; init; }
            public bool NativeRightOrRtlReading { get; init; }
            // Owner correction 2026-12-08: caption buttons sit
            // opposite the language direction, so the native layout
            // flag is the inverse of the content direction.
            public bool Compliant => WindowFlowDirection == TargetFlowDirection &&
                NativeLayoutRtlActive != (TargetFlowDirection == FlowDirection.RightToLeft);
        }

        private const int GwlExStyle = -20;
        private const long WsExRight = 0x00001000L;
        private const long WsExRtlReading = 0x00002000L;
        private const long WsExLayoutRtl = 0x00400000L;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int value);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
            int x, int y, int cx, int cy, uint flags);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpFrameChanged = 0x0020;

        /// <summary>
        /// Owner rule (corrected 2026-12-08): the native Windows
        /// caption buttons sit opposite the language direction and
        /// the window name/title on the opposite side from the
        /// buttons. Arabic (RTL) therefore clears WS_EX_LAYOUTRTL so
        /// Windows draws buttons-right/title-left; en/fr/tr (LTR) set
        /// it so Windows draws buttons-left/title-right. The buttons
        /// and title themselves are drawn by
        /// Windows only — nothing here paints chrome. No-op until the
        /// window handle exists (Win11Chrome re-applies at
        /// SourceInitialized); re-applied on every language switch
        /// through ApplyToWindow/ApplyToAllWindows.
        /// </summary>
        public static void ApplyNativeCaptionDirection(Window window, bool isRtl)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return;
                var current = GetWindowExStyleSafe(window);
                var updated = isRtl
                    ? current & ~WsExLayoutRtl
                    : current | WsExLayoutRtl;
                if (updated == current)
                    return;
                if (Environment.Is64BitProcess)
                    _ = SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(updated));
                else
                    _ = SetWindowLong32(hwnd, GwlExStyle, (int)updated);
                _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                    "LangDirSv.ApplyNativeCaptionDirection");
            }
        }

        private static long GetWindowExStyleSafe(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return 0;

                return Environment.Is64BitProcess
                    ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64()
                    : GetWindowLong32(hwnd, GwlExStyle);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.GetWindowExStyleSafe");
                return 0;
            }
        }

        public static void ApplyToAllWindows(string languageCode)
        {
            var app = System.Windows.Application.Current;
            if (app is null)
                return;

            // Shared alignment resources are application-wide: update once,
            // not once for every open window. Each window then receives only
            // its inherited root FlowDirection and native caption direction.
            UpdateApplicationAlignmentResources(IsRtl(languageCode));
            foreach (Window window in app.Windows)
                ApplyToWindow(window, languageCode, updateApplicationResources: false);
        }

        public static RtlSenseReport SenseAndFlipWindow(Window window, string? reason = null)
        {
            ArgumentNullException.ThrowIfNull(window);

            var code = GetEffectiveLanguageCode();
            var targetFlow = GetFlowDirection(code);
            var windowType = window.GetType().Name;

            if (window.FlowDirection != targetFlow)
                ApplyToWindow(window, code);
            else
                UpdateApplicationAlignmentResources(IsRtl(code));

            var flipped = 0;
            var popupsAligned = 0;
            var exempted = 0;

            try
            {
                var isCalcWindow = string.Equals(windowType, "CalcW", StringComparison.Ordinal);
                var visited = new HashSet<DependencyObject>();
                var pending = new Stack<(DependencyObject Node, bool InsideExemptSubtree)>();
                pending.Push((window, isCalcWindow));

                while (pending.Count > 0)
                {
                    var (current, parentExempt) = pending.Pop();
                    if (!visited.Add(current))
                        continue;

                    var isSelfExempt = parentExempt || IsRtlSenseExempt(current);
                    if (isSelfExempt)
                    {
                        if (!ReferenceEquals(current, window))
                            exempted++;
                    }
                    else if (current is FrameworkElement element && !ReferenceEquals(element, window))
                    {
                        var flowSource = DependencyPropertyHelper.GetValueSource(
                            element, FrameworkElement.FlowDirectionProperty);
                        if (flowSource.BaseValueSource == BaseValueSource.Local &&
                            element.FlowDirection != targetFlow)
                        {
                            element.ClearValue(FrameworkElement.FlowDirectionProperty);
                            flipped++;
                        }

                        if (element.ContextMenu is { } menu && menu.FlowDirection != targetFlow)
                        {
                            menu.FlowDirection = targetFlow;
                            popupsAligned++;
                        }

                        if (element.ToolTip is ToolTip tip && tip.FlowDirection != targetFlow)
                        {
                            tip.FlowDirection = targetFlow;
                            popupsAligned++;
                        }
                    }

                    foreach (var child in EnumerateSenseChildren(current))
                        pending.Push((child, isSelfExempt));
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.SenseAndFlipWindow");
            }

            var exStyle = GetWindowExStyleSafe(window);
            var report = new RtlSenseReport
            {
                WindowType = windowType,
                LanguageCode = code,
                TargetFlowDirection = targetFlow,
                WindowFlowDirection = window.FlowDirection,
                FlippedSubtreeCount = flipped,
                AlignedPopupCount = popupsAligned,
                ExemptedLtrCount = exempted,
                NativeExStyleHex = $"0x{exStyle:X}",
                NativeLayoutRtlActive = (exStyle & WsExLayoutRtl) != 0,
                NativeRightOrRtlReading = (exStyle & (WsExRight | WsExRtlReading)) != 0
            };

            try
            {
                AppHost.Logging?.LogLifecycle(
                    "RTL-SENSE",
                    $"Reason={reason ?? "Unspecified"}; Window={report.WindowType}; " +
                    $"Lang={report.LanguageCode}; Target={report.TargetFlowDirection}; " +
                    $"Actual={report.WindowFlowDirection}; Flipped={report.FlippedSubtreeCount}; " +
                    $"Popups={report.AlignedPopupCount}; Exempt={report.ExemptedLtrCount}; " +
                    $"ExStyle={report.NativeExStyleHex}; NativeRtl={report.NativeRightOrRtlReading}; " +
                    $"LayoutRtl={report.NativeLayoutRtlActive}; Compliant={report.Compliant}");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.SenseAndFlipWindow.Log");
            }

            return report;
        }

        public static void SenseAndFlipAllOpenWindows(string? reason = null)
        {
            if (System.Windows.Application.Current is null)
                return;

            foreach (Window window in System.Windows.Application.Current.Windows)
            {
                try
                {
                    SenseAndFlipWindow(window, reason);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "LangDirSv.SenseAndFlipAllOpenWindows");
                }
            }
        }

        public static RtlSenseReport VerifyWindowRtlCompliance(Window window) =>
            SenseAndFlipWindow(window, "VerifyCompliance");

        private static bool IsRtlSenseExempt(DependencyObject node)
        {
            if (FlowAlign.GetLtrContent(node) || GetPreserveLtr(node))
                return true;

            if (node is FrameworkElement fe)
            {
                if (fe.Name is "RecycleBinLayer" or "RecycleBinCornerButton" or "CalcDisplay")
                    return true;

                if (fe is DataGridColumnHeader || fe is DataGridCell)
                {
                    var alignment = fe.GetValue(TextBlock.TextAlignmentProperty);
                    if (alignment is TextAlignment.Right && FlowAlign.GetLtrContent(fe))
                        return true;
                }
            }

            return false;
        }

        private static IEnumerable<DependencyObject> EnumerateSenseChildren(DependencyObject current)
        {
            var seen = new HashSet<DependencyObject>();
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var count = VisualTreeHelper.GetChildrenCount(current);
                for (var i = count - 1; i >= 0; i--)
                {
                    var child = VisualTreeHelper.GetChild(current, i);
                    if (seen.Add(child))
                        yield return child;
                }
            }

            foreach (var child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dep && seen.Add(dep))
                    yield return dep;
            }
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

            // Customer installations carry the catalogs encrypted in
            // the resource pack; never create folders in the program
            // directory (it is read-only for standard users).
            return candidates[0];
        }

        private void BuildLabelIndex()
        {
            _labelToKey.Clear();
            // Packed catalogs (customer install) or loose files (dev).
            var catalogs = ProtPack.IsPresent
                ? ProtPack.List("Resources/Lang", ".json")
                    .Select(p => ProtPack.ReadText(p))
                    .Where(t => t != null).Cast<string>()
                : Directory.Exists(_resourcesPath)
                    ? Directory.EnumerateFiles(_resourcesPath, "*.json").Select(File.ReadAllText)
                    : Enumerable.Empty<string>();
            foreach (var catalogJson in catalogs)
            {
                try
                {
                    var flat = new Dictionary<string, string>();
                    FlattenJson(catalogJson, flat);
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

        // Single parse, recursive JsonElement walk. The former form
        // deserialized Dictionary<string,object> and then re-serialized
        // + re-parsed every nested object (GetRawText), so a catalog
        // was parsed once per nesting level on the startup path.
        private static void FlattenJson(string json, Dictionary<string, string> target)
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                FlattenElement(document.RootElement, string.Empty, target);
        }

        private static void FlattenElement(
            JsonElement element, string prefix, Dictionary<string, string> target)
        {
            foreach (var property in element.EnumerateObject())
            {
                var key = string.IsNullOrEmpty(prefix)
                    ? property.Name
                    : $"{prefix}.{property.Name}";
                if (property.Value.ValueKind == JsonValueKind.Object)
                    FlattenElement(property.Value, key, target);
                else if (property.Value.ValueKind == JsonValueKind.String)
                    target[key] = property.Value.GetString() ?? key;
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
                var catalogJson = ProtPack.ReadText($"Resources/Lang/{fileName}", filePath);
                if (catalogJson == null)
                    return resources;

                FlattenJson(catalogJson, resources);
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

            // Re-selecting the active language must be a no-op.
            // Raising LanguageChanged here re-ran every subscriber's
            // full-window relocalize/re-layout passes for zero
            // change (live freeze report 2026-12-31).
            if (normalized == _currentLanguage && _resourcesLoaded)
                return;

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            _currentLanguage = normalized;
            LoadResources();
            
            try
            {
                var culture = LangDirSv.CreateCulture(normalized);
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
            try
            {
                AppHost.Logging?.LogLifecycle(
                    "LANG-SWITCH",
                    $"Lang={normalized}; Keys={_resources.Count}; " +
                    $"ElapsedMs={stopwatch.ElapsedMilliseconds}");
            }
            catch (Exception exLog)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exLog, "Localization.SetLanguage.Log");
            }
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
                    // Cache the parsed overlay like English: switching
                    // back and forth must not re-read/re-parse the
                    // catalog file on the UI thread every time. A
                    // missing catalog caches empty and every key
                    // falls back to English above — never a hang.
                    if (!_languageResources.TryGetValue(languageCode, out var overlay))
                    {
                        overlay = LoadLanguageResources(languageCode);
                        _languageResources[languageCode] = overlay;
                    }
                    foreach (var pair in overlay)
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

            // Packed catalog (customer install): nothing to seed and
            // the program folder must not gain plaintext files.
            if (ProtPack.Contains($"Resources/Lang/{fileName}"))
                return;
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
