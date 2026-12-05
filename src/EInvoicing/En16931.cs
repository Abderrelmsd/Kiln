namespace Kiln.EInvoicing;

/// <summary>A broken EN 16931 business rule: its id (for example <c>BR-CO-15</c>) and what is wrong.</summary>
public sealed record EInvoiceRuleViolation(string Rule, string Message);

/// <summary>
/// The EN 16931 core business rules that need no code lists: mandatory terms (BR-01…BR-16), totals (BR-CO-10…BR-CO-17)
/// and the VAT category rules (BR-S, BR-Z, BR-E, BR-AE, BR-K, BR-G, BR-O). Amounts compare to the cent.
/// </summary>
public static class En16931
{
    private static readonly HashSet<string> s_categories = ["S", "Z", "E", "AE", "K", "G", "O", "L", "M"];
    private static readonly HashSet<string> s_exempt = ["E", "AE", "K", "G", "O"];

    public static IReadOnlyList<EInvoiceRuleViolation> Validate(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var errors = new List<EInvoiceRuleViolation>();
        void Check(bool ok, string rule, string message)
        {
            if (!ok)
            {
                errors.Add(new EInvoiceRuleViolation(rule, message));
            }
        }

        Check(!string.IsNullOrWhiteSpace(invoice.Number), "BR-02", "The invoice has a number.");
        Check(!string.IsNullOrWhiteSpace(invoice.TypeCode), "BR-04", "The invoice has a type code.");
        Check(invoice.Currency is { Length: 3 }, "BR-05", "The invoice currency is an ISO 4217 code.");
        Check(!string.IsNullOrWhiteSpace(invoice.Seller.Name), "BR-06", "The seller has a name.");
        Check(!string.IsNullOrWhiteSpace(invoice.Buyer.Name), "BR-07", "The buyer has a name.");
        Check(invoice.Seller.CountryCode is { Length: 2 }, "BR-09", "The seller's address has a country code.");
        Check(invoice.Buyer.CountryCode is { Length: 2 }, "BR-11", "The buyer's address has a country code.");
        Check(invoice.Lines.Count > 0, "BR-16", "The invoice has at least one line.");
        Check(invoice.DueDate is not null || invoice.Totals.Payable <= 0 || !string.IsNullOrWhiteSpace(invoice.Note), "BR-CO-25",
            "A positive amount due needs a due date or payment terms.");

        foreach (var line in invoice.Lines)
        {
            Check(!string.IsNullOrWhiteSpace(line.Id), "BR-21", "Each line has an identifier.");
            Check(!string.IsNullOrWhiteSpace(line.Name), "BR-25", $"Line {line.Id} has an item name.");
            Check(!string.IsNullOrWhiteSpace(line.UnitCode), "BR-23", $"Line {line.Id} has a unit of measure.");
            Check(line.NetPrice >= 0, "BR-27", $"Line {line.Id}'s net price is not negative.");
            Check(s_categories.Contains(line.VatCategory), "BR-CO-04", $"Line {line.Id} has a VAT category code.");
        }

        var lineTotal = invoice.Lines.Sum(l => l.NetAmount);
        Check(Same(invoice.Totals.LineTotal, lineTotal), "BR-CO-10", "The line total is the sum of the line net amounts.");
        Check(Same(invoice.Totals.TaxExclusive, invoice.Totals.LineTotal), "BR-CO-13", "The total without VAT is the line total (no document allowances or charges).");
        Check(Same(invoice.Totals.Tax, invoice.VatBreakdown.Sum(v => v.TaxAmount)), "BR-CO-14", "The VAT total is the sum of the breakdown's VAT.");
        Check(Same(invoice.Totals.TaxInclusive, invoice.Totals.TaxExclusive + invoice.Totals.Tax), "BR-CO-15", "The total with VAT is the total without VAT plus VAT.");
        Check(Same(invoice.Totals.Payable, invoice.Totals.TaxInclusive - invoice.Totals.Prepaid), "BR-CO-16", "The amount due is the total with VAT less what was paid in advance.");
        Check(invoice.VatBreakdown.Count > 0, "BR-CO-18", "The invoice has at least one VAT breakdown.");

        foreach (var vat in invoice.VatBreakdown)
        {
            var lines = invoice.Lines.Where(l => l.VatCategory == vat.Category && l.VatRate == vat.Rate).ToList();
            var label = $"{vat.Category} {vat.Rate}%";
            Check(lines.Count > 0, $"BR-{vat.Category}-01", $"The {label} breakdown has lines.");
            Check(Same(vat.TaxableAmount, lines.Sum(l => l.NetAmount)), $"BR-{vat.Category}-08", $"The {label} taxable amount is the sum of its lines.");
            Check(Same(vat.TaxAmount, Math.Round(vat.TaxableAmount * vat.Rate / 100m, 2, MidpointRounding.AwayFromZero)), "BR-CO-17",
                $"The {label} VAT is the taxable amount times the rate.");
            if (vat.Category is "S")
            {
                Check(vat.Rate > 0, "BR-S-05", "Standard rated VAT has a rate above zero.");
            }
            else if (vat.Category is "L" or "M")
            {
                // Canary Islands and Ceuta/Melilla rates may be zero or more.
            }
            else
            {
                Check(vat.Rate == 0, $"BR-{vat.Category}-05", $"Category {vat.Category} has a rate of zero.");
            }

            if (s_exempt.Contains(vat.Category))
            {
                Check(!string.IsNullOrWhiteSpace(vat.ExemptionReason), $"BR-{vat.Category}-10", $"Category {vat.Category} gives an exemption reason.");
            }

            if (vat.Category is "S" or "Z" or "E" or "AE" or "K" or "G")
            {
                Check(!string.IsNullOrWhiteSpace(invoice.Seller.VatNumber), $"BR-{vat.Category}-02", $"Category {vat.Category} needs the seller's VAT number.");
            }

            if (vat.Category is "AE" or "K")
            {
                Check(!string.IsNullOrWhiteSpace(invoice.Buyer.VatNumber), $"BR-{vat.Category}-03", $"Category {vat.Category} needs the buyer's VAT number.");
            }
        }

        foreach (var group in invoice.Lines.GroupBy(l => (l.VatCategory, l.VatRate)))
        {
            Check(invoice.VatBreakdown.Any(v => v.Category == group.Key.VatCategory && v.Rate == group.Key.VatRate), "BR-CO-18",
                $"Lines in {group.Key.VatCategory} {group.Key.VatRate}% have a VAT breakdown.");
        }

        return errors;
    }

    private static bool Same(decimal a, decimal b) => Math.Abs(a - b) < 0.005m;
}
