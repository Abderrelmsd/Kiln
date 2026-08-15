using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.Extensions.Options;

namespace Kiln;

internal sealed class HtmlRenderer(ITemplateEngine engine) : IRenderer<HtmlOutput>
{
    public OutputFormat Format => OutputFormat.Html;

    public Task<HtmlOutput> RenderAsync(RenderInput input, CancellationToken ct = default)
        => Task.FromResult(new HtmlOutput(engine.Render(input.Template, input.Data, htmlEscape: true, input.Culture, ct)));
}

internal sealed class CsvRenderer(ITemplateEngine engine, IOptions<KilnOptions> options) : IRenderer<CsvOutput>
{
    private readonly KilnOptions _o = options.Value;
    public OutputFormat Format => OutputFormat.Csv;

    public Task<CsvOutput> RenderAsync(RenderInput input, CancellationToken ct = default)
    {
        var def = KilnJson.Parse<CsvDefinition>(input.Template, "CSV");
        if (def.Columns.Count == 0) throw new TemplateException("A CSV template needs at least one column.");
        var sb = new StringBuilder();
        void Line(IEnumerable<string> cells) => sb.Append(string.Join(def.Delimiter, cells.Select(c => Escape(c, def)))).Append("\r\n");

        if (def.IncludeHeader) Line(def.Columns.Select(c => Text(engine, c.Header, input, ct)));
        var rows = 0;
        foreach (var row in DataPaths.Rows(input.Data, def.Rows))
        {
            if (++rows > _o.MaxCsvRows) throw new TemplateException($"More than {_o.MaxCsvRows} rows.");
            ct.ThrowIfCancellationRequested();
            Line(def.Columns.Select(c => DataPaths.Display(DataPaths.Read(row, c.Path), c.Format, c.Type, input.Culture)));
            if (sb.Length > _o.MaxOutputBytes) throw new TemplateException("The CSV exceeds the output size limit.");
        }
        return Task.FromResult(new CsvOutput(sb.ToString(), rows));
    }

    internal static string Text(ITemplateEngine e, string template, RenderInput i, CancellationToken ct) => template.Contains("{{") ? e.Render(template, i.Data, false, i.Culture, ct) : template;

    private static string Escape(string v, CsvDefinition d)
    {
        if (d.SafeForSpreadsheets && v.Length > 0 && (v[0] is '=' or '+' or '@' or '\t' or '\r' || (v[0] == '-' && v.Length > 1 && !char.IsDigit(v[1]) && v[1] != '.'))) v = "'" + v;
        return v.IndexOfAny([d.Delimiter, '"', '\r', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}

internal sealed class XlsxRenderer(ITemplateEngine engine, IOptions<KilnOptions> options) : IRenderer<XlsxOutput>
{
    private readonly KilnOptions _o = options.Value;
    public OutputFormat Format => OutputFormat.Xlsx;

    public Task<XlsxOutput> RenderAsync(RenderInput input, CancellationToken ct = default)
    {
        var def = KilnJson.Parse<WorkbookDefinition>(input.Template, "workbook");
        if (def.Sheets.Count is 0 or > 50) throw new TemplateException("A workbook needs 1-50 sheets.");

        using var wb = new XLWorkbook();
        var totalRows = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in def.Sheets)
        {
            if (sheet.Columns.Count is 0 or > 200) throw new TemplateException($"Sheet '{sheet.Name}' needs 1-200 columns.");
            var ws = wb.AddWorksheet(UniqueName(sheet.Name, names));
            var r = 1;
            if (!string.IsNullOrWhiteSpace(sheet.Title))
            {
                ws.Cell(r, 1).SetValue(XLCellValue.FromObject(CsvRenderer.Text(engine, sheet.Title, input, ct))); ws.Cell(r, 1).Style.Font.Bold = true; ws.Cell(r, 1).Style.Font.FontSize = 14;
                r += 2;
            }
            var headerRow = r;
            for (var c = 0; c < sheet.Columns.Count; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.SetValue(XLCellValue.FromObject(CsvRenderer.Text(engine, sheet.Columns[c].Header, input, ct)));
                cell.Style.Font.Bold = true; cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8ECF1");
                if (sheet.Columns[c].Width is { } w) ws.Column(c + 1).Width = w;
            }
            r++;

            foreach (var row in DataPaths.Rows(input.Data, sheet.Rows))
            {
                if (++totalRows > _o.MaxXlsxRows) throw new TemplateException($"More than {_o.MaxXlsxRows} rows.");
                ct.ThrowIfCancellationRequested();
                for (var c = 0; c < sheet.Columns.Count; c++) Write(ws.Cell(r, c + 1), DataPaths.Read(row, sheet.Columns[c].Path), sheet.Columns[c], input.Culture);
                r++;
            }
            if (sheet.FreezeHeader) ws.SheetView.FreezeRows(headerRow);
            if (sheet.AutoFilter && r > headerRow + 1) ws.Range(headerRow, 1, r - 1, sheet.Columns.Count).SetAutoFilter();
            for (var c = 0; c < sheet.Columns.Count; c++) if (sheet.Columns[c].Width is null) ws.Column(c + 1).AdjustToContents(headerRow, Math.Min(r, headerRow + 200));
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        if (ms.Length > _o.MaxOutputBytes) throw new TemplateException("The workbook exceeds the output size limit.");
        return Task.FromResult(new XlsxOutput(ms.ToArray(), def.Sheets.Count, totalRows));
    }

    /// <summary>Values are written with their real types and — deliberately — never as formulas, so data that starts with '=' stays text.</summary>
    private static void Write(IXLCell cell, JsonNode? v, ColumnDefinition col, System.Globalization.CultureInfo culture)
    {
        if (v is not JsonValue jv || jv.GetValueKind() == System.Text.Json.JsonValueKind.Null) return;
        switch (jv.GetValueKind())
        {
            case System.Text.Json.JsonValueKind.Number:
                cell.SetValue(XLCellValue.FromObject(double.Parse(jv.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)));
                if (col.Format is not null) cell.Style.NumberFormat.Format = col.Format;
                break;
            case System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False:
                cell.SetValue(XLCellValue.FromObject(jv.GetValue<bool>()));
                break;
            default:
                var s = jv.GetValue<string>();
                if ((col.Type == "date" || col.Format is not null) && DateTimeOffset.TryParse(s, culture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
                {
                    cell.SetValue(XLCellValue.FromObject(d.UtcDateTime));
                    cell.Style.NumberFormat.Format = col.Format ?? "yyyy-mm-dd";
                }
                else if (col.Type == "number" && double.TryParse(s, System.Globalization.NumberStyles.Float, culture, out var n)) cell.SetValue(XLCellValue.FromObject(n));
                else cell.SetValue(XLCellValue.FromObject(s));
                break;
        }
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        var clean = new string([.. (string.IsNullOrWhiteSpace(name) ? "Sheet" : name).Where(c => !"[]:*?/\\".Contains(c))]).Trim('\'');
        if (clean.Length > 31) clean = clean[..31];
        if (clean.Length == 0) clean = "Sheet";
        var candidate = clean; var i = 2;
        while (!used.Add(candidate)) { var suffix = " (" + i++ + ")"; candidate = clean[..Math.Min(clean.Length, 31 - suffix.Length)] + suffix; }
        return candidate;
    }
}
