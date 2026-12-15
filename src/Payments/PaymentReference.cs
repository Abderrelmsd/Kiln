using System.Globalization;
using System.Numerics;
using System.Text;

namespace Kiln.Payments;

/// <summary>
/// Reference numbers a receiver matches payments by: the national one of Estonia and Finland (digits with a 7-3-1 check digit) and the
/// international <c>RF</c> creditor reference (ISO 11649, mod 97). Banks refuse a payment whose reference number fails its check.
/// </summary>
public static class PaymentReference
{
    /// <summary>The national reference number: <paramref name="digits"/> (at most 19) and a check digit from weights 7, 3, 1 repeating from the right.</summary>
    public static string National(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        if (digits.Length is 0 or > 19 || !digits.All(char.IsAsciiDigit)) throw new ArgumentException("1 to 19 digits.", nameof(digits));
        int[] weights = [7, 3, 1];
        var sum = digits.Reverse().Select((c, i) => (c - '0') * weights[i % 3]).Sum();
        return digits + ((10 - (sum % 10)) % 10).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The RF creditor reference: RF, two check digits (98 − mod 97) and <paramref name="reference"/> (at most 21 letters and digits).</summary>
    public static string Rf(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.Length is 0 or > 21 || !reference.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("1 to 21 letters and digits.", nameof(reference));
        var upper = reference.ToUpperInvariant();
        var check = 98 - (int)(BigInteger.Parse(Numeric(upper + "RF00"), CultureInfo.InvariantCulture) % 97);
        return string.Create(CultureInfo.InvariantCulture, $"RF{check:00}{upper}");
    }

    /// <summary>Whether it is a reference number, national or RF, whose check digits are right. Spaces are not accepted.</summary>
    public static bool IsValid(string? reference) => IsNational(reference) || IsRf(reference);

    public static bool IsNational(string? reference) =>
        reference is { Length: >= 2 and <= 20 } && reference.All(char.IsAsciiDigit) && National(reference[..^1]) == reference;

    public static bool IsRf(string? reference) =>
        reference is { Length: >= 5 and <= 25 } && reference.StartsWith("RF", StringComparison.Ordinal) &&
        reference.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)) && char.IsAsciiDigit(reference[2]) && char.IsAsciiDigit(reference[3]) &&
        BigInteger.Parse(Numeric(reference[4..] + reference[..4]), CultureInfo.InvariantCulture) % 97 == 1;

    /// <summary>Letters as numbers (A = 10 … Z = 35), digits as they are.</summary>
    private static string Numeric(string text)
    {
        var builder = new StringBuilder(text.Length * 2);
        foreach (var c in text)
        {
            builder.Append(char.IsAsciiLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString());
        }

        return builder.ToString();
    }
}
