using System.Xml.Linq;
using System.Xml.XPath;
using System.Xml;
using Kiln.EInvoicing;

namespace Kiln.Tests;

/// <summary>EN 16931 as UBL 2.1 (Peppol BIS 3): structure, order, amounts, credit notes, and the core business rules.</summary>
public class EInvoiceTests
{
    private static readonly EInvoiceParty Seller = new("Nordlight OÜ", "EE102030405", "12345678", "Pärnu mnt 10", "Tallinn", "10148", "EE", "0191:12345678");
    private static readonly EInvoiceParty Buyer = new("Baltic Freight AS", "LV40003000000", "40003000000", "Brīvības iela 1", "Rīga", "LV-1010", "LV", "9939:LV40003000000");

    private static EInvoice Invoice(string type = "380") => new(
        type, "2026-0042", new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 4), "EUR", "PO-77", type == "381" ? "2026-0041" : null, "Thank you",
        Seller, Buyer,
        [
            new EInvoiceLine("1", "Consulting", 10, "HUR", 80m, 800m, "S", 24m),
            new EInvoiceLine("2", "Book", 2, "C62", 12.5m, 25m, "S", 9m),
        ],
        [new EInvoiceVat("S", 24m, 800m, 192m), new EInvoiceVat("S", 9m, 25m, 2.25m)],
        new EInvoiceTotals(825m, 825m, 194.25m, 1019.25m, 1019.25m),
        new EInvoicePayment("EE38 2200 2210 2014 5685", "HABAEE2X", "20260042003"));

    private static XmlNamespaceManager Ns()
    {
        var ns = new XmlNamespaceManager(new NameTable());
        ns.AddNamespace("i", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2");
        ns.AddNamespace("c", "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2");
        ns.AddNamespace("cac", "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2");
        ns.AddNamespace("cbc", "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2");
        return ns;
    }

    private static string Value(XDocument doc, string path) => doc.XPathSelectElement(path, Ns())?.Value ?? "(missing)";

    [Fact]
    public void An_invoice_is_peppol_ubl_with_parties_payment_vat_totals_and_lines()
    {
        var doc = XDocument.Parse(System.Text.Encoding.UTF8.GetString(Ubl.Write(Invoice())));

        Assert.Equal(Ubl.CustomizationId, Value(doc, "/i:Invoice/cbc:CustomizationID"));
        Assert.Equal("2026-0042", Value(doc, "/i:Invoice/cbc:ID"));
        Assert.Equal("2026-12-19", Value(doc, "/i:Invoice/cbc:DueDate"));
        Assert.Equal("380", Value(doc, "/i:Invoice/cbc:InvoiceTypeCode"));
        Assert.Equal("PO-77", Value(doc, "/i:Invoice/cbc:BuyerReference"));
        Assert.Equal("12345678", Value(doc, "/i:Invoice/cac:AccountingSupplierParty/cac:Party/cbc:EndpointID"));
        Assert.Equal("0191", doc.XPathSelectElement("/i:Invoice/cac:AccountingSupplierParty/cac:Party/cbc:EndpointID", Ns())!.Attribute("schemeID")!.Value);
        Assert.Equal("EE102030405", Value(doc, "/i:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme/cbc:CompanyID"));
        Assert.Equal("LV", Value(doc, "/i:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode"));
        Assert.Equal("2026-12-04", Value(doc, "/i:Invoice/cac:Delivery/cbc:ActualDeliveryDate"));
        Assert.Equal("EE382200221020145685", Value(doc, "/i:Invoice/cac:PaymentMeans/cac:PayeeFinancialAccount/cbc:ID"));
        Assert.Equal("20260042003", Value(doc, "/i:Invoice/cac:PaymentMeans/cbc:PaymentID"));
        Assert.Equal("194.25", Value(doc, "/i:Invoice/cac:TaxTotal/cbc:TaxAmount"));
        Assert.Equal("EUR", doc.XPathSelectElement("/i:Invoice/cac:TaxTotal/cbc:TaxAmount", Ns())!.Attribute("currencyID")!.Value);
        Assert.Equal(2, doc.XPathSelectElements("/i:Invoice/cac:TaxTotal/cac:TaxSubtotal", Ns()).Count());
        Assert.Equal("1019.25", Value(doc, "/i:Invoice/cac:LegalMonetaryTotal/cbc:PayableAmount"));
        Assert.Equal("10", Value(doc, "/i:Invoice/cac:InvoiceLine[1]/cbc:InvoicedQuantity"));
        Assert.Equal("HUR", doc.XPathSelectElement("/i:Invoice/cac:InvoiceLine[1]/cbc:InvoicedQuantity", Ns())!.Attribute("unitCode")!.Value);
        Assert.Equal("12.5", Value(doc, "/i:Invoice/cac:InvoiceLine[2]/cac:Price/cbc:PriceAmount"));
        Assert.Equal("9", Value(doc, "/i:Invoice/cac:InvoiceLine[2]/cac:Item/cac:ClassifiedTaxCategory/cbc:Percent"));
        Assert.Empty(En16931.Validate(Invoice()));
    }

    [Fact]
    public void Elements_follow_the_ubl_schema_order()
    {
        var names = Ubl.ToXml(Invoice()).Root!.Elements().Select(e => e.Name.LocalName).Distinct().ToList();
        Assert.Equal(
            ["CustomizationID", "ProfileID", "ID", "IssueDate", "DueDate", "InvoiceTypeCode", "Note", "DocumentCurrencyCode", "BuyerReference",
             "AccountingSupplierParty", "AccountingCustomerParty", "Delivery", "PaymentMeans", "TaxTotal", "LegalMonetaryTotal", "InvoiceLine"],
            names);
        var party = Ubl.ToXml(Invoice()).Root!.Elements().First(e => e.Name.LocalName == "AccountingSupplierParty").Elements().Single().Elements().Select(e => e.Name.LocalName);
        Assert.Equal(["EndpointID", "PartyName", "PostalAddress", "PartyTaxScheme", "PartyLegalEntity"], party);
    }

    [Fact]
    public void A_credit_note_is_a_ubl_credit_note_referring_to_its_invoice()
    {
        var credit = Invoice("381");
        var doc = Ubl.ToXml(credit);

        Assert.Equal("CreditNote", doc.Root!.Name.LocalName);
        Assert.Equal("381", Value(doc, "/c:CreditNote/cbc:CreditNoteTypeCode"));
        Assert.Equal("2026-0041", Value(doc, "/c:CreditNote/cac:BillingReference/cac:InvoiceDocumentReference/cbc:ID"));
        Assert.Equal("2026-12-19", Value(doc, "/c:CreditNote/cac:PaymentMeans/cbc:PaymentDueDate"));
        Assert.Null(doc.XPathSelectElement("/c:CreditNote/cbc:DueDate", Ns()));
        Assert.Equal("10", Value(doc, "/c:CreditNote/cac:CreditNoteLine[1]/cbc:CreditedQuantity"));
        Assert.Equal("credit-note-2026-0042.xml", Ubl.FileName(credit));
        Assert.Equal("invoice-2026-0042.xml", Ubl.FileName(Invoice()));
    }

    [Fact]
    public void Exempt_and_reverse_charge_need_reasons_and_vat_numbers()
    {
        var reverse = Invoice() with
        {
            Buyer = Buyer with { VatNumber = null },
            Lines = [new EInvoiceLine("1", "Consulting", 1, "HUR", 100m, 100m, "AE", 0m)],
            VatBreakdown = [new EInvoiceVat("AE", 0m, 100m, 0m)],
            Totals = new EInvoiceTotals(100m, 100m, 0m, 100m, 100m),
        };

        var rules = En16931.Validate(reverse).Select(v => v.Rule).ToList();
        Assert.Contains("BR-AE-10", rules);
        Assert.Contains("BR-AE-03", rules);

        var fixedUp = reverse with { Buyer = Buyer, VatBreakdown = [new EInvoiceVat("AE", 0m, 100m, 0m, "Reverse charge")] };
        Assert.Empty(En16931.Validate(fixedUp));
        Assert.Equal("Reverse charge", Value(Ubl.ToXml(fixedUp), "/i:Invoice/cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cbc:TaxExemptionReason"));
    }

    [Fact]
    public void Totals_that_do_not_add_up_are_reported_by_rule()
    {
        var wrong = Invoice() with
        {
            VatBreakdown = [new EInvoiceVat("S", 24m, 800m, 190m), new EInvoiceVat("S", 9m, 25m, 2.25m)],
            Totals = new EInvoiceTotals(820m, 825m, 194.25m, 1000m, 1019.25m),
        };

        var rules = En16931.Validate(wrong).Select(v => v.Rule).ToHashSet();
        Assert.Superset(new HashSet<string> { "BR-CO-10", "BR-CO-13", "BR-CO-14", "BR-CO-15", "BR-CO-16", "BR-CO-17" }, rules);

        var empty = Invoice() with { Number = "", Lines = [], VatBreakdown = [], Totals = new EInvoiceTotals(0, 0, 0, 0, 0) };
        var missing = En16931.Validate(empty).Select(v => v.Rule).ToHashSet();
        Assert.Contains("BR-02", missing);
        Assert.Contains("BR-16", missing);
        Assert.Contains("BR-CO-18", missing);
    }
}
