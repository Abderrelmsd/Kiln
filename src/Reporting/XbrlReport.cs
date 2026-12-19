namespace Kiln.Reporting;

/// <summary>
/// A company's financial report as an XBRL 2.1 instance: the taxonomy entry point (<paramref name="SchemaRef"/>), the
/// taxonomy's namespace and prefix for its concepts, the entity (scheme and identifier, such as the business register
/// and the registry code), the reporting currency (ISO 4217), the current period and, when there is one, the period
/// before it, and the monetary facts.
/// </summary>
public sealed record XbrlReport(
    string SchemaRef,
    string Namespace,
    string Prefix,
    string EntityScheme,
    string EntityId,
    string Currency,
    DateOnly Start,
    DateOnly End,
    DateOnly? PriorStart,
    DateOnly? PriorEnd,
    IReadOnlyList<XbrlFact> Facts);

/// <summary>When a fact holds: at the end of a period (balance sheet) or over it (income and cash flows).</summary>
public enum XbrlPeriod
{
    CurrentInstant,
    PriorInstant,
    CurrentDuration,
    PriorDuration,
}

/// <summary>A monetary fact: the taxonomy concept's local name, the period, the amount, and its precision as decimals (2 = cents).</summary>
public sealed record XbrlFact(string Concept, XbrlPeriod Period, decimal Value, int Decimals = 2);
