// ========================================================================
// FILE: Reporting/ReportDesignerVM.cs
// PROJECT: SHOUTECH ERP — Excel-like report designer ViewModel
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System;
using CommunityToolkit.Mvvm.Input;

using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Reporting
{
    public sealed class ReportRow : Dictionary<string, object?>, IRowValueProvider
    {
        public new bool TryGetValue(string columnKey, out object? value)
			=> base.TryGetValue(columnKey, out value);
    }

    public sealed class EditableColumn : INotifyPropertyChanged
    {
        private readonly ReportColumnDef _def;
        private string _formulaError = string.Empty;

        public ReportColumnDef Def => _def;

        public EditableColumn(ReportColumnDef def) => _def = def;

        public string FieldKey => _def.FieldKey;

        public string Caption
        {
            get => _def.CaptionAR;
            set
            {
                _def.CaptionAR = value;
                // Export files are English-only (owner rule): an
                // Arabic caption must never overwrite CaptionEN,
                // or the Excel/CSV header leaves in Arabic.
                if (!string.IsNullOrWhiteSpace(value) &&
                    !value.Any(c => c is >= '\u0600' and <= '\u06FF'))
                    _def.CaptionEN = value;
                OnChanged();
            }
        }

        /// <summary>Totals aggregate edited in the designer panel
        /// (empty = none). Without this the totals row could never
        /// be switched on from the UI.</summary>
        public string AggregateFunc
        {
            get => _def.AggregateFunc ?? string.Empty;
            set { _def.AggregateFunc = string.IsNullOrWhiteSpace(value) ? null : value; OnChanged(); }
        }

        public string DataFormatName
        {
            get => _def.DataFormat.ToString();
            set
            {
                if (Enum.TryParse<ReportDataFormat>(value, out var format))
                    _def.DataFormat = format;
                OnChanged();
            }
        }

        /// <summary>Conditional formatting: negative values in red.</summary>
        public bool NegativeInRed
        {
            get => _def.NegativeInRed;
            set { _def.NegativeInRed = value; OnChanged(); }
        }

        public bool IsVisible
        {
            get => _def.IsVisible;
            set { _def.IsVisible = value; OnChanged(); }
        }

        public double Width
        {
            get => _def.ColumnWidth;
            set
            {
                _def.ColumnWidth = Math.Clamp(value, 30, 2000);
                OnChanged();
            }
        }

        public ReportColumnType ColumnType
        {
            get => _def.ColumnType;
            set { _def.ColumnType = value; OnChanged(); OnChanged(nameof(IsFormula)); }
        }

        public bool IsFormula => _def.ColumnType == ReportColumnType.Formula;

        public string FormulaText
        {
            get => _def.FormulaText ?? string.Empty;
            set
            {
                _def.FormulaText = value;
                FormulaError = string.IsNullOrWhiteSpace(value)
                    ? string.Empty
                    : CompiledFormula.TryCompile(value, out var err) ? string.Empty : err!;
                OnChanged();
            }
        }

        public string FormulaError
        {
            get => _formulaError;
            private set { _formulaError = value; OnChanged(); OnChanged(nameof(HasFormulaError)); }
        }

        public bool HasFormulaError => !string.IsNullOrEmpty(_formulaError);

        private string _totalsFormulaError = string.Empty;

        /// <summary>Cell-level formula for this column's totals /
        /// subtotal cell (B2): an expression over the column
        /// aggregates, validated as it is typed.</summary>
        public string TotalsFormula
        {
            get => _def.TotalsFormula ?? string.Empty;
            set
            {
                _def.TotalsFormula = value;
                TotalsFormulaError = string.IsNullOrWhiteSpace(value)
                    ? string.Empty
                    : CompiledFormula.TryCompile(value, out var err) ? string.Empty : err!;
                OnChanged();
            }
        }

        public string TotalsFormulaError
        {
            get => _totalsFormulaError;
            private set { _totalsFormulaError = value; OnChanged(); OnChanged(nameof(HasTotalsFormulaError)); }
        }

        public bool HasTotalsFormulaError => !string.IsNullOrEmpty(_totalsFormulaError);

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// </summary>
    public sealed class ReportDesignerVM : INotifyPropertyChanged
    {
        private readonly Guid _companyId;
        private readonly int _userId;
        private ReportDefinition _definition;
        private bool _isEditMode;
        private string _statusMessage = string.Empty;
        private bool _isBusy;

        public ReportDesignerVM(ReportDefinition definition, Guid companyId, int userId)
        {
            _definition = definition ?? throw new ArgumentNullException(nameof(definition));
            _companyId = companyId;
            _userId = userId;

            ToggleEditModeCommand = new RelayCommand(ToggleEditMode);
            AddFormulaColumnCommand = new RelayCommand(AddFormulaColumn);
            AddDataColumnCommand = new RelayCommand<string>(AddDataColumn);
            RemoveColumnCommand = new RelayCommand<EditableColumn>(RemoveColumn);
            MoveColumnUpCommand = new RelayCommand<EditableColumn>(c => MoveColumn(c, -1));
            MoveColumnDownCommand = new RelayCommand<EditableColumn>(c => MoveColumn(c, +1));
            SaveCommand = new AsyncRelayCommand(SaveAsync);
            SaveAsCommand = new AsyncRelayCommand<string>(SaveAsAsync);

            RebuildEditableColumns();
        }


        public ReportDefinition Definition => _definition;
        public ObservableCollection<ReportRow> Rows { get; } = new();
        public ObservableCollection<EditableColumn> EditableColumns { get; } = new();

        public bool IsEditMode
        {
            get => _isEditMode;
            private set { _isEditMode = value; OnChanged(); }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set { _isBusy = value; OnChanged(); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set { _statusMessage = value; OnChanged(); }
        }

        private static string Fmt(string key, string fallback, params object?[] args)
            => string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Loc.Get(key, fallback), args);

        public string ReportName
        {
            get => _definition.ReportName;
            set { _definition.ReportName = value; OnChanged(); }
        }

        public bool IsOwner => _definition.OwnerUserID == _userId && !_definition.IsSystem;


        public ICommand ToggleEditModeCommand { get; }
        public ICommand AddFormulaColumnCommand { get; }
        public ICommand AddDataColumnCommand { get; }

        /// <summary>Source fields present in the loaded rows but not
        /// yet designed as columns — the designer's add-field list,
        /// so a removed data column can be brought back.</summary>
        public IReadOnlyList<string> AvailableFields =>
            Rows.SelectMany(r => r.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(k => !_definition.Columns.Any(c =>
                    string.Equals(c.FieldKey, k, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();

        private void AddDataColumn(string? fieldKey)
        {
            if (string.IsNullOrWhiteSpace(fieldKey) ||
                _definition.Columns.Any(c => string.Equals(
                    c.FieldKey, fieldKey, StringComparison.OrdinalIgnoreCase)))
                return;
            _definition.Columns.Add(new ReportColumnDef
            {
                FieldKey = fieldKey,
                CaptionAR = fieldKey,
                CaptionEN = fieldKey,
                ColumnType = ReportColumnType.Data,
                DataFormat = ReportDataFormat.Text,
                ColumnWidth = 140,
                IsVisible = true,
                DisplayOrder = _definition.Columns.Count
            });
            RebuildEditableColumns();
            GridRebuildRequested?.Invoke(this, EventArgs.Empty);
        }
        public ICommand RemoveColumnCommand { get; }
        public ICommand MoveColumnUpCommand { get; }
        public ICommand MoveColumnDownCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand SaveAsCommand { get; }

        public event EventHandler? GridRebuildRequested;

        // ═══════════════════════════════════════════════════════════════
        // Data loading & formula computation
        // ═══════════════════════════════════════════════════════════════

        public void SetData(IEnumerable<Dictionary<string, object?>> rawRows)
        {
            Rows.Clear();

            foreach (var raw in rawRows)
            {
                var row = new ReportRow();
                foreach (var kv in raw)
                    row[kv.Key] = kv.Value;
                Rows.Add(row);
            }

            ComputeFormulaColumns();
        }

        public void ComputeFormulaColumns()
        {
            var formulaCols = _definition.Columns
                .Where(c => c.ColumnType == ReportColumnType.Formula
                            && !string.IsNullOrWhiteSpace(c.FormulaText))
                .ToList();

            if (formulaCols.Count == 0)
                return;

            var compiled = new List<(string Key, CompiledFormula Formula)>();
            foreach (var col in formulaCols)
            {
                try
                {
                    compiled.Add((col.FieldKey, col.GetCompiled()!));
                }
                catch (FormulaException ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ReportDesignerVM.ComputeFormulaColumns");
                    StatusMessage = Fmt("CustomReports.FormulaError", "Error in the formula of column '{0}': {1}", col.CaptionAR, ex.Message);
                }
            }

            // Display-order passes so a calculated column can feed a
            // later calculated column (Al-Ameen calculated fields do
            // this); repeat until stable, bounded by the column count
            // so a reference cycle terminates with empty cells.
            var ordered = compiled
                .OrderBy(c => _definition.Columns
                    .First(col => col.FieldKey == c.Key).DisplayOrder)
                .ToList();
            for (var pass = 0; pass < ordered.Count; pass++)
            {
                var changed = false;
                foreach (var row in Rows)
                {
                    foreach (var (key, formula) in ordered)
                    {
                        var value = formula.Evaluate(row);
                        if (!Equals(row.TryGetValue(key, out var old) ? old : null, value))
                            changed = true;
                        row[key] = value;
                    }
                }
                if (!changed)
                    break;
            }
        }

        /// <summary>
        /// Computes the totals line for a row scope (the whole result
        /// set for the grand total, one group for a subtotal): first
        /// the plain aggregates (AggregateFunc per column), then the
        /// cell-level TotalsFormulas in display order — each formula
        /// reads the aggregates (and earlier formula results) by
        /// field key through the formula engine.
        /// </summary>
        public Dictionary<string, object?> ComputeTotals(IEnumerable<ReportRow> scope)
        {
            var rows = scope as IReadOnlyCollection<ReportRow> ?? scope.ToList();
            var totals = new ReportRow();

            foreach (var col in _definition.Columns)
            {
                if (string.IsNullOrWhiteSpace(col.AggregateFunc))
                    continue;

                var values = new List<decimal>();
                foreach (var row in rows)
                {
                    if (row.TryGetValue(col.FieldKey, out var raw) && TryToDecimal(raw, out var d))
                        values.Add(d);
                }

                totals[col.FieldKey] = col.AggregateFunc.Trim().ToUpperInvariant() switch
                {
                    "SUM" => values.Sum(),
                    "AVG" => values.Count > 0 ? values.Average() : null,
                    "MIN" => values.Count > 0 ? values.Min() : null,
                    "MAX" => values.Count > 0 ? values.Max() : null,
                    "COUNT" => (decimal)values.Count,
                    _ => null
                };
            }

            foreach (var col in _definition.Columns.OrderBy(c => c.DisplayOrder))
            {
                if (string.IsNullOrWhiteSpace(col.TotalsFormula))
                    continue;

                try
                {
                    var compiled = CompiledFormula.Compile(col.TotalsFormula);
                    totals[col.FieldKey] = compiled.Evaluate(totals);
                }
                catch (FormulaException ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ReportDesignerVM.ComputeTotals");
                    StatusMessage = Fmt("CustomReports.TotalsFormulaError", "Error in the totals formula of column '{0}': {1}", col.CaptionAR, ex.Message);
                }
            }

            return totals;
        }

        private static bool TryToDecimal(object? raw, out decimal value)
        {
            value = 0m;
            switch (raw)
            {
                case null or DBNull: return false;
                case decimal d: value = d; return true;
                case double db: value = (decimal)db; return true;
                case float f: value = (decimal)f; return true;
                case int i: value = i; return true;
                case long l: value = l; return true;
                case short s: value = s; return true;
                case byte b: value = b; return true;
                case string str when decimal.TryParse(str, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed):
                    value = parsed; return true;
                default: return false;
            }
        }

        public void CommitColumnWidth(string fieldKey, double newWidth)
        {
            var col = _definition.Columns.FirstOrDefault(
                c => string.Equals(c.FieldKey, fieldKey, StringComparison.OrdinalIgnoreCase));
            if (col is not null)
                col.ColumnWidth = Math.Clamp(newWidth, 30, 2000);
        }

        // ═══════════════════════════════════════════════════════════════
        // Edit mode actions
        // ═══════════════════════════════════════════════════════════════

        private void ToggleEditMode()
        {
            IsEditMode = !IsEditMode;
            if (!IsEditMode)
            {
                RenumberColumns();
                ComputeFormulaColumns();
                GridRebuildRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        private void AddFormulaColumn()
        {
            var index = 1;
            string key;
            do { key = $"CALC_{index++}"; }
            while (_definition.Columns.Any(c => c.FieldKey == key));

            var col = new ReportColumnDef
            {
                FieldKey = key,
                CaptionAR = $"{Loc.Get("CustomReports.CalculatedColumn", "Calculated column")} {index - 1}",
                CaptionEN = $"{Loc.Get("CustomReports.CalculatedColumn", "Calculated column")} {index - 1}",
                ColumnType = ReportColumnType.Formula,
                FormulaText = string.Empty,
                DataFormat = ReportDataFormat.Money,
                ColumnWidth = 120,
                IsVisible = true,
                DisplayOrder = _definition.Columns.Count
            };

            _definition.Columns.Add(col);
            RebuildEditableColumns();
        }

        private void RemoveColumn(EditableColumn? editable)
        {
            if (editable is null || editable.Def.IsLocked)
                return;

            _definition.Columns.Remove(editable.Def);
            RenumberColumns();
            RebuildEditableColumns();
        }

        private void MoveColumn(EditableColumn? editable, int delta)
        {
            if (editable is null)
                return;

            var ordered = _definition.Columns.OrderBy(c => c.DisplayOrder).ToList();
            var idx = ordered.IndexOf(editable.Def);
            var target = idx + delta;
            if (idx < 0 || target < 0 || target >= ordered.Count)
                return;

            (ordered[idx].DisplayOrder, ordered[target].DisplayOrder) =
                (ordered[target].DisplayOrder, ordered[idx].DisplayOrder);

            RebuildEditableColumns();
            GridRebuildRequested?.Invoke(this, EventArgs.Empty);
        }

        private void RenumberColumns()
        {
            var order = 0;
            foreach (var col in _definition.Columns.OrderBy(c => c.DisplayOrder))
                col.DisplayOrder = order++;
        }

        private void RebuildEditableColumns()
        {
            EditableColumns.Clear();
            foreach (var col in _definition.Columns.OrderBy(c => c.DisplayOrder))
                EditableColumns.Add(new EditableColumn(col));
        }

        // ═══════════════════════════════════════════════════════════════
        // Persistence
        // ═══════════════════════════════════════════════════════════════

        private async Task SaveAsync()
        {
            if (!IsOwner)
            {
                StatusMessage = Loc.Get("CustomReports.CannotEdit", "You cannot edit this report - use 'Save As'.");
                return;
            }

            if (ValidateDesign() is { } saveError)
            {
                StatusMessage = saveError;
                return;
            }

            IsBusy = true;
            try
            {
                _definition.ReportDefID = await ReportRepo.SaveReportAsync(
                    _definition, _companyId, _userId);
                StatusMessage = Loc.Get("CustomReports.Saved", "Report definition saved.");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ReportDesignerVM.SaveAsync");
                StatusMessage = Fmt("CustomReports.SaveFailed", "Save failed: {0}", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SaveAsAsync(string? newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                StatusMessage = Loc.Get("CustomReports.EnterName", "Enter a name for the new report.");
                return;
            }

            if (ValidateDesign() is { } saveAsError)
            {
                StatusMessage = saveAsError;
                return;
            }

            IsBusy = true;
            try
            {
                var clone = _definition.CloneForSaveAs(newName.Trim(), _userId);
                clone.ReportDefID = await ReportRepo.SaveReportAsync(clone, _companyId, _userId);

                _definition = clone;
                OnChanged(nameof(Definition));
                OnChanged(nameof(ReportName));
                OnChanged(nameof(IsOwner));
                StatusMessage = Fmt("CustomReports.SavedAs", "The report was saved as '{0}'.", newName.Trim());
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ReportDesignerVM.SaveAsAsync");
                StatusMessage = Fmt("CustomReports.SaveFailed", "Save failed: {0}", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>Design-time validation shared by the designer
        /// surface and the hosting window's save path: duplicate keys,
        /// empty/invalid formulas, unknown or self field references.</summary>
        public string? ValidateDesign()
        {
            var keys = new HashSet<string>(
                _definition.Columns.Select(c => c.FieldKey),
                StringComparer.OrdinalIgnoreCase);
            foreach (var col in _definition.Columns)
            {
                foreach (var formula in new[] { col.FormulaText, col.TotalsFormula })
                {
                    if (string.IsNullOrWhiteSpace(formula))
                        continue;
                    foreach (var field in CompiledFormula.ReferencedFields(formula))
                    {
                        if (string.Equals(field, col.FieldKey, StringComparison.OrdinalIgnoreCase))
                            return Fmt("CustomReports.FormulaSelfReference",
                                "Column '{0}' references itself.", col.CaptionAR);
                        if (!keys.Contains(field))
                            return Fmt("CustomReports.FormulaUnknownField",
                                "Formula references unknown field '{0}'.", field);
                    }
                }
            }
            // Reference cycles (A reads B, B reads A) pass the
            // unknown/self checks but can never settle; refuse
            // them at design time instead of rendering empties.
            var cycle = ReportDesignValidator.FindCycle(_definition);
            if (cycle is not null)
                return Fmt("CustomReports.FormulaCycle",
                    "Formula columns reference each other in a cycle: {0}.", cycle);
            return ValidateBeforeSave() ? null : StatusMessage;
        }

        private bool ValidateBeforeSave()
        {
            var duplicate = _definition.Columns
                .GroupBy(c => c.FieldKey, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
            {
                StatusMessage = Fmt("CustomReports.DuplicateColumn", "Duplicate column key: {0}.", duplicate.Key);
                return false;
            }

            foreach (var col in _definition.Columns.Where(
                         c => c.ColumnType == ReportColumnType.Formula))
            {
                if (string.IsNullOrWhiteSpace(col.FormulaText))
                {
                    StatusMessage = Fmt("CustomReports.EmptyFormula", "Column '{0}' has an empty formula.", col.CaptionAR);
                    return false;
                }
                if (!CompiledFormula.TryCompile(col.FormulaText, out var err))
                {
                    StatusMessage = Fmt("CustomReports.FormulaInvalid", "The formula of column '{0}' is invalid: {1}", col.CaptionAR, err);
                    return false;
                }
            }

            foreach (var col in _definition.Columns.Where(
                         c => !string.IsNullOrWhiteSpace(c.TotalsFormula)))
            {
                if (!CompiledFormula.TryCompile(col.TotalsFormula!, out var err))
                {
                    StatusMessage = Fmt("CustomReports.TotalsFormulaInvalid", "The totals formula of column '{0}' is invalid: {1}", col.CaptionAR, err);
                    return false;
                }
            }

            return true;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Headless design validation + run-time application shared by
    /// the designer surface, the hosting window and ReportRepo's
    /// save path, so an invalid design is refused identically
    /// however it arrives (UI, import, schedule).
    /// </summary>
    public static class ReportDesignValidator
    {
        /// <summary>First formula reference cycle as "A -> B -> A",
        /// or null. Considers formula and totals formulas.</summary>
        public static string? FindCycle(ReportDefinition def)
        {
            var edges = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in def.Columns)
            {
                var refs = new List<string>();
                foreach (var formula in new[] { col.FormulaText, col.TotalsFormula })
                {
                    if (string.IsNullOrWhiteSpace(formula))
                        continue;
                    try { refs.AddRange(CompiledFormula.ReferencedFields(formula)); }
                    catch (FormulaException) { /* compile validation reports it; cycle scan only */ }
                }
                edges[col.FieldKey] = refs
                    .Where(r => !string.Equals(r, col.FieldKey, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var stack = new List<string>();
            foreach (var key in edges.Keys)
            {
                var cycle = Visit(key);
                if (cycle is not null)
                    return cycle;
            }
            return null;

            string? Visit(string key)
            {
                if (!edges.TryGetValue(key, out var next))
                    return null;
                if (state.TryGetValue(key, out var mark))
                    return mark == 1
                        ? string.Join(" -> ", stack.SkipWhile(k =>
                            !string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                            .Concat(new[] { key }))
                        : null;
                state[key] = 1;
                stack.Add(key);
                foreach (var n in next)
                {
                    var cycle = Visit(n);
                    if (cycle is not null)
                        return cycle;
                }
                stack.RemoveAt(stack.Count - 1);
                state[key] = 2;
                return null;
            }
        }

        /// <summary>English validation error for the persistence
        /// layer, or null when the design may be saved.</summary>
        public static string? Validate(ReportDefinition def)
        {
            if (def.Columns.Count == 0)
                return "A report must contain at least one column.";
            var duplicate = def.Columns
                .GroupBy(c => c.FieldKey, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
                return $"Duplicate column key: {duplicate.Key}.";
            var keys = new HashSet<string>(
                def.Columns.Select(c => c.FieldKey), StringComparer.OrdinalIgnoreCase);
            foreach (var col in def.Columns)
            {
                if (col.ColumnType == ReportColumnType.Formula &&
                    !CompiledFormula.TryCompile(col.FormulaText ?? string.Empty, out var err))
                    return $"Invalid formula in column '{col.CaptionAR}': {err}";
                if (!string.IsNullOrWhiteSpace(col.TotalsFormula) &&
                    !CompiledFormula.TryCompile(col.TotalsFormula, out var terr))
                    return $"Invalid totals formula in column '{col.CaptionAR}': {terr}";
                foreach (var formula in new[] { col.FormulaText, col.TotalsFormula })
                {
                    if (string.IsNullOrWhiteSpace(formula))
                        continue;
                    foreach (var field in CompiledFormula.ReferencedFields(formula))
                    {
                        if (string.Equals(field, col.FieldKey, StringComparison.OrdinalIgnoreCase))
                            return $"Column '{col.CaptionAR}' references itself.";
                        if (!keys.Contains(field))
                            return $"Formula references unknown field '{field}'.";
                    }
                }
            }
            var cycle = FindCycle(def);
            return cycle is null ? null
                : $"Formula columns reference each other in a cycle: {cycle}.";
        }
    }

    /// <summary>
    /// Applies a design's stored filters and groupings to loaded
    /// rows. Groupings/filters were persisted for years but never
    /// applied at run time; this is the single application path
    /// for the designer run, print/export and scheduled reports.
    /// </summary>
    public static class ReportRunApply
    {
        public static List<ReportRow> Apply(
            ReportDefinition def, IEnumerable<ReportRow> rows)
        {
            var result = rows.ToList();
            foreach (var filter in def.Filters)
            {
                if (string.IsNullOrWhiteSpace(filter.FilterKey) ||
                    string.IsNullOrWhiteSpace(filter.ValueFrom))
                    continue;
                result = result.Where(r => Matches(r, filter)).ToList();
            }
            // Grouping fields are the sort keys (level order), so
            // groups are contiguous for subtotals and printing.
            foreach (var grouping in def.Groupings
                         .OrderByDescending(g => g.GroupLevel))
            {
                var key = grouping.FieldKey;
                result = string.Equals(grouping.SortDirection, "DESC",
                        StringComparison.OrdinalIgnoreCase)
                    ? result.OrderByDescending(r => Cell(r, key), CellComparer.Instance).ToList()
                    : result.OrderBy(r => Cell(r, key), CellComparer.Instance).ToList();
            }
            return result;
        }

        private static object? Cell(ReportRow row, string key)
            => row.TryGetValue(key, out var v) ? v : null;

        private sealed class CellComparer : IComparer<object?>
        {
            public static readonly CellComparer Instance = new();
            public int Compare(object? x, object? y) => CompareCells(x, y);
        }

        internal static int CompareCells(object? x, object? y)
        {
            if (x is null or DBNull) return y is null or DBNull ? 0 : -1;
            if (y is null or DBNull) return 1;
            if (TryDecimal(x, out var dx) && TryDecimal(y, out var dy))
                return dx.CompareTo(dy);
            if (x is DateTime tx && y is DateTime ty)
                return tx.CompareTo(ty);
            return string.Compare(
                Convert.ToString(x, System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(y, System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryDecimal(object? raw, out decimal value)
        {
            value = 0m;
            switch (raw)
            {
                case decimal d: value = d; return true;
                case double db when double.IsFinite(db): value = (decimal)db; return true;
                case float f when float.IsFinite(f): value = (decimal)f; return true;
                case int i: value = i; return true;
                case long l: value = l; return true;
                case short sh: value = sh; return true;
                case byte b: value = b; return true;
                case string str:
                    return decimal.TryParse(str,
                        System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out value);
                default: return false;
            }
        }

        private static bool Matches(ReportRow row, ReportFilterDef filter)
        {
            var cell = Cell(row, filter.FilterKey);
            var op = (filter.Operator ?? "EQ").Trim().ToUpperInvariant();
            if (op == "CONTAINS")
                return cell is not null && Convert.ToString(cell,
                        System.Globalization.CultureInfo.InvariantCulture)?
                    .Contains(filter.ValueFrom!, StringComparison.OrdinalIgnoreCase) == true;
            var cmp = CompareCells(cell, ParseLike(cell, filter.ValueFrom!));
            return op switch
            {
                "NE" or "<>" => cmp != 0,
                "GT" or ">" => cmp > 0,
                "GTE" or ">=" => cmp >= 0,
                "LT" or "<" => cmp < 0,
                "LTE" or "<=" => cmp <= 0,
                "BETWEEN" => cmp >= 0 && (string.IsNullOrWhiteSpace(filter.ValueTo) ||
                    CompareCells(cell, ParseLike(cell, filter.ValueTo)) <= 0),
                _ => cmp == 0
            };
        }

        private static object ParseLike(object? cell, string text)
        {
            if (cell is DateTime &&
                DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var date))
                return date;
            if (decimal.TryParse(text, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var number) &&
                TryDecimal(cell, out _))
                return number;
            return text;
        }
    }
}
