using System.Globalization;
using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// An accept in flight as its offer runs out, in both commit orders, raced a batch at a time.
[Collection(ConformanceCollection.Name)]
public sealed class WaitlistExpiryRaceTests(ExpiryHost host) : IClassFixture<ExpiryHost>
{
    // Smaller than the consumer concurrency, so held expiries never stall the queue.
    private const int BatchSize = 5;
    private const int BatchAttempts = 3;

    private static readonly int BatchesPerOrder = Math.Max(1, RaceRequests.Repeats / 10);
    private static readonly TimeSpan MinimumRemaining = TimeSpan.FromSeconds(8);

    private readonly ConformanceFixture fixture = host.Fixture;
    private int nextDay;

    [Fact]
    public async Task AcceptOffer_CommittingBeforeTheExpiryDoes_KeepsTheBooking()
    {
        WaitlistScenario scenario = await WaitlistScenario.CreateAsync(fixture);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, scenario.Waiter.Token);
        await using RaceGate bookingGate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");

        // An expiry writes this row after reading the open offer and before updating it.
        await using RaceGate expiryGate = await RaceGate.BeforeRowAsync(
            fixture,
            "INSERT",
            "OutboxMessages",
            scenario.SlotOpenedRows
        );
        List<int> winners = [];

        for (int batch = 0; batch < BatchesPerOrder; batch++)
        {
            WaitlistOffer[] offers = await OfferBatchAsync(scenario);
            await bookingGate.CloseAsync();
            await expiryGate.CloseAsync();
            Task<Reply>[] accepts = [.. offers.Select(scenario.AcceptAsync)];
            await bookingGate.WaitUntilHeldAsync(BatchSize, accepts);
            await expiryGate.WaitUntilHeldAsync(BatchSize);

            await bookingGate.OpenAsync();
            Reply[] replies = await Task.WhenAll(accepts);
            await expiryGate.OpenAsync();

            winners.AddRange(replies.Select(reply => reply.Expect(HttpStatusCode.OK).Id));
            foreach (WaitlistOffer offer in offers)
            {
                await WaitUntilExpiryIsSettledAsync(offer);
                Assert.Equal("Claimed", await scenario.StatusAsync(offer.EntryId));
                Assert.Equal(1, await scenario.CountBookingsAsync(offer.EntryId));
                Assert.Equal(1, await scenario.CountSlotOpenedAsync(offer));
            }
        }

        await scenario.AssertWinnersPublishedOnceAsync(hub, winners);
    }

    [Fact]
    public async Task AcceptOffer_ExpiryCommittingFirst_BooksNothing()
    {
        WaitlistScenario scenario = await WaitlistScenario.CreateAsync(fixture);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, scenario.Waiter.Token);
        await using RaceGate bookingGate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");

        for (int batch = 0; batch < BatchesPerOrder; batch++)
        {
            WaitlistOffer[] offers = await OfferBatchAsync(scenario);
            await bookingGate.CloseAsync();
            Task<Reply>[] accepts = [.. offers.Select(scenario.AcceptAsync)];
            await bookingGate.WaitUntilHeldAsync(BatchSize, accepts);
            foreach (WaitlistOffer offer in offers)
            {
                await Eventually.TrueAsync(
                    async () => string.Equals(
                        await scenario.StatusAsync(offer.EntryId),
                        "Expired",
                        StringComparison.Ordinal
                    ),
                    $"waitlist entry {offer.EntryId} is expired"
                );
            }

            await bookingGate.OpenAsync();
            Reply[] replies = await Task.WhenAll(accepts);

            foreach (Reply reply in replies)
            {
                reply.ExpectConflict();
            }

            foreach (WaitlistOffer offer in offers)
            {
                Assert.Equal("Expired", await scenario.StatusAsync(offer.EntryId));
                Assert.Equal(0, await scenario.CountBookingsAsync(offer.EntryId));
                Assert.Equal(2, await scenario.CountSlotOpenedAsync(offer));
            }
        }

        await scenario.AssertWinnersPublishedOnceAsync(hub, []);
    }

    // A batch a slow runner made too late is left to expire, and a new one is made on later days.
    private async Task<WaitlistOffer[]> OfferBatchAsync(WaitlistScenario scenario)
    {
        for (int attempt = 0; attempt < BatchAttempts; attempt++)
        {
            WaitlistOffer[] offers = await Task.WhenAll(
                Enumerable.Range(nextDay, BatchSize).Select(scenario.OfferAsync)
            );
            nextDay += BatchSize;
            DateTime firstExpiry = await fixture.Database.ScalarAsync<DateTime>(
                """SELECT min("OfferExpiresAtUtc") FROM "WaitlistEntries" WHERE "Id" = ANY($1)""",
                offers.Select(offer => offer.EntryId).ToArray()
            );
            if (firstExpiry - TimeProvider.System.GetUtcNow().UtcDateTime >= MinimumRemaining)
            {
                return offers;
            }

            // Their expiries must be over before a gate closes, or they would be counted as held.
            foreach (WaitlistOffer offer in offers)
            {
                await WaitUntilExpiryIsSettledAsync(offer);
            }
        }

        throw new InvalidOperationException(
            $"No batch of {BatchSize} offers kept {MinimumRemaining.TotalSeconds} seconds of life."
        );
    }

    // The consumer records a message only in the transaction that settles it.
    private Task WaitUntilExpiryIsSettledAsync(WaitlistOffer offer) =>
        Eventually.TrueAsync(
            async () => await fixture.Database.CountAsync(
                """
                SELECT count(*) FROM "OutboxMessages" AS o
                WHERE o."EventType" IN ('waitlist.offer-made', 'waitlist.offer-expired') AND o."MessageKey" = $1
                  AND NOT EXISTS (SELECT 1 FROM "InboxMessageConsumers" AS i WHERE i."MessageId" = o."Id")
                """,
                offer.EntryId.ToString(CultureInfo.InvariantCulture)
            ) == 0,
            $"the expiry of waitlist entry {offer.EntryId} is settled"
        );
}
