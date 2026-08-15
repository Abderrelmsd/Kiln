using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Bedrock;
using Silo;

namespace Kiln;

public sealed class RenderRequest
{
    public required OutputFormat Format { get; init; }
    /// <summary>A tenant template (latest version unless <see cref="Version"/>), else a built-in one.</summary>
    public string? TemplateKey { get; init; }
    public int? Version { get; init; }
    /// <summary>Render this definition directly instead of a stored template (previews, one-offs). Same validation and limits apply.</summary>
    public string? InlineTemplate { get; init; }
    public JsonNode? Data { get; init; }
    /// <summary>BCP-47 culture for numbers and dates (default: the configured default locale).</summary>
    public string? Locale { get; init; }
    public string? FileName { get; init; }
    /// <summary>PNG only: which page (0-based); default 0.</summary>
    public int Page { get; init; }
}

public interface IKiln
{
    /// <exception cref="TemplateNotFoundException"/><exception cref="TemplateException"/>
    Task<RenderedFile> RenderAsync(RenderRequest request, CancellationToken cancellationToken = default);
}

internal sealed class KilnService(IKilnTemplates templates, IRenderer<HtmlOutput> html, IRenderer<PdfOutput> pdf, IRenderer<XlsxOutput> xlsx, IRenderer<CsvOutput> csv, IRenderer<ImageOutput> png,
    ITemplateEngine engine, IServiceProvider sp, ITenantContext tenant, IOptions<KilnOptions> options) : IKiln
{
    private readonly KilnOptions _o = options.Value;

    public async Task<RenderedFile> RenderAsync(RenderRequest r, CancellationToken ct = default)
    {
        if ((r.TemplateKey is null) == (r.InlineTemplate is null)) throw new KilnException("Give either a TemplateKey or an InlineTemplate.");
        var culture = CultureFor(r.Locale);

        string body;
        if (r.InlineTemplate is not null)
        {
            TemplateValidator.Validate(r.Format, r.InlineTemplate, engine, _o);
            body = r.InlineTemplate;
        }
        else body = await templates.ReadContentAsync(r.TemplateKey!, r.Format, r.Version, ct) ?? throw new TemplateNotFoundException(r.TemplateKey!, r.Format);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_o.RenderTimeout);
        var input = new RenderInput(body, r.Data, culture) { ImageLoader = ImageLoader };
        try
        {
            var name = r.FileName ?? $"{r.TemplateKey ?? "document"}.{Formats.Extension(r.Format)}";
            return r.Format switch
            {
                OutputFormat.Html => Wrap((await html.RenderAsync(input, timeout.Token)).Html, r.Format, name),
                OutputFormat.Csv => Wrap((await csv.RenderAsync(input, timeout.Token)).Csv, r.Format, name),
                OutputFormat.Pdf => new RenderedFile((await pdf.RenderAsync(input, timeout.Token)).Bytes, Formats.ContentType(r.Format), name, r.Format),
                OutputFormat.Xlsx => new RenderedFile((await xlsx.RenderAsync(input, timeout.Token)).Bytes, Formats.ContentType(r.Format), name, r.Format),
                OutputFormat.Png => Page(await png.RenderAsync(input, timeout.Token), r.Page, name),
                _ => throw new KilnException($"Unsupported format {r.Format}."),
            };
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested) { throw new TemplateException($"Rendering took longer than {_o.RenderTimeout}."); }
    }

    private static RenderedFile Wrap(string text, OutputFormat f, string name) => new(new UTF8Encoding(false).GetBytes(text), Formats.ContentType(f), name, f);

    private static RenderedFile Page(ImageOutput o, int page, string name)
        => page < 0 || page >= o.Pages.Count ? throw new KilnException($"The document has {o.Pages.Count} page(s); page {page} does not exist.") : new RenderedFile(o.Pages[page], Formats.ContentType(OutputFormat.Png), name, OutputFormat.Png);

    private CultureInfo CultureFor(string? locale)
    {
        try { return CultureInfo.GetCultureInfo(locale ?? _o.DefaultLocale); }
        catch (CultureNotFoundException) { throw new KilnException($"'{locale}' is not a known locale."); }
    }

    private async Task<byte[]?> ImageLoader(Guid id, CancellationToken ct)
    {
        if (tenant.TenantId is null || sp.GetService(typeof(ISilo)) is not ISilo silo) return null;
        await using var read = await silo.OpenReadAsync(id, ct);
        if (read is null) return null;
        using var ms = new MemoryStream();
        await read.Content.CopyToAsync(ms, ct);
        return ms.Length > _o.MaxImageBytes ? throw new TemplateException($"Image {id} exceeds {_o.MaxImageBytes} bytes.") : ms.ToArray();
    }
}
