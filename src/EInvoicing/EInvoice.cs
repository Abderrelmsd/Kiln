namespace Kiln.EInvoicing;

/// <summary>
/// An EN 16931 invoice or credit note as business terms (BT/BG numbers in the docs), independent of syntax. Rendered as
/// UBL 2.1 under the Peppol BIS Billing 3.0 specification by <see cref="Ubl"/>, checked by <see cref="En16931"/>.
/// </summary>
/// <param name="TypeCode">BT-3: 380 commercial invoice, 381 credit note (and the other UNTDID 1001 codes).</param>
/// <param name="Number">BT-1.</param>
/// <param name="IssueDate">BT-2.</param>
/// <param name="DueDate">BT-9.</param>
/// <param name="SupplyDate">BT-72 (actual delivery date).</param>
/// <param name="Currency">BT-5 (ISO 4217).</param>
/// <param name="BuyerReference">BT-10.</param>
/// <param name="PrecedingInvoice">BT-25 (a credit note's invoice).</param>
/// <param name="Note">BT-22.</param>
/// <param name="Payment">BG-16, when the buyer pays by credit transfer.</param>
public sealed record EInvoice(
    string TypeCode,
    string Number,
    DateOnly IssueDate,
    DateOnly? DueDate,
    DateOnly? SupplyDate,
    string Currency,
    string? BuyerReference,
    string? PrecedingInvoice,
    string? Note,
    EInvoiceParty Seller,
    EInvoiceParty Buyer,
    IReadOnlyList<EInvoiceLine> Lines,
    IReadOnlyList<EInvoiceVat> VatBreakdown,
    EInvoiceTotals Totals,
    EInvoicePayment? Payment = null)
{
    /// <summary>Credit notes (381, 81, 83, 261, 262, 296, 308, 396, 420, 458, 532) render as UBL CreditNote.</summary>
    public bool IsCreditNote => TypeCode is "381" or "81" or "83" or "261" or "262" or "296" or "308" or "396" or "420" or "458" or "532";
}

/// <summary>
/// The seller (BG-4) or buyer (BG-7): name (BT-27/44), VAT number (BT-31/48), legal registration id (BT-30/47), street
/// (BT-35/50), city (BT-37/52), postal code (BT-38/53), country (BT-40/55) and electronic address (BT-34/49) as
/// <c>scheme:id</c> (for example <c>0191:12345678</c> or <c>9931:EE123456789</c>).
/// </summary>
public sealed record EInvoiceParty(
    string Name,
    string? VatNumber,
    string? RegistrationId,
    string? Street,
    string? City,
    string? PostalCode,
    string CountryCode,
    string? ElectronicAddress);

/// <summary>A line (BG-25): id (BT-126), item name (BT-153), quantity (BT-129), UN/ECE unit (BT-130), net price (BT-146), net amount (BT-131), VAT category (BT-151) and rate (BT-152).</summary>
public sealed record EInvoiceLine(
    string Id,
    string Name,
    decimal Quantity,
    string UnitCode,
    decimal NetPrice,
    decimal NetAmount,
    string VatCategory,
    decimal VatRate);

/// <summary>A VAT breakdown (BG-23): category (BT-118), rate (BT-119), taxable amount (BT-116), tax (BT-117), exemption reason (BT-120).</summary>
public sealed record EInvoiceVat(string Category, decimal Rate, decimal TaxableAmount, decimal TaxAmount, string? ExemptionReason = null);

/// <summary>Totals (BG-22): line net total (BT-106), without VAT (BT-109), VAT (BT-110), with VAT (BT-112), paid in advance (BT-113), amount due (BT-115).</summary>
public sealed record EInvoiceTotals(decimal LineTotal, decimal TaxExclusive, decimal Tax, decimal TaxInclusive, decimal Payable, decimal Prepaid = 0);

/// <summary>Credit transfer (BG-16/BG-17): payment means (BT-81, default 30), remittance information (BT-83), the payee's IBAN (BT-84) and BIC (BT-86).</summary>
public sealed record EInvoicePayment(string? Iban, string? Bic = null, string? Reference = null, string MeansCode = "30");
