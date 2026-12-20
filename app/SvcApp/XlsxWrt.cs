using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Dependency-free XLSX writer (Open Packaging Conventions, inline strings).
/// Produces a professional worksheet: frozen styled header row, zebra striping,
/// column widths, auto filter, RTL sheet view when requested.
/// No third-party packages required; safe for offline enterprise deployments.
/// </summary>
public static class XlsxWrt
{
    public sealed class Col
    {
        public required string Header { get; init; }
        public double Width { get; init; } = 18;
        public bool Numeric { get; init; }
    }

    /// <summary>
    /// Writes a worksheet. Rows must align with <paramref name="cols"/> order.
    /// Values supported: string, numeric primitives, DateTime, bool, null.
    /// </summary>
    public static void Write(
        string path,
        string sheetName,
        IReadOnlyList<Col> cols,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        bool rtl,
        string? hiddenHeader = null)
        => WriteStreaming(path, sheetName, cols, rows, rows.Count, rtl, hiddenHeader);

    /// <summary>
    /// Writes an XLSX package from a streaming row source. The worksheet XML
    /// is emitted one row at a time instead of building a second full-size
    /// worksheet string in memory.
    /// </summary>
    public static void WriteStreaming(
        string path,
        string sheetName,
        IReadOnlyList<Col> cols,
        IEnumerable<IReadOnlyList<object?>> rows,
        int rowCount,
        bool rtl,
        string? hiddenHeader = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rowCount < 0)
            throw new ArgumentOutOfRangeException(nameof(rowCount));

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                WritePackage(stream, sheetName, cols, rows, rowCount, rtl, hiddenHeader);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch (IOException cleanupEx)
            {
                // Cleanup is best-effort; report its failure without masking the original export error.
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, cleanupEx,
                    "XlsxWrt.WriteStreaming.TempCleanup");
            }
            throw;
        }
    }

    public static byte[] WriteBytes(
        string sheetName,
        IReadOnlyList<Col> cols,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        bool rtl,
        string? hiddenHeader = null)
    {
        using var stream = new MemoryStream();
        WritePackage(stream, sheetName, cols, rows, rows.Count, rtl, hiddenHeader);
        return stream.ToArray();
    }

    private static void WritePackage(
        Stream stream,
        string sheetName,
        IReadOnlyList<Col> cols,
        IEnumerable<IReadOnlyList<object?>> rows,
        int rowCount,
        bool rtl,
        string? hiddenHeader)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        AddEntry(zip, "[Content_Types].xml", ContentTypes());
        AddEntry(zip, "_rels/.rels", RootRels());
        AddEntry(zip, "xl/workbook.xml", Workbook(sheetName, rtl));
        AddEntry(zip, "xl/_rels/workbook.xml.rels", WorkbookRels());
        AddEntry(zip, "xl/styles.xml", Styles());
        AddEntry(zip, "docProps/core.xml", CoreProps());
        AddSheetEntry(zip, cols, rows, rowCount, rtl, hiddenHeader);
    }

    // ------------------------------------------------------------------
    // Parts
    // ------------------------------------------------------------------

    private static void AddEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private static void AddSheetEntry(
        ZipArchive zip,
        IReadOnlyList<Col> cols,
        IEnumerable<IReadOnlyList<object?>> rows,
        int rowCount,
        bool rtl,
        string? hiddenHeader)
    {
        var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        WriteSheet(writer, cols, rows, rowCount, rtl, hiddenHeader);
    }

    private static string ContentTypes() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="xml" ContentType="application/xml"/>
          <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
          <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
          <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
          <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
        </Types>
        """;

    private static string RootRels() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
          <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
        </Relationships>
        """;

    private static string Workbook(string sheetName, bool rtl) =>
        $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                  xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
          <sheets>
            <sheet name="{Xml(sheetName)}" sheetId="1" r:id="rId1"/>
          </sheets>
        </workbook>
        """;

    private static string WorkbookRels() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
          <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
        </Relationships>
        """;

    private static string CoreProps() =>
        $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
                           xmlns:dc="http://purl.org/dc/elements/1.1/"
                           xmlns:dcterms="http://purl.org/dc/terms/"
                           xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <dc:creator>ShouTech ERP</dc:creator>
          <cp:lastModifiedBy>ShouTech ERP</cp:lastModifiedBy>
          <dcterms:created xsi:type="dcterms:W3CDTF">{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}</dcterms:created>
        </cp:coreProperties>
        """;

    // Style indexes used by the sheet:
    //   0 default | 1 header | 2 zebra | 3 money | 4 money+zebra
    private static string Styles() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <numFmts count="1"><numFmt numFmtId="164" formatCode="#,##0.00"/></numFmts>
          <fonts count="2">
            <font><sz val="11"/><name val="Segoe UI"/></font>
            <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Segoe UI"/></font>
          </fonts>
          <fills count="4">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF1F4E79"/><bgColor indexed="64"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFF2F6FB"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="2">
            <border><left/><right/><top/><bottom/><diagonal/></border>
            <border>
              <left style="thin"><color rgb="FFB9C6D4"/></left>
              <right style="thin"><color rgb="FFB9C6D4"/></right>
              <top style="thin"><color rgb="FFB9C6D4"/></top>
              <bottom style="thin"><color rgb="FFB9C6D4"/></bottom>
              <diagonal/>
            </border>
          </borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="5">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="1" xfId="0" applyBorder="1"/>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1">
              <alignment horizontal="center" vertical="center" wrapText="1"/>
            </xf>
            <xf numFmtId="0" fontId="0" fillId="3" borderId="1" xfId="0" applyFill="1" applyBorder="1"/>
            <xf numFmtId="164" fontId="0" fillId="0" borderId="1" xfId="0" applyNumberFormat="1" applyBorder="1"/>
            <xf numFmtId="164" fontId="0" fillId="3" borderId="1" xfId="0" applyNumberFormat="1" applyFill="1" applyBorder="1"/>
          </cellXfs>
        </styleSheet>
        """;

    private static void WriteSheet(
        StreamWriter writer,
        IReadOnlyList<Col> cols,
        IEnumerable<IReadOnlyList<object?>> rows,
        int rowCount,
        bool rtl,
        string? hiddenHeader)
    {
        var hasHiddenHeader = !string.IsNullOrEmpty(hiddenHeader);
        var columnCount = cols.Count + (hasHiddenHeader ? 1 : 0);
        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        writer.Write(rtl
            ? "<sheetViews><sheetView rightToLeft=\"1\" workbookViewId=\"0\">"
            : "<sheetViews><sheetView workbookViewId=\"0\">");
        writer.Write("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");

        writer.Write("<cols>");
        for (var i = 0; i < cols.Count; i++)
        {
            var width = Math.Max(8, Math.Min(cols[i].Width, 60));
            writer.Write(CultureInfo.InvariantCulture,
                $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{width:0.#}\" customWidth=\"1\"/>");
        }
        if (hasHiddenHeader)
            writer.Write(CultureInfo.InvariantCulture,
                $"<col min=\"{columnCount}\" max=\"{columnCount}\" width=\"0\" hidden=\"1\" customWidth=\"1\"/>");
        writer.Write("</cols><sheetData>");

        var rowBuffer = new StringBuilder(Math.Max(1024, cols.Count * 128));
        rowBuffer.Append("<row r=\"1\" ht=\"24\" customHeight=\"1\">");
        for (var c = 0; c < cols.Count; c++)
            AppendCell(rowBuffer, 1, c, cols[c].Header, style: 1);
        if (hasHiddenHeader)
            AppendCell(rowBuffer, 1, cols.Count, hiddenHeader, style: 1);
        rowBuffer.Append("</row>");
        writer.Write(rowBuffer.ToString());

        var rowIndex = 0;
        foreach (var row in rows)
        {
            if (rowIndex >= rowCount)
                throw new InvalidOperationException("The XLSX row source contains more rows than declared.");

            rowBuffer.Clear();
            var zebra = (rowIndex % 2) == 1;
            rowBuffer.Append(CultureInfo.InvariantCulture, $"<row r=\"{rowIndex + 2}\">");
            for (var c = 0; c < cols.Count; c++)
            {
                var value = c < row.Count ? row[c] : null;
                var numeric = cols[c].Numeric && IsNumeric(value);
                var style = numeric ? (zebra ? 4 : 3) : (zebra ? 2 : 0);
                AppendCell(rowBuffer, rowIndex + 2, c, value, style);
            }
            rowBuffer.Append("</row>");
            writer.Write(rowBuffer.ToString());
            rowIndex++;
        }

        if (rowIndex != rowCount)
            throw new InvalidOperationException("The XLSX row source contains fewer rows than declared.");

        writer.Write("</sheetData>");
        if (columnCount > 0 && rowCount > 0)
            writer.Write(CultureInfo.InvariantCulture,
                $"<autoFilter ref=\"A1:{ColName(columnCount - 1)}{rowCount + 1}\"/>");
        writer.Write("</worksheet>");
    }

    private static void AppendCell(StringBuilder sb, int row, int col, object? value, int style)
    {
        var reference = $"{ColName(col)}{row}";
        switch (value)
        {
            case null:
                sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" s=\"{style}\"/>");
                break;
            case string s:
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Xml(s)}</t></is></c>");
                break;
            case bool b:
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\" t=\"b\"><v>{(b ? 1 : 0)}</v></c>");
                break;
            case DateTime dt:
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t>{Xml(dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}</t></is></c>");
                break;
            case IFormattable f when IsNumeric(value):
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\"><v>{f.ToString(null, CultureInfo.InvariantCulture)}</v></c>");
                break;
            case IFormattable f:
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Xml(f.ToString(null, CultureInfo.InvariantCulture))}</t></is></c>");
                break;
            default:
                sb.Append(CultureInfo.InvariantCulture,
                    $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t>{Xml(value.ToString() ?? string.Empty)}</t></is></c>");
                break;
        }
    }

    private static bool IsNumeric(object? value)
        => value switch
        {
            byte or sbyte or short or ushort or int or uint or long or ulong or decimal => true,
            float number => float.IsFinite(number),
            double number => double.IsFinite(number),
            _ => false
        };

    private static string ColName(int index)
    {
        // 0 -> A, 25 -> Z, 26 -> AA ...
        var name = string.Empty;
        var i = index;
        do
        {
            name = (char)('A' + (i % 26)) + name;
            i = i / 26 - 1;
        } while (i >= 0);
        return name;
    }

    private static string Xml(string text)
        => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
               .Replace("\"", "&quot;").Replace("'", "&apos;");
}
