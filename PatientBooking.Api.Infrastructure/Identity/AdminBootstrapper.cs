using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Identifiers;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Infrastructure.Identity;

public static class AdminBootstrapper
{
    public static async Task SeedAsync(
        UserManager<ApplicationUser> userManager,
        PatientBookingDbContext db,
        AdminSeedSettings settings,
        TimeProvider clock,
        ILogger logger,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(settings.Email))
        {
            if (!string.IsNullOrEmpty(settings.Password))
            {
                throw new InvalidOperationException(
                    "AdminSeed:Email is required when a bootstrap password is supplied."
                );
            }

            return;
        }

        // Serialize bootstrap decisions; all account/profile writes must commit together.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var user = await userManager.FindByEmailAsync(settings.Email.Trim());
        var adminUserIds = await db.Admins.Select(a => a.UserId).ToListAsync(ct);

        if (adminUserIds.Count > 0)
        {
            if (
                user is null || adminUserIds.Count != 1 ||
                !string.Equals(adminUserIds[0], user.Id, StringComparison.Ordinal) || user.DeletedAtUtc is not null
            )
            {
                throw new InvalidOperationException(
                    "Admin bootstrap refused: an admin other than the configured active account exists."
                );
            }

            // Never reset an existing admin's password from deployment configuration.
            await transaction.CommitAsync(ct);
            return;
        }

        if (user is not null)
        {
            logger.AdminBootstrapSkippedEmailInUse();
            return;
        }

        user = await CreateAdminUserAsync(userManager, settings, settings.Email.Trim(), clock);
        await CreateAdminProfilesAsync(db, user.Id, clock, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<ApplicationUser> CreateAdminUserAsync(
        UserManager<ApplicationUser> userManager,
        AdminSeedSettings settings,
        string email,
        TimeProvider clock
    )
    {
        if (
            string.IsNullOrWhiteSpace(settings.Password) || string.IsNullOrWhiteSpace(
                settings.FirstName
            ) || string.IsNullOrWhiteSpace(settings.LastName)
        )
        {
            throw new InvalidOperationException(
                "Creating the initial admin requires AdminSeed:Password, FirstName and LastName."
            );
        }

        if (settings.Password.Length > PasswordPolicy.MaximumLength)
        {
            throw new InvalidOperationException(
                $"AdminSeed:Password must be at most {PasswordPolicy.MaximumLength} characters long."
            );
        }

        var user = new ApplicationUser
        {
            Email = email,
            UserName = email,
            FirstName = settings.FirstName.Trim(),
            LastName = settings.LastName.Trim(),
            // The deployment operator provisions this account; no SMTP dependency at startup.
            EmailConfirmed = true,
            CreatedAtUtc = clock.GetUtcNow(),
        };

        var result = await userManager.CreateAsync(user, settings.Password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                "Admin account creation failed. Identity error codes: " + string.Join(
                    ", ",
                    result.Errors.Select(e => e.Code)
                )
            );
        }

        return user;
    }

    // Numbers need the generated Ids, so profiles are saved once before encoding them.
    private static async Task CreateAdminProfilesAsync(
        PatientBookingDbContext db,
        string userId,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var patient = new Patient { UserId = userId, CreatedAtUtc = clock.GetUtcNow() };
        var admin = new Admin { UserId = userId, CreatedAtUtc = clock.GetUtcNow() };
        db.Patients.Add(patient);
        db.Admins.Add(admin);
        await db.SaveChangesAsync(ct);

        patient.MedicalRecordNumber = IdentifierCodeEncoder.Encode(
            patient.Id,
            IdentifierCodeEncoder.MedicalRecordNumberShape
        );
        admin.AdminNumber = IdentifierCodeEncoder.Encode(admin.Id, IdentifierCodeEncoder.AdminNumberShape);
        await db.SaveChangesAsync(ct);
    }
}
