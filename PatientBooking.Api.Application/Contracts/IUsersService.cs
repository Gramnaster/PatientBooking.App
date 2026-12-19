using PatientBooking.Api.Application.DTOs.Auth;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Contracts;

public interface IUsersService
{
    Task<Outcome<LoginResponseDto>> LoginAsync(LoginUserDto loginUserDto, CancellationToken ct);
    Task<Outcome<RegisteredUserDto>> RegisterAsync(RegisterUserDto registerUserDto, CancellationToken ct);
    Task<Outcome> ConfirmEmailAsync(string userId, string token);
    Task<Outcome> ResendConfirmationEmailAsync(string email);
    Task<Outcome> ForgotPasswordAsync(string email);
    Task<Outcome> ResetPasswordAsync(ResetPasswordDto resetPasswordDto);
    Task<Outcome<LoginResponseDto>> RefreshTokenAsync(string refreshToken, CancellationToken ct);
    Task<Outcome> RevokeSessionsAsync(int sessionId, CancellationToken ct);
    Task<Outcome> RevokeRefreshTokenAsync(string refreshToken, CancellationToken ct);
    Task<Outcome<IEnumerable<RefreshTokenSessionDto>>> GetActiveSessionsAsync(CancellationToken ct);
    Task<Outcome<TwoFactorSetupDto>> GetTwoFactorSetupAsync();
    Task<Outcome<TwoFactorEnabledDto>> EnableTwoFactorAsync(TwoFactorCodeDto codeDto);
    Task<Outcome> DisableTwoFactorAsync();
    Task<Outcome<LoginResponseDto>> VerifyTwoFactorLoginAsync(string pendingToken, string code, CancellationToken ct);
    Task<Outcome<LoginResponseDto>> ExternalLoginAsync(ExternalLoginDto externalLoginDto, CancellationToken ct);
    Task<Outcome> SoftDeleteAccountAsync(string? password, CancellationToken ct);
    Task<Outcome> HardDeleteAccountAsync(string? password, CancellationToken ct);
    Task<Outcome> AdminSoftDeleteUserAsync(string userId, CancellationToken ct);
    Task<Outcome> AdminHardDeleteUserAsync(string userId, CancellationToken ct);
}
