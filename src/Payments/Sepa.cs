using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Kiln.Payments;

/// <summary>
/// Writes SEPA credit transfers as ISO 20022 <c>pain.001.001.09</c>, the file business internet banks take. Elements follow the
/// schema's order. Addresses are optional in SEPA and left out; an unknown bank is left out (IBAN-only).
/// </summary>
public static class Sepa
{
    public const string ContentType = "application/xml";
    public const string Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09";

    /// <summary>SEPA's limits on names, texts and identifiers.</summary>
    public const int MaxName = 70, MaxText = 140, MaxId = 35, MaxReference = 25;

    /// <summary>The largest SEPA credit transfer.</summary>
    public const decimal MaxAmount = 999_999_999.99m;

    private static readonly XNamespace P = Namespace;

    /// <summary>What a bank would refuse, in words (empty when the file can be written).</summary>
    public static IReadOnlyList<string> Problems(CreditTransferFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var problems = new List<string>();
        if (!IsId(file.Id)) problems.Add("The file needs an id of 1 to 35 letters, digits or hyphens.");
        if (Clean(file.Debtor, MaxName).Length == 0) problems.Add("The payer's name is missing.");
        if (!IsIban(file.DebtorIban)) problems.Add("The payer's IBAN is missing or not written as one.");
        if (file.Transfers.Count == 0) problems.Add("There are no payments.");
        if (file.Transfers.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != file.Transfers.Count) problems.Add("Two payments have the same id.");
        foreach (var t in file.Transfers)
        {
            var name = Clean(t.Creditor, MaxName);
            if (!IsId(t.Id)) problems.Add($"{name}: the payment needs an id of 1 to 35 letters, digits or hyphens.");
            if (name.Length == 0) problems.Add($"{t.Id}: the receiver's name is missing.");
            if (!IsIban(t.Iban)) problems.Add($"{name}: the IBAN is missing or not written as one.");
            if (t.Amount is <= 0 or > MaxAmount || decimal.Round(t.Amount, 2) != t.Amount) problems.Add($"{name}: the amount is more than zero, in whole cents.");
            if (Clean(t.Text, MaxText).Length == 0) problems.Add($"{name}: the payment needs a text or a reference number.");
            if (t.IsReference && Reference(t.Text) is not { Length: > 0 and <= MaxReference }) problems.Add($"{name}: the reference number has at most 25 letters and digits.");
        }

        return problems;
    }

    /// <summary>The file as UTF-8 XML bytes. Throws when <see cref="Problems"/> finds any.</summary>
    public static byte[] Write(CreditTransferFile file)
    {
        var document = ToXml(file);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    public static XDocument ToXml(CreditTransferFile file)
    {
        if (Problems(file) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(file));
        }

        var count = file.Transfers.Count.ToString(CultureInfo.InvariantCulture);
        var sum = Amount(file.Transfers.Sum(t => t.Amount));
        return new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement(P + "Document", new XElement(P + "CstmrCdtTrfInitn",
            new XElement(P + "GrpHdr",
                new XElement(P + "MsgId", file.Id),
                new XElement(P + "CreDtTm", file.CreatedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
                new XElement(P + "NbOfTxs", count),
                new XElement(P + "CtrlSum", sum),
                new XElement(P + "InitgPty", Name(file.Debtor))),
            new XElement(P + "PmtInf",
                new XElement(P + "PmtInfId", file.Id),
                new XElement(P + "PmtMtd", "TRF"),
                new XElement(P + "NbOfTxs", count),
                new XElement(P + "CtrlSum", sum),
                new XElement(P + "PmtTpInf", new XElement(P + "SvcLvl", new XElement(P + "Cd", "SEPA"))),
                new XElement(P + "ReqdExctnDt", new XElement(P + "Dt", file.ExecutionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
                new XElement(P + "Dbtr", Name(file.Debtor)),
                new XElement(P + "DbtrAcct", Account(file.DebtorIban), new XElement(P + "Ccy", "EUR")),
                new XElement(P + "DbtrAgt", Bank(file.DebtorBic) ?? new XElement(P + "FinInstnId", new XElement(P + "Othr", new XElement(P + "Id", "NOTPROVIDED")))),
                new XElement(P + "ChrgBr", "SLEV"),
                file.Transfers.Select(Transfer)))));
    }

    private static XElement Transfer(CreditTransfer t) => new(P + "CdtTrfTxInf",
        new XElement(P + "PmtId", new XElement(P + "EndToEndId", t.Id)),
        new XElement(P + "Amt", new XElement(P + "InstdAmt", new XAttribute("Ccy", "EUR"), Amount(t.Amount))),
        Bank(t.Bic) is { } bank ? new XElement(P + "CdtrAgt", bank) : null,
        new XElement(P + "Cdtr", Name(t.Creditor)),
        new XElement(P + "CdtrAcct", Account(t.Iban)),
        new XElement(P + "RmtInf", t.IsReference
            ? new XElement(P + "Strd", new XElement(P + "CdtrRefInf",
                new XElement(P + "Tp", new XElement(P + "CdOrPrtry", new XElement(P + "Cd", "SCOR"))),
                new XElement(P + "Ref", Reference(t.Text))))
            : new XElement(P + "Ustrd", Clean(t.Text, MaxText))));

    private static XElement Name(string name) => new(P + "Nm", Clean(name, MaxName));

    private static XElement Account(string iban) => new(P + "Id", new XElement(P + "IBAN", Compact(iban)));

    private static XElement? Bank(string? bic) => Compact(bic) is { Length: 8 or 11 } code ? new XElement(P + "FinInstnId", new XElement(P + "BICFI", code)) : null;

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Reference(string text) => Compact(text) is var r && r.All(char.IsAsciiLetterOrDigit) ? r : string.Empty;

    private static string Compact(string? value) => new([.. (value ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)]);

    private static bool IsId(string id) => id is { Length: > 0 and <= MaxId } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static bool IsIban(string? iban) => Compact(iban) is { Length: >= 15 and <= 34 } s && char.IsAsciiLetterUpper(s[0]) && char.IsAsciiLetterUpper(s[1])
        && char.IsAsciiDigit(s[2]) && char.IsAsciiDigit(s[3]) && s.All(char.IsAsciiLetterOrDigit);

    /// <summary>One line without control characters or repeated spaces, cut to the length (never through a surrogate pair).</summary>
    private static string Clean(string? text, int max)
    {
        var clean = string.Join(' ', new string([.. (text ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length <= max) return clean;
        return clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].TrimEnd();
    }
}
