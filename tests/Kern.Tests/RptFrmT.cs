using System;
using System.Collections.Generic;
using ShouTech.App.Reporting;
using Xunit;

namespace Kern.Tests;

/// <summary>Superiority phase 2026-12-09: Excel-style report formula
/// columns (Sahli flexibility / Al-Ameen calculated fields).</summary>
public sealed class RptFrmT
{
    private static ReportRow Row(params (string Key, object? Value)[] cells)
    {
        var row = new ReportRow();
        foreach (var (key, value) in cells)
            row[key] = value;
        return row;
    }

    [Fact]
    public void ExcelFormula_EvaluatesPerCell()
    {
        var formula = CompiledFormula.Compile("=[Qty]*[Price]");
        Assert.Equal(30m, formula.Evaluate(Row(("Qty", 3m), ("Price", 10m))));
    }

    [Fact]
    public void BasicExcelFunctions_AndSemicolonSeparator()
    {
        var row = Row(("A", 4m), ("B", 6m));
        Assert.Equal(10m, CompiledFormula.Compile("=SUM([A];[B])").Evaluate(row));
        Assert.Equal(5m, CompiledFormula.Compile("=AVERAGE([A],[B])").Evaluate(row));
        Assert.Equal(2m, CompiledFormula.Compile("=COUNT([A],[B],[Missing])").Evaluate(row));
        Assert.Equal(16m, CompiledFormula.Compile("=[A]^2").Evaluate(row));
        Assert.Equal(6m, CompiledFormula.Compile("=IF([A]>[B],[A],[B])").Evaluate(row));
    }

    [Fact]
    public void ReferencedFields_AreExtracted()
    {
        Assert.Equal(
            new[] { "Qty", "Price" },
            CompiledFormula.ReferencedFields("=ROUND([Qty]*[Price],2)"));
    }

    [Fact]
    public void CalculatedColumn_FeedsLaterCalculatedColumn()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "Qty", CaptionAR = "Qty", DisplayOrder = 0
        });
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "Price", CaptionAR = "Price", DisplayOrder = 1
        });
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_1", CaptionAR = "Total", DisplayOrder = 2,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[Qty]*[Price]"
        });
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_2", CaptionAR = "WithTax", DisplayOrder = 3,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[CALC_1]*1.15"
        });
        var vm = new ReportDesignerVM(def, Guid.Empty, 1);
        vm.SetData(new[]
        {
            new Dictionary<string, object?> { ["Qty"] = 2m, ["Price"] = 50m }
        });
        Assert.Equal(100m, vm.Rows[0]["CALC_1"]);
        Assert.Equal(115m, vm.Rows[0]["CALC_2"]);
        Assert.Null(vm.ValidateDesign());
    }

    [Fact]
    public void UnknownAndSelfReferences_AreRefused()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_1", CaptionAR = "Bad", DisplayOrder = 0,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[Nope]+1"
        });
        var vm = new ReportDesignerVM(def, Guid.Empty, 1);
        Assert.NotNull(vm.ValidateDesign());

        def.Columns[0].FormulaText = "=[CALC_1]+1";
        Assert.NotNull(vm.ValidateDesign());
    }
}
