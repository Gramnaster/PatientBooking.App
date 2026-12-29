using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// One clinic, a patient whose cancellations free slots, and a patient who waits for them.
internal sealed class WaitlistScenario
{
    private const int Hour = 10;
    private const int WarmUpDay = 500;

    private readonly ConformanceFixture fixture;
    private readonly SignedInPatient booker;

    // The warm-ups and the bookings cancelled to free each slot.
    private readonly ConcurrentBag<int> setupBookings;

    private WaitlistScenario(
        ConformanceFixture fixture,
        int clinicId,
        SignedInPatient booker,
        SignedInPatient waiter,
        int bookerWarmUpId,
        int waiterWarmUpId
    )
    {
        this.fixture = fixture;
        ClinicId = clinicId;
        this.booker = booker;
        Waiter = waiter;
        WarmUpBookingId = waiterWarmUpId;
        setupBookings = [bookerWarmUpId, waiterWarmUpId];
    }

    public int ClinicId { get; }

    public SignedInPatient Waiter { get; }

    // The waiter's one booking that did not come from an offer.
    public int WarmUpBookingId { get; }

    // A trigger condition matching only this clinic's slot-opened outbox rows.
    public string SlotOpenedRows => string.Create(
        CultureInfo.InvariantCulture,
        $"NEW.\"EventType\" = 'waitlist.slot-opened' AND NEW.\"MessageKey\" = '{ClinicId}'"
    );

    public static async Task<WaitlistScenario> CreateAsync(ConformanceFixture fixture)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignedInPatient booker = await fixture.SignInNewPatientAsync(ct);
        SignedInPatient waiter = await fixture.SignInNewPatientAsync(ct);

        // A first booking carries a surcharge guarded by its own index, so neither patient is new during a race.
        int bookerWarmUp = await fixture.BookedIdAsync(booker.Token, clinicId, RaceRequests.Slot(WarmUpDay, 8));
        int waiterWarmUp = await fixture.BookedIdAsync(waiter.Token, clinicId, RaceRequests.Slot(WarmUpDay, 12));
        return new WaitlistScenario(fixture, clinicId, booker, waiter, bookerWarmUp, waiterWarmUp);
    }

    // Frees a slot on its own day and returns once the waiting patient holds the offer for it.
    public async Task<WaitlistOffer> OfferAsync(int day)
    {
        DateTime start = RaceRequests.Slot(day, Hour);
        int bookingId = await fixture.BookedIdAsync(booker.Token, ClinicId, start);
        setupBookings.Add(bookingId);
        Reply joined = await fixture.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"/api/clinic/{ClinicId}/waitlist"),
            Waiter.Token,
            new { preferredDateUtc = RaceRequests.Day(day) }
        );
        int entryId = joined.Expect(HttpStatusCode.OK).Id;
        (await fixture.CancelAsync(booker.Token, bookingId)).Expect(HttpStatusCode.NoContent);
        await Eventually.TrueAsync(
            async () => string.Equals(await StatusAsync(entryId), "Offered", StringComparison.Ordinal),
            $"waitlist entry {entryId} is offered"
        );
        return new WaitlistOffer(entryId, start);
    }

    public Task<Reply> AcceptAsync(WaitlistOffer offer) =>
        fixture.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"/api/waitlist/{offer.EntryId}/accept"),
            Waiter.Token
        );

    public Task<Reply> LeaveAsync(WaitlistOffer offer) =>
        fixture.SendAsync(
            HttpMethod.Delete,
            string.Create(CultureInfo.InvariantCulture, $"/api/waitlist/{offer.EntryId}"),
            Waiter.Token
        );

    public Task<string?> StatusAsync(int entryId) =>
        fixture.Database.ScalarAsync<string>("""SELECT "Status" FROM "WaitlistEntries" WHERE "Id" = $1""", entryId);

    // Bookings any accept of this entry produced, across all of its offers.
    public Task<long> CountBookingsAsync(int entryId) =>
        fixture.Database.CountAsync(
            """SELECT count(*) FROM "Bookings" WHERE "IdempotencyKey" LIKE $1""",
            string.Create(CultureInfo.InvariantCulture, $"waitlist:{entryId}:%")
        );

    // Every time the slot was handed back to the matcher: the cancellation that freed it, then any decline or expiry.
    public Task<long> CountSlotOpenedAsync(WaitlistOffer offer) =>
        fixture.Database.CountAsync(
            """
            SELECT count(*) FROM "OutboxMessages"
            WHERE "EventType" = 'waitlist.slot-opened' AND "MessageKey" = $1
              AND ("Payload"::jsonb ->> 'SlotStartUtc')::timestamptz = $2
            """,
            ClinicId.ToString(CultureInfo.InvariantCulture),
            offer.SlotStartUtc
        );

    // One committed booking event for the winner, published once, after the row could be read.
    public async Task AssertWinnersPublishedOnceAsync(HubListener hub, IReadOnlyCollection<int> winners)
    {
        // Events are dispatched in order, so once this one arrives every earlier one has too.
        int sentinel = await fixture.BookedIdAsync(Waiter.Token, ClinicId, RaceRequests.Slot(WarmUpDay + 1, 12));
        await hub.WaitForAsync(sentinel, "Scheduled");

        ReceivedBookingChange[] offered =
        [
            .. hub.Received.Where(
                item => item.Change.ClinicId == ClinicId && item.Change.BookingId != sentinel &&
                    item.Change.BookingId != WarmUpBookingId
            ),
        ];
        Assert.Equal(winners.Order(), offered.Select(item => item.Change.BookingId).Order());
        Assert.All(offered, item => Assert.Equal("Scheduled", item.Change.Status));
        Assert.All(offered, item => Assert.Equal("Scheduled", item.StoredStatus));

        // The whole expected set, so an event a loser published is caught even when nothing won.
        IReadOnlyList<PublishedEvent> events = await BookingEventLog.ReadAsync(fixture, ClinicId);
        Assert.Equal(
            winners.Order().Select(id => new PublishedEvent(id, BookingEventLog.Created)),
            events.Where(e => e.BookingId != sentinel && !setupBookings.Contains(e.BookingId)).OrderBy(e => e.BookingId)
        );
    }
}
