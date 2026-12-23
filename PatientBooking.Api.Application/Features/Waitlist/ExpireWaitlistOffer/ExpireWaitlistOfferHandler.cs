using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.ExpireWaitlistOffer;

// Ends an ignored offer and frees its slot again in one transaction, so a crash cannot strand the next patient.
public sealed class ExpireWaitlistOfferHandler(
    IPatientBookingDbContext patientBookingDbContext,
    IWaitlistMatchingStore matchingStore,
    IOutboxWakeUp outboxWakeUp,
    TimeProvider clock
)
{
    // Returning normally means the message is settled. A concurrent accept throws on xmin, and the retry sees the winner.
    public async Task HandleAsync(Guid messageId, OfferExpiry expiry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expiry);

        await using IDbContextTransaction transaction = await patientBookingDbContext.Database.BeginTransactionAsync(
            ct
        );

        DateTimeOffset now = clock.GetUtcNow();
        if (!await matchingStore.TryClaimMessageAsync(messageId, WaitlistInbox.ConsumerName, now, ct))
        {
            return;
        }

        OutboxMessage? followUp = await SettleAsync(expiry, now, ct);
        if (followUp is not null)
        {
            await patientBookingDbContext.OutboxMessages.AddAsync(followUp, ct);
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        if (followUp is not null)
        {
            outboxWakeUp.NotifyRabbitMq();
        }
    }

    // Null when the offer was accepted, withdrawn or replaced, which makes this message stale.
    private async Task<OutboxMessage?> SettleAsync(OfferExpiry expiry, DateTimeOffset now, CancellationToken ct)
    {
        WaitlistEntry? entry = await patientBookingDbContext.WaitlistEntries.FirstOrDefaultAsync(
            e => e.Id == expiry.WaitlistEntryId && e.Status == WaitlistStatus.Offered && e.OfferExpiresAtUtc == expiry.OfferExpiresAtUtc,
            ct
        );
        if (entry is not { OfferedSlotStartUtc: { } slotStart, OfferedSlotEndUtc: { } slotEnd })
        {
            return null;
        }

        // The broker's clock can run ahead of this one.
        if (expiry.OfferExpiresAtUtc > now)
        {
            return WorkflowMessages.OfferExpired(expiry, now);
        }

        if (entry.Expire(now).Value is not Success)
        {
            throw new InvalidOperationException("A due offer refused to expire.");
        }

        return WorkflowMessages.SlotOpened(new SlotOpened(entry.ClinicId, slotStart, slotEnd), now);
    }
}
