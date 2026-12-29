using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// One Idempotency-Key must never produce two bookings, however its requests arrive.
[Collection(ConformanceCollection.Name)]
public sealed class IdempotencyRaceTests(ConformanceFixture fixture)
{
    private const int Racers = 8;
    private const string SlotUnavailable = "bookings.slot-unavailable";

    [Fact]
    public async Task CreateBooking_SameKeyStorm_CreatesOneBookingAndOneOfEachEffect()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignedInPatient patient = await fixture.SignInNewPatientAsync(ct);
        int patientId = await fixture.Database.PatientIdAsync(patient.UserId);
        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");
        List<int> booked = [];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            string key = Guid.NewGuid().ToString();
            DateTime start = RaceRequests.Slot(i, 9);
            await gate.CloseAsync();
            Task<Reply>[] racers =
            [
                .. Enumerable.Range(0, Racers).Select(_ => fixture.BookAsync(patient.Token, clinicId, start, key)),
            ];
            await gate.WaitUntilHeldAsync(Racers, racers);
            await gate.OpenAsync();
            Reply[] replies = await Task.WhenAll(racers);

            // A later identical request is the client's retry, and every racer must have seen what it sees.
            Reply retry = (await fixture.BookAsync(patient.Token, clinicId, start, key)).Expect(HttpStatusCode.OK);
            Assert.All(replies, reply => Assert.Equal(retry.Id, reply.Expect(HttpStatusCode.OK).Id));
            Assert.Equal(1, await CountByKeyAsync(patientId, key));
            Assert.Equal(
                1,
                await fixture.Database.CountAsync(
                    """
                    SELECT count(*) FROM "OutboxMessages"
                    WHERE "Transport" = 'Kafka' AND ("Payload"::jsonb ->> 'bookingId')::int = $1
                    """,
                    retry.Id
                )
            );
            Assert.Equal(
                i + 1,
                await fixture.Database.CountAsync(
                    """
                    SELECT count(*) FROM "EmailOutboxMessages"
                    WHERE "Recipient" = $1 AND "Kind" = 'BookingConfirmation'
                    """,
                    patient.Email
                )
            );
            booked.Add(retry.Id);
        }

        IReadOnlyList<PublishedEvent> events = await BookingEventLog.ReadAsync(fixture, clinicId);
        Assert.Equal(
            booked.Select(id => new PublishedEvent(id, BookingEventLog.Created)).OrderBy(e => e.BookingId),
            events.OrderBy(e => e.BookingId)
        );
    }

    // Two clinics, because within one the slot and number rules would also stop a second booking.
    [Fact]
    public async Task CreateBooking_SameKeyDifferentBodies_BooksOnlyOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int firstClinicId = await fixture.CreateClinicAsync(ct);
        int secondClinicId = await fixture.CreateClinicAsync(ct);
        SignedInPatient patient = await fixture.SignInNewPatientAsync(ct);
        int patientId = await fixture.Database.PatientIdAsync(patient.UserId);
        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");
        int firstClinicWins = 0;

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            string key = Guid.NewGuid().ToString();
            (int ClinicId, DateTime Start)[] bodies =
            [
                (firstClinicId, RaceRequests.Slot(i, 9)),
                (secondClinicId, RaceRequests.Slot(i, 11)),
                (firstClinicId, RaceRequests.Slot(i, 13)),
            ];

            // Rotated, so no body is always sent first.
            (int ClinicId, DateTime Start)[] sent =
            [
                .. Enumerable.Range(0, Racers).Select(racer => bodies[(racer + i) % bodies.Length]),
            ];
            await gate.CloseAsync();
            Task<Reply>[] racers =
            [
                .. sent.Select(body => fixture.BookAsync(patient.Token, body.ClinicId, body.Start, key)),
            ];
            await gate.WaitUntilHeldAsync(Racers, racers);
            await gate.OpenAsync();
            Reply[] replies = await Task.WhenAll(racers);

            Assert.Equal(1, await CountByKeyAsync(patientId, key));
            int winnerClinicId = await fixture.Database.ScalarAsync<int>(
                """SELECT "ClinicId" FROM "Bookings" WHERE "PatientId" = $1 AND "IdempotencyKey" = $2""",
                patientId,
                key
            );
            int winnerId = await fixture.Database.ScalarAsync<int>(
                """SELECT "Id" FROM "Bookings" WHERE "PatientId" = $1 AND "IdempotencyKey" = $2""",
                patientId,
                key
            );

            // The key is looked up per clinic: the winner's clinic replays it, and the other one refuses.
            for (int racer = 0; racer < Racers; racer++)
            {
                if (sent[racer].ClinicId == winnerClinicId)
                {
                    Assert.Equal(winnerId, replies[racer].Expect(HttpStatusCode.OK).Id);
                }
                else
                {
                    replies[racer].ExpectConflict(SlotUnavailable);
                }
            }

            // A later request with a new body still gets the first booking, and books nothing.
            Reply later = await fixture.BookAsync(patient.Token, winnerClinicId, RaceRequests.Slot(i, 15), key);
            Assert.Equal(winnerId, later.Expect(HttpStatusCode.OK).Id);
            Assert.Equal(1, await CountByKeyAsync(patientId, key));
            firstClinicWins += winnerClinicId == firstClinicId ? 1 : 0;
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Winning clinic: first {firstClinicWins}, second {RaceRequests.Repeats - firstClinicWins}."
        );
    }

    private Task<long> CountByKeyAsync(int patientId, string key) =>
        fixture.Database.CountAsync(
            """SELECT count(*) FROM "Bookings" WHERE "PatientId" = $1 AND "IdempotencyKey" = $2""",
            patientId,
            key
        );
}
