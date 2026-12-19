using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Kiln.Reporting;

/// <summary>
/// Writes XBRL 2.1 instances: the schema reference, one context per period used (instants at the period ends,
/// durations over the periods), one unit for the currency, and the facts in the order given. Which concepts a register
/// takes, and their names, come from its taxonomy and are the caller's (country data); Kiln checks the shape only.
/// </summary>
public static class Xbrl
{
    public const string ContentType = "application/xml";
    public const string InstanceNamespace = "http://www.xbrl.org/2003/instance";
    public const string LinkNamespace = "http://www.xbrl.org/2003/linkbase";
    public const string XLinkNamespace = "http://www.w3.org/1999/xlink";
    public const string Iso4217Namespace = "http://www.xbrl.org/2003/iso4217";

    private static readonly XNamespace X = InstanceNamespace, Link = LinkNamespace, XLink = XLinkNamespace, Iso = Iso4217Namespace;

    /// <summary>What makes the instance unwritable, in words (empty when it can be written).</summary>
    public static IReadOnlyList<string> Problems(XbrlReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var problems = new List<string>();
        if (!Uri.TryCreate(report.SchemaRef, UriKind.RelativeOrAbsolute, out _) || string.IsNullOrWhiteSpace(report.SchemaRef)) problems.Add("The taxonomy entry point (schema reference) is missing.");
        if (!Uri.TryCreate(report.Namespace, UriKind.Absolute, out _)) problems.Add("The taxonomy namespace is missing or not a URI.");
        if (!IsName(report.Prefix) || report.Prefix is "xbrli" or "link" or "xlink" or "iso4217") problems.Add("The taxonomy prefix is missing or clashes with XBRL's own.");
        if (string.IsNullOrWhiteSpace(report.EntityScheme) || string.IsNullOrWhiteSpace(report.EntityId)) problems.Add("The entity's identifier scheme and identifier are needed.");
        if (report.Currency is not { Length: 3 } || !report.Currency.All(char.IsAsciiLetterUpper)) problems.Add("The currency is a three-letter ISO 4217 code.");
        if (report.End < report.Start) problems.Add("The period ends before it starts.");
        if (report.PriorStart is { } ps && report.PriorEnd is { } pe ? pe < ps || pe >= report.Start : report.PriorStart is not null || report.PriorEnd is not null)
        {
            problems.Add("The prior period needs a start and an end, before the current period.");
        }

        foreach (var fact in report.Facts)
        {
            if (!IsName(fact.Concept)) problems.Add($"'{fact.Concept}' is not a concept name.");
            if (fact.Period is XbrlPeriod.PriorInstant or XbrlPeriod.PriorDuration && report.PriorEnd is null) problems.Add($"{fact.Concept}: a prior-period fact without a prior period.");
            if (fact.Decimals is < -10 or > 10) problems.Add($"{fact.Concept}: decimals from -10 to 10.");
        }

        if (report.Facts.GroupBy(f => (f.Concept, f.Period)).FirstOrDefault(g => g.Count() > 1) is { } twice) problems.Add($"{twice.Key.Concept} is given twice for the same period.");
        return problems;
    }

    /// <summary>The instance as UTF-8 XML bytes. Throws when <see cref="Problems"/> finds any.</summary>
    public static byte[] Write(XbrlReport report)
    {
        var document = ToXml(report);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    public static XDocument ToXml(XbrlReport report)
    {
        if (Problems(report) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(report));
        }

        XNamespace taxonomy = report.Namespace;
        var used = report.Facts.Select(f => f.Period).Distinct().Order().ToList();
        var root = new XElement(X + "xbrl",
            new XAttribute(XNamespace.Xmlns + "xbrli", X.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "link", Link.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xlink", XLink.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "iso4217", Iso.NamespaceName),
            new XAttribute(XNamespace.Xmlns + report.Prefix, taxonomy.NamespaceName),
            new XElement(Link + "schemaRef", new XAttribute(XLink + "type", "simple"), new XAttribute(XLink + "href", report.SchemaRef)),
            used.Select(p => Context(report, p)),
            new XElement(X + "unit", new XAttribute("id", report.Currency), new XElement(X + "measure", "iso4217:" + report.Currency)),
            report.Facts.Select(f => new XElement(taxonomy + f.Concept,
                new XAttribute("contextRef", ContextId(f.Period)), new XAttribute("unitRef", report.Currency),
                new XAttribute("decimals", f.Decimals.ToString(CultureInfo.InvariantCulture)),
                f.Value.ToString(f.Decimals > 0 ? "0." + new string('0', f.Decimals) : "0", CultureInfo.InvariantCulture))));
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XElement Context(XbrlReport report, XbrlPeriod period)
    {
        var (start, end) = period is XbrlPeriod.CurrentInstant or XbrlPeriod.CurrentDuration ? (report.Start, report.End) : (report.PriorStart!.Value, report.PriorEnd!.Value);
        var when = period is XbrlPeriod.CurrentInstant or XbrlPeriod.PriorInstant
            ? new XElement(X + "period", new XElement(X + "instant", Day(end)))
            : new XElement(X + "period", new XElement(X + "startDate", Day(start)), new XElement(X + "endDate", Day(end)));
        return new XElement(X + "context", new XAttribute("id", ContextId(period)),
            new XElement(X + "entity", new XElement(X + "identifier", new XAttribute("scheme", report.EntityScheme), report.EntityId)), when);
    }

    private static string ContextId(XbrlPeriod period) => period switch
    {
        XbrlPeriod.CurrentInstant => "CurrentInstant",
        XbrlPeriod.PriorInstant => "PriorInstant",
        XbrlPeriod.CurrentDuration => "CurrentDuration",
        _ => "PriorDuration",
    };

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        try
        {
            XmlConvert.VerifyNCName(name);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
