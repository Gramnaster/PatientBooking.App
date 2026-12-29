using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Two changes to one booking: one wins, and only the winner is stored and published.
[Collection(ConformanceCollection.Name)]
public sealed class BookingTransitionRaceTests(ConformanceFixture fixture)
{
    [Fact]
    public async Task CancelBooking_AgainstCheckIn_HasOneWinner()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignedInPatient patient = await fixture.SignInNewPatientAsync(ct);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, patient.Token);
        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "UPDATE", "Bookings");
        List<(int BookingId, string Status, string EventType)> winners = [];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            int bookingId = await fixture.BookedIdAsync(patient.Token, clinicId, RaceRequests.Slot(i, 9));
            await gate.CloseAsync();
            Task<Reply> cancel = fixture.CancelAsync(patient.Token, bookingId);
            Task<Reply> checkIn = fixture.TransitionAsync(clinicId, bookingId, "check-in");
            await gate.WaitUntilHeldAsync(2, [cancel, checkIn]);
            await gate.OpenAsync();
            Reply cancelled = await cancel;
            Reply checkedIn = await checkIn;

            bool isCancelled = cancelled.Status == HttpStatusCode.NoContent;
            if (isCancelled)
            {
                checkedIn.ExpectConflict();
                winners.Add((bookingId, "Cancelled", BookingEventLog.Cancelled));
            }
            else
            {
                cancelled.ExpectConflict();
                checkedIn.Expect(HttpStatusCode.OK);
                winners.Add((bookingId, "CheckedIn", BookingEventLog.CheckedIn));
            }

            Assert.Equal(winners[^1].Status, await StatusAsync(bookingId));
            Assert.Equal(
                isCancelled ? 2 : 0,
                await fixture.Database.CountAsync(
                    """
                    SELECT (SELECT count(*) FROM "Bookings" WHERE "Id" = $1 AND "DeletedAtUtc" IS NOT NULL)
                         + (SELECT count(*) FROM "EmailOutboxMessages"
                            WHERE "Recipient" = $2 AND "Kind" = 'BookingCancellation'
                              AND "CreatedAtUtc" = (SELECT "DeletedAtUtc" FROM "Bookings" WHERE "Id" = $1))
                    """,
                    bookingId,
                    patient.Email
                )
            );
            // A check-in winner leaves no DeletedAtUtc to match, so a losing cancel's email shows only in the total.
            Assert.Equal(
                winners.Count(w => string.Equals(w.Status, "Cancelled", StringComparison.Ordinal)),
                await fixture.Database.CountAsync(
                    """
                    SELECT count(*) FROM "EmailOutboxMessages"
                    WHERE "Recipient" = $1 AND "Kind" = 'BookingCancellation'
                    """,
                    patient.Email
                )
            );
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Cancel won {winners.Count(w => string.Equals(w.Status, "Cancelled", StringComparison.Ordinal))} of {RaceRequests.Repeats}."
        );
        await AssertOnlyWinnersPublishedAsync(hub, patient, clinicId, winners, [("Scheduled", BookingEventLog.Created)]);
    }

    // Cancelling is no longer allowed once the consultation started, so it must lose to either completion.
    [Fact]
    public async Task CompleteBooking_AgainstCompleteAndCancel_CompletesOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignedInPatient patient = await fixture.SignInNewPatientAsync(ct);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, patient.Token);
        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "UPDATE", "Bookings");
        List<(int BookingId, string Status, string EventType)> winners = [];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            int bookingId = await fixture.BookedIdAsync(patient.Token, clinicId, RaceRequests.Slot(i, 9));
            (await fixture.TransitionAsync(clinicId, bookingId, "check-in")).Expect(HttpStatusCode.OK);
            (await fixture.TransitionAsync(clinicId, bookingId, "start")).Expect(HttpStatusCode.OK);
            await gate.CloseAsync();
            Task<Reply>[] completions =
            [
                fixture.TransitionAsync(clinicId, bookingId, "complete"),
                fixture.TransitionAsync(clinicId, bookingId, "complete"),
            ];
            Task<Reply> cancel = fixture.CancelAsync(patient.Token, bookingId);
            await gate.WaitUntilHeldAsync(2, completions);
            (await cancel).ExpectConflict("bookings.invalid-status-transition");
            await gate.OpenAsync();
            Reply[] replies = await Task.WhenAll(completions);

            Assert.Single(replies, reply => reply.Status == HttpStatusCode.OK);
            Assert.Single(replies, reply => reply.Status != HttpStatusCode.OK).ExpectConflict();
            Assert.Equal("Completed", await StatusAsync(bookingId));
            winners.Add((bookingId, "Completed", BookingEventLog.Completed));
        }

        await AssertOnlyWinnersPublishedAsync(
            hub,
            patient,
            clinicId,
            winners,
            [
                ("Scheduled", BookingEventLog.Created),
                ("CheckedIn", BookingEventLog.CheckedIn),
                ("InConsultation", "booking.consultation-started.v1"),
            ]
        );
    }

    private Task<string?> StatusAsync(int bookingId) =>
        fixture.Database.ScalarAsync<string>("""SELECT "Status" FROM "Bookings" WHERE "Id" = $1""", bookingId);

    // Setup events aside, the hub and Kafka hold exactly one event per booking: the winner's.
    private async Task AssertOnlyWinnersPublishedAsync(
        HubListener hub,
        SignedInPatient patient,
        int clinicId,
        List<(int BookingId, string Status, string EventType)> winners,
        (string Status, string EventType)[] setup
    )
    {
        // Events are dispatched in order, so once this one arrives every earlier one has too.
        int sentinel = await fixture.BookedIdAsync(patient.Token, clinicId, RaceRequests.Slot(RaceRequests.Repeats, 9));
        await hub.WaitForAsync(sentinel, "Scheduled");

        ReceivedBookingChange[] raced =
        [
            .. hub.Received.Where(
                item => item.Change.BookingId != sentinel &&
                    !setup.Any(s => string.Equals(s.Status, item.Change.Status, StringComparison.Ordinal))
            ),
        ];
        Assert.Equal(
            winners.Select(w => (w.BookingId, w.Status)),
            raced.Select(item => (item.Change.BookingId, item.Change.Status)).OrderBy(item => item.BookingId)
        );
        Assert.All(raced, item => Assert.Equal(item.Change.Status, item.StoredStatus));

        IReadOnlyList<PublishedEvent> events = await BookingEventLog.ReadAsync(fixture, clinicId);
        Assert.Equal(
            winners.Select(w => new PublishedEvent(w.BookingId, w.EventType)),
            events
                .Where(
                    e => e.BookingId != sentinel &&
                        !setup.Any(s => string.Equals(s.EventType, e.EventType, StringComparison.Ordinal))
                )
                .OrderBy(e => e.BookingId)
        );
    }
}
