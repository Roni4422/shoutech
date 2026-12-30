using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Search-and-insert table cells (Man 2026-12-25): NO combo
/// columns in any table in the program, without exception.
/// Entry-table cells that choose from a known set are plain
/// text search cells — typing part of a value (multi-part, any
/// order, Arabic digits folded) and committing inserts the
/// exact/unique match in place; no match or several matches
/// keep the cell in edit so the user narrows the text instead
/// of silently storing a wrong value. Report tables are fixed
/// display only (see RptBase double-click source opening).
/// </summary>
internal static class GridSrchCell
{
    private sealed class Resolver
    {
        public required Func<string, bool> TryApply { get; init; }
    }

    private static readonly ConditionalWeakTable<DataGrid, Dictionary<DataGridColumn, Resolver>>
        Registry = new();

    /// <summary>A plain text search column bound to the row's
    /// display property. Never a combo column.</summary>
    public static DataGridTextColumn Column(
        string header, double width, string bindingPath) => new()
    {
        Header = header,
        Width = new DataGridLength(width),
        Binding = new Binding(bindingPath)
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        }
    };

    /// <summary>
    /// Wires one search column: on commit the typed text is
    /// resolved against <paramref name="options"/> by display
    /// text and code; an exact/unique match calls
    /// <paramref name="apply"/> with the row and the match and
    /// the cell shows the match display. Blank calls
    /// <paramref name="applyBlank"/> when given (nullable
    /// choice), otherwise blank is invalid. Unresolved text
    /// cancels the commit and calls <paramref name="onInvalid"/>.
    /// </summary>
    public static void Attach<T>(
        DataGrid grid,
        DataGridColumn column,
        Func<IEnumerable<T>> options,
        Func<T, string> display,
        Func<T, string?>? code,
        Action<object, T> apply,
        Action<object>? applyBlank = null,
        Action? onInvalid = null,
        Func<T, string>? searchable = null) where T : class
    {
        var map = Registry.GetOrCreateValue(grid);
        if (map.Count == 0)
            grid.CellEditEnding += OnCellEditEnding;
        map[column] = new Resolver
        {
            TryApply = typed =>
            {
                // Row is captured by the handler through CurrentRow.
                var row = CurrentRow;
                if (row is null)
                    return false;
                if (string.IsNullOrWhiteSpace(typed))
                {
                    if (applyBlank is null)
                        return false;
                    applyBlank(row);
                    CurrentEditorText = string.Empty;
                    return true;
                }
                var resolution = LookupSearch.Resolve(
                    options(), typed, searchable ?? display, code);
                if (resolution.Match is not { } match)
                    return false;
                apply(row, match);
                CurrentEditorText = display(match);
                return true;
            }
        };
        InvalidHandlers.Remove(grid);
        if (onInvalid is not null)
            InvalidHandlers.Add(grid, onInvalid);
    }

    private static readonly ConditionalWeakTable<DataGrid, Action?>
        InvalidHandlers = new();

    [ThreadStatic] private static object? CurrentRow;
    [ThreadStatic] private static string? CurrentEditorText;

    private static void OnCellEditEnding(
        object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (sender is not DataGrid grid
            || e.EditAction != DataGridEditAction.Commit
            || !Registry.TryGetValue(grid, out var map)
            || !map.TryGetValue(e.Column, out var resolver)
            || e.EditingElement is not TextBox editor)
            return;
        CurrentRow = e.Row.Item;
        CurrentEditorText = null;
        bool ok;
        try
        {
            ok = resolver.TryApply(editor.Text);
        }
        finally
        {
            CurrentRow = null;
        }
        if (!ok)
        {
            e.Cancel = true;
            if (InvalidHandlers.TryGetValue(grid, out var onInvalid))
                onInvalid?.Invoke();
            editor.SelectAll();
            return;
        }
        if (CurrentEditorText is { } text)
            editor.Text = text;
        CurrentEditorText = null;
    }
}
