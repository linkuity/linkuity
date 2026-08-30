using Linkuity.Core.Models;
using Linkuity.Core.Normalization;

namespace Linkuity.Core.Tests.Normalization;

public class FieldNormalizerTests
{
    [Theory]
    [InlineData("USER@EXAMPLE.COM", "user@example.com")]
    [InlineData("  user@example.com  ", "user@example.com")]
    [InlineData("user@example.com", "user@example.com")]
    public void Normalize_Email_TrimsAndLowercases(string input, string expected)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, SemanticFieldType.Email));

    [Theory]
    [InlineData("EXAMPLE.COM", "example.com")]
    [InlineData("  example.com  ", "example.com")]
    public void Normalize_DomainName_TrimsAndLowercases(string input, string expected)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, SemanticFieldType.DomainName));

    [Fact]
    public void Normalize_Phone_ValidUSWithCountryCode_ReturnsE164()
        => Assert.Equal("+18005550100", FieldNormalizer.Normalize("+1 800 555 0100", SemanticFieldType.Phone));

    [Fact]
    public void Normalize_Phone_ValidUSWithoutCountryCode_ReturnsE164()
        => Assert.Equal("+18005550100", FieldNormalizer.Normalize("(800) 555-0100", SemanticFieldType.Phone));

    [Fact]
    public void Normalize_Phone_ValidInternational_ReturnsE164()
        => Assert.Equal("+447400123456", FieldNormalizer.Normalize("+44 7400 123456", SemanticFieldType.Phone));

    [Fact]
    public void Normalize_Phone_Unparseable_ReturnsOriginal()
        => Assert.Equal("not-a-phone", FieldNormalizer.Normalize("not-a-phone", SemanticFieldType.Phone));

    [Theory]
    [InlineData("2025-01-15", "2025-01-15")]       // yyyy-MM-dd — already ISO
    [InlineData("2025/01/15", "2025-01-15")]       // yyyy/MM/dd
    [InlineData("01/15/2025", "2025-01-15")]       // MM/dd/yyyy
    [InlineData("1/15/2025", "2025-01-15")]        // M/d/yyyy
    [InlineData("Jan 15 2025", "2025-01-15")]      // MMM d yyyy
    [InlineData("January 15 2025", "2025-01-15")] // MMMM d yyyy
    [InlineData("15-01-2025", "15-01-2025")]       // unrecognized — passthrough
    public void Normalize_DateOfBirth_ConvertsToIsoOrPassesThrough(string input, string expected)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, SemanticFieldType.DateOfBirth));

    [Theory]
    [InlineData("Mr. John Doe", "John Doe")]
    [InlineData("Mrs. Jane Doe", "Jane Doe")]
    [InlineData("Ms. Jane Doe", "Jane Doe")]
    [InlineData("Miss Jane Doe", "Jane Doe")]
    [InlineData("Dr. House", "House")]
    [InlineData("Prof. Smith", "Smith")]
    [InlineData("DR. House", "House")]
    public void Normalize_FirstName_StripsHonorific(string input, string expected)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, SemanticFieldType.FirstName));

    [Fact]
    public void Normalize_LastName_NoHonorific_Unchanged()
        => Assert.Equal("Smith", FieldNormalizer.Normalize("Smith", SemanticFieldType.LastName));

    [Fact]
    public void Normalize_FullName_StripsHonorific()
        => Assert.Equal("John Doe", FieldNormalizer.Normalize("Prof. John Doe", SemanticFieldType.FullName));

    [Theory]
    [InlineData("  123 Main St  ", "123 Main St", SemanticFieldType.AddressLine)]
    [InlineData("  90210  ", "90210", SemanticFieldType.PostalCode)]
    [InlineData("  Acme Corp  ", "Acme Corp", SemanticFieldType.OrganizationName)]
    public void Normalize_TrimOnlyTypes_Trims(string input, string expected, SemanticFieldType type)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, type));

    [Fact]
    public void Normalize_EmptyString_ReturnsEmpty()
        => Assert.Equal(string.Empty, FieldNormalizer.Normalize(string.Empty, SemanticFieldType.Email));

    [Fact]
    public void Normalize_WhitespaceOnly_ReturnsEmpty()
        => Assert.Equal(string.Empty, FieldNormalizer.Normalize("   ", SemanticFieldType.Email));

    [Fact]
    public void Normalize_NewProductIdentifierTypes_PassThroughUnchanged()
    {
        Assert.Equal("ALPHA-100", FieldNormalizer.Normalize("ALPHA-100", SemanticFieldType.Sku));
        Assert.Equal("00012345600012", FieldNormalizer.Normalize("00012345600012", SemanticFieldType.Gtin));
        Assert.Equal("Widget Alpha", FieldNormalizer.Normalize("Widget Alpha", SemanticFieldType.ProductName));
    }

    [Fact]
    public void Normalize_SourceIdentifier_PassesThroughUnchanged()
        => Assert.Equal("crm-1", FieldNormalizer.Normalize("crm-1", SemanticFieldType.SourceIdentifier));

    [Theory]
    [InlineData("SC-12 3456", "SC123456")]   // separators (hyphen + space) stripped, folded upper
    [InlineData("it998877", "IT998877")]      // already separator-free, folded upper
    [InlineData("12.345.678", "12345678")]    // dots stripped
    [InlineData("  sc123456  ", "SC123456")]  // surrounding whitespace gone too
    [InlineData("GB123/4567", "GB1234567")]   // slash stripped
    public void Normalize_RegistrationNumber_StripsSeparatorsAndUpperCases(string input, string expected)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, SemanticFieldType.RegistrationNumber));

    [Theory]
    [InlineData("  London  ", "LONDON", SemanticFieldType.City)]
    [InlineData("  gb-lnd  ", "GB-LND", SemanticFieldType.Region)]
    [InlineData("  gb  ", "GB", SemanticFieldType.Country)]
    [InlineData("  gb  ", "GB", SemanticFieldType.Jurisdiction)]
    [InlineData("  8888  ", "8888", SemanticFieldType.LegalForm)]
    public void Normalize_TrimAndUpperCaseTypes_TrimsAndFolds(string input, string expected, SemanticFieldType type)
        => Assert.Equal(expected, FieldNormalizer.Normalize(input, type));

    /// <summary>
    /// The point of this task: <see cref="FieldNormalizer.Normalize"/> has no catch-all case, so
    /// a <see cref="SemanticFieldType"/> added without a matching normalization rule fails loudly
    /// (an unmatched switch expression throws at runtime) instead of silently passing through
    /// unnormalized. This enumerates every declared value and calls each one, so deleting a case
    /// fails this test.
    /// </summary>
    [Fact]
    public void Normalize_EveryDeclaredSemanticFieldType_HasAnExplicitCase()
    {
        foreach (var type in Enum.GetValues<SemanticFieldType>())
        {
            var exception = Record.Exception(() => FieldNormalizer.Normalize("value", type));
            Assert.True(exception is null,
                $"{type} has no explicit case in FieldNormalizer.Normalize (threw {exception?.GetType().Name}).");
        }
    }
}
