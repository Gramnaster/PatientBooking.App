using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Identifiers;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Register;

public sealed class RegisterHandler(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    ConfirmationLinkBuilder confirmationLinkBuilder,
    TimeProvider clock
)
{
    // Matches ASP.NET Core Identity's default DataProtectionTokenProviderOptions.TokenLifespan (1
    // day) - Program.cs does not override it. If that default is ever configured explicitly, this
    // must change with it so a queued email's expiry can't outlive (or undercut) the token itself.
    private static readonly TimeSpan ConfirmationLinkLifespan = TimeSpan.FromDays(1);

    public async Task<Outcome<RegisteredUserDto>> HandleAsync(RegisterUserDto registerUserDto, CancellationToken ct)
    {
        ApplicationUser user = new()
        {
            Email = registerUserDto.Email,
            FirstName = registerUserDto.FirstName,
            LastName = registerUserDto.LastName,
            UserName = registerUserDto.Email,
            CreatedAtUtc = clock.GetUtcNow(),
        };

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        // UserManager from Identity will handle the validations for uniqueness
        IdentityResult createResult = await userManager.CreateAsync(user, registerUserDto.Password);
        if (!createResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(createResult.Errors);
        }

        // MRN needs patient.Id, which doesn't exist until this save assigns it
        // so Patient row is saved once without it. Fail = user created with no Patient profile
        Patient patient = new() { UserId = user.Id, CreatedAtUtc = clock.GetUtcNow() };

        patientBookingDbContext.Patients.Add(patient);

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
            patient.MedicalRecordNumber = IdentifierCodeEncoder.Encode(
                patient.Id,
                IdentifierCodeEncoder.MedicalRecordNumberShape
            );

            // Queues the confirmation email in the same transaction instead of awaiting SMTP here -
            // a background worker delivers it, so broker/SMTP downtime can no longer fail registration.
            await EnqueueConfirmationEmailAsync(user, ct);

            await patientBookingDbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return AuthErrors.RegistrationConflict;
        }

        // User now has an ID at this point, which we can use to finalise the creation
        RegisteredUserDto registeredUserDto = new()
        {
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Id = user.Id,
            MedicalRecordNumber = patient.MedicalRecordNumber,
        };

        return new Success<RegisteredUserDto>(registeredUserDto);
    }

    // Queues the email in the outbox instead of sending it inline, so the caller gets a successful
    // Outcome once the transaction commits, not once SMTP replies.
    private async Task EnqueueConfirmationEmailAsync(ApplicationUser user, CancellationToken ct)
    {
        var confirmationLink = await confirmationLinkBuilder.BuildAsync(user, ct);
        (string subject, string htmlBody) = ComposeConfirmationEmail(confirmationLink);
        DateTimeOffset now = clock.GetUtcNow();

        // Same subject/body the synchronous resend has always sent - only the composition point
        // moved, from SmtpIdentityEmailSender (post-dequeue) to here (pre-stage), so the shared
        // consumer never needs registration-specific formatting knowledge. Expiry is aligned to the
        // token's own lifespan: a link delivered after the token has expired would just fail
        // email confirmation anyway, so there is no point sending (or recording as sent) an email past
        // that point.
        EmailEnvelope evt = new(
            Guid.CreateVersion7(),
            user.Email!,
            subject,
            htmlBody,
            PlainTextBody: null,
            now,
            now + ConfirmationLinkLifespan,
            Kind: "RegistrationConfirmation"
        );

        EmailOutboxMessage outboxMessage = new()
        {
            Id = evt.NotificationId,
            Recipient = user.Email!,
            Kind = evt.Kind,
            Payload = JsonSerializer.Serialize(evt),
            CreatedAtUtc = now,
        };

        await patientBookingDbContext.EmailOutboxMessages.AddAsync(outboxMessage, ct);
    }

    // Same subject/body as the synchronous resend-confirmation email.
    private static (string Subject, string HtmlBody) ComposeConfirmationEmail(string confirmationLink) =>
        ("Confirm your email", $"""Please confirm your Patient Booking account by <a href="{WebUtility.HtmlEncode(confirmationLink)}">clicking here</a>""");
}
