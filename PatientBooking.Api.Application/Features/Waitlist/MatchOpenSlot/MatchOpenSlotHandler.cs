using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.MatchOpenSlot;

// Offers a freed slot to the patient who has waited longest. The offer, its expiry message and its email commit together.
public sealed class MatchOpenSlotHandler(
    IPatientBookingDbContext patientBookingDbContext,
    IWaitlistMatchingStore matchingStore,
    IClinicOperationsNotifier notifier,
    IOutboxWakeUp outboxWakeUp,
    IOptions<WaitlistOptions> options,
    TimeProvider clock
)
{
    // Returning normally means the message is settled and can be acknowledged. A throw means retry it.
    public async Task HandleAsync(Guid messageId, SlotOpened slot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);

        await using IDbContextTransaction transaction = await patientBookingDbContext.Database.BeginTransactionAsync(
            ct
        );

        // First statement in the transaction, so a redelivered message can never offer twice.
        if (!await matchingStore.TryClaimMessageAsync(messageId, WaitlistInbox.ConsumerName, clock.GetUtcNow(), ct))
        {
            return;
        }

        WaitlistOfferNotification? offer = await TryOfferAsync(slot, ct);
        await patientBookingDbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (offer is not null)
        {
            outboxWakeUp.NotifyRabbitMq();
            notifier.PublishWaitlistOffer(offer);
        }
    }

    private async Task<WaitlistOfferNotification?> TryOfferAsync(SlotOpened slot, CancellationToken ct)
    {
        DateOnly date = DateOnly.FromDateTime(slot.SlotStartUtc.UtcDateTime);
        await matchingStore.LockClinicDateAsync(slot.ClinicId, date, ct);

        // Read after the lock, because waiting for it can take time.
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset expiresAt = now + options.Value.OfferTtl;
        if (slot.SlotStartUtc <= expiresAt || !await IsSlotOfferableAsync(slot, now, ct))
        {
            return null;
        }

        int slotMinutes = (int)(slot.SlotEndUtc - slot.SlotStartUtc).TotalMinutes;
        WaitlistEntry? entry = await matchingStore.FindOldestWaitingAsync(slot.ClinicId, date, slotMinutes, now, ct);
        if (entry is null)
        {
            return null;
        }

        if (entry.OfferSlot(slot.SlotStartUtc, expiresAt, now).Value is not Success)
        {
            throw new InvalidOperationException("A row-locked waiting entry refused an offer.");
        }

        // The entry rounds its expiry to what PostgreSQL stores, and the message must match it exactly.
        DateTimeOffset storedExpiry = entry.OfferExpiresAtUtc!.Value;
        await patientBookingDbContext.OutboxMessages.AddAsync(
            WorkflowMessages.OfferMade(new OfferExpiry(entry.Id, storedExpiry), now),
            ct
        );

        string userId = await StageEmailAsync(entry, storedExpiry, now, ct);
        return new WaitlistOfferNotification(
            entry.Id,
            entry.ClinicId,
            userId,
            slot.SlotStartUtc,
            entry.OfferedSlotEndUtc!.Value,
            storedExpiry
        );
    }

    private async Task<bool> IsSlotOfferableAsync(SlotOpened slot, DateTimeOffset now, CancellationToken ct)
    {
        TimeSpan endOfDay = slot.SlotStartUtc.UtcDateTime.TimeOfDay + (slot.SlotEndUtc - slot.SlotStartUtc);
        if (endOfDay >= TimeSpan.FromDays(1))
        {
            return false;
        }

        DayOfWeek day = slot.SlotStartUtc.UtcDateTime.DayOfWeek;
        TimeOnly startTime = TimeOnly.FromDateTime(slot.SlotStartUtc.UtcDateTime);
        TimeOnly endTime = TimeOnly.FromTimeSpan(endOfDay);

        // Same rules BookingPlacement applies, so an offer never points at a slot the patient cannot book.
        bool isOpen = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == slot.ClinicId && c.DeletedAtUtc == null,
            ct
        ) && await patientBookingDbContext.ClinicOperatingHours.AnyAsync(
            h => h.ClinicId == slot.ClinicId && h.DayOfWeek == day && h.OpenTime != null && h.CloseTime !=
                null && startTime >= h.OpenTime && endTime <= h.CloseTime,
            ct
        );
        if (!isOpen)
        {
            return false;
        }

        return !await matchingStore.HasOverlappingBookingOrOfferAsync(
            slot.ClinicId,
            slot.SlotStartUtc,
            slot.SlotEndUtc,
            now,
            ct
        );
    }

    // Returns the patient's user id, which routes the realtime event.
    private async Task<string> StageEmailAsync(
        WaitlistEntry entry,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var recipient = await patientBookingDbContext
            .Patients
            .Where(p => p.Id == entry.PatientId)
            .Select(
                p =>
                    new
                    {
                        p.UserId,
                        p.User!.Email,
                        p.User.FirstName,
                        p.User.LastName,
                        p.User.EmailConfirmed,
                        PatientDeletedAtUtc = p.DeletedAtUtc,
                        UserDeletedAtUtc = p.User.DeletedAtUtc,
                    }
            )
            .FirstAsync(ct);

        // A soft delete can commit after the store picked the entry.
        if (
            recipient is { EmailConfirmed: true, PatientDeletedAtUtc: null, UserDeletedAtUtc: null } &&
            !string.IsNullOrWhiteSpace(recipient.Email)
        )
        {
            string clinicName = await patientBookingDbContext
                .Clinics
                .Where(c => c.Id == entry.ClinicId)
                .Select(c => c.Name)
                .FirstAsync(ct);
            await patientBookingDbContext.EmailOutboxMessages.AddAsync(
                CreateEmail(
                    recipient.Email,
                    $"{recipient.LastName}, {recipient.FirstName}",
                    clinicName,
                    entry,
                    expiresAt,
                    now
                ),
                ct
            );
        }

        return recipient.UserId;
    }

    private static EmailOutboxMessage CreateEmail(
        string email,
        string patientName,
        string clinicName,
        WaitlistEntry entry,
        DateTimeOffset expiresAt,
        DateTimeOffset now
    )
    {
        string htmlBody = string.Create(
            CultureInfo.InvariantCulture,
            $"Hi {WebUtility.HtmlEncode(patientName)}, a {entry.DurationMinutes}-minute slot opened at {WebUtility.HtmlEncode(clinicName)} on {entry.OfferedSlotStartUtc!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Accept the offer before {expiresAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC or it goes to the next patient. The slot is not held, so accept early."
        );

        EmailEnvelope envelope = new(
            Guid.CreateVersion7(),
            email,
            "A slot opened for your waitlist request",
            htmlBody,
            PlainTextBody: null,
            now,
            ExpiresAtUtc: expiresAt,
            Kind: "WaitlistOffer"
        );

        return new EmailOutboxMessage
        {
            Id = envelope.NotificationId,
            Recipient = email,
            Kind = envelope.Kind,
            Payload = JsonSerializer.Serialize(envelope),
            CreatedAtUtc = now,
        };
    }
}
