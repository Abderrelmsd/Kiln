using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Kiln;

/// <summary>Turns a <see cref="DocumentDefinition"/> into a QuestPDF document. Shared by the PDF and PNG renderers.</summary>
internal sealed class DocumentBuilder(ITemplateEngine engine, IOptions<KilnOptions> options)
{
    private readonly KilnOptions _o = SetLicense(options.Value);

    /// <summary>QuestPDF's licence is process-wide; set it when the first document builder is created.</summary>
    private static KilnOptions SetLicense(KilnOptions o)
    {
        QuestPDF.Settings.License = o.PdfLicense switch
        {
            QuestPdfLicense.Professional => LicenseType.Professional,
            QuestPdfLicense.Enterprise => LicenseType.Enterprise,
            _ => LicenseType.Community,
        };
        return o;
    }

    public async Task<QuestPDF.Infrastructure.IDocument> BuildAsync(RenderInput input, CancellationToken ct)
    {
        var def = KilnJson.Parse<DocumentDefinition>(input.Template, "document");
        if (def.Blocks.Count > _o.MaxBlocks) throw new TemplateException($"More than {_o.MaxBlocks} blocks.");

        // resolve everything that needs the template engine or I/O up front (QuestPDF's composition callbacks are synchronous)
        var prepared = new List<Prepared>();
        var tableRows = 0;
        foreach (var b in def.Blocks)
        {
            ct.ThrowIfCancellationRequested();
            if (b.If is not null && !engine.IsTruthy(b.If, input.Data, ct)) continue;
            var p = new Prepared(b);
            switch (b.Type)
            {
                case "heading" or "paragraph": p.Text = Render(b.Text ?? "", input, ct); break;
                case "list":
                    p.Items = b.Each is not null
                        ? [.. DataPaths.Rows(input.Data, b.Each).Select(item => engine.Render(b.Text ?? "{{ item }}", new JsonObject { ["item"] = item?.DeepClone(), ["root"] = input.Data?.DeepClone() }, false, input.Culture, ct))]
                        : [.. (b.Items ?? []).Select(i => Render(i, input, ct))];
                    break;
                case "table":
                    if (b.Columns is not { Count: > 0 }) throw new TemplateException("A table block needs columns.");
                    p.Headers = [.. b.Columns.Select(c => Render(c.Header, input, ct))];
                    p.Rows = [.. DataPaths.Rows(input.Data, b.Rows).Select(row => b.Columns.Select(c => DataPaths.Display(DataPaths.Read(row, c.Path), c.Format, c.Type, input.Culture)).ToArray())];
                    tableRows += p.Rows.Count;
                    if (tableRows > _o.MaxPdfTableRows) throw new TemplateException($"More than {_o.MaxPdfTableRows} table rows in one document.");
                    break;
                case "keyvalue": p.Pairs = [.. (b.Pairs ?? []).Select(x => (Render(x.Label, input, ct), Render(x.Value, input, ct)))]; break;
                case "image": p.Image = await LoadImageAsync(b, input, ct); break;
                case "spacer" or "line" or "pagebreak": break;
                default: throw new TemplateException($"Unknown block type '{b.Type}'. Use heading, paragraph, list, table, keyvalue, image, spacer, line or pagebreak.");
            }
            prepared.Add(p);
        }
        var header = def.Header is null ? null : Render(def.Header, input, ct);
        var footer = def.Footer is null ? null : Render(def.Footer, input, ct);
        var title = def.Title is null ? null : Render(def.Title, input, ct);

        return Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(Size(def.PageSize, def.Landscape));
                page.Margin(def.Margin);
                page.DefaultTextStyle(x => x.FontSize(10));
                if (header is not null) page.Header().PaddingBottom(8).Text(header).FontSize(9).FontColor(Colors.Grey.Darken1);
                page.Content().Column(col => { col.Spacing(6); foreach (var p in prepared) Compose(col, p, def); });
                if (footer is not null || def.PageNumbers)
                    page.Footer().PaddingTop(8).Row(row =>
                    {
                        row.RelativeItem().Text(footer ?? "").FontSize(8).FontColor(Colors.Grey.Darken1);
                        if (def.PageNumbers) row.AutoItem().Text(t => { t.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1)); t.Span("Page "); t.CurrentPageNumber(); t.Span(" / "); t.TotalPages(); });
                    });
            });
        }).WithMetadata(new DocumentMetadata { Title = title ?? "", Producer = "Kiln", CreationDate = DateTimeOffset.UtcNow });
    }

    private sealed class Prepared(BlockDefinition block)
    {
        public BlockDefinition Block { get; } = block;
        public string? Text; public List<string>? Items; public List<string>? Headers; public List<string[]>? Rows; public List<(string, string)>? Pairs; public byte[]? Image;
    }

    private string Render(string template, RenderInput input, CancellationToken ct) => template.Contains("{{") || template.Contains("{%") ? engine.Render(template, input.Data, false, input.Culture, ct) : template;

    private static void Compose(ColumnDescriptor col, Prepared p, DocumentDefinition def)
    {
        var b = p.Block;
        switch (b.Type)
        {
            case "heading":
            {
                var size = b.FontSize ?? b.Level switch { 1 => 22, 2 => 16, _ => 13 };
                Align(col.Item(), b.Align).Text(p.Text).FontSize(size).Bold();
                break;
            }
            case "paragraph":
            {
                var t = Align(col.Item(), b.Align).Text(p.Text);
                if (b.FontSize is { } fs) t.FontSize(fs);
                if (b.Bold) t.Bold();
                break;
            }
            case "list":
                col.Item().Column(c => { c.Spacing(2); foreach (var item in p.Items!) c.Item().Row(r => { r.ConstantItem(14).Text("•"); r.RelativeItem().Text(item); }); });
                break;
            case "table":
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(c => { foreach (var cd in b.Columns!) c.RelativeColumn(cd.Width ?? 1); });
                    t.Header(h => { foreach (var (hd, cd) in p.Headers!.Zip(b.Columns!)) Cell(h.Cell().Background(Colors.Grey.Lighten3).BorderBottom(1).Padding(3), cd.Align).Text(hd).Bold(); });
                    foreach (var row in p.Rows!)
                        for (var i = 0; i < row.Length; i++) Cell(t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3), b.Columns![i].Align ?? (b.Columns[i].Type is "number" ? "right" : null)).Text(row[i]);
                });
                break;
            case "keyvalue":
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(1); c.RelativeColumn(2); });
                    foreach (var (k, v) in p.Pairs!) { t.Cell().Padding(2).Text(k).Bold(); t.Cell().Padding(2).Text(v); }
                });
                break;
            case "image":
            {
                var box = col.Item();
                if (b.Width is { } w) box = box.Width(w);
                if (b.Height is { } h) box = box.Height(h);
                if (p.Image is not null) box.Image(p.Image).FitArea();
                break;
            }
            case "spacer": col.Item().Height(b.Size); break;
            case "line": col.Item().LineHorizontal(1).LineColor(Colors.Grey.Medium); break;
            case "pagebreak": col.Item().PageBreak(); break;
        }
    }

    private static IContainer Align(IContainer c, string? a) => a switch { "center" => c.AlignCenter(), "right" => c.AlignRight(), _ => c };
    private static IContainer Cell(IContainer c, string? a) => Align(c, a);

    private async Task<byte[]?> LoadImageAsync(BlockDefinition b, RenderInput input, CancellationToken ct)
    {
        byte[]? bytes = null;
        if (b.Silo is not null)
        {
            var id = Guid.TryParse(Render(b.Silo, input, ct), out var g) ? g : throw new TemplateException("An image's silo id must be a GUID.");
            bytes = input.ImageLoader is null ? throw new TemplateException("This render has no access to stored images.") : await input.ImageLoader(id, ct);
            if (bytes is null) throw new TemplateException($"Image {id} was not found.");
        }
        else if (b.Src is not null)
        {
            var src = Render(b.Src, input, ct).Trim();
            const string marker = ";base64,";
            var at = src.IndexOf(marker, StringComparison.Ordinal);
            if (!src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || at < 0) throw new TemplateException("Images must be data:image/…;base64 URIs or Silo objects — remote URLs are never fetched.");
            try { bytes = Convert.FromBase64String(src[(at + marker.Length)..]); } catch (FormatException) { throw new TemplateException("The image data is not valid base64."); }
        }
        if (bytes is null) return null;
        if (bytes.Length > _o.MaxImageBytes) throw new TemplateException($"An image exceeds {_o.MaxImageBytes} bytes.");
        var png = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        var jpg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8;
        if (!png && !jpg) throw new TemplateException("Only PNG and JPEG images are supported.");
        return bytes;
    }

    private static PageSize Size(string name, bool landscape)
    {
        var size = name.ToUpperInvariant() switch
        {
            "A3" => PageSizes.A3, "A4" => PageSizes.A4, "A5" => PageSizes.A5, "LETTER" => PageSizes.Letter, "LEGAL" => PageSizes.Legal,
            _ => throw new TemplateException($"Unknown page size '{name}'. Use A3, A4, A5, Letter or Legal."),
        };
        return landscape ? size.Landscape() : size;
    }
}

internal sealed class PdfRenderer(DocumentBuilder builder, IOptions<KilnOptions> options) : IRenderer<PdfOutput>
{
    public OutputFormat Format => OutputFormat.Pdf;

    public async Task<PdfOutput> RenderAsync(RenderInput input, CancellationToken ct = default)
    {
        var doc = await builder.BuildAsync(input, ct);
        var bytes = await Task.Run(() => doc.GeneratePdf(), ct);
        if (bytes.Length > options.Value.MaxOutputBytes) throw new TemplateException("The PDF exceeds the output size limit.");
        return new PdfOutput(bytes, CountPages(bytes));
    }

    /// <summary>Counts <c>/Type /Page</c> objects (not <c>/Pages</c>) — good enough for the PDFs Skia writes.</summary>
    internal static int CountPages(byte[] pdf)
    {
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        return System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page(?![s\w])").Count;
    }
}

internal sealed class ImageRenderer(DocumentBuilder builder, IOptions<KilnOptions> options) : IRenderer<ImageOutput>
{
    public OutputFormat Format => OutputFormat.Png;

    public async Task<ImageOutput> RenderAsync(RenderInput input, CancellationToken ct = default)
    {
        var doc = await builder.BuildAsync(input, ct);
        var pages = await Task.Run(() => doc.GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = options.Value.PngDpi }).ToList(), ct);
        if (pages.Sum(p => (long)p.Length) > options.Value.MaxOutputBytes) throw new TemplateException("The images exceed the output size limit.");
        return new ImageOutput(pages);
    }
}
