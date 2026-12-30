using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShouTech.App.Interaction;
using Xunit;

namespace Kern.Tests
{
    /// <summary>
    /// Excel-style Enter navigation: the pure advance computation behind
    /// DataGridTableBehavior (Enter = next editable cell in reading order,
    /// Shift+Enter = previous, wrapping across rows, read-only columns
    /// skipped, focus stays at the ends).
    ///
    /// The column flags are always supplied in DisplayIndex order, which is
    /// the reading order in LTR and RTL alike (under RightToLeft the grid
    /// mirrors visually, but the first DisplayIndex column is still read
    /// first), so one ordered walk proves both layout directions.
    /// </summary>
    public class GridCellNavigatorTests
    {
        private static GridCellNavigator.CellPosition Pos(int row, int col) => new(row, col);

        private static GridCellNavigator.CellPosition? Advance(
            bool[] editable, int rows, int row, int col, int direction)
            => GridCellNavigator.Advance(editable, rows, Pos(row, col), direction);

        [Theory]
        [InlineData(0, -1, 1, 2, 1, 0)]
        [InlineData(0, 1, 1, 0, 1, 2)]
        [InlineData(-1, 0, 1, 0, 0, 0)]
        [InlineData(1, 0, 1, 0, 2, 0)]
        public void DirectionalMove_SkipsReadOnlyColumns(
            int rowStep, int columnStep, int startRow, int startColumn,
            int expectedRow, int expectedColumn)
        {
            var editable = new[] { true, false, true };
            var actual = GridCellNavigator.MoveDirectional(
                editable, 3, Pos(startRow, startColumn), rowStep, columnStep);
            Assert.Equal(Pos(expectedRow, expectedColumn), actual);
        }

        [Fact]
        public void DirectionalMove_StopsAtGridEdge()
        {
            var editable = new[] { true, false, true };
            Assert.Null(GridCellNavigator.MoveDirectional(
                editable, 2, Pos(0, 0), 0, -1));
            Assert.Null(GridCellNavigator.MoveDirectional(
                editable, 2, Pos(1, 2), 1, 0));
        }

        [Fact]
        public void DirectionalMove_RejectsInvalidDirection()
        {
            Assert.Null(GridCellNavigator.MoveDirectional(
                new[] { true }, 1, Pos(0, 0), 1, 1));
        }

        [Fact]
        public void Forward_MovesToNextEditableCellInSameRow()
        {
            var editable = new[] { true, true, true };
            Assert.Equal(Pos(0, 1), Advance(editable, 3, 0, 0, +1));
            Assert.Equal(new GridCellNavigator.CellPosition(0, 2), Advance(editable, 3, 0, 1, +1));
        }

        [Fact]
        public void Forward_SkipsReadOnlyColumns()
        {
            var editable = new[] { true, false, false, true };
            Assert.Equal(Pos(0, 3), Advance(editable, 2, 0, 0, +1));
        }

        [Fact]
        public void Forward_WrapsToFirstEditableCellOfNextRow()
        {
            var editable = new[] { false, true, false };
            Assert.Equal(Pos(1, 1), Advance(editable, 3, 0, 1, +1));
            Assert.Equal(Pos(2, 1), Advance(editable, 3, 1, 1, +1));
        }

        [Fact]
        public void Forward_AtLastEditableCell_StaysPut()
        {
            var editable = new[] { true, false, true };
            Assert.Null(Advance(editable, 2, 1, 2, +1));
        }

        [Fact]
        public void Backward_MovesToPreviousEditableCellInSameRow()
        {
            var editable = new[] { true, true, true };
            Assert.Equal(Pos(0, 1), Advance(editable, 3, 0, 2, -1));
            Assert.Equal(Pos(0, 0), Advance(editable, 3, 0, 1, -1));
        }

        [Fact]
        public void Backward_SkipsReadOnlyColumns()
        {
            var editable = new[] { true, false, false, true };
            Assert.Equal(Pos(0, 0), Advance(editable, 2, 0, 3, -1));
        }

        [Fact]
        public void Backward_WrapsToLastEditableCellOfPreviousRow()
        {
            var editable = new[] { false, true, false };
            Assert.Equal(Pos(0, 1), Advance(editable, 3, 1, 1, -1));
            Assert.Equal(Pos(1, 1), Advance(editable, 3, 2, 1, -1));
        }

        [Fact]
        public void Backward_AtFirstEditableCell_StaysPut()
        {
            var editable = new[] { true, false, true };
            Assert.Null(Advance(editable, 2, 0, 0, -1));
        }

        [Fact]
        public void AllColumnsReadOnly_NoMoveEitherDirection()
        {
            var editable = new[] { false, false };
            Assert.Null(Advance(editable, 4, 1, 0, +1));
            Assert.Null(Advance(editable, 4, 1, 1, -1));
        }

        [Fact]
        public void NoColumnsOrNoRows_NoMove()
        {
            Assert.Null(Advance(new bool[0], 3, 0, -1, +1));
            Assert.Null(Advance(new[] { true }, 0, 0, -1, +1));
        }

        [Fact]
        public void FromBeforeFirstColumn_ForwardLandsOnFirstEditableCell()
        {
            // The adapter's "no current cell" start for Enter.
            var editable = new[] { false, true, true };
            Assert.Equal(Pos(0, 1), Advance(editable, 2, 0, -1, +1));
        }

        [Fact]
        public void FromAfterLastColumn_BackwardLandsOnLastEditableCell()
        {
            // The adapter's "no current cell" start for Shift+Enter.
            var editable = new[] { true, true, false };
            Assert.Equal(Pos(1, 1), Advance(editable, 2, 1, 3, -1));
        }

        [Fact]
        public void CurrentColumnReadOnly_AdvancesFromItsPosition()
        {
            // Enter pressed while a read-only column (e.g. line number) is
            // current: forward takes the next editable after it, backward
            // the previous editable before it.
            var editable = new[] { true, false, true };
            Assert.Equal(new GridCellNavigator.CellPosition(0, 2), Advance(editable, 2, 0, 1, +1));
            Assert.Equal(Pos(0, 0), Advance(editable, 2, 0, 1, -1));
        }

        [Fact]
        public void SingleEditableColumn_WalksDownAndUpTheRows()
        {
            var editable = new[] { false, true, false };
            Assert.Equal(Pos(1, 1), Advance(editable, 3, 0, 1, +1));
            Assert.Equal(Pos(2, 1), Advance(editable, 3, 1, 1, +1));
            Assert.Null(Advance(editable, 3, 2, 1, +1));
            Assert.Equal(Pos(0, 1), Advance(editable, 3, 1, 1, -1));
            Assert.Null(Advance(editable, 3, 0, 1, -1));
        }

        [Fact]
        public void Traversal_FollowsReadingOrder_ForLtrAndRtl()
        {
            // DisplayIndex order == reading order in both layout directions:
            // in an RTL grid the walk below is seen moving right-to-left, in
            // an LTR grid left-to-right, but the cell sequence is identical.
            var editable = new[] { true, false, true, true };
            var expected = new[]
            {
                Pos(0, 0), new GridCellNavigator.CellPosition(0, 2), Pos(0, 3),
                Pos(1, 0), Pos(1, 2), Pos(1, 3),
                Pos(2, 0), Pos(2, 2), Pos(2, 3)
            };

            var forward = new List<GridCellNavigator.CellPosition>();
            var cursor = Pos(0, -1);
            while (GridCellNavigator.Advance(editable, 3, cursor, +1) is { } next)
            {
                forward.Add(next);
                cursor = next;
            }
            Assert.Equal(expected, forward);

            var backward = new List<GridCellNavigator.CellPosition>();
            cursor = Pos(2, editable.Length);
            while (GridCellNavigator.Advance(editable, 3, cursor, -1) is { } prev)
            {
                backward.Add(prev);
                cursor = prev;
            }
            backward.Reverse();
            Assert.Equal(expected, backward);
        }

        [Fact]
        public void JumpToEdge_Horizontal_LandsOnFarthestReachableCell()
        {
            var editable = new[] { true, false, true, true };
            Assert.Equal(Pos(1, 3), GridCellNavigator.JumpToEdge(editable, 3, Pos(1, 0), 0, 1));
            Assert.Equal(Pos(1, 0), GridCellNavigator.JumpToEdge(editable, 3, Pos(1, 3), 0, -1));
            Assert.Null(GridCellNavigator.JumpToEdge(editable, 3, Pos(1, 3), 0, 1));
        }

        [Fact]
        public void JumpToEdge_Vertical_GoesToFirstOrLastRow()
        {
            var editable = new[] { true, false, true };
            Assert.Equal(Pos(4, 2), GridCellNavigator.JumpToEdge(editable, 5, Pos(1, 2), 1, 0));
            Assert.Equal(Pos(0, 0), GridCellNavigator.JumpToEdge(editable, 5, Pos(3, 0), -1, 0));
            Assert.Null(GridCellNavigator.JumpToEdge(editable, 5, Pos(4, 0), 1, 0));
            Assert.Null(GridCellNavigator.JumpToEdge(editable, 5, Pos(2, 1), 1, 0));
        }

        [Fact]
        public void RowEdge_AndGridCorner_FindReachableEnds()
        {
            var editable = new[] { false, true, false, true };
            Assert.Equal(Pos(2, 1), GridCellNavigator.RowEdge(editable, 4, Pos(2, 3), toEnd: false));
            Assert.Equal(Pos(2, 3), GridCellNavigator.RowEdge(editable, 4, Pos(2, 1), toEnd: true));
            Assert.Null(GridCellNavigator.RowEdge(editable, 4, Pos(2, 3), toEnd: true));
            Assert.Equal(Pos(0, 1), GridCellNavigator.GridCorner(editable, 4, toEnd: false));
            Assert.Equal(Pos(3, 3), GridCellNavigator.GridCorner(editable, 4, toEnd: true));
        }

        [Fact]
        public void PageMove_ClampsAndSnapsToReachableColumn()
        {
            var editable = new[] { true, false, true };
            Assert.Equal(Pos(10, 0), GridCellNavigator.PageMove(editable, 30, Pos(2, 0), 8, 1));
            Assert.Equal(Pos(29, 2), GridCellNavigator.PageMove(editable, 30, Pos(25, 2), 8, 1));
            Assert.Equal(new GridCellNavigator.CellPosition(0, 2), GridCellNavigator.PageMove(editable, 30, Pos(3, 2), 8, -1));
            Assert.Null(GridCellNavigator.PageMove(editable, 30, Pos(29, 0), 8, 1));
            // Current column read-only: snap outward to the nearest reachable.
            Assert.Equal(Pos(9, 2), GridCellNavigator.PageMove(editable, 30, Pos(1, 1), 8, 1));
        }

        [Fact]
        public void Selection_NormalizesAndEnumeratesRowMajor()
        {
            var range = GridCellNavigator.NormalizeSelection(Pos(3, 2), Pos(1, 0));
            Assert.Equal(new GridCellNavigator.CellRange(1, 0, 3, 2), range);
            var cells = GridCellNavigator.SelectionCells(range);
            Assert.Equal(9, cells.Count);
            Assert.Equal(Pos(1, 0), cells[0]);
            Assert.Equal(Pos(3, 2), cells[^1]);
        }

        [Fact]
        public void FillDownPlan_CopiesTopRowDownEachColumn()
        {
            var range = new GridCellNavigator.CellRange(1, 0, 3, 1);
            var plan = GridCellNavigator.FillDownPlan(range);
            Assert.Equal(4, plan.Count);
            Assert.Contains((Pos(1, 0), Pos(2, 0)), plan);
            Assert.Contains((Pos(1, 0), Pos(3, 0)), plan);
            Assert.Contains((Pos(1, 1), Pos(2, 1)), plan);
            Assert.Contains((Pos(1, 1), Pos(3, 1)), plan);
            Assert.Empty(GridCellNavigator.FillDownPlan(
                new GridCellNavigator.CellRange(2, 0, 2, 3)));
        }

        [Fact]
        public void Tsv_RoundTripsPlainAndQuotedCells()
        {
            var rows = new List<IReadOnlyList<string>>
            {
                new List<string> { "a", "b\tc", "d\"e" },
                new List<string> { "x\ny", "", "z" }
            };
            var parsed = GridCellNavigator.ParseTsv(GridCellNavigator.SerializeTsv(rows));
            Assert.Equal(2, parsed.Count);
            Assert.Equal(new[] { "a", "b\tc", "d\"e" }, parsed[0]);
            Assert.Equal(new[] { "x\ny", "", "z" }, parsed[1]);
        }

        [Theory]
        [InlineData("Code", new[] { "Code" }, new[] { false })]
        [InlineData("[ItemCode]", new[] { "ItemCode" }, new[] { true })]
        [InlineData("Values[Name]", new[] { "Values", "Name" }, new[] { false, true })]
        [InlineData("Customer.Name", new[] { "Customer", "Name" }, new[] { false, false })]
        [InlineData("Lines[0].Qty", new[] { "Lines", "0", "Qty" }, new[] { false, true, false })]
        public void BindingPath_ParsesPropertyAndIndexerSegments(
            string path, string[] names, bool[] indexers)
        {
            var segments = GridBindingPath.Parse(path);
            Assert.Equal(names.Length, segments.Count);
            for (var i = 0; i < names.Length; i++)
            {
                Assert.Equal(names[i], segments[i].Name);
                Assert.Equal(indexers[i], segments[i].IsIndexer);
            }
        }

        [Fact]
        public void BindingPath_EmptyAndMalformedYieldNoSegments()
        {
            Assert.Empty(GridBindingPath.Parse(null));
            Assert.Empty(GridBindingPath.Parse("  "));
            Assert.Empty(GridBindingPath.Parse("[unclosed"));
        }

        [Fact]
        public void Tsv_ParsesExcelClipboardShape()
        {
            var parsed = GridCellNavigator.ParseTsv("1\t2\r\n3\t4\r\n");
            Assert.Equal(2, parsed.Count);
            Assert.Equal(new[] { "1", "2" }, parsed[0]);
            Assert.Equal(new[] { "3", "4" }, parsed[1]);
            Assert.Empty(GridCellNavigator.ParseTsv(string.Empty));
        }
    }
    /// <summary>Excel-like tables (Man 2026-12-23): no borders other
    /// than cell borders, and moving to a cell makes it ready to
    /// type in at once — no double-click activation. Read-only
    /// grids/cells stay non-editable.</summary>
    public class ExcelLikeGridGuardTests
    {
        private static string Read(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()))
                .Replace("\r\n", "\n");
        }

        [Fact]
        public void GridStyleHasNoOuterBorderOnlyCellBorders()
        {
            var xaml = Read("app", "Themes", "VisuId.xaml");
            var start = xaml.IndexOf("x:Key=\"VisuDataGridStyle\"", StringComparison.Ordinal);
            var end = xaml.IndexOf("x:Key=\"VisuDataGridHeaderGripperStyle\"",
                start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            // Bound the segment by the next style, not a fixed
            // character count: the nested editor styles pushed
            // GridLinesVisibility past the old 2600-char window
            // although the setter itself never left the style.
            var segment = xaml[start..end];
            Assert.Contains("Property=\"BorderBrush\"\n            Value=\"Transparent\"",
                segment, StringComparison.Ordinal);
            Assert.Contains("Property=\"BorderThickness\"\n            Value=\"0\"",
                segment, StringComparison.Ordinal);
            Assert.Contains("Property=\"GridLinesVisibility\"\n            Value=\"None\"",
                segment, StringComparison.Ordinal);
            // Cell borders only, editors borderless: no double lines.
            Assert.Contains("BorderThickness\" Value=\"0,0,1,1\"", xaml, StringComparison.Ordinal);
            var bar = Read("app", "Views", "BarWin.cs");
            Assert.Contains("var nameColumn = new DataGridTextColumn", bar, StringComparison.Ordinal);
            Assert.DoesNotContain("var nameColumn = new DataGridComboBoxColumn", bar, StringComparison.Ordinal);
        }

        [Fact]
        public void NoFocusBorderAndUniformOrangeRedRowHighlight()
        {
            // Man 2026-12-25 (item-search screenshot): navigating a
            // table drew an outer border around the cell, and the
            // selected row showed two colours (system highlight cell
            // over slate row). Central fix: no focus rectangle or
            // thickened border anywhere in a table, cell grid
            // borders only, and the clicked row paints ONE uniform
            // orange/red colour across every cell.
            var xaml = Read("app", "Themes", "VisuId.xaml");
            var cellStart = xaml.IndexOf("x:Key=\"VisuDataGridCellStyle\"", StringComparison.Ordinal);
            var cellEnd = xaml.IndexOf("VisuDataGridNumericCellStyle", cellStart, StringComparison.Ordinal);
            Assert.True(cellStart >= 0 && cellEnd > cellStart);
            var cell = xaml.Substring(cellStart, cellEnd - cellStart);
            Assert.Contains("FocusVisualStyle\" Value=\"{x:Null}\"", cell, StringComparison.Ordinal);
            Assert.DoesNotContain("Win11FocusVisualStyle", cell, StringComparison.Ordinal);
            Assert.DoesNotContain("BorderThickness\" Value=\"2\"", cell, StringComparison.Ordinal);
            Assert.DoesNotContain("TableSelectedBorderBrush", cell, StringComparison.Ordinal);
            // Whole-row uniform paint: every cell of the selected
            // row, via the ancestor row, same brush as the row.
            Assert.Contains("AncestorType={x:Type DataGridRow}", cell, StringComparison.Ordinal);
            Assert.Contains("IsSelected, RelativeSource", cell, StringComparison.Ordinal);
            // Man 2026-12-26 (barcode print): the cell being
            // written in must not be coloured - no selected/
            // editing cell paint, only the whole selected row.
            // Grid rows 22, grid font bold 11.
            Assert.DoesNotContain("<Trigger Property=\"IsSelected\"", cell, StringComparison.Ordinal);
            // Editing paints the plain surface over the row colour,
            // never the selection brush (2026-12-30 range fix).
            Assert.Contains("<Trigger Property=\"IsEditing\" Value=\"True\">", cell, StringComparison.Ordinal);
            Assert.Contains("TableSurfaceBrush", cell, StringComparison.Ordinal);
            Assert.Contains("Property=\"FontWeight\" Value=\"Bold\"", cell, StringComparison.Ordinal);
            var headerStart = xaml.IndexOf("x:Key=\"VisuDataGridHeaderStyle\"", StringComparison.Ordinal);
            var header = xaml.Substring(headerStart, cellStart - headerStart);
            Assert.Contains("Value=\"{DynamicResource TableFontSize}\"", header, StringComparison.Ordinal);
            Assert.Contains("Property=\"FontWeight\" Value=\"Bold\"", header, StringComparison.Ordinal);
            Assert.Contains("x:Key=\"TableRowHeight\">22<", xaml, StringComparison.Ordinal);
            Assert.Contains("x:Key=\"TableFontSize\">11<", xaml, StringComparison.Ordinal);
            // Custom cell/row templates: framework defaults repaint
            // selection with the system highlight (second colour).
            Assert.Contains("ControlTemplate TargetType=\"{x:Type DataGridCell}\"", cell, StringComparison.Ordinal);
            var rowStart = xaml.IndexOf("x:Key=\"VisuDataGridRowStyle\"", StringComparison.Ordinal);
            var row = xaml.Substring(rowStart, cellStart - rowStart);
            Assert.Contains("ControlTemplate TargetType=\"{x:Type DataGridRow}\"", row, StringComparison.Ordinal);
            Assert.Contains("FocusVisualStyle\" Value=\"{x:Null}\"", row, StringComparison.Ordinal);
            // Orange/red family, not slate/gray/blue.
            Assert.Contains("x:Key=\"TableSelectedBrush\"\n        Color=\"#F6BE96\"", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("Color=\"#B9CFE8\"", xaml, StringComparison.Ordinal);
            var visu = Read("app", "SvcApp", "VisuId.cs");
            Assert.Contains("[\"TableSelectedBrush\"] = \"#7A3E1D\"", visu, StringComparison.Ordinal);
            // Framework grid lines would double the cell borders.
            var app = Read("App.xaml");
            Assert.DoesNotContain("GridLinesVisibility\" Value=\"All\"", app, StringComparison.Ordinal);
            Assert.Contains("GridLinesVisibility\" Value=\"None\"", app, StringComparison.Ordinal);
            // No bare cell style anywhere bypasses the central one.
            var ser = Read("app", "Views", "SerWin.xaml.cs");
            Assert.Contains("TryFindResource(\"VisuDataGridCellStyle\")", ser, StringComparison.Ordinal);
            Assert.DoesNotContain("new Style(typeof(DataGridCell));", ser, StringComparison.Ordinal);
            // No field template may invent/thicken a focus border
            // inside a borderless cell editor: focus recolours the
            // field's own border only, at any thickness (the
            // PasswordBox template still thickened to 1.5 after
            // TextBox was fixed; group C 2026-12-26).
            Assert.DoesNotContain("TargetName=\"FieldBorder\" Property=\"BorderThickness\"",
                xaml, StringComparison.Ordinal);
        }

        [Fact]
        public void MovingToCellEditsImmediatelyWithoutDoubleClick()
        {
            var code = Read("app", "GrdTbB.cs");
            // Arrow/Home/End/Page/Enter all edit on move (shift = range).
            Assert.Contains("var editOnMove = !(shift && effectiveKey != Key.Enter);", code, StringComparison.Ordinal);
            // Single click edits template/combo cells too, not text only.
            Assert.DoesNotContain("Only plain text cells enter edit on first click", code, StringComparison.Ordinal);
            // Typing on a landed cell replaces/enters, any column kind.
            Assert.DoesNotContain("column is not DataGridTextColumn", code, StringComparison.Ordinal);
            // Read-only stays non-editable.
            Assert.Contains("if (!IsEditableColumn(grid, column, item))", code, StringComparison.Ordinal);
        }
        [Fact]
        public void EnterHorizontalArrowsAllDirectionsRtlMirrored()
        {
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("Enter moves HORIZONTALLY", code, StringComparison.Ordinal);
            Assert.Contains("Key.Enter => GridCellNavigator.Advance(", code, StringComparison.Ordinal);
            Assert.Contains("rtl ? 1 : -1", code, StringComparison.Ordinal);
            Assert.Contains("rtl ? -1 : 1", code, StringComparison.Ordinal);
            Assert.DoesNotContain("effectiveKey is Key.Left or Key.Right or Key.Home or Key.End", code, StringComparison.Ordinal);
        }

        [Fact]
        public void EnterAfterTypingMovesToNextEntryCellInEveryEntryGrid()
        {
            // Man 2026-12-26: in all entry grids, typing text or a
            // number in a cell and pressing Enter moves to the next
            // cell in the row. Centrally: Enter commits first, a
            // cancelled commit (unresolved search / bad number) does
            // not advance, and "next" skips computed/one-way/
            // getter-only columns even when IsReadOnly was never set.
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("private static bool IsEditableColumn(", code, StringComparison.Ordinal);
            Assert.Contains("binding.Mode is BindingMode.OneWay or BindingMode.OneTime", code, StringComparison.Ordinal);
            Assert.Contains("ResolveTarget(column, item) is not null", code, StringComparison.Ordinal);
            Assert.Contains("private static bool TryCommitEdit(DataGrid grid)", code, StringComparison.Ordinal);
            Assert.Contains("if (!TryCommitEdit(grid))", code, StringComparison.Ordinal);
            Assert.Contains("key != Key.Enter || !edit || IsEditableColumn(grid, c, sample)", code, StringComparison.Ordinal);
            Assert.Contains("!edit || IsEditableColumn(grid, c, originItem)", code, StringComparison.Ordinal);
            // The contract rides the implicit + keyed grid styles, so
            // no entry window can opt out by style alone; read-only
            // report/picker grids keep Enter for opening the record.
            var app = Read("App.xaml");
            Assert.Contains("EnableCellInteraction\" Value=\"True\"", app, StringComparison.Ordinal);
            var xaml = Read("app", "Themes", "VisuId.xaml");
            Assert.Contains("EnableCellInteraction\" Value=\"True\"", xaml, StringComparison.Ordinal);
            Assert.Contains("Enter in a read-only grid belongs to the window", code, StringComparison.Ordinal);
        }

        [Fact]
        public void SelectionContractFollowsReadOnlyNotConstructionOrder()
        {
            // Man 2026-12-30: some grids not smooth / row not one
            // colour. Root cause: F2Ui.ConfigureGrid applied the
            // editable cell-selection contract BEFORE IsReadOnly, and
            // attach only filled unset values, so ~98 report grids
            // selected cells instead of the whole row forever.
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("public static void NormalizeSelectionContract(DataGrid grid)", code, StringComparison.Ordinal);
            Assert.Contains("DataGridSelectionUnit.FullRow", code, StringComparison.Ordinal);
            Assert.Contains("DataGridSelectionUnit.CellOrRowHeader", code, StringComparison.Ordinal);
            Assert.Contains("GetPreserveSelectionContract(grid)", code, StringComparison.Ordinal);
            Assert.Contains("NormalizeSelectionContract(grid);", code, StringComparison.Ordinal);
            var f2 = Read("app", "Views", "F2WinUi.cs");
            Assert.True(f2.IndexOf("grid.IsReadOnly = true;", StringComparison.Ordinal)
                        < f2.IndexOf("GridEngine.ApplyStandard(grid);", StringComparison.Ordinal),
                "read-only must be set before the standard contract");
            // Declared exceptions only: pivot heat-map + commission
            // multi-settle keep their deliberate selection.
            Assert.Contains("SetPreserveSelectionContract(_pivotGrid, true)",
                Read("app", "Views", "RptAnV.cs"), StringComparison.Ordinal);
            Assert.Contains("SetPreserveSelectionContract(_entryGrid, true)",
                Read("app", "Views", "CommWin.cs"), StringComparison.Ordinal);
            // No window may force cell-only selection (row never
            // paints as one) or framework grid lines locally.
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            foreach (var file in Directory.EnumerateFiles(
                         Path.Combine(dir!.FullName, "app"), "*.cs",
                         SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(
                         Path.Combine(dir.FullName, "app"), "*.xaml",
                         SearchOption.AllDirectories)))
            {
                var text = File.ReadAllText(file);
                Assert.DoesNotContain("= DataGridSelectionUnit.Cell;", text, StringComparison.Ordinal);
                Assert.DoesNotContain("SelectionUnit=\"Cell\"", text, StringComparison.Ordinal);
                Assert.DoesNotContain("GridLinesVisibility = DataGridGridLinesVisibility.All", text, StringComparison.Ordinal);
                Assert.DoesNotContain("GridLinesVisibility=\"All\"", text, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void ActivationIsSynchronousAndTypedTextIsBuffered()
        {
            // Fast typing raced the Background-queued BeginEdit:
            // characters were overwritten by SelectAll. Activation
            // is synchronous now and typed text buffers/appends.
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("private static void BeginEditSync(", code, StringComparison.Ordinal);
            Assert.Contains("state.PendingText += typed;", code, StringComparison.Ordinal);
            Assert.Contains("textBox.Text = state.PendingText;", code, StringComparison.Ordinal);
            Assert.DoesNotContain("DiagEnter", code, StringComparison.Ordinal);
            Assert.DoesNotContain("DispatcherPriority.ApplicationIdle", code, StringComparison.Ordinal);
            // Row header selects, empty area lands in clicked column,
            // already-editing click keeps the caret.
            Assert.Contains("DataGridRowHeader", code, StringComparison.Ordinal);
            Assert.Contains("ColumnAtPoint(grid, position)", code, StringComparison.Ordinal);
            Assert.Contains("if (cell.IsEditing)", code, StringComparison.Ordinal);
            // Escape cancels the cell only, F2 caret at end, editor
            // clipboard stays the editor's.
            Assert.DoesNotContain("CancelEdit(DataGridEditingUnit.Row);\n                e.Handled = true;", code, StringComparison.Ordinal);
            Assert.Contains("StateOf(grid).CaretAtEndOnEdit = true;", code, StringComparison.Ordinal);
        }

        [Fact]
        public void CentralStyleCarriesRowCellHeaderAndBorderlessEditors()
        {
            var xaml = Read("app", "Themes", "VisuId.xaml");
            var start = xaml.IndexOf("x:Key=\"VisuDataGridStyle\"", StringComparison.Ordinal);
            var end = xaml.IndexOf("x:Key=\"VisuDataGridHeaderGripperStyle\"", start, StringComparison.Ordinal);
            var segment = xaml[start..end];
            Assert.Contains("Property=\"CellStyle\"", segment, StringComparison.Ordinal);
            Assert.Contains("Property=\"RowStyle\"", segment, StringComparison.Ordinal);
            Assert.Contains("Property=\"ColumnHeaderStyle\"", segment, StringComparison.Ordinal);
            Assert.Contains("Property=\"RowHeaderStyle\"", segment, StringComparison.Ordinal);
            // Range selection visible in the same one colour; the
            // writing cell itself uncoloured.
            var cellStart = xaml.IndexOf("x:Key=\"VisuDataGridCellStyle\"", StringComparison.Ordinal);
            var cellEnd = xaml.IndexOf("VisuDataGridNumericCellStyle", cellStart, StringComparison.Ordinal);
            var cell = xaml[cellStart..cellEnd];
            Assert.Contains("<Condition Property=\"IsSelected\" Value=\"True\"/>", cell, StringComparison.Ordinal);
            Assert.Contains("<Condition Property=\"IsEditing\" Value=\"True\"/>", cell, StringComparison.Ordinal);
            Assert.Contains("TableSurfaceBrush", cell, StringComparison.Ordinal);
            // Every editor kind borderless inside the cell.
            Assert.Contains("TargetType=\"{x:Type DatePicker}\"", segment, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type CheckBox}\"", segment, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type PasswordBox}\"", segment, StringComparison.Ordinal);
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("public static void EnsureCentralStyles(DataGrid grid)", code, StringComparison.Ordinal);
        }

        [Fact]
        public void ActiveCellBorderSlightlyDarkerNoExtraFrameNoFill()
        {
            // Man 2026-12-30 (Al-Ameen 7 video): the active cell's
            // OWN border darkens slightly; no outer frame, no second
            // inner editor border, no fill, no thick/dashed outline.
            var xaml = Read("app", "Themes", "VisuId.xaml");
            var cellStart = xaml.IndexOf("x:Key=\"VisuDataGridCellStyle\"", StringComparison.Ordinal);
            var cellEnd = xaml.IndexOf("VisuDataGridNumericCellStyle", cellStart, StringComparison.Ordinal);
            var cell = xaml[cellStart..cellEnd];
            var active = cell.IndexOf("IsKeyboardFocusWithin", StringComparison.Ordinal);
            Assert.True(active > 0);
            var trigger = cell[active..];
            Assert.Contains("BorderStrongBrush", trigger, StringComparison.Ordinal);
            Assert.Contains("BorderThickness\" Value=\"1,1,1,1\"", trigger, StringComparison.Ordinal);
            Assert.DoesNotContain("Background", trigger, StringComparison.Ordinal);
            Assert.DoesNotContain("BorderThickness\" Value=\"2", cell, StringComparison.Ordinal);
            Assert.DoesNotContain("StrokeDashArray", cell, StringComparison.Ordinal);
            // Editors inside the cell stay borderless.
            Assert.Contains("TargetType=\"{x:Type TextBox}\"", cell, StringComparison.Ordinal);
        }

        [Fact]
        public void LayoutPersistsOnlyOnRealUserChangeAndSuggestNeverStealsFocus()
        {
            // Studied picks from work/quality-gate-37-42 (their row
            // 20 / dashed in-cell frame rejected by Man's rules):
            // no layout save without a user change, and the
            // suggestion list is not focusable / stale results drop.
            var layout = Read("app", "SvcApp", "GridLayoutBehavior.cs");
            Assert.Contains("public bool UserLayoutChanged { get; set; }", layout, StringComparison.Ordinal);
            Assert.Contains("!state.UserLayoutChanged", layout, StringComparison.Ordinal);
            Assert.Contains("public static void MarkUserLayoutChanged(DataGrid grid)", layout, StringComparison.Ordinal);
            var suggest = Read("app", "Views", "LookupSuggest.cs");
            Assert.Contains("Focusable = false", suggest, StringComparison.Ordinal);
            Assert.Contains("!_target.IsKeyboardFocusWithin", suggest, StringComparison.Ordinal);
            // Generalized empty line + typed qty/price/notes survive.
            var code = Read("app", "GrdTbB.cs");
            Assert.Contains("identityEditable", code, StringComparison.Ordinal);
            Assert.Contains("sourcedOnly", code, StringComparison.Ordinal);
        }

        [Fact]
        public void AllTablesNoExemptionEnterWrapsToNextRowFirstColumn()
        {
            // Last column -> first column (reading start) next row.
            var next = GridCellNavigator.Advance(
                new[] { true, true, true }, 3, new GridCellNavigator.CellPosition(0, 2), 1);
            Assert.Equal(new GridCellNavigator.CellPosition(1, 0), next);
            var app = Read("App.xaml");
            Assert.Contains("EnableCellInteraction\" Value=\"True\"", app, StringComparison.Ordinal);
            var code = Read("app", "GrdTbB.cs");
            Assert.DoesNotContain("EnableCellInteractionProperty, false", code, StringComparison.Ordinal);
        }

        // Man 2026-12-30 keyboard contract.

        [Fact]
        public void WindowShortcutsAreAltArabicLeftHandAndNeverClaimEditingChords()
        {
            // ShouTech's own map: save is ف of احفظ, not a copied map.
            Assert.Equal("Save", WindowShortcuts.ActionForArabic("ف"));
            Assert.Null(WindowShortcuts.ActionForArabic("ض"));
            Assert.Equal("Print", WindowShortcuts.ActionForArabic("ط"));
            Assert.Equal("Edit", WindowShortcuts.ActionForArabic("ت"));
            Assert.Equal(13, WindowShortcuts.All.Count);
            var leftKeys = WindowShortcuts.LeftSideKeys.Split(',');
            foreach (var def in WindowShortcuts.All)
            {
                Assert.Contains(def.Key, leftKeys);
                Assert.Contains(def.Zone,
                    new[] { "Left", "LeftCentre", "Man" });
                Assert.Equal("Alt+" + def.Arabic, def.Gesture);
                // Arabic-layout letter and English-layout physical
                // key name the same action (layout-independent).
                Assert.Equal(def.Action,
                    WindowShortcuts.ActionFor(false, true, false, def.Key));
                Assert.Equal(def.Action,
                    WindowShortcuts.ActionForArabic(def.Arabic));
                // Ctrl/Shift/bare variants are never claimed.
                Assert.Null(WindowShortcuts.ActionFor(true, true, false, def.Key));
                Assert.Null(WindowShortcuts.ActionFor(false, true, true, def.Key));
                Assert.Null(WindowShortcuts.ActionFor(false, false, false, def.Key));
            }
            // Clipboard/undo, Excel fill-down, Tab/arrows/Enter and
            // POS operator keys stay untouched.
            foreach (var key in new[]
                     { "A", "C", "V", "X", "Z", "D", "Tab", "Enter",
                       "Up", "Down", "Left", "Right" })
                Assert.Null(WindowShortcuts.ActionFor(true, false, false, key));
            Assert.Equal("New", WindowShortcuts.ActionFor(false, true, false, "W"));
            Assert.Equal("Delete", WindowShortcuts.ActionFor(false, true, false, "Oem3"));
            Assert.Equal("Cancel", WindowShortcuts.ActionFor(false, true, false, "Y"));
            Assert.Equal("Close", WindowShortcuts.ActionFor(false, true, false, "R"));
            Assert.Equal("Search", WindowShortcuts.ActionFor(false, true, false, "F"));
            Assert.Equal("Preview", WindowShortcuts.ActionFor(false, true, false, "A"));
            Assert.Equal("Refresh", WindowShortcuts.ActionFor(false, true, false, "E"));
            Assert.Equal("Installments", WindowShortcuts.ActionFor(false, true, false, "S"));
            Assert.Equal("Collect", WindowShortcuts.ActionFor(false, true, false, "G"));
            Assert.Equal("Save", WindowShortcuts.ActionFor(false, true, false, "T"));
            Assert.Equal("Discount", WindowShortcuts.ActionFor(false, true, false, "O"));
            Assert.Equal("Alt+ف", WindowShortcuts.GestureFor("Save"));
            Assert.Equal("Alt+ط", WindowShortcuts.GestureFor("Print"));
            Assert.Equal("Alt+ت", WindowShortcuts.GestureFor("Edit"));
            // POS opts out of the window map entirely.
            var pos = Read("app", "Views", "PosWin.cs");
            Assert.Contains(
                "WindowActionShortcutsEnabled => false", pos,
                StringComparison.Ordinal);
            // Four-language shortcut help keeps the Arabic letters.
            foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
            {
                var json = Read("app", "Resources", "Lang", lang + ".json");
                Assert.Contains("\"ShortcutMap\"", json,
                    StringComparison.Ordinal);
                Assert.Contains("Alt+ف", json, StringComparison.Ordinal);
                Assert.Contains("Alt+ط", json, StringComparison.Ordinal);
                Assert.Contains("Alt+ت", json, StringComparison.Ordinal);
            }
        }

        [Theory]
        [InlineData('*', "3", true, "3")]
        [InlineData('*', "2.5", true, "2.5")]
        [InlineData('*', "٢٫٥", true, "2.5")]
        [InlineData('*', "0", false, "0")]
        [InlineData('*', "-1", false, "0")]
        [InlineData('+', "0", true, "0")]
        [InlineData('+', "12,75", true, "12.75")]
        [InlineData('+', "١٢٫٧٥", true, "12.75")]
        [InlineData('+', "-0.01", false, "0")]
        [InlineData('/', "2", true, "2")]
        [InlineData('/', "0", false, "0")]
        [InlineData('/', "1.5", false, "0")]
        [InlineData('*', "", false, "0")]
        [InlineData('+', "abc", false, "0")]
        public void PosOperatorValuesValidate(char command, string raw,
            bool ok, string expected)
        {
            Assert.Equal(ok, PosOperator.TryValue(command, raw, out var value));
            if (ok)
                Assert.Equal(decimal.Parse(expected,
                    System.Globalization.CultureInfo.InvariantCulture), value);
        }

        [Fact]
        public void TabIsWindowNavigationNeverCellNavigation()
        {
            var grid = Read("app", "GrdTbB.cs");
            // Tab leaves the grid; no Tab branch advances a cell.
            Assert.Contains("ExitGridByTab(grid, shift)", grid,
                StringComparison.Ordinal);
            Assert.Contains("public static void FocusFirstCell(DataGrid grid)",
                grid, StringComparison.Ordinal);
            var baseWin = Read("app", "Views", "BaseWin.cs");
            Assert.Contains("OnTabPreviewKeyDown", baseWin,
                StringComparison.Ordinal);
            Assert.Contains("WindowTabStops", baseWin,
                StringComparison.Ordinal);
            Assert.Contains("AcceptsTab: true", baseWin,
                StringComparison.Ordinal);
            // Shortcut invokes the window's own button, disabled
            // buttons never fire, POS opts out of the map.
            Assert.Contains("TryWindowActionShortcut", baseWin,
                StringComparison.Ordinal);
            Assert.Contains("b.IsVisible && b.IsEnabled", baseWin,
                StringComparison.Ordinal);
            var pos = Read("app", "Views", "PosWin.cs");
            Assert.Contains("WindowActionShortcutsEnabled => false", pos,
                StringComparison.Ordinal);
        }

    }

    /// <summary>
    /// Man 2026-12-30: arrows and Enter are ONE contract in
    /// every window. Pure decision table plus source guards that
    /// the central handler exists, declared exceptions opt out
    /// by name, and search fields continue the entry flow.
    /// </summary>
    public class KeyContractTests
    {
        private static KeyContract.Action Decide(
            KeyContract.Context context, string key,
            bool shift = false, bool ctrl = false, bool alt = false)
            => KeyContract.Decide(context, key, shift, ctrl, alt);

        [Fact]
        public void Field_EnterAndDownAdvance_ShiftEnterAndUpRetreat()
        {
            Assert.Equal(KeyContract.Action.Advance,
                Decide(KeyContract.Context.Field, "Enter"));
            Assert.Equal(KeyContract.Action.Retreat,
                Decide(KeyContract.Context.Field, "Enter", shift: true));
            Assert.Equal(KeyContract.Action.Advance,
                Decide(KeyContract.Context.Field, "Down"));
            Assert.Equal(KeyContract.Action.Retreat,
                Decide(KeyContract.Context.Field, "Up"));
            // Caret keys stay in the text; chords are never claimed.
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.Field, "Left"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.Field, "Right"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.Field, "Home"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.Field, "Enter", ctrl: true));
        }

        [Fact]
        public void SearchField_EnterAndArrowsBelongToSuggestions()
        {
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.SearchField, "Enter"));
            Assert.Equal(KeyContract.Action.OpenSuggestions,
                Decide(KeyContract.Context.SearchField, "Down"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.SearchField, "Up"));
            Assert.Equal(KeyContract.Action.Retreat,
                Decide(KeyContract.Context.SearchField, "Enter", shift: true));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.SearchField, "Escape"));
        }

        [Fact]
        public void ComboDateCheck_EnterAdvances_ArrowsKeepOwnDuty()
        {
            Assert.Equal(KeyContract.Action.Advance,
                Decide(KeyContract.Context.ComboClosed, "Enter"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.ComboClosed, "Down"));
            Assert.Equal(KeyContract.Action.AcceptAndAdvance,
                Decide(KeyContract.Context.ComboOpen, "Enter"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.ComboOpen, "Down"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.ComboOpen, "Escape"));
            Assert.Equal(KeyContract.Action.Advance,
                Decide(KeyContract.Context.DateField, "Enter"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.DateField, "Up"));
            Assert.Equal(KeyContract.Action.Advance,
                Decide(KeyContract.Context.CheckOrRadio, "Enter"));
            Assert.Equal(KeyContract.Action.Yield,
                Decide(KeyContract.Context.CheckOrRadio, "Space"));
        }

        [Fact]
        public void DeclaredContexts_NeverAdvanceFromCentralHandler()
        {
            foreach (var context in new[]
            {
                KeyContract.Context.EntryGrid,
                KeyContract.Context.BrowseGrid,
                KeyContract.Context.ListOrTree,
                KeyContract.Context.Button,
                KeyContract.Context.MultiLine,
                KeyContract.Context.DialogDefault,
                KeyContract.Context.Pos,
            })
            {
                Assert.Equal(KeyContract.Action.Yield,
                    Decide(context, "Enter"));
                Assert.Equal(KeyContract.Action.Yield,
                    Decide(context, "Down"));
            }
        }

        [Fact]
        public void CentralHandler_AndDeclaredExceptions_AreWired()
        {
            var root = FindRepoRoot();
            string Read(params string[] parts) =>
                File.ReadAllText(Path.Combine(
                    new[] { root }.Concat(parts).ToArray()));
            var baseWin = Read("app", "Views", "BaseWin.cs");
            Assert.Contains("OnEnterContractPreviewKeyDown", baseWin,
                StringComparison.Ordinal);
            Assert.Contains("KeyContract.Decide", baseWin,
                StringComparison.Ordinal);
            // Validation failure keeps the user in the field.
            Assert.Contains("Validation.GetHasError", baseWin,
                StringComparison.Ordinal);
            // Declared exceptions opt out by name only.
            Assert.Contains("EnterContractEnabled => false",
                Read("app", "Views", "PosWin.cs"),
                StringComparison.Ordinal);
            Assert.Contains("EnterContractEnabled => false",
                Read("app", "Views", "RptBase.cs"),
                StringComparison.Ordinal);
            // Search fields own Enter and continue the flow.
            var lookup = Read("app", "Views", "LookupSuggest.cs");
            Assert.Contains("MarkEnterOwned(_target)", lookup,
                StringComparison.Ordinal);
            Assert.Contains("AdvanceAfterResolve", lookup,
                StringComparison.Ordinal);
            Assert.Contains("OpenSuggestionsAsync", lookup,
                StringComparison.Ordinal);
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null &&
                   !File.Exists(Path.Combine(dir.FullName,
                       "ShouTech.ERP.csproj")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }
    }

}
