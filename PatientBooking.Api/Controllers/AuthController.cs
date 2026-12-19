using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.ConfirmEmail;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Application.Features.Auth.DeleteUser;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Application.Features.Auth.ForgotPassword;
using PatientBooking.Api.Application.Features.Auth.ListSessions;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Auth.Logout;
using PatientBooking.Api.Application.Features.Auth.RefreshSession;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Features.Auth.ResendConfirmation;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Application.Features.Auth.RevokeSession;
using PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorLogin;
using PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;

// For more information on enabling Web API for empty projects, visit https://go.microsoft.com/fwlink/?LinkID=397860

namespace PatientBooking.Api.Controllers;

// Each action resolves only its own slice handler ([FromServices]), so the controller has no constructor.
[Route("api/[controller]")]
[ApiController]
public class AuthController : BaseApiController
{
    // POST: api/<AuthController>
    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<ActionResult<RegisteredUserDto>> RegisterAsync(
        RegisterUserDto registerUserDto,
        [FromServices] RegisterHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(registerUserDto, ct);
        return ToActionResult(result);
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponseDto>> LoginAsync(
        LoginUserDto loginUserDto,
        [FromServices] LoginHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(loginUserDto, ct);
        return ToActionResult(result);
    }

    [HttpGet("confirm-email")]
    [AllowAnonymous]
    public async Task<ActionResult> ConfirmEmailAsync(
        [FromQuery] string userId,
        [FromQuery] string token,
        [FromServices] ConfirmEmailHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(userId, token, ct);
        return ToActionResult(result);
    }

    [HttpPost("resend-confirmation")]
    [AllowAnonymous]
    public async Task<ActionResult> ResendConfirmationAsync(
        ResendConfirmationDto resendConfirmationDto,
        [FromServices] ResendConfirmationHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(resendConfirmationDto.Email, ct);
        return ToActionResult(result);
    }

    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<ActionResult> ForgotPasswordAsync(
        ForgotPasswordDto forgotPasswordDto,
        [FromServices] ForgotPasswordHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(forgotPasswordDto.Email, ct);
        return ToActionResult(result);
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<ActionResult> ResetPasswordAsync(
        ResetPasswordDto resetPasswordDto,
        [FromServices] ResetPasswordHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(resetPasswordDto, ct);
        return ToActionResult(result);
    }

    // Anonymous. Caller's access token may already be expired (which is the point of calling this),
    // So only the refresh token itself is checked.
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponseDto>> RefreshTokenAsync(
        RefreshTokenRequestDto requestDto,
        [FromServices] RefreshSessionHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(requestDto.RefreshToken, ct);
        return ToActionResult(result);
    }

    // Requires the caller's own bearer token, unlike refresh - logout is a deliberate action taken by
    // an authenticated session, not a credential-recovery path
    [HttpPost("logout")]
    [Authorize]
    public async Task<ActionResult> LogoutAsync(
        RefreshTokenRequestDto requestDto,
        [FromServices] LogoutHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(requestDto.RefreshToken, ct);
        return ToActionResult(result);
    }

    [HttpGet("sessions")]
    [Authorize]
    public async Task<ActionResult<IEnumerable<RefreshTokenSessionDto>>> GetActiveSessionsAsync(
        [FromServices] ListSessionsHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpDelete("sessions/{sessionId:int}")]
    [Authorize]
    public async Task<ActionResult> RevokeSessionsAsync(
        int sessionid,
        [FromServices] RevokeSessionHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(sessionid, ct);
        return ToActionResult(result);
    }

    [HttpGet("2fa/setup")]
    [Authorize]
    public async Task<ActionResult<TwoFactorSetupDto>> GetTwoFactorSetupAsync(
        [FromServices] TwoFactorSetupHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpPost("2fa/enable")]
    [Authorize]
    public async Task<ActionResult<TwoFactorEnabledDto>> EnableTwoFactorAsync(
        TwoFactorCodeDto codeDto,
        [FromServices] TwoFactorEnableHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(codeDto, ct);
        return ToActionResult(result);
    }

    [HttpPost("2fa/disable")]
    [Authorize]
    public async Task<ActionResult> DisableTwoFactorAsync(
        [FromServices] TwoFactorDisableHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpPost("2fa/login")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponseDto>> VerifyTwoFactorLoginAsync(
        [FromHeader(Name = "Authorization")] string? authorization,
        TwoFactorCodeDto codeDto,
        [FromServices] TwoFactorLoginHandler handler,
        CancellationToken ct
    )
    {
        if (
            string.IsNullOrWhiteSpace(authorization) ||
            !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        )
        {
            return Unauthorized();
        }

        var pendingToken = authorization["Bearer ".Length..].Trim();

        var result = await handler.HandleAsync(pendingToken, codeDto.Code, ct);
        return ToActionResult(result);
    }

    [HttpPost("external")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponseDto>> ExternalLoginAsync(
        ExternalLoginDto externalLoginDto,
        [FromServices] ExternalLoginHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(externalLoginDto, ct);
        return ToActionResult(result);
    }

    [HttpDelete("account")]
    [Authorize]
    public async Task<ActionResult> SoftDeleteAccountAsync(
        DeleteAccountDto deleteAccountDto,
        [FromServices] DeleteAccountHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.SoftDeleteAsync(deleteAccountDto.Password, ct);
        return ToActionResult(result);
    }

    [HttpDelete("account/permanent")]
    [Authorize]
    public async Task<ActionResult> HardDeleteAccountAsync(
        DeleteAccountDto deleteAccount,
        [FromServices] DeleteAccountHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HardDeleteAsync(deleteAccount.Password, ct);
        return ToActionResult(result);
    }

    [HttpDelete("users/{userId}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult> AdminSoftDeleteUserAsync(
        string userId,
        [FromServices] DeleteUserHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.SoftDeleteAsync(userId, ct);
        return ToActionResult(result);
    }

    [HttpDelete("users/{userId}/permanent")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult> AdminHardDeleteUserAsync(
        string userId,
        [FromServices] DeleteUserHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HardDeleteAsync(userId, ct);
        return ToActionResult(result);
    }
}
