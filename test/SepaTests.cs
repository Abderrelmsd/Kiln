using System.Text;
using System.Xml.Linq;
using Kiln.Payments;

namespace Kiln.Tests;

public sealed class SepaTests
{
    private static readonly XNamespace P = Sepa.Namespace;

    private static CreditTransferFile File(params CreditTransfer[] transfers) => new("B-1", new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(2)), new DateOnly(2026, 12, 18),
        "Põhjala OÜ", "EE38 2200 2210 2014 5685", "HABAEE2X", transfers);

    private static readonly CreditTransfer Supplier = new("L-1", "Elektrum Eesti OÜ", "EE471000001020145685", null, 1875.40m, "12 345 6783", IsReference: true);
    private static readonly CreditTransfer Salary = new("L-2", "Mari Tamm", "ee471000001020145685", "EEUHEE2X", 1200m, "Salary\n2026-11");

    [Fact]
    public void The_file_counts_and_sums_its_payments_in_the_order_of_the_schema()
    {
        var root = Sepa.ToXml(File(Supplier, Salary)).Root!;
        Assert.Equal(P + "Document", root.Name);
        var message = root.Element(P + "CstmrCdtTrfInitn")!;
        Assert.Equal(["GrpHdr", "PmtInf"], Names(message));
        var header = message.Element(P + "GrpHdr")!;
        Assert.Equal(["MsgId", "CreDtTm", "NbOfTxs", "CtrlSum", "InitgPty"], Names(header));
        Assert.Equal("2026-12-15T10:00:00Z", header.Element(P + "CreDtTm")!.Value);
        var payment = message.Element(P + "PmtInf")!;
        Assert.Equal(["PmtInfId", "PmtMtd", "NbOfTxs", "CtrlSum", "PmtTpInf", "ReqdExctnDt", "Dbtr", "DbtrAcct", "DbtrAgt", "ChrgBr", "CdtTrfTxInf", "CdtTrfTxInf"], Names(payment));
        Assert.All(new[] { header, payment }, e => Assert.Equal(("2", "3075.40"), (e.Element(P + "NbOfTxs")!.Value, e.Element(P + "CtrlSum")!.Value)));
        Assert.Equal("EE382200221020145685", payment.Element(P + "DbtrAcct")!.Descendants(P + "IBAN").Single().Value);
    }

    [Fact]
    public void A_reference_number_is_structured_and_a_text_is_one_line()
    {
        var transfers = Sepa.ToXml(File(Supplier, Salary)).Descendants(P + "CdtTrfTxInf").ToList();
        Assert.Equal(["PmtId", "Amt", "Cdtr", "CdtrAcct", "RmtInf"], Names(transfers[0]));
        Assert.Equal("123456783", transfers[0].Descendants(P + "Ref").Single().Value);
        Assert.Equal("SCOR", transfers[0].Descendants(P + "Cd").Single().Value);
        Assert.Equal(["PmtId", "Amt", "CdtrAgt", "Cdtr", "CdtrAcct", "RmtInf"], Names(transfers[1]));
        Assert.Equal("Salary 2026-11", transfers[1].Descendants(P + "Ustrd").Single().Value);
        Assert.Equal("1200.00", transfers[1].Descendants(P + "InstdAmt").Single().Value);
    }

    [Fact]
    public void Names_keep_their_letters_and_are_cut_to_what_sepa_takes()
    {
        var text = Encoding.UTF8.GetString(Sepa.Write(File(Supplier with { Creditor = "Šokolaad & Õun " + new string('x', 90) })));
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", text);
        Assert.Contains("Šokolaad &amp; Õun", text);
        Assert.Equal(Sepa.MaxName, XDocument.Parse(text).Descendants(P + "Cdtr").Single().Value.Length);
    }

    [Fact]
    public void An_unknown_paying_bank_is_marked_as_not_provided() =>
        Assert.Equal("NOTPROVIDED", Sepa.ToXml(File(Supplier) with { DebtorBic = null }).Descendants(P + "DbtrAgt").Single().Value);

    [Fact]
    public void What_a_bank_would_refuse_is_never_written()
    {
        Assert.Empty(Sepa.Problems(File(Supplier, Salary)));
        Assert.Single(Sepa.Problems(File()));
        Assert.Single(Sepa.Problems(File(Supplier, Salary with { Id = "L-1" })));
        Assert.Single(Sepa.Problems(File(Supplier with { Amount = 0 })));
        Assert.Single(Sepa.Problems(File(Supplier with { Amount = 1.005m })));
        Assert.Single(Sepa.Problems(File(Supplier with { Iban = "" })));
        Assert.Single(Sepa.Problems(File(Supplier with { Text = "12/34" })));
        Assert.Throws<ArgumentException>(() => Sepa.Write(File(Supplier with { Creditor = " " })));
    }

    private static List<string> Names(XElement element) => [.. element.Elements().Select(e => e.Name.LocalName)];
}
