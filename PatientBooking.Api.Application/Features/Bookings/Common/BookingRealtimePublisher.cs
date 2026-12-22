using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// Call only after the write has committed. Nothing here may fail the request.
public sealed class BookingRealtimePublisher(
    IPatientBookingDbContext patientBookingDbContext,
    IClinicOperationsNotifier notifier,
    TimeProvider clock,
    ILogger<BookingRealtimePublisher> logger
)
{
    private static readonly TimeSpan QueueQueryTimeout = TimeSpan.FromSeconds(5);

    // cwm:ignore AP009 No request token: a client that disconnects after the commit must not skip the notifications.
    public async Task PublishAsync(BookingStateChangedNotification change)
    {
        ArgumentNullException.ThrowIfNull(change);

        notifier.PublishBookingStateChanged(change);

        // A patient enters the queue at check-in and leaves it when the consultation starts. Cancel and
        // no-show apply to Scheduled bookings only, so no other status can move the queue.
        if (change.Status is BookingStatus.CheckedIn or BookingStatus.InConsultation)
        {
            await PublishQueuePositionsAsync(change.ClinicId, change.Date);
        }

        notifier.PublishClinicBoardDirty(change.ClinicId, change.Date);
    }

    private async Task PublishQueuePositionsAsync(int clinicId, DateOnly date)
    {
        try
        {
            using CancellationTokenSource timeout = new(QueueQueryTimeout, clock);

            var waiting = await patientBookingDbContext
                .Bookings
                .AsNoTracking()
                .Where(
                    b => b.ClinicId == clinicId && b.AppointmentDateUtc == date && b.DeletedAtUtc ==
                        null && b.Status == BookingStatus.CheckedIn
                )
                .OrderBy(b => b.CheckedInAtUtc)
                .ThenBy(b => b.Id)
                .Select(b => new { b.Id, b.Patient!.UserId })
                .ToListAsync(timeout.Token);

            if (waiting.Count > 0)
            {
                notifier.PublishQueuePositionsUpdated([
                    .. waiting.Select(
                        (w, index) => new QueuePositionNotification(clinicId, date, w.Id, w.UserId, index + 1)
                    )
                ]);
            }
        }
#pragma warning disable CA1031 // The write is committed, so a failed read must not turn the response into an error.
        // cwm:ignore AP005 Must also catch the 5 s timeout cancellation, so no OperationCanceledException filter.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.QueuePositionPublishFailed(ex, clinicId, date);
        }
    }
}
