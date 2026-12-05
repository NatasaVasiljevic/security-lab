using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using NUnit.Framework;
using Platform.Api.Contracts.Identity;

namespace Platform.Identity.Tests.Contracts.Mfa;

[TestFixture]
[Category("IDN-09")]
public sealed class BackupCodeGenerationContractTests
{
    private const string ValidPassword =
        "SecurePassword123!";

    private const string FirstCode =
        "12345678-ABCDEF01-23456789-ABCDEF02";

    private const string SecondCode =
        "ABCDEF12-34567890-ABCDEF34-56789012";

    [Test]
    public void Request_ValidPassword_ShouldPassValidation()
    {
        BackupCodeGenerationRequest request =
            new(ValidPassword);

        List<ValidationResult> errors = new();

        bool result = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            errors,
            validateAllProperties: true);

        Assert.That(result, Is.True);
        Assert.That(errors, Is.Empty);
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("   ")]
    public void Request_EmptyPassword_ShouldFailValidation(
        string password)
    {
        BackupCodeGenerationRequest request =
            new(password);

        List<ValidationResult> errors = new();

        bool result = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            errors,
            validateAllProperties: true);

        Assert.That(result, Is.False);
        Assert.That(errors, Is.Not.Empty);
    }

    [TestCase(1)]
    [TestCase(128)]
    public void Request_AllowedPasswordLength_ShouldPassValidation(
        int length)
    {
        BackupCodeGenerationRequest request =
            new(new string('A', length));

        List<ValidationResult> errors = new();

        bool result = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            errors,
            validateAllProperties: true);

        Assert.That(result, Is.True);
        Assert.That(errors, Is.Empty);
    }

    [TestCase(129)]
    [TestCase(256)]
    [TestCase(1024)]
    public void Request_ExcessivePasswordLength_ShouldFailValidation(
        int length)
    {
        BackupCodeGenerationRequest request =
            new(new string('A', length));

        List<ValidationResult> errors = new();

        bool result = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            errors,
            validateAllProperties: true);

        Assert.That(result, Is.False);
        Assert.That(errors, Is.Not.Empty);
    }

    [Test]
    public void Request_ToString_ShouldNotExposePassword()
    {
        BackupCodeGenerationRequest request =
            new(ValidPassword);

        string result = request.ToString();

        Assert.That(
            result,
            Is.EqualTo("BackupCodeGenerationRequest { *** }"));

        Assert.That(
            result,
            Does.Not.Contain(ValidPassword));
    }

    [Test]
    public void Request_Serialization_ShouldExposeOnlyCurrentPassword()
    {
        BackupCodeGenerationRequest request =
            new(ValidPassword);

        JsonSerializerOptions options =
            new(JsonSerializerDefaults.Web);

        string json = JsonSerializer.Serialize(
            request,
            options);

        using JsonDocument document =
            JsonDocument.Parse(json);

        JsonElement root = document.RootElement;

        Assert.That(
            root.EnumerateObject().Count(),
            Is.EqualTo(1));

        Assert.That(
            root.GetProperty("currentPassword").GetString(),
            Is.EqualTo(ValidPassword));
    }

    [Test]
    public void Response_GeneratedCodes_ShouldPreserveValues()
    {
        string[] codes = { FirstCode, SecondCode };

        BackupCodeGenerationResponse response =
            new(codes);

        Assert.That(response.Codes, Is.EqualTo(codes));
    }

    [Test]
    public void Response_SourceCollectionModified_ShouldPreserveOriginalCodes()
    {
        List<string> codes = new()
        {
            FirstCode,
            SecondCode
        };

        BackupCodeGenerationResponse response =
            new(codes);

        codes[0] = "Modified";
        codes.Clear();

        Assert.That(
            response.Codes,
            Is.EqualTo(new[] { FirstCode, SecondCode }));
    }

    [Test]
    public void Response_CodesCollection_ShouldBeReadOnly()
    {
        BackupCodeGenerationResponse response =
            new(new[] { FirstCode, SecondCode });

        Assert.That(
            response.Codes,
            Is.InstanceOf<ICollection<string>>());

        ICollection<string> collection =
            (ICollection<string>)response.Codes;

        Assert.That(collection.IsReadOnly, Is.True);
    }

    [Test]
    public void Response_ToString_ShouldNotExposeCodes()
    {
        BackupCodeGenerationResponse response =
            new(new[] { FirstCode, SecondCode });

        string result = response.ToString();

        Assert.That(
            result,
            Is.EqualTo("BackupCodeGenerationResponse { *** }"));

        Assert.That(result, Does.Not.Contain(FirstCode));
        Assert.That(result, Does.Not.Contain(SecondCode));
    }

    [Test]
    public void Response_Serialization_ShouldExposeOnlyGeneratedCodes()
    {
        BackupCodeGenerationResponse response =
            new(new[] { FirstCode, SecondCode });

        JsonSerializerOptions options =
            new(JsonSerializerDefaults.Web);

        string json = JsonSerializer.Serialize(
            response,
            options);

        using JsonDocument document =
            JsonDocument.Parse(json);

        JsonElement root = document.RootElement;

        Assert.That(
            root.EnumerateObject().Count(),
            Is.EqualTo(1));

        JsonElement codes = root.GetProperty("codes");

        Assert.That(codes.GetArrayLength(), Is.EqualTo(2));

        Assert.That(
            codes[0].GetString(),
            Is.EqualTo(FirstCode));

        Assert.That(
            codes[1].GetString(),
            Is.EqualTo(SecondCode));
    }

    [Test]
    public void MfaVerifyRequest_BackupCode_ShouldNotExposeCodeInToString()
    {
        MfaVerifyRequest request = new(FirstCode);

        string result = request.ToString();

        Assert.That(result, Does.Not.Contain(FirstCode));
    }
}