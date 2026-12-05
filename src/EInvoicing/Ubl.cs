using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Kiln.EInvoicing;

/// <summary>
/// Writes an <see cref="EInvoice"/> as UBL 2.1 (Invoice or CreditNote) under Peppol BIS Billing 3.0, the EN 16931 CIUS
/// most operators accept. Elements follow the UBL schema order; amounts carry the document currency.
/// </summary>
public static class Ubl
{
    public const string CustomizationId = "urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0";
    public const string ProfileId = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";
    public const string ContentType = "application/xml";

    private static readonly XNamespace Inv = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace Cn = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    /// <summary>The document as UTF-8 XML bytes.</summary>
    public static byte[] Write(EInvoice invoice)
    {
        var document = ToXml(invoice);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    /// <summary>A file name for the document, from its number (<c>invoice-2026-0042.xml</c>).</summary>
    public static string FileName(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var safe = new string([.. invoice.Number.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')]);
        return $"{(invoice.IsCreditNote ? "credit-note" : "invoice")}-{safe}.xml";
    }

    public static XDocument ToXml(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var credit = invoice.IsCreditNote;
        var root = credit ? Cn + "CreditNote" : Inv + "Invoice";
        var currency = invoice.Currency;

        var body = new List<object?>
        {
            new XAttribute(XNamespace.Xmlns + "cac", Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc),
            new XElement(Cbc + "CustomizationID", CustomizationId),
            new XElement(Cbc + "ProfileID", ProfileId),
            new XElement(Cbc + "ID", invoice.Number),
            new XElement(Cbc + "IssueDate", Date(invoice.IssueDate)),
            credit ? null : Optional(Cbc + "DueDate", invoice.DueDate),
            new XElement(Cbc + (credit ? "CreditNoteTypeCode" : "InvoiceTypeCode"), invoice.TypeCode),
            Optional(Cbc + "Note", invoice.Note),
            new XElement(Cbc + "DocumentCurrencyCode", currency),
            Optional(Cbc + "BuyerReference", invoice.BuyerReference),
            string.IsNullOrWhiteSpace(invoice.PrecedingInvoice) ? null
                : new XElement(Cac + "BillingReference", new XElement(Cac + "InvoiceDocumentReference", new XElement(Cbc + "ID", invoice.PrecedingInvoice))),
            new XElement(Cac + "AccountingSupplierParty", Party(invoice.Seller)),
            new XElement(Cac + "AccountingCustomerParty", Party(invoice.Buyer)),
            invoice.SupplyDate is { } supplied ? new XElement(Cac + "Delivery", new XElement(Cbc + "ActualDeliveryDate", Date(supplied))) : null,
            PaymentMeans(invoice, credit),
            new XElement(Cac + "TaxTotal",
                Amount(Cbc + "TaxAmount", invoice.Totals.Tax, currency),
                invoice.VatBreakdown.Select(v => new XElement(Cac + "TaxSubtotal",
                    Amount(Cbc + "TaxableAmount", v.TaxableAmount, currency),
                    Amount(Cbc + "TaxAmount", v.TaxAmount, currency),
                    TaxCategory(Cac + "TaxCategory", v.Category, v.Rate, v.ExemptionReason)))),
            new XElement(Cac + "LegalMonetaryTotal",
                Amount(Cbc + "LineExtensionAmount", invoice.Totals.LineTotal, currency),
                Amount(Cbc + "TaxExclusiveAmount", invoice.Totals.TaxExclusive, currency),
                Amount(Cbc + "TaxInclusiveAmount", invoice.Totals.TaxInclusive, currency),
                invoice.Totals.Prepaid == 0 ? null : Amount(Cbc + "PrepaidAmount", invoice.Totals.Prepaid, currency),
                Amount(Cbc + "PayableAmount", invoice.Totals.Payable, currency)),
        };

        body.AddRange(invoice.Lines.Select(l => new XElement(Cac + (credit ? "CreditNoteLine" : "InvoiceLine"),
            new XElement(Cbc + "ID", l.Id),
            new XElement(Cbc + (credit ? "CreditedQuantity" : "InvoicedQuantity"), new XAttribute("unitCode", l.UnitCode), Number(l.Quantity)),
            Amount(Cbc + "LineExtensionAmount", l.NetAmount, currency),
            new XElement(Cac + "Item",
                new XElement(Cbc + "Name", l.Name),
                TaxCategory(Cac + "ClassifiedTaxCategory", l.VatCategory, l.VatRate, null)),
            new XElement(Cac + "Price", new XElement(Cbc + "PriceAmount", new XAttribute("currencyID", currency), Number(l.NetPrice))))));

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(root, body));
    }

    private static XElement? PaymentMeans(EInvoice invoice, bool credit)
    {
        var payment = invoice.Payment;
        var due = credit ? invoice.DueDate : null;
        if (payment is null && due is null)
        {
            return null;
        }

        payment ??= new EInvoicePayment(null);
        return new XElement(Cac + "PaymentMeans",
            new XElement(Cbc + "PaymentMeansCode", payment.MeansCode),
            Optional(Cbc + "PaymentDueDate", due),
            Optional(Cbc + "PaymentID", payment.Reference),
            string.IsNullOrWhiteSpace(payment.Iban) ? null : new XElement(Cac + "PayeeFinancialAccount",
                new XElement(Cbc + "ID", payment.Iban.Replace(" ", string.Empty, StringComparison.Ordinal)),
                string.IsNullOrWhiteSpace(payment.Bic) ? null
                    : new XElement(Cac + "FinancialInstitutionBranch", new XElement(Cbc + "ID", payment.Bic))));
    }

    private static XElement Party(EInvoiceParty party)
    {
        XElement? endpoint = null;
        if (party.ElectronicAddress is { } address && address.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
        {
            endpoint = new XElement(Cbc + "EndpointID", new XAttribute("schemeID", address[..colon]), address[(colon + 1)..]);
        }

        return new XElement(Cac + "Party",
            endpoint,
            new XElement(Cac + "PartyName", new XElement(Cbc + "Name", party.Name)),
            new XElement(Cac + "PostalAddress",
                Optional(Cbc + "StreetName", party.Street),
                Optional(Cbc + "CityName", party.City),
                Optional(Cbc + "PostalZone", party.PostalCode),
                new XElement(Cac + "Country", new XElement(Cbc + "IdentificationCode", party.CountryCode))),
            string.IsNullOrWhiteSpace(party.VatNumber) ? null : new XElement(Cac + "PartyTaxScheme",
                new XElement(Cbc + "CompanyID", party.VatNumber),
                new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT"))),
            new XElement(Cac + "PartyLegalEntity",
                new XElement(Cbc + "RegistrationName", party.Name),
                Optional(Cbc + "CompanyID", party.RegistrationId)));
    }

    private static XElement TaxCategory(XName name, string category, decimal rate, string? exemptionReason) => new(name,
        new XElement(Cbc + "ID", category),
        category == "O" ? null : new XElement(Cbc + "Percent", Number(rate)),
        Optional(Cbc + "TaxExemptionReason", exemptionReason),
        new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT")));

    private static XElement Amount(XName name, decimal value, string currency) =>
        new(name, new XAttribute("currencyID", currency), Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture));

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static XElement? Optional(XName name, string? value) => string.IsNullOrWhiteSpace(value) ? null : new XElement(name, value);

    private static XElement? Optional(XName name, DateOnly? value) => value is { } d ? new XElement(name, Date(d)) : null;
}
