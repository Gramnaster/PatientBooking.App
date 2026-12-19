using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Authorization;

// DB lookup, not a JWT claim - stays correct if an employee's clinic assignment changes.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via AddScoped<IAuthorizationHandler, T>.")]
internal sealed class AdminOrEmployeeAuthorizationHandler(
    PatientBookingDbContext dbContext
) : AuthorizationHandler<AdminOrEmployeeRequirement, HttpContext>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AdminOrEmployeeRequirement requirement,
        HttpContext resource
    )
    {
        ClaimsPrincipal user = context.User;

        // Unauthenticated callers fail the policy's RequireAuthenticatedUser → 401 challenge.
        if (user is not { Identity.IsAuthenticated: true })
        {
            return;
        }

        if (user.IsInRole("Admin"))
        {
            context.Succeed(requirement);
            return;
        }

        if (
            !user.IsInRole("Employee") ||
            !int.TryParse(
                resource.Request.RouteValues["clinicId"]?.ToString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int clinicId
            )
        )
        {
            return;
        }

        string? userId = user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? user.FindFirst(
            ClaimTypes.NameIdentifier
        )?.Value;

        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        // Excludes soft-deleted Employees - removal from a clinic's roster takes effect immediately.
        bool isAssignedToClinic = await dbContext.Employees.AnyAsync(
            e => e.UserId == userId && e.ClinicId == clinicId && e.DeletedAtUtc == null,
            resource.RequestAborted
        );

        if (isAssignedToClinic)
        {
            context.Succeed(requirement);
        }
    }
}
