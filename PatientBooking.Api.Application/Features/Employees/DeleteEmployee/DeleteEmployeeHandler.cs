using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Employees.DeleteEmployee;

public sealed class DeleteEmployeeHandler(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    IUserConnectionRevoker connectionRevoker,
    TimeProvider clock
)
{
    public async Task<Outcome> HandleAsync(int id, CancellationToken ct)
    {
        Employee? employee = await patientBookingDbContext.Employees.FirstOrDefaultAsync(
            e => e.Id == id && e.DeletedAtUtc == null,
            ct
        );

        if (employee is null)
        {
            return EmployeeErrors.NotFound(id);
        }

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);
        var user = await userManager.FindByIdAsync(employee.UserId);
        if (user is null)
            return EmployeeErrors.AccountNotFound;

        var now = clock.GetUtcNow();
        user.UpdatedAtUtc = now;
        user.DeletedAtUtc = now;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;

        var updateResult = await userManager.UpdateSecurityStampAsync(user);
        if (!updateResult.Succeeded)
            return EmployeeErrors.IdentityRejected(updateResult.Errors);

        var tokens = await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ToListAsync(ct);
        foreach (var token in tokens)
            token.Revoke(now);

        employee.UpdatedAtUtc = now;
        employee.DeletedAtUtc = now;
        await patientBookingDbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // The deletion is committed, so the request token must not skip this.
        await connectionRevoker.RevokeUserConnectionsAsync(user.Id, CancellationToken.None);

        return Success.Instance;
    }
}
