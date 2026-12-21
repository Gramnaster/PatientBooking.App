using FluentValidation.Results;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The same length-only policy at each FluentValidation entry point; needs no Docker.
public sealed class PasswordPolicyValidatorTests
{
    private static readonly KnownBreachedPasswordChecker Breached = new(BookingEndpointTestFixture.BreachedPassword);

    public static TheoryData<string, string?> PasswordCases =>
        new()
        {
            { new string('a', PasswordPolicy.MinimumLength - 1), PasswordPolicy.TooShortMessage },
            { string.Empty, null },
            { new string('a', PasswordPolicy.MaximumLength + 1), PasswordPolicy.TooLongMessage },
            { new string('a', PasswordPolicy.MinimumLength), string.Empty },
            { new string('a', PasswordPolicy.MaximumLength), string.Empty },
            { "calm river lantern meadow", string.Empty },
            // U+1F600 is one code point but two UTF-16 units: 8 of them are 16 units yet only 8 code points.
            { string.Concat(Enumerable.Repeat("\U0001F600", 8)), PasswordPolicy.TooShortMessage },
            { string.Concat(Enumerable.Repeat("\U0001F600", PasswordPolicy.MinimumLength)), string.Empty },
        };

    [Theory]
    [MemberData(nameof(PasswordCases))]
    public async Task RegisterValidator_Password_AppliesLengthOnlyPolicy(string password, string? expectedMessage)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RegisterUserDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new RegisterUserDto { Email = "a@b.test", Password = password, FirstName = "A", LastName = "B" },
            ct
        );

        AssertPasswordOutcome(result, expectedMessage);
    }

    [Theory]
    [MemberData(nameof(PasswordCases))]
    public async Task ResetPasswordValidator_NewPassword_AppliesLengthOnlyPolicy(
        string password,
        string? expectedMessage
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ResetPasswordDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new ResetPasswordDto { UserId = "user", Token = "token", NewPassword = password },
            ct
        );

        AssertPasswordOutcome(result, expectedMessage);
    }

    [Theory]
    [MemberData(nameof(PasswordCases))]
    public async Task CreateEmployeeValidator_Password_AppliesLengthOnlyPolicy(string password, string? expectedMessage)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        CreateEmployeeDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new CreateEmployeeDto
            {
                Email = "a@b.test",
                Password = password,
                FirstName = "A",
                LastName = "B",
                ClinicId = 1,
            },
            ct
        );

        AssertPasswordOutcome(result, expectedMessage);
    }

    [Fact]
    public async Task RegisterValidator_BreachedPassword_ReturnsBreachedMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RegisterUserDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new RegisterUserDto
            {
                Email = "a@b.test",
                Password = BookingEndpointTestFixture.BreachedPassword,
                FirstName = "A",
                LastName = "B",
            },
            ct
        );

        AssertPasswordOutcome(result, PasswordPolicy.BreachedMessage);
    }

    [Fact]
    public async Task ResetPasswordValidator_BreachedPassword_ReturnsBreachedMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ResetPasswordDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new ResetPasswordDto
            {
                UserId = "user",
                Token = "token",
                NewPassword = BookingEndpointTestFixture.BreachedPassword,
            },
            ct
        );

        AssertPasswordOutcome(result, PasswordPolicy.BreachedMessage);
    }

    [Fact]
    public async Task CreateEmployeeValidator_BreachedPassword_ReturnsBreachedMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        CreateEmployeeDtoValidator validator = new(Breached);

        ValidationResult result = await validator.ValidateAsync(
            new CreateEmployeeDto
            {
                Email = "a@b.test",
                Password = BookingEndpointTestFixture.BreachedPassword,
                FirstName = "A",
                LastName = "B",
                ClinicId = 1,
            },
            ct
        );

        AssertPasswordOutcome(result, PasswordPolicy.BreachedMessage);
    }

    // null = any failure on the password rule, empty string = no failure, otherwise the exact message.
    private static void AssertPasswordOutcome(ValidationResult result, string? expectedMessage)
    {
        var passwordErrors = result
            .Errors
            .Where(e => e.PropertyName is "Password" or "NewPassword")
            .Select(e => e.ErrorMessage)
            .ToList();

        if (expectedMessage is null)
        {
            Assert.NotEmpty(passwordErrors);
        }
        else if (expectedMessage.Length == 0)
        {
            Assert.Empty(passwordErrors);
        }
        else
        {
            Assert.Equal(expectedMessage, Assert.Single(passwordErrors));
        }
    }
}
