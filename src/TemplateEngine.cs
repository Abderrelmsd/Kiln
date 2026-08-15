using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Scriban;
using Scriban.Parsing;
using Scriban.Runtime;
using Scriban.Syntax;

namespace Kiln;

/// <summary>Sandboxed Scriban. Templates only ever see the JSON data (turned into plain script objects) and Scriban's built-in functions: no .NET objects, no file includes, bounded loops and recursion.</summary>
public interface ITemplateEngine
{
    /// <summary>Renders a text/HTML template. With <paramref name="htmlEscape"/> every string value from the data is HTML-encoded, and the unescaped originals are available under <c>raw</c> (<c>{{ raw.notes }}</c>).</summary>
    string Render(string template, JsonNode? data, bool htmlEscape = false, System.Globalization.CultureInfo? culture = null, CancellationToken cancellationToken = default);

    /// <summary>Throws <see cref="TemplateException"/> if the template doesn't parse.</summary>
    void Validate(string template);

    /// <summary>True when the Scriban expression (e.g. <c>invoice.total &gt; 0</c>) evaluates truthy.</summary>
    bool IsTruthy(string expression, JsonNode? data, CancellationToken cancellationToken = default);
}

internal sealed class ScribanEngine(IOptions<KilnOptions> options) : ITemplateEngine
{
    private readonly KilnOptions _o = options.Value;

    public string Render(string template, JsonNode? data, bool htmlEscape = false, System.Globalization.CultureInfo? culture = null, CancellationToken ct = default)
    {
        var parsed = Parse(template);
        var context = Context(data, htmlEscape, culture, ct);
        try { return parsed.Render(context); }
        catch (ScriptRuntimeException ex) { throw new TemplateException($"Template error: {ex.Message}", ex); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or FormatException or OverflowException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TemplateException($"Template error: {ex.Message}", ex);
        }
    }

    public void Validate(string template) => Parse(template);

    public bool IsTruthy(string expression, JsonNode? data, CancellationToken ct = default)
    {
        var result = Render("{{ if " + expression + " }}1{{ end }}", data, false, null, ct);
        return result == "1";
    }

    private Template Parse(string template)
    {
        if (template.Length > _o.MaxTemplateBytes) throw new TemplateException($"The template is larger than {_o.MaxTemplateBytes} characters.");
        var t = Template.Parse(template);
        if (t.HasErrors) throw new TemplateException("Template syntax error: " + string.Join("; ", t.Messages.Where(m => m.Type == ParserMessageType.Error).Take(5).Select(m => $"{m.Message} (line {m.Span.Start.Line + 1})")));
        return t;
    }

    private TemplateContext Context(JsonNode? data, bool escape, System.Globalization.CultureInfo? culture, CancellationToken ct)
    {
        var globals = new ScriptObject();
        var root = ToScript(data, escape);
        globals["data"] = root;                                     // always reachable as `data.x`, even when the name collides with a built-in (date, math, string…)
        if (escape) globals["raw"] = ToScript(data, false);

        var context = new TemplateContext
        {
            LoopLimit = _o.TemplateLoopLimit, RecursiveLimit = _o.TemplateRecursionLimit, ObjectRecursionLimit = _o.TemplateRecursionLimit, LimitToString = 1_000_000, OutputLimit = _o.MaxOutputBytes,
            TemplateLoader = null,                       // no `include`
            EnableRelaxedMemberAccess = true, StrictVariables = false,
            CancellationToken = ct,
            RegexTimeOut = TimeSpan.FromMilliseconds(500),
        };
        // top-level data keys are also plain variables — except those that would hide a Scriban built-in (a `date` field must not break `date.to_string`)
        if (root is ScriptObject so) foreach (var kv in so) if (!context.BuiltinObject.ContainsKey(kv.Key) && kv.Key is not ("data" or "raw")) globals[kv.Key] = kv.Value;
        context.PushCulture(culture ?? System.Globalization.CultureInfo.GetCultureInfo(_o.DefaultLocale));
        context.PushGlobal(globals);
        return context;
    }

    private static object Number(string text)
        => long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l) ? l
         : decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d
         : double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static object? ToScript(JsonNode? node, bool escape)
    {
        switch (node)
        {
            case null: return null;
            case JsonObject o:
            {
                var so = new ScriptObject();
                foreach (var (k, v) in o) so[k] = ToScript(v, escape);
                return so;
            }
            case JsonArray a: { var sa = new ScriptArray(); foreach (var v in a) sa.Add(ToScript(v, escape)); return sa; }
            case JsonValue v:
                return v.GetValueKind() switch
                {
                    JsonValueKind.String => escape ? WebUtility.HtmlEncode(v.GetValue<string>()) : v.GetValue<string>(),
                    JsonValueKind.Number => Number(v.ToJsonString()),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
            default: return null;
        }
    }
}

/// <summary>Reading values out of the data by dotted path (<c>customer.address.city</c>, <c>items.0.sku</c>).</summary>
internal static class DataPaths
{
    public static JsonNode? Read(JsonNode? root, string? path)
    {
        if (string.IsNullOrEmpty(path) || path == ".") return root;
        var node = root;
        foreach (var seg in path.Split('.'))
        {
            node = node switch
            {
                JsonObject o => o.TryGetPropertyValue(seg, out var v) ? v : null,
                JsonArray a when int.TryParse(seg, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    public static IEnumerable<JsonNode?> Rows(JsonNode? root, string? path)
        => Read(root, path) is JsonArray a ? a : [];

    /// <summary>Formats a JSON value for display with an optional .NET format string.</summary>
    public static string Display(JsonNode? v, string? format, string type, System.Globalization.CultureInfo culture)
    {
        if (v is not JsonValue jv) return v is null ? "" : v.ToJsonString();
        switch (jv.GetValueKind())
        {
            case JsonValueKind.Number when format is not null || type == "number":
                return double.Parse(jv.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture).ToString(format ?? "N2", culture);
            case JsonValueKind.String when type == "date" || format is not null && DateTimeOffset.TryParse(jv.GetValue<string>(), culture, System.Globalization.DateTimeStyles.AssumeUniversal, out _):
                return DateTimeOffset.TryParse(jv.GetValue<string>(), culture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.ToString(format ?? "d", culture) : jv.GetValue<string>();
            case JsonValueKind.String: return jv.GetValue<string>();
            case JsonValueKind.True: return "true";
            case JsonValueKind.False: return "false";
            default: return jv.ToString();
        }
    }
}
