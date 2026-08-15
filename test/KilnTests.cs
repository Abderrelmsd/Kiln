using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Bedrock;
using Cipher;
using Kiln.Data;
using Silo;
using Silo.Data;

namespace Kiln.Tests;

internal sealed class InMemorySiloDb(InMemoryDatabaseRoot root, string name, ITenantContext ambient) : ISiloDbFactory
{
    public SiloDb CreateTenant() => new(new DbContextOptionsBuilder<SiloDb>().UseInMemoryDatabase(name, root).AddInterceptors(new TenantSaveChangesInterceptor(ambient)).Options, ambient);
    public SiloDb CreateSystem() => new(new DbContextOptionsBuilder<SiloDb>().UseInMemoryDatabase(name, root).AddInterceptors(new TenantSaveChangesInterceptor(FixedTenantContext.System)).Options, FixedTenantContext.System);
}

internal sealed class InMemoryKilnDb(InMemoryDatabaseRoot root, string name, ITenantContext ambient) : IKilnDbFactory
{
    public KilnDb CreateTenant() => new(new DbContextOptionsBuilder<KilnDb>().UseInMemoryDatabase(name, root).AddInterceptors(new TenantSaveChangesInterceptor(ambient)).Options, ambient);
}

public sealed class Env : IAsyncDisposable
{
    public ServiceProvider Sp { get; }
    public IKiln Kiln => Sp.GetRequiredService<IKiln>();
    public IKilnTemplates Templates => Sp.GetRequiredService<IKilnTemplates>();
    public ISilo Silo => Sp.GetRequiredService<ISilo>();
    public ITenantContextAccessor Tenants => Sp.GetRequiredService<ITenantContextAccessor>();

    public Env(Action<IServiceCollection>? more = null, Action<KilnOptions>? configure = null, bool ef = false)
    {
        var s = new ServiceCollection();
        s.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
        var ambient = new AmbientTenantContext();
        s.AddSingleton(ambient); s.AddSingleton<ITenantContextAccessor>(ambient); s.AddSingleton<ITenantContext>(ambient);
        s.AddCipher();
        s.AddSingleton<ISiloDbFactory>(new InMemorySiloDb(new InMemoryDatabaseRoot(), Guid.NewGuid().ToString(), ambient));
        s.AddSilo(); s.AddSiloInMemory();
        if (ef) { s.AddSingleton<IKilnDbFactory>(new InMemoryKilnDb(new InMemoryDatabaseRoot(), Guid.NewGuid().ToString(), ambient)); s.AddSingleton<IKilnTemplateIndex, EfKilnTemplateIndex>(); }
        s.AddKiln(configure);
        more?.Invoke(s);
        Sp = s.BuildServiceProvider();
    }

    public ValueTask DisposeAsync() => Sp.DisposeAsync();

    public static JsonNode Invoice() => JsonNode.Parse("""
    {
      "number": "INV-2026-001", "date": "2026-03-15T00:00:00Z", "paid": false,
      "customer": { "name": "Ada <Lovelace> & Co", "email": "ada@example.com", "address": "1 Analytical St" },
      "items": [
        { "sku": "A-1", "name": "Difference engine", "qty": 2, "price": 1500.5 },
        { "sku": "B-2", "name": "Punch cards (box)", "qty": 10, "price": 12.25 },
        { "sku": "C-3", "name": "=HYPERLINK(\"http://evil\")", "qty": 1, "price": 0 }
      ],
      "total": 3123.5, "notes": "<script>alert(1)</script>"
    }
    """)!;

    public static readonly string InvoicePdf = """
    {
      "pageSize": "A4", "title": "Invoice {{ number }}", "header": "Invoice {{ number }}", "footer": "{{ customer.name }}",
      "blocks": [
        { "type": "heading", "text": "Invoice {{ number }}", "level": 1 },
        { "type": "keyvalue", "pairs": [ { "label": "Customer", "value": "{{ customer.name }}" }, { "label": "Date", "value": "{{ data.date | date.parse | date.to_string '%Y-%m-%d' }}" } ] },
        { "type": "spacer", "size": 10 },
        { "type": "table", "rows": "items", "columns": [
            { "header": "SKU", "path": "sku", "width": 1 }, { "header": "Item", "path": "name", "width": 3 },
            { "header": "Qty", "path": "qty", "type": "number", "format": "N0", "width": 1 }, { "header": "Price", "path": "price", "type": "number", "format": "N2", "width": 1 } ] },
        { "type": "line" },
        { "type": "paragraph", "text": "Total: {{ total }}", "bold": true, "align": "right" },
        { "type": "paragraph", "text": "PAID", "if": "paid" },
        { "type": "list", "each": "items", "text": "{{ item.qty }} x {{ item.name }}" }
      ]
    }
    """;
}

public class HtmlTests
{
    [Fact]
    public async Task Scriban_templates_render_data_loops_conditions_and_filters()
    {
        await using var env = new Env();
        var html = await env.Kiln.RenderAsync(new RenderRequest
        {
            Format = OutputFormat.Html, Data = Env.Invoice(),
            InlineTemplate = "<h1>{{ number }}</h1>{{ for i in items }}<li>{{ i.name | string.upcase }} x{{ i.qty }}</li>{{ end }}{{ if !paid }}<p>Unpaid: {{ total | math.round 1 }}</p>{{ end }}",
        });
        var text = Encoding.UTF8.GetString(html.Content);
        Assert.Equal("text/html; charset=utf-8", html.ContentType);
        Assert.Contains("<h1>INV-2026-001</h1>", text);
        Assert.Contains("<li>DIFFERENCE ENGINE x2</li>", text);
        Assert.Contains("<p>Unpaid: 3123.5</p>", text);
    }

    [Fact]
    public async Task Html_output_escapes_data_by_default_and_raw_is_an_explicit_opt_out()
    {
        await using var env = new Env();
        var data = Env.Invoice();
        var safe = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, Data = data, InlineTemplate = "<p>{{ customer.name }}</p><p>{{ notes }}</p>" });
        var text = Encoding.UTF8.GetString(safe.Content);
        Assert.Contains("Ada &lt;Lovelace&gt; &amp; Co", text);
        Assert.DoesNotContain("<script>", text);

        var raw = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, Data = data, InlineTemplate = "{{ raw.customer.name }}" });
        Assert.Equal("Ada <Lovelace> & Co", Encoding.UTF8.GetString(raw.Content));
    }

    [Fact]
    public async Task The_sandbox_blocks_includes_runaway_loops_and_dotnet_access()
    {
        await using var env = new Env(configure: o => { o.TemplateLoopLimit = 1000; o.MaxTemplateBytes = 2048; });
        async Task<string> Run(string t, JsonNode? data = null)
            => Encoding.UTF8.GetString((await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, InlineTemplate = t, Data = data })).Content);

        await Assert.ThrowsAsync<TemplateException>(() => Run("{{ include '/etc/passwd' }}"));                                    // no template loader
        await Assert.ThrowsAsync<TemplateException>(() => Run("{{ for i in 1..1000000 }}x{{ end }}"));                             // loop limit
        await Assert.ThrowsAsync<TemplateException>(() => Run("{{ if }}"));                                                        // syntax error
        await Assert.ThrowsAsync<TemplateException>(() => Run(new string('a', 5000)));                                             // size limit
        Assert.DoesNotContain("System.", await Run("{{ customer.GetType }}{{ customer.name.GetType }}", Env.Invoice()));                     // plain script objects: no reflection into .NET types
        Assert.Equal("", await Run("{{ missing }}"));                                                                              // an absent value renders empty
        var nullDeref = await Assert.ThrowsAsync<TemplateException>(() => Run("{{ missing.deeply.nested }}"));                     // digging into it is reported clearly
        Assert.Contains("missing.deeply", nullDeref.Message);
    }

    [Fact]
    public async Task Locale_drives_number_and_date_formatting()
    {
        await using var env = new Env();
        var data = JsonNode.Parse("""{"n":1234567.891,"d":"2026-03-15T00:00:00Z"}""")!;
        string Render(string? locale) => Encoding.UTF8.GetString(env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, Data = data, Locale = locale, InlineTemplate = "{{ n | math.format 'N2' }}" }).Result.Content);
        Assert.Equal("1,234,567.89", Render("en-US"));
        Assert.Equal("1 234 567,89", Render("fr-FR").Replace(" ", " ").Replace(" ", " "));
        await Assert.ThrowsAsync<KilnException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, InlineTemplate = "x", Locale = "!! not a locale" }));
    }
}

public class CsvXlsxTests
{
    [Fact]
    public async Task Csv_is_rendered_from_rows_and_columns_with_escaping_and_formula_protection()
    {
        await using var env = new Env();
        var csv = await env.Kiln.RenderAsync(new RenderRequest
        {
            Format = OutputFormat.Csv, Data = Env.Invoice(), FileName = "items.csv",
            InlineTemplate = """{"rows":"items","columns":[{"header":"SKU","path":"sku"},{"header":"Item","path":"name"},{"header":"Qty","path":"qty"},{"header":"Line total","path":"price","type":"number","format":"N2"}]}""",
        });
        Assert.Equal("items.csv", csv.FileName);
        Assert.Equal("SKU,Item,Qty,Line total\r\nA-1,Difference engine,2,\"1,500.50\"\r\nB-2,Punch cards (box),10,12.25\r\nC-3,\"'=HYPERLINK(\"\"http://evil\"\")\",1,0.00\r\n", Encoding.UTF8.GetString(csv.Content));

        var semi = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Csv, Data = Env.Invoice(), InlineTemplate = """{"rows":"items","delimiter":";","includeHeader":false,"columns":[{"header":"x","path":"sku"},{"header":"y","path":"qty"}]}""" });
        Assert.Equal("A-1;2\r\nB-2;10\r\nC-3;1\r\n", Encoding.UTF8.GetString(semi.Content));
    }

    [Fact]
    public async Task Xlsx_workbooks_carry_typed_cells_never_formulas_and_multiple_sheets()
    {
        await using var env = new Env();
        var file = await env.Kiln.RenderAsync(new RenderRequest
        {
            Format = OutputFormat.Xlsx, Data = Env.Invoice(),
            InlineTemplate = """
            {"sheets":[
              {"name":"Items","title":"Invoice {{ number }}","rows":"items","columns":[
                {"header":"SKU","path":"sku"},{"header":"Item","path":"name","width":30},{"header":"Qty","path":"qty","type":"number"},{"header":"Price","path":"price","format":"#,##0.00"}]},
              {"name":"Customer: [info]","rows":"","columns":[{"header":"Name","path":"customer.name"}]}
            ]}
            """,
        });
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        Assert.Equal(["Items", "Customer info"], wb.Worksheets.Select(w => w.Name));                                   // forbidden sheet-name characters removed
        var ws = wb.Worksheet("Items");
        Assert.Equal("Invoice INV-2026-001", ws.Cell(1, 1).GetString());
        Assert.Equal(["SKU", "Item", "Qty", "Price"], Enumerable.Range(1, 4).Select(c => ws.Cell(3, c).GetString()));
        Assert.Equal(2, ws.Cell(4, 3).GetDouble());                                                                    // numbers stay numbers
        Assert.Equal(1500.5, ws.Cell(4, 4).GetDouble());
        Assert.Equal("#,##0.00", ws.Cell(4, 4).Style.NumberFormat.Format);
        var hostile = ws.Cell(6, 2);
        Assert.Equal("=HYPERLINK(\"http://evil\")", hostile.GetString());
        Assert.False(hostile.HasFormula);                                                                              // data that looks like a formula is stored as text
        Assert.True(ws.Cell(3, 1).Style.Font.Bold);
        Assert.Equal(3, ws.SheetView.SplitRow);                                                                        // header frozen
    }

    [Fact]
    public async Task Row_and_size_limits_and_bad_definitions_are_rejected()
    {
        await using var env = new Env(configure: o => { o.MaxCsvRows = 2; o.MaxXlsxRows = 2; });
        var data = Env.Invoice();
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Csv, Data = data, InlineTemplate = """{"rows":"items","columns":[{"header":"a","path":"sku"}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Xlsx, Data = data, InlineTemplate = """{"sheets":[{"rows":"items","columns":[{"header":"a","path":"sku"}]}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Csv, Data = data, InlineTemplate = """{"rows":"items","columns":[]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Csv, Data = data, InlineTemplate = "not json" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Xlsx, Data = data, InlineTemplate = """{"sheets":[]}""" }));
    }
}

public class PdfTests
{
    [Fact]
    public async Task A_document_definition_renders_to_a_pdf()
    {
        await using var env = new Env();
        var pdf = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, Data = Env.Invoice(), InlineTemplate = Env.InvoicePdf, FileName = "invoice.pdf" });
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf.Content, 0, 5));
        Assert.InRange(pdf.Length, 1500, 500_000);
        Assert.Equal(1, PdfRenderer.CountPages(pdf.Content));
    }

    [Fact]
    public async Task Long_tables_paginate_and_conditional_blocks_are_skipped()
    {
        await using var env = new Env();
        var rows = new JsonArray(Enumerable.Range(1, 200).Select(i => (JsonNode?)new JsonObject { ["n"] = i, ["text"] = $"Row number {i}" }).ToArray());
        var def = """{"blocks":[{"type":"heading","text":"Report"},{"type":"table","rows":"rows","columns":[{"header":"#","path":"n","type":"number","format":"N0"},{"header":"Text","path":"text","width":4}]},{"type":"paragraph","text":"never shown","if":"false"}]}""";
        var many = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, Data = new JsonObject { ["rows"] = rows }, InlineTemplate = def });
        Assert.True(PdfRenderer.CountPages(many.Content) >= 4);
        var few = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, Data = new JsonObject { ["rows"] = new JsonArray() }, InlineTemplate = def });
        Assert.Equal(1, PdfRenderer.CountPages(few.Content));
        Assert.True(many.Length > few.Length * 2);
    }

    [Fact]
    public async Task Page_setup_and_page_breaks_are_honoured()
    {
        await using var env = new Env();
        var two = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"pageSize":"Letter","landscape":true,"pageNumbers":false,"blocks":[{"type":"paragraph","text":"one"},{"type":"pagebreak"},{"type":"paragraph","text":"two"}]}""" });
        Assert.Equal(2, PdfRenderer.CountPages(two.Content));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"pageSize":"Tabloid","blocks":[{"type":"paragraph","text":"x"}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"hologram"}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[]}""" }));
    }

    [Fact]
    public async Task Pdf_limits_apply_to_blocks_and_table_rows()
    {
        await using var env = new Env(configure: o => { o.MaxBlocks = 3; o.MaxPdfTableRows = 5; });
        var rows = new JsonArray(Enumerable.Range(1, 10).Select(i => (JsonNode?)new JsonObject { ["n"] = i }).ToArray());
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, Data = new JsonObject { ["rows"] = rows }, InlineTemplate = """{"blocks":[{"type":"table","rows":"rows","columns":[{"header":"n","path":"n"}]}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"line"},{"type":"line"},{"type":"line"},{"type":"line"}]}""" }));
    }

    // a 1x1 PNG
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Fact]
    public async Task Images_come_from_data_uris_or_the_tenants_silo_and_remote_urls_are_never_fetched()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        var withData = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = $$"""{"blocks":[{"type":"image","src":"data:image/png;base64,{{Png}}","width":40,"height":40}]}""" });
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(withData.Content, 0, 4));

        var stored = await env.Silo.UploadAsync(new UploadRequest { FileName = "logo.png", ContentType = "image/png" }, new MemoryStream(Convert.FromBase64String(Png)));
        var fromSilo = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"image","silo":"{{ logo }}"}]}""", Data = new JsonObject { ["logo"] = stored.Id.ToString() } });
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(fromSilo.Content, 0, 4));

        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"image","src":"http://169.254.169.254/latest/meta-data"}]}""" }));
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"image","src":"data:image/png;base64,AAAA"}]}""" }));   // not an image
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = """{"blocks":[{"type":"image","silo":"not-a-guid"}]}""" }));
    }

    [Fact]
    public async Task A_silo_image_from_another_tenant_is_not_readable()
    {
        await using var env = new Env();
        Guid id;
        using (env.Tenants.Use("acme")) id = (await env.Silo.UploadAsync(new UploadRequest { FileName = "logo.png", ContentType = "image/png" }, new MemoryStream(Convert.FromBase64String(Png)))).Id;
        using var _ = env.Tenants.Use("globex");
        await Assert.ThrowsAsync<TemplateException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, InlineTemplate = $$"""{"blocks":[{"type":"image","silo":"{{id}}"}]}""" }));
    }

    [Fact]
    public async Task Documents_can_also_be_rendered_as_png_images()
    {
        await using var env = new Env();
        var png = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Png, Data = Env.Invoice(), InlineTemplate = Env.InvoicePdf });
        Assert.Equal("image/png", png.ContentType);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png.Content.Take(4));
        Assert.EndsWith(".png", png.FileName);
        await Assert.ThrowsAsync<KilnException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Png, Data = Env.Invoice(), InlineTemplate = Env.InvoicePdf, Page = 5 }));
    }
}

public class TemplateStoreTests
{
    [Fact]
    public async Task Custom_templates_are_versioned_stored_in_silo_and_rendered_by_key()
    {
        foreach (var ef in new[] { false, true })
        {
            await using var env = new Env(ef: ef);
            using var _ = env.Tenants.Use("acme");
            var v1 = await env.Templates.PutAsync(new TemplateUpload { Key = "welcome", Format = OutputFormat.Html, Content = "<p>Hello {{ name }} (v1)</p>", Description = "first", CreatedBy = "admin" });
            var v2 = await env.Templates.PutAsync(new TemplateUpload { Key = "welcome", Format = OutputFormat.Html, Content = "<p>Hello {{ name }} (v2)</p>" });
            Assert.Equal((1, 2), (v1.Version, v2.Version));

            var data = new JsonObject { ["name"] = "Ada" };
            Assert.Equal("<p>Hello Ada (v2)</p>", Encoding.UTF8.GetString((await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = "welcome", Data = data })).Content));
            Assert.Equal("<p>Hello Ada (v1)</p>", Encoding.UTF8.GetString((await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = "welcome", Version = 1, Data = data })).Content));
            Assert.Equal([1, 2], (await env.Templates.ListVersionsAsync("welcome", OutputFormat.Html)).Select(t => t.Version));
            Assert.Equal("<p>Hello {{ name }} (v1)</p>", await env.Templates.ReadContentAsync("welcome", OutputFormat.Html, 1));

            // the same key can exist per format
            await env.Templates.PutAsync(new TemplateUpload { Key = "welcome", Format = OutputFormat.Csv, Content = """{"rows":"items","columns":[{"header":"a","path":"a"}]}""" });
            Assert.Equal(2, (await env.Templates.ListAsync()).Count);
            Assert.Equal(3, (await env.Silo.FindByOwnerAsync("kiln-template", "welcome")).Count);                          // every version's body is a Silo object
        }
    }

    [Fact]
    public async Task Templates_are_validated_before_they_are_stored()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        async Task Bad(OutputFormat f, string content, string key = "t") => await Assert.ThrowsAsync<TemplateException>(() => env.Templates.PutAsync(new TemplateUpload { Key = key, Format = f, Content = content }));
        await Bad(OutputFormat.Html, "{{ if }}");
        await Bad(OutputFormat.Pdf, "{ nope");
        await Bad(OutputFormat.Pdf, """{"blocks":[{"type":"hologram"}]}""");
        await Bad(OutputFormat.Pdf, """{"blocks":[{"type":"paragraph","text":"{{ if }}"}]}""");
        await Bad(OutputFormat.Xlsx, """{"sheets":[]}""");
        await Bad(OutputFormat.Csv, """{"columns":[]}""");
        await Bad(OutputFormat.Html, "   ");
        await Bad(OutputFormat.Html, "ok", key: "bad key!");
        Assert.Empty(await env.Templates.ListAsync());                                                                // nothing was stored
    }

    [Fact]
    public async Task Templates_are_isolated_per_tenant_and_built_ins_are_shared_but_overridable()
    {
        await using var env = new Env(s => s.AddKilnTemplate("receipt", OutputFormat.Html, "<p>Built-in receipt for {{ name }}</p>", "Standard receipt"));
        var data = new JsonObject { ["name"] = "X" };
        string Render(string key) => Encoding.UTF8.GetString(env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = key, Data = data }).Result.Content);

        using (env.Tenants.Use("acme"))
        {
            await env.Templates.PutAsync(new TemplateUpload { Key = "receipt", Format = OutputFormat.Html, Content = "<p>ACME receipt {{ name }}</p>" });
            await env.Templates.PutAsync(new TemplateUpload { Key = "private", Format = OutputFormat.Html, Content = "secret" });
            Assert.Equal("<p>ACME receipt X</p>", Render("receipt"));                                                 // the tenant's override wins
            Assert.Equal(["private", "receipt"], (await env.Templates.ListAsync()).Select(t => t.Key));
            Assert.All(await env.Templates.ListAsync(), t => Assert.False(t.BuiltIn));
        }
        using (env.Tenants.Use("globex"))
        {
            Assert.Equal("<p>Built-in receipt for X</p>", Render("receipt"));                                         // everyone else gets the built-in
            await Assert.ThrowsAsync<TemplateNotFoundException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = "private" }));
            var listed = await env.Templates.ListAsync();
            Assert.Equal([("receipt", true)], listed.Select(t => (t.Key, t.BuiltIn)));
            Assert.Null(await env.Templates.ReadContentAsync("private", OutputFormat.Html));
        }
        await Assert.ThrowsAsync<TemplateNotFoundException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = "receipt", Version = 3 }));
        Assert.Equal("<p>Built-in receipt for X</p>", Render("receipt"));                                             // built-ins render without any tenant
        await Assert.ThrowsAsync<TenantContextMissingException>(() => env.Templates.PutAsync(new TemplateUpload { Key = "x", Format = OutputFormat.Html, Content = "x" }));
    }

    [Fact]
    public async Task Deleting_a_template_removes_every_version_and_its_stored_bodies()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        await env.Templates.PutAsync(new TemplateUpload { Key = "t", Format = OutputFormat.Html, Content = "one" });
        await env.Templates.PutAsync(new TemplateUpload { Key = "t", Format = OutputFormat.Html, Content = "two" });
        Assert.Equal(2, (await env.Silo.FindByOwnerAsync("kiln-template", "t")).Count);

        Assert.True(await env.Templates.DeleteAsync("t", OutputFormat.Html));
        Assert.Empty(await env.Silo.FindByOwnerAsync("kiln-template", "t"));
        Assert.Null(await env.Templates.GetAsync("t", OutputFormat.Html));
        Assert.False(await env.Templates.DeleteAsync("t", OutputFormat.Html));
    }

    [Fact]
    public async Task A_stored_pdf_template_renders_with_data()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        await env.Templates.PutAsync(new TemplateUpload { Key = "invoice", Format = OutputFormat.Pdf, Content = Env.InvoicePdf });
        var pdf = await env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf, TemplateKey = "invoice", Data = Env.Invoice() });
        Assert.Equal("invoice.pdf", pdf.FileName);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf.Content, 0, 5));
    }

    [Fact]
    public async Task A_request_needs_exactly_one_template_source_and_options_are_validated()
    {
        await using var env = new Env();
        await Assert.ThrowsAsync<KilnException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html }));
        await Assert.ThrowsAsync<KilnException>(() => env.Kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Html, TemplateKey = "a", InlineTemplate = "b" }));

        var s = new ServiceCollection().AddLogging();
        s.AddKiln(o => { o.MaxOutputBytes = 1; o.DefaultLocale = "!! not a locale"; });
        var ex = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => s.BuildServiceProvider().GetRequiredService<Microsoft.Extensions.Options.IOptions<KilnOptions>>().Value);
        Assert.Equal(2, ex.Failures.Count());
    }
}
