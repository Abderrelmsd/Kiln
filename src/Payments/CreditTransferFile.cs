namespace Kiln.Payments;

/// <summary>A file of SEPA credit transfers from one account on one day, for uploading to the bank.</summary>
/// <param name="Id">Unique per file, at most 35 characters. Making the same file again keeps it, so a bank can refuse a second upload.</param>
/// <param name="Debtor">Who pays: the account holder's name.</param>
/// <param name="DebtorIban">The account the money leaves.</param>
/// <param name="DebtorBic">The paying bank, when known.</param>
public sealed record CreditTransferFile(
    string Id,
    DateTimeOffset CreatedAt,
    DateOnly ExecutionDate,
    string Debtor,
    string DebtorIban,
    string? DebtorBic,
    IReadOnlyList<CreditTransfer> Transfers);

/// <summary>One payment in euros.</summary>
/// <param name="Id">Unique in the file, at most 35 characters; it comes back on the statement (end-to-end id).</param>
/// <param name="Text">What the payment is for, or the reference number when <paramref name="IsReference"/> (national or ISO 11649 <c>RF</c>).</param>
public sealed record CreditTransfer(string Id, string Creditor, string Iban, string? Bic, decimal Amount, string Text, bool IsReference = false);
