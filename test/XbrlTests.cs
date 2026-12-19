using System.Xml.Linq;
using Kiln.Reporting;

namespace Kiln.Tests;

public sealed class XbrlTests
{
    private static readonly XNamespace X = Xbrl.InstanceNamespace;
    private static readonly XNamespace T = "http://example.com/taxonomy/2026";

    private static XbrlReport Report(params XbrlFact[] facts) => new("https://example.com/taxonomy/2026/entry.xsd", T.NamespaceName, "tx", "https://example.com/register", "12345678", "EUR",
        new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31), facts);

    [Fact]
    public void Facts_refer_to_one_context_per_period_used_and_one_currency_unit()
    {
        var root = Xbrl.ToXml(Report(
            new XbrlFact("Cash", XbrlPeriod.CurrentInstant, 1234.5m),
            new XbrlFact("Cash", XbrlPeriod.PriorInstant, 1000m),
            new XbrlFact("Revenue", XbrlPeriod.CurrentDuration, -20m))).Root!;
        Assert.Equal(X + "xbrl", root.Name);
        Assert.Equal("https://example.com/taxonomy/2026/entry.xsd", root.Element(XNamespace.Get(Xbrl.LinkNamespace) + "schemaRef")!.Attribute(XNamespace.Get(Xbrl.XLinkNamespace) + "href")!.Value);
        var contexts = root.Elements(X + "context").ToList();
        Assert.Equal(["CurrentInstant", "PriorInstant", "CurrentDuration"], contexts.Select(c => c.Attribute("id")!.Value));
        Assert.Equal("2025-12-31", contexts[1].Descendants(X + "instant").Single().Value);
        Assert.Equal(("2026-01-01", "2026-12-31"), (contexts[2].Descendants(X + "startDate").Single().Value, contexts[2].Descendants(X + "endDate").Single().Value));
        Assert.Equal("12345678", contexts[0].Descendants(X + "identifier").Single().Value);
        Assert.Equal("iso4217:EUR", root.Element(X + "unit")!.Element(X + "measure")!.Value);
        var cash = root.Elements(T + "Cash").ToList();
        Assert.Equal(["1234.50", "1000.00"], cash.Select(c => c.Value));
        Assert.All(cash, c => Assert.Equal(("EUR", "2"), (c.Attribute("unitRef")!.Value, c.Attribute("decimals")!.Value)));
        Assert.Equal("-20.00", root.Element(T + "Revenue")!.Value);
    }

    [Fact]
    public void Problems_are_reported_in_words_before_writing()
    {
        var bad = Report(new XbrlFact("1Cash", XbrlPeriod.CurrentInstant, 1), new XbrlFact("Cash", XbrlPeriod.CurrentInstant, 1), new XbrlFact("Cash", XbrlPeriod.CurrentInstant, 2))
            with { SchemaRef = "", Prefix = "xbrli", Currency = "eur", PriorStart = null };
        var problems = Xbrl.Problems(bad);
        Assert.Equal(6, problems.Count);
        Assert.Throws<ArgumentException>(() => Xbrl.Write(bad));
        Assert.Empty(Xbrl.Problems(Report(new XbrlFact("Cash", XbrlPeriod.CurrentInstant, 1)) with { PriorStart = null, PriorEnd = null }));
        Assert.Contains(Xbrl.Problems(Report(new XbrlFact("Cash", XbrlPeriod.PriorInstant, 1)) with { PriorStart = null, PriorEnd = null }), p => p.Contains("prior-period", StringComparison.Ordinal));
    }
}
