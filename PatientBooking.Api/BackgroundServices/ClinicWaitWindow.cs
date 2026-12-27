using PatientBooking.Api.Application.Abstractions.Realtime;

namespace PatientBooking.Api.BackgroundServices;

// One clinic's trailing waits. Time comes from the events, so reading them again leads to the same alerts.
internal sealed class ClinicWaitWindow(int clinicId, TimeSpan length, TimeSpan threshold)
{
    private readonly PriorityQueue<(Guid EventId, long WaitSeconds), DateTimeOffset> samples = new();
    private readonly HashSet<Guid> eventIds = [];
    private long totalWaitSeconds;
    private DateTimeOffset? lastAlertAt;

    public DateTimeOffset EndUtc { get; private set; } = DateTimeOffset.MinValue;

    // Returns an alert when this sample leaves the average over the threshold and the last alert is a window old.
    public ClinicSlaAlertNotification? Add(
        Guid eventId,
        DateTimeOffset startedAt,
        long waitSeconds,
        DateTimeOffset now,
        bool mayAlert
    )
    {
        // A host clock that runs ahead must not push the window into the future.
        DateTimeOffset reached = startedAt < now ? startedAt : now;
        DateTimeOffset end = reached > EndUtc ? reached : EndUtc;
        DateTimeOffset start = end - length;
        if (startedAt <= start || !eventIds.Add(eventId))
        {
            return null;
        }

        EndUtc = end;
        samples.Enqueue((eventId, waitSeconds), startedAt);
        totalWaitSeconds += waitSeconds;
        DropSamplesUpTo(start);

        double average = (double)totalWaitSeconds / samples.Count;
        if (!mayAlert || average <= threshold.TotalSeconds || EndUtc - lastAlertAt < length)
        {
            return null;
        }

        lastAlertAt = EndUtc;
        return new ClinicSlaAlertNotification(clinicId, average, threshold.TotalSeconds, samples.Count, start, EndUtc);
    }

    private void DropSamplesUpTo(DateTimeOffset start)
    {
        while (samples.TryPeek(out (Guid EventId, long WaitSeconds) oldest, out DateTimeOffset at) && at <= start)
        {
            samples.Dequeue();
            eventIds.Remove(oldest.EventId);
            totalWaitSeconds -= oldest.WaitSeconds;
        }
    }
}
