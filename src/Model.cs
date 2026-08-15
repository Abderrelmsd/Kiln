using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kiln;

public enum OutputFormat { Html, Pdf, Xlsx, Csv, Png }

public static class Formats
{
    public static string ContentType(OutputFormat f) => f switch
    {
        OutputFormat.Html => "text/html; charset=utf-8",
        OutputFormat.Pdf => "application/pdf",
        OutputFormat.Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        OutputFormat.Csv => "text/csv; charset=utf-8",
        OutputFormat.Png => "image/png",
        _ => "application/octet-stream",
    };

    public static string Extension(OutputFormat f) => f switch { OutputFormat.Html => "html", OutputFormat.Pdf => "pdf", OutputFormat.Xlsx => "xlsx", OutputFormat.Csv => "csv", _ => "png" };
}

/// <summary>The result of a render.</summary>
public sealed record RenderedFile(byte[] Content, string ContentType, string FileName, OutputFormat Format)
{
    public long Length => Content.Length;
}

// ---- per-format typed outputs (IRenderer<TOutput>) ---------------------------------------------------------------

public sealed record HtmlOutput(string Html);
public sealed record PdfOutput(byte[] Bytes, int Pages);
public sealed record XlsxOutput(byte[] Bytes, int Sheets, int Rows);
public sealed record CsvOutput(string Csv, int Rows);
/// <summary>One PNG per rendered page (first page only by default).</summary>
public sealed record ImageOutput(IReadOnlyList<byte[]> Pages);

/// <summary>Everything a renderer needs: the template body (format-specific: Scriban text for HTML, JSON definitions for the rest), the data and formatting culture.</summary>
public sealed record RenderInput(string Template, JsonNode? Data, System.Globalization.CultureInfo Culture)
{
    /// <summary>Resolves silo-hosted images in PDF/PNG documents. Null = only inline (data URI) images.</summary>
    public Func<Guid, CancellationToken, Task<byte[]?>>? ImageLoader { get; init; }
}

public interface IRenderer<TOutput>
{
    OutputFormat Format { get; }
    Task<TOutput> RenderAsync(RenderInput input, CancellationToken cancellationToken = default);
}

// ---- template definitions (JSON) -----------------------------------------------------------------------------------

/// <summary>
/// A page-based document (PDF, PNG). All text fields are Scriban templates evaluated against the data, so <c>{{ customer.name }}</c> works anywhere.
/// A block with <see cref="If"/> is included only when that Scriban expression is truthy.
/// </summary>
public sealed class DocumentDefinition
{
    public string PageSize { get; set; } = "A4";
    public bool Landscape { get; set; }
    /// <summary>Points (1/72 inch).</summary>
    public float Margin { get; set; } = 40;
    public string? Header { get; set; }
    public string? Footer { get; set; }
    /// <summary>Append "Page n / total" to the footer.</summary>
    public bool PageNumbers { get; set; } = true;
    public string? Title { get; set; }
    public List<BlockDefinition> Blocks { get; set; } = [];
}

/// <summary><c>Type</c>: heading, paragraph, list, table, keyvalue, image, spacer, line, pagebreak.</summary>
public sealed class BlockDefinition
{
    public string Type { get; set; } = "";
    public string? If { get; set; }
    /// <summary>heading/paragraph: the text. image: unused.</summary>
    public string? Text { get; set; }
    /// <summary>heading level 1–3.</summary>
    public int Level { get; set; } = 1;
    public bool Bold { get; set; }
    public string? Align { get; set; }
    public float? FontSize { get; set; }
    /// <summary>list: data path of an array (items rendered with their own text template in <see cref="Text"/>, e.g. <c>{{ item.name }}</c>) or fixed <see cref="Items"/>.</summary>
    public string? Each { get; set; }
    public List<string>? Items { get; set; }
    /// <summary>table: data path of the row array.</summary>
    public string? Rows { get; set; }
    public List<ColumnDefinition>? Columns { get; set; }
    /// <summary>keyvalue: label/value template pairs.</summary>
    public List<KeyValueDefinition>? Pairs { get; set; }
    /// <summary>image: <c>data:image/png;base64,…</c> (a Scriban template, so it may come from the data) or a Silo object id via <see cref="Silo"/>.</summary>
    public string? Src { get; set; }
    public string? Silo { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
    /// <summary>spacer: points.</summary>
    public float Size { get; set; } = 12;
}

public sealed class KeyValueDefinition { public string Label { get; set; } = ""; public string Value { get; set; } = ""; }

/// <summary>A column of a table, sheet or CSV. <see cref="Path"/> is relative to the row (<c>customer.name</c>); <see cref="Format"/> is a .NET format string for numbers/dates (e.g. <c>N2</c>, <c>yyyy-MM-dd</c>; in XLSX an Excel number format such as <c>#,##0.00</c>).</summary>
public sealed class ColumnDefinition
{
    public string Header { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Format { get; set; }
    /// <summary>Relative width (PDF) or characters (XLSX).</summary>
    public float? Width { get; set; }
    /// <summary>text (default), number, date, bool.</summary>
    public string Type { get; set; } = "text";
    public string? Align { get; set; }
}

public sealed class WorkbookDefinition
{
    public List<SheetDefinition> Sheets { get; set; } = [];
}

public sealed class SheetDefinition
{
    public string Name { get; set; } = "Sheet1";
    public string? Title { get; set; }
    /// <summary>Data path of the row array.</summary>
    public string Rows { get; set; } = "";
    public List<ColumnDefinition> Columns { get; set; } = [];
    public bool FreezeHeader { get; set; } = true;
    public bool AutoFilter { get; set; } = true;
}

public sealed class CsvDefinition
{
    public string Rows { get; set; } = "";
    public List<ColumnDefinition> Columns { get; set; } = [];
    public char Delimiter { get; set; } = ',';
    public bool IncludeHeader { get; set; } = true;
    /// <summary>Prefix cells that start with <c>= + - @</c> with an apostrophe so spreadsheets don't run them as formulas.</summary>
    public bool SafeForSpreadsheets { get; set; } = true;
}

internal static class KilnJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static T Parse<T>(string json, string what) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Options) ?? throw new TemplateException($"The {what} template is empty."); }
        catch (JsonException ex) { throw new TemplateException($"The {what} template is not valid: {ex.Message}"); }
    }
}

// ---- errors ----------------------------------------------------------------------------------------------------------

public class KilnException(string message, Exception? inner = null) : Exception(message, inner);
/// <summary>The template (or its definition) is invalid or too expensive to render.</summary>
public sealed class TemplateException(string message, Exception? inner = null) : KilnException(message, inner);
public sealed class TemplateNotFoundException(string key, OutputFormat? format = null) : KilnException(format is null ? $"No template '{key}'." : $"No {format} template '{key}'.");
