using System;
using System.Buffers;
using System.Collections.Generic;

namespace ShouTech.App.Interaction;

/// <summary>
/// Pure cell-advance computation behind the Excel-style Enter navigation of
/// <see cref="DataGridTableBehavior"/>. Kept free of any WPF type so the
/// navigation rules can be unit-tested directly.
///
/// Columns are supplied in logical reading order (the grid's DisplayIndex
/// order). DisplayIndex order is the reading order in both layout directions:
/// under a RightToLeft FlowDirection WPF mirrors the visual placement, but
/// the first column in DisplayIndex order is still the first column read
/// (it appears at the right edge). "Forward" therefore always means "next in
/// reading order" and no left/right knowledge is needed here.
///
/// Rows and columns are addressed by index. As the current position, Column
/// may be -1 ("before the first column") or columnEditable.Count ("after the
/// last column") so callers can express "no current column" for a row.
/// </summary>
public static class GridCellNavigator
{
    /// <summary>A cell address: item row index + ordered-column index.</summary>
    public readonly record struct CellPosition(int Row, int Column);

    /// <summary>
    /// Moves in one arrow-key direction without wrapping. Read-only columns
    /// are skipped; if no editable cell exists before the grid edge, returns null.
    /// rowStep and columnStep must each be -1, 0, or +1 and cannot both be nonzero.
    /// </summary>
    public static CellPosition? MoveDirectional(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        CellPosition current,
        int rowStep,
        int columnStep)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);
        if (columnEditable.Count == 0 || rowCount <= 0 ||
            current.Row < 0 || current.Row >= rowCount ||
            current.Column < 0 || current.Column >= columnEditable.Count ||
            Math.Abs(rowStep) + Math.Abs(columnStep) != 1)
            return null;

        var row = current.Row + rowStep;
        var column = current.Column + columnStep;
        while (row >= 0 && row < rowCount &&
               column >= 0 && column < columnEditable.Count)
        {
            if (columnEditable[column])
                return new CellPosition(row, column);

            row += rowStep;
            column += columnStep;
        }

        return null;
    }

    /// <summary>
    /// Computes the next cell to move to.
    /// </summary>
    /// <param name="columnEditable">
    /// One flag per visible column, in reading (DisplayIndex) order: true when
    /// the column may receive the move (an editable column in an entry grid;
    /// every visible column in a read-only browse grid).
    /// </param>
    /// <param name="rowCount">Number of item rows in the grid.</param>
    /// <param name="current">The cell the key was pressed in.</param>
    /// <param name="direction">+1 forward (Enter), -1 backward (Shift+Enter).</param>
    /// <returns>
    /// The target cell, or null when there is no further cell in that
    /// direction — the caller then stays where it is.
    /// </returns>
    public static CellPosition? Advance(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        CellPosition current,
        int direction)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);

        if (columnEditable.Count == 0 || rowCount <= 0)
            return null;

        if (current.Row < 0 || current.Row >= rowCount)
            return null;

        if (current.Column < -1 || current.Column > columnEditable.Count)
            return null;

        if (direction >= 0)
        {
            // Rest of the current row, in reading order.
            for (var col = current.Column + 1; col < columnEditable.Count; col++)
                if (columnEditable[col])
                    return new CellPosition(current.Row, col);

            // Then the first reachable cell of each following row.
            for (var row = current.Row + 1; row < rowCount; row++)
                for (var col = 0; col < columnEditable.Count; col++)
                    if (columnEditable[col])
                        return new CellPosition(row, col);

            return null;
        }

        // Backward: rest of the current row, against reading order.
        for (var col = current.Column - 1; col >= 0; col--)
            if (columnEditable[col])
                return new CellPosition(current.Row, col);

        // Then the last reachable cell of each preceding row.
        for (var row = current.Row - 1; row >= 0; row--)
            for (var col = columnEditable.Count - 1; col >= 0; col--)
                if (columnEditable[col])
                    return new CellPosition(row, col);

        return null;
    }

    /// <summary>
    /// Excel Ctrl+arrow: jump to the farthest reachable cell in one
    /// direction (the data edge of the row or column). Returns null when
    /// the current cell already sits at that edge.
    /// </summary>
    public static CellPosition? JumpToEdge(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        CellPosition current,
        int rowStep,
        int columnStep)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);
        if (columnEditable.Count == 0 || rowCount <= 0 ||
            current.Row < 0 || current.Row >= rowCount ||
            current.Column < 0 || current.Column >= columnEditable.Count ||
            Math.Abs(rowStep) + Math.Abs(columnStep) != 1)
            return null;

        if (columnStep != 0)
        {
            CellPosition? edge = null;
            for (var col = current.Column + columnStep;
                 col >= 0 && col < columnEditable.Count;
                 col += columnStep)
            {
                if (columnEditable[col])
                    edge = new CellPosition(current.Row, col);
            }
            return edge;
        }

        if (!columnEditable[current.Column])
            return null;

        var targetRow = rowStep > 0 ? rowCount - 1 : 0;
        return targetRow == current.Row
            ? null
            : new CellPosition(targetRow, current.Column);
    }

    /// <summary>Home/End: first (or last) reachable cell of the row.</summary>
    public static CellPosition? RowEdge(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        CellPosition current,
        bool toEnd)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);
        if (columnEditable.Count == 0 || rowCount <= 0 ||
            current.Row < 0 || current.Row >= rowCount)
            return null;

        if (toEnd)
        {
            for (var col = columnEditable.Count - 1; col >= 0; col--)
                if (columnEditable[col])
                    return col == current.Column ? null : new CellPosition(current.Row, col);
        }
        else
        {
            for (var col = 0; col < columnEditable.Count; col++)
                if (columnEditable[col])
                    return col == current.Column ? null : new CellPosition(current.Row, col);
        }
        return null;
    }

    /// <summary>Ctrl+Home/Ctrl+End: first (or last) reachable cell overall.</summary>
    public static CellPosition? GridCorner(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        bool toEnd)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);
        if (columnEditable.Count == 0 || rowCount <= 0)
            return null;

        if (toEnd)
        {
            for (var col = columnEditable.Count - 1; col >= 0; col--)
                if (columnEditable[col])
                    return new CellPosition(rowCount - 1, col);
        }
        else
        {
            for (var col = 0; col < columnEditable.Count; col++)
                if (columnEditable[col])
                    return new CellPosition(0, col);
        }
        return null;
    }

    /// <summary>
    /// PageUp/PageDown: move by a page of rows, clamped to the grid; when
    /// the current column is not reachable the nearest reachable column
    /// of the target row is used (searching outward from the current one).
    /// </summary>
    public static CellPosition? PageMove(
        IReadOnlyList<bool> columnEditable,
        int rowCount,
        CellPosition current,
        int pageSize,
        int direction)
    {
        ArgumentNullException.ThrowIfNull(columnEditable);
        if (columnEditable.Count == 0 || rowCount <= 0 ||
            current.Row < 0 || current.Row >= rowCount ||
            current.Column < 0 || current.Column >= columnEditable.Count ||
            pageSize <= 0 || direction == 0)
            return null;

        var targetRow = Math.Clamp(
            current.Row + Math.Sign(direction) * pageSize, 0, rowCount - 1);
        if (targetRow == current.Row)
            return null;

        if (columnEditable[current.Column])
            return new CellPosition(targetRow, current.Column);

        for (var distance = 1; distance < columnEditable.Count; distance++)
        {
            var forward = current.Column + distance;
            if (forward < columnEditable.Count && columnEditable[forward])
                return new CellPosition(targetRow, forward);
            var backward = current.Column - distance;
            if (backward >= 0 && columnEditable[backward])
                return new CellPosition(targetRow, backward);
        }
        return null;
    }

    /// <summary>A normalized rectangular cell selection (inclusive bounds).</summary>
    public readonly record struct CellRange(
        int TopRow, int LeftColumn, int BottomRow, int RightColumn);

    /// <summary>Normalizes anchor/active corners into a selection range.</summary>
    public static CellRange NormalizeSelection(CellPosition anchor, CellPosition active) =>
        new(
            Math.Min(anchor.Row, active.Row),
            Math.Min(anchor.Column, active.Column),
            Math.Max(anchor.Row, active.Row),
            Math.Max(anchor.Column, active.Column));

    /// <summary>Every cell of a range, row-major (reading order).</summary>
    public static IReadOnlyList<CellPosition> SelectionCells(CellRange range)
    {
        var cells = new List<CellPosition>();
        for (var row = range.TopRow; row <= range.BottomRow; row++)
            for (var col = range.LeftColumn; col <= range.RightColumn; col++)
                cells.Add(new CellPosition(row, col));
        return cells;
    }

    /// <summary>
    /// Fill-down plan (Excel Ctrl+D): for each column of the range, the
    /// top-row cell is the source and every cell below it a target.
    /// </summary>
    public static IReadOnlyList<(CellPosition Source, CellPosition Target)> FillDownPlan(
        CellRange range)
    {
        var plan = new List<(CellPosition, CellPosition)>();
        for (var col = range.LeftColumn; col <= range.RightColumn; col++)
        {
            var source = new CellPosition(range.TopRow, col);
            for (var row = range.TopRow + 1; row <= range.BottomRow; row++)
                plan.Add((source, new CellPosition(row, col)));
        }
        return plan;
    }

    /// <summary>
    /// Serializes cell text as TSV (tab-separated, one row per line),
    /// quoting cells that contain tabs, line breaks, or quotes the way
    /// Excel does, so the text round-trips through ParseTsv.
    /// </summary>
    private static readonly SearchValues<char> TsvSpecialChars =
        SearchValues.Create("\t\n\r\"");

    public static string SerializeTsv(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            var cells = new List<string>(row.Count);
            foreach (var cell in row)
            {
                var text = cell ?? string.Empty;
                cells.Add(text.AsSpan().IndexOfAny(TsvSpecialChars) >= 0
                    ? "\"" + text.Replace("\"", "\"\"") + "\""
                    : text);
            }
            lines.Add(string.Join("\t", cells));
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Parses TSV clipboard text (Excel copy format, quoted cells
    /// supported) into rows of cell text. A single trailing empty line
    /// from the final newline is dropped; blank interior cells are kept.
    /// </summary>
    public static List<List<string>> ParseTsv(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new System.Text.StringBuilder();
        var inQuotes = false;
        var cellQuoted = false;

        void EndCell()
        {
            row.Add(cellQuoted ? cell.ToString() : cell.ToString().TrimEnd('\r'));
            cell.Clear();
            cellQuoted = false;
        }

        void EndRow()
        {
            EndCell();
            rows.Add(row);
            row = new List<string>();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }
                continue;
            }

            switch (ch)
            {
                case '"' when cell.Length == 0:
                    inQuotes = true;
                    cellQuoted = true;
                    break;
                case '\t':
                    EndCell();
                    break;
                case '\n':
                    EndRow();
                    break;
                case '\r':
                    break;
                default:
                    cell.Append(ch);
                    break;
            }
        }

        if (cell.Length > 0 || row.Count > 0 || cellQuoted)
            EndRow();

        while (rows.Count > 0 && rows[^1].Count == 1 && rows[^1][0].Length == 0)
            rows.RemoveAt(rows.Count - 1);

        return rows;
    }
}

/// <summary>
/// Pure parser for the binding paths grids actually use. Report and
/// search-dialog rows are dictionary-backed, so their columns bind
/// through indexers ("[ItemCode]", "Values[Name]") instead of plain
/// properties; central copy/paste/search code that split on '.' and
/// looked up a property named "[ItemCode]" silently produced blank
/// cells and zero search matches in those windows. Parsing here keeps
/// the rule in one WPF-free, unit-tested place.
/// </summary>
public static class GridBindingPath
{
    /// <summary>One path step: a property name, or an indexer key.</summary>
    public readonly record struct Segment(string Name, bool IsIndexer);

    public static IReadOnlyList<Segment> Parse(string? path)
    {
        var segments = new List<Segment>();
        if (string.IsNullOrWhiteSpace(path))
            return segments;

        var i = 0;
        while (i < path.Length)
        {
            var ch = path[i];
            if (ch == '.' || ch == ' ')
            {
                i++;
                continue;
            }
            if (ch == '[')
            {
                var close = path.IndexOf(']', i + 1);
                if (close < 0)
                    break;
                var key = path[(i + 1)..close].Trim().Trim('\'', '"');
                if (key.Length > 0)
                    segments.Add(new Segment(key, true));
                i = close + 1;
                continue;
            }

            var start = i;
            while (i < path.Length && path[i] != '.' && path[i] != '[')
                i++;
            var name = path[start..i].Trim();
            if (name.Length > 0)
                segments.Add(new Segment(name, false));
        }
        return segments;
    }
}

/// <summary>
/// Man 2026-12-30: ShouTech's OWN shortcut map. The functional
/// principle only is Alt + a mnemonic Arabic letter on the left /
/// left-centre of the physical keyboard, so the right hand stays
/// on the mouse / numeric pad; the visible map, letters and help
/// text are original ShouTech choices from its own Arabic action
/// names, not a copied competitor map. Alt+ت edit and Alt+ط print
/// use the obvious first letter of تعديل/طباعة; save deliberately
/// takes ف of احفظ on T. The chord is recognized by
/// PHYSICAL key position (WPF Key), never by the produced
/// character, so it works identically with an Arabic or an
/// English keyboard layout: ف sits on T, ص on W, ث on E, ق on R,
/// ل on G, غ on Y, ش on A, س on S, ب on F, ت on J, خ on O,
/// ذ on the grave key (Oem3), ط on the quote key (OemQuotes).
/// ت/ط are not far-left but Man named them, so they are fixed.
/// Clipboard/undo chords (Ctrl+A/C/V/X/Z), Tab/arrows/Enter and
/// the POS operator keys are never claimed; POS opts out.
/// Pure seam: no WPF types, unit-tested directly.
/// </summary>
public static class WindowShortcuts
{
    public readonly record struct Def(
        string Action, string Arabic, string Key, string Zone)
    {
        public string Gesture => "Alt+" + Arabic;
    }

    public static readonly IReadOnlyList<Def> All = new[]
    {
        // ص of إنشاء (create), W: far left.
        new Def("New",          "ص", "W",         "Left"),
        // ت, first letter of تعديل (edit), J.
        new Def("Edit",         "ت", "J",         "Man"),
        // ف of احفظ (save), T: left-centre, ShouTech's own choice.
        new Def("Save",         "ف", "T",         "LeftCentre"),
        // ذ of حذف (delete), grave key: far left.
        new Def("Delete",       "ذ", "Oem3",      "Left"),
        // غ of إلغاء (cancel), Y: left-centre.
        new Def("Cancel",       "غ", "Y",         "LeftCentre"),
        // ق of إغلاق (close), R: left.
        new Def("Close",        "ق", "R",         "Left"),
        // ب of بحث (search), F: left home row.
        new Def("Search",       "ب", "F",         "Left"),
        // ش of مشاهدة (preview), A: far left.
        new Def("Preview",      "ش", "A",         "Left"),
        // ط, first letter of طباعة (print), quote key.
        new Def("Print",        "ط", "OemQuotes", "Man"),
        // ث of تحديث (refresh), E: left.
        new Def("Refresh",      "ث", "E",         "Left"),
        // س of أقساط (installments), S: left home row.
        new Def("Installments", "س", "S",         "Left"),
        // ل of تحصيل (collect/payment), G: left-centre.
        new Def("Collect",      "ل", "G",         "LeftCentre"),
        // خ of خصم (discount), O: centre, mnemonic first letter.
        new Def("Discount",     "خ", "O",         "LeftCentre"),
    };

    /// <summary>Physical keys of the left / left-centre board,
    /// plus the two first-letter exceptions (J for ت, quote for ط).</summary>
    public const string LeftSideKeys =
        "Oem3,Q,W,E,R,T,Y,A,S,F,G,Z,X,C,V,B,O,J,OemQuotes";

    public static string? ActionFor(bool ctrl, bool alt, bool shift, string? key)
    {
        // Alt + physical key only: Ctrl/Shift variants and the
        // bare key are never claimed, so text editing, Tab,
        // arrows and Enter keep their meanings in both layouts.
        if (ctrl || !alt || shift || string.IsNullOrEmpty(key))
            return null;
        foreach (var def in All)
            if (string.Equals(def.Key, key, StringComparison.OrdinalIgnoreCase))
                return def.Action;
        return null;
    }

    /// <summary>The Arabic letter of the chord, for help/tooltip
    /// text and for proving the Arabic-layout letter and the
    /// English-layout physical key name the same action.</summary>
    public static string? ActionForArabic(string? arabic)
    {
        if (string.IsNullOrEmpty(arabic))
            return null;
        foreach (var def in All)
            if (string.Equals(def.Arabic, arabic, StringComparison.Ordinal))
                return def.Action;
        return null;
    }

    public static string? GestureFor(string? action)
    {
        foreach (var def in All)
            if (string.Equals(def.Action, action, StringComparison.Ordinal))
                return def.Gesture;
        return null;
    }
}

/// <summary>
/// POS operator commands (Man 2026-12-30, Phenix till pattern):
/// "+number" sets the current line's unit price, "*number" sets
/// its quantity, "/number" selects the line's unit by its number
/// in the item's unit list ("/" then Enter alone opens the unit
/// list). Pure value parsing/validation seam: Arabic-Indic and
/// Eastern Arabic digits and the Arabic decimal separator are
/// normalized to Western digits, a comma decimal separator is
/// accepted, quantity must be positive, price may be zero (a free
/// service line) but never negative, and a unit number is a
/// positive whole number. An invalid value changes nothing.
/// </summary>
public static class PosOperator
{
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        var chars = new char[raw.Length];
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            chars[i] = ch switch
            {
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                '٫' or ',' => '.',
                _ => ch
            };
        }
        return new string(chars).Trim();
    }

    public static bool TryValue(char command, string? raw, out decimal value)
    {
        value = 0m;
        var text = Normalize(raw);
        if (text.Length == 0 ||
            !decimal.TryParse(text,
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out value))
            return false;
        return command switch
        {
            '*' => value > 0m,
            '+' => value >= 0m,
            '/' => value >= 1m && value == decimal.Truncate(value),
            _ => false
        };
    }
}

/// <summary>
/// Man 2026-12-30: arrows and Enter are a sensitive, central
/// subject in accounting programs and their behaviour must be ONE
/// in every window. This is that single contract as a pure
/// decision seam (no WPF types, unit-tested directly); BaseWin
/// classifies the focused element into a context and executes
/// the decided action, the grid engine and the search-suggestion
/// control execute their own contexts, and no window invents a
/// local variant.
///
/// The contract in one line: Enter commits and advances in entry
/// order and never saves/closes a document by itself; arrows
/// navigate inside the current control; Tab crosses controls
/// (grid = one stop, Man 2026-12-30); Esc cancels the innermost
/// thing first. Declared exceptions only: multi-line text (Enter
/// is a newline), short modal dialogs and the login/company/
/// language windows (Enter is the safe default button), report
/// windows (Enter executes/refreshes the read-only report), and
/// POS (scan box and +number/*number//number operators).
/// </summary>
public static class KeyContract
{
    public enum Context
    {
        Field,          // single-line text / password / number field
        SearchField,    // designated lookup field with suggestions
        ComboClosed,    // combo box, drop-down closed
        ComboOpen,      // combo / date / search popup open
        DateField,      // date segments own the arrows
        CheckOrRadio,   // Space toggles (Windows), Enter advances
        EntryGrid,      // editable schedule: grid engine executes
        BrowseGrid,     // read-only report/picker grid
        ListOrTree,     // list, tree, tab header: native inner keys
        Button,         // focused button: Enter/Space activate it
        MultiLine,      // declared exception: Enter is a newline
        DialogDefault,  // declared exception: Enter = safe default
        Pos,            // declared exception: till keys
    }

    public enum Action
    {
        Yield,          // native control / owning handler decides
        Advance,        // commit, move to next field in Tab order
        Retreat,        // commit, move to previous field
        AcceptAndAdvance, // popup accepts its choice, then advance
        OpenSuggestions,  // Down in a closed search field opens them
    }

    /// <summary>Decides one key press. <paramref name="key"/> is the
    /// key name ("Enter", "Up", "Down", "Left", "Right", "Escape",
    /// "Home", "End", "PageUp", "PageDown", "Space", "Tab").</summary>
    public static Action Decide(
        Context context, string? key, bool shift, bool ctrl, bool alt)
    {
        if (ctrl || alt || string.IsNullOrEmpty(key))
            return Action.Yield;
        return context switch
        {
            // Ordinary field: Enter/Down advance, Shift+Enter/Up
            // retreat — the Al-Ameen left-hand entry flow. Left/
            // Right/Home/End keep caret duty in the text.
            Context.Field => key switch
            {
                "Enter" => shift ? Action.Retreat : Action.Advance,
                "Down" when !shift => Action.Advance,
                "Up" when !shift => Action.Retreat,
                _ => Action.Yield
            },
            // Search field: Enter and the arrows belong to the
            // suggestion/contextual-search handler (unique match in
            // place, several/none open search, arrows choose);
            // Down with the list closed opens the suggestions.
            // Shift+Enter retreats like any field.
            Context.SearchField => key switch
            {
                "Enter" when shift => Action.Retreat,
                "Down" => Action.OpenSuggestions,
                _ => Action.Yield
            },
            // Closed combo: Enter advances (Alt+Down/F4 open it,
            // arrows keep changing the selection — Windows).
            Context.ComboClosed => key switch
            {
                "Enter" => shift ? Action.Retreat : Action.Advance,
                _ => Action.Yield
            },
            // Open popup: Enter accepts the highlighted choice and
            // then advances; arrows/Esc are the popup's own.
            Context.ComboOpen => key switch
            {
                "Enter" when !shift => Action.AcceptAndAdvance,
                _ => Action.Yield
            },
            // Date: arrows step/move the day-month-year segments
            // (central DateArw); Enter commits and advances.
            Context.DateField => key switch
            {
                "Enter" => shift ? Action.Retreat : Action.Advance,
                _ => Action.Yield
            },
            Context.CheckOrRadio => key switch
            {
                "Enter" => shift ? Action.Retreat : Action.Advance,
                _ => Action.Yield
            },
            // Grids, lists, trees, tabs, buttons, multi-line text,
            // dialogs and POS execute their declared context
            // contract in their owning central handler / natively.
            _ => Action.Yield
        };
    }
}
