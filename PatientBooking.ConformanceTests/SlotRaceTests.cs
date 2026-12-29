using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Different patients going for the same time: exactly one of them may have it.
[Collection(ConformanceCollection.Name)]
public sealed class SlotRaceTests(ConformanceFixture fixture)
{
    // Every pair of these overlaps, because each one covers 09:15 to 09:30.
    private static readonly (int Minute, int DurationMinutes)[] Requests =
    [
        (0, 30),
        (0, 30),
        (15, 30),
        (15, 30),
        (0, 60),
        (15, 15),
    ];

    [Fact]
    public async Task CreateBooking_OverlappingSlotsByDifferentPatients_HasOneActiveBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        List<SignedInPatient> patients = [];
        foreach (var _ in Requests)
        {
            patients.Add(await fixture.SignInNewPatientAsync(ct));
        }

        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");
        List<int> booked = [];
        int[] wins = new int[Requests.Length];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            await gate.CloseAsync();
            var racers = new Task<Reply>[Requests.Length];
            for (int sent = 0; sent < Requests.Length; sent++)
            {
                // Rotated, so no request is always sent first.
                int racer = (sent + i) % Requests.Length;
                (int minute, int duration) = Requests[racer];
                racers[racer] = fixture.BookAsync(
                    patients[racer].Token,
                    clinicId,
                    RaceRequests.Slot(i, 9, minute),
                    durationMinutes: duration
                );
            }

            await gate.WaitUntilHeldAsync(Requests.Length, racers);
            await gate.OpenAsync();
            Reply[] replies = await Task.WhenAll(racers);

            Reply winner = Assert.Single(replies, reply => reply.Status == HttpStatusCode.OK);
            foreach (Reply loser in replies.Where(reply => reply.Status != HttpStatusCode.OK))
            {
                loser.ExpectConflict("bookings.slot-unavailable");
            }

            Assert.Equal(
                1,
                await fixture.Database.CountAsync(
                    """
                    SELECT count(*) FROM "Bookings"
                    WHERE "ClinicId" = $1 AND "AppointmentDateUtc" = $2 AND "DeletedAtUtc" IS NULL
                    """,
                    clinicId,
                    RaceRequests.Day(i)
                )
            );
            booked.Add(winner.Id);
            wins[Array.IndexOf(replies, winner)]++;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Wins per request: {string.Join(", ", wins)}.");
        IReadOnlyList<PublishedEvent> events = await BookingEventLog.ReadAsync(fixture, clinicId);
        Assert.Equal(
            booked.Select(id => new PublishedEvent(id, BookingEventLog.Created)).OrderBy(e => e.BookingId),
            events.OrderBy(e => e.BookingId)
        );
    }
}
