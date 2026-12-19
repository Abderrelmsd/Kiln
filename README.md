# Kiln

Turns a template plus data into **HTML, PDF, XLSX, CSV or PNG**. It uses Scriban for text, QuestPDF for documents and images, and ClosedXML for spreadsheets. Tenants can upload their own templates; the template files live in Silo and their versions are tracked in Bedrock.

Use it for invoices, receipts, reports, exports and any document your customers want customised.

## Install

```bash
dotnet add package Abderrelmsd.Kiln
```

## Quick start

```csharp
services.AddKiln(o => o.PdfLicense = QuestPdfLicense.Community);      // needs Silo and Bedrock for tenant templates; AddKilnBedrockData() for durable references
services.AddKilnTemplate("receipt", OutputFormat.Html, "<p>Thanks {{ customer.name }}!</p>");   // a built-in template

// a tenant uploads a PDF template: a JSON document definition whose text fields are Scriban
await templates.PutAsync(new TemplateUpload { Key = "invoice", Format = OutputFormat.Pdf, Content = """
{ "pageSize": "A4", "footer": "{{ customer.name }}",
  "blocks": [ { "type": "heading", "text": "Invoice {{ number }}" },
              { "type": "table", "rows": "items", "columns": [ { "header": "Item", "path": "name", "width": 3 }, { "header": "Price", "path": "price", "type": "number", "format": "N2" } ] },
              { "type": "paragraph", "text": "Total {{ total }}", "align": "right", "bold": true } ] }
""" });

RenderedFile pdf  = await kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Pdf,  TemplateKey = "invoice", Data = invoiceJson, Locale = "fr-FR" });
RenderedFile xlsx = await kiln.RenderAsync(new RenderRequest { Format = OutputFormat.Xlsx, InlineTemplate = workbookJson, Data = data });
```

`RenderedFile` holds the bytes, the content type and a file name.

## What a template is

It depends on the format.
- **HTML:** Scriban text.
- **CSV, XLSX, PDF and PNG:** small declarative JSON *definitions*: `CsvDefinition` (columns over a data path), `WorkbookDefinition` (sheets, columns, formats) and `DocumentDefinition` (page setup, header and footer, and blocks: heading, paragraph, list, table, keyvalue, image, spacer, line, pagebreak).

Every text field inside a definition is itself a Scriban template, and a block can carry an `if`. Definitions are data, so tenants can upload, version and validate them without shipping code. An HTML-to-PDF converter was rejected because it would need a browser engine.

There is one renderer per format (`IRenderer<TOutput>`) behind the `IKiln` facade. Inject a renderer directly when you need its typed output, for example page or sheet counts.

## Tenant templates

Each `PutAsync` first checks that the template parses and passes structural checks, so nothing invalid is stored. It then uploads the body to Silo (malware scan, optional encryption, owner-tagged `kiln-template`) and records an immutable version row (`kiln_templates`, RLS-protected). Rendering resolves: the tenant's template (latest, or a pinned version) then a built-in template, otherwise `TemplateNotFoundException`. Deleting removes every version and purges the Silo bodies. Built-ins registered with `AddKilnTemplate` are overridden per tenant by key and format.

## Security

- **Scriban is sandboxed**, because tenants write templates. Data becomes plain script objects, so no .NET types can be reflected into. There is no template loader (`include` fails). Loops, recursion, output and regex time are bounded, templates are size-limited, and each render has a timeout. A data key that collides with a built-in (`date`, `math`, `string`) never hides it; every top-level key is also reachable as `data.<key>`. Errors (syntax, null dereference, limits) surface as `TemplateException` with the location.
- **HTML output is escaped by default.** All string values are HTML-encoded, and the raw originals are opt-in through `raw.<path>`. PDF, CSV and XLSX are not HTML and are not escaped.
- **Spreadsheets are formula-safe.** XLSX cells are written with real types and never as formulas, so data starting with `=` stays text. CSV prefixes such cells with an apostrophe (`SafeForSpreadsheets`, default on) and quotes correctly. Sheet names are sanitized and de-duplicated.
- **Images cannot cause SSRF.** PDF and PNG images are inline `data:image/...;base64` URIs or Silo objects of the *current tenant* (scanned and tenant-checked through Silo). http(s) URLs are never fetched. Only PNG and JPEG (checked by magic bytes) up to `MaxImageBytes`.

## Limits

Bounded on template size, blocks, PDF table rows, XLSX and CSV rows, image size, output size and render time. QuestPDF runs off the calling thread but cannot be interrupted mid-page, so the timeout is a guard, not a kill switch.

## Locale and fonts

Numbers and dates use the request's `Locale` (BCP-47) or `DefaultLocale`; a malformed locale is rejected. Fonts are QuestPDF's defaults. Custom fonts are a host concern (`QuestPDF.Drawing.FontManager`).

## Licensing

QuestPDF is free under its Community licence for qualifying organizations and paid otherwise. `KilnOptions.PdfLicense` sets it (default `Community`): choose the licence that applies to your company. ClosedXML (MIT) and Scriban (BSD-2) carry no such condition.

## Configuration

Section `Kiln`.

| Option | Default | Meaning |
|---|---|---|
| `PdfLicense` | `Community` | QuestPDF licence |
| `MaxTemplateBytes` | `512 KB` | Largest template |
| `MaxOutputBytes` | `50 MB` | Largest output |
| `MaxBlocks` | `1000` | Blocks in a document |
| `MaxPdfTableRows` / `MaxXlsxRows` / `MaxCsvRows` | `5,000` / `200,000` / `1,000,000` | Row limits |
| `MaxImageBytes` | `5 MB` | Largest embedded image |
| `TemplateLoopLimit` / `TemplateRecursionLimit` | `100,000` / `50` | Scriban limits |
| `RenderTimeout` | `30 s` | Time allowed for one render |
| `DefaultLocale` | `en-US` | Locale when the request gives none |
| `PngDpi` | `144` | Resolution of PNG output |

## Depends on

Silo, Bedrock.

## E-invoices (EN 16931)

`Kiln.EInvoicing` writes an `EInvoice` (business terms, BT/BG numbers in the docs) as UBL 2.1 under Peppol BIS Billing 3.0,
the EN 16931 CIUS most operators accept, and checks the core business rules that need no code lists.

```csharp
var problems = En16931.Validate(invoice);     // BR-02, BR-CO-15, BR-AE-10, ... (empty when it passes)
byte[] xml = Ubl.Write(invoice);              // Invoice, or CreditNote for 381 and the other credit types
string name = Ubl.FileName(invoice);          // invoice-2026-0042.xml
```

The operator's own validation (full Schematron with code lists) runs where the document is sent.

## SEPA payment files (ISO 20022)

`Kiln.Payments` writes credit transfers in euros as `pain.001.001.09`, the file business internet banks take.

```csharp
var problems = Sepa.Problems(file);           // what a bank would refuse, in words (empty when it can be written)
byte[] xml = Sepa.Write(file);                // one account, one day, any number of payments
```

A file made again with the same id stays the same file, so a bank can refuse a second upload. IBAN check digits are the caller's
(Weave's `Iban`). The bank's own checks run when the file is uploaded.

`PaymentReference` makes and checks reference numbers (Estonian and Finnish, and ISO 11649 `RF`). Send a reference as structured only when
`IsValid` says so: banks refuse a payment whose reference number fails its check.

## XBRL instances

```csharp
var report = new XbrlReport(schemaRef, taxonomyNamespace, "tx", registerScheme, registryCode, "EUR",
    start, end, priorStart, priorEnd, [new XbrlFact("Cash", XbrlPeriod.CurrentInstant, 1234.50m)]);
var problems = Xbrl.Problems(report);   // what makes it unwritable, in words
byte[] xml = Xbrl.Write(report);        // XBRL 2.1: schemaRef, one context per period used, one currency unit, the facts
```

Kiln writes the instance's shape; which concepts a register takes and their names come from its taxonomy and are the caller's data.
