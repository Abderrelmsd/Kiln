using Kiln.Payments;

namespace Kiln.Tests;

public sealed class PaymentReferenceTests
{
    [Theory]
    [InlineData("123456", "1234561")]
    [InlineData("2026014311", "20260143114")]
    [InlineData("7", "71")]
    public void National_references_end_with_a_check_digit(string digits, string reference)
    {
        Assert.Equal(reference, PaymentReference.National(digits));
        Assert.True(PaymentReference.IsValid(reference));
    }

    [Fact]
    public void Rf_references_follow_the_standards_example()
    {
        Assert.Equal("RF18539007547034", PaymentReference.Rf("539007547034"));
        Assert.True(PaymentReference.IsValid("RF18539007547034"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234560")]
    [InlineData("RF19539007547034")]
    [InlineData("RFAB1")]
    [InlineData("RF18 5390 0754 7034")]
    [InlineData("2026-09-0381")]
    public void Anything_else_is_text(string? text) => Assert.False(PaymentReference.IsValid(text));
}
