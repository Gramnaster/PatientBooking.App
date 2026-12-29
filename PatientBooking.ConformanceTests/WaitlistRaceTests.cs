using System.Globalization;
using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// An open offer can be accepted or left, and only one of those may happen.
[Collection(ConformanceCollection.Name)]
public sealed class WaitlistRaceTests(ConformanceFixture fixture)
{
    private const int Racers = 6;

    [Fact]
    public async Task AcceptOffer_ConcurrentAccepts_BooksOnce()
    {
        WaitlistScenario scenario = await WaitlistScenario.CreateAsync(fixture);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, scenario.Waiter.Token);
        await using RaceGate gate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");
        List<int> winners = [];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            WaitlistOffer offer = await scenario.OfferAsync(i);
            await gate.CloseAsync();
            Task<Reply>[] racers = [.. Enumerable.Range(0, Racers).Select(_ => scenario.AcceptAsync(offer))];
            await gate.WaitUntilHeldAsync(Racers, racers);
            await gate.OpenAsync();
            Reply[] replies = await Task.WhenAll(racers);

            int[] booked = [.. replies.Where(r => r.Status == HttpStatusCode.OK).Select(r => r.Id).Distinct()];
            int winner = Assert.Single(booked);
            foreach (Reply reply in replies.Where(r => r.Status != HttpStatusCode.OK))
            {
                reply.ExpectConflict();
            }

            Assert.Equal(1, await scenario.CountBookingsAsync(offer.EntryId));
            Assert.Equal("Claimed", await scenario.StatusAsync(offer.EntryId));
            winners.Add(winner);
        }

        await scenario.AssertWinnersPublishedOnceAsync(hub, winners);
    }

    [Fact]
    public async Task AcceptOffer_AgainstLeavingTheWaitlist_HasOneWinner()
    {
        WaitlistScenario scenario = await WaitlistScenario.CreateAsync(fixture);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, scenario.Waiter.Token);
        await using RaceGate bookingGate = await RaceGate.BeforeStatementAsync(fixture, "INSERT", "Bookings");
        await using RaceGate leaveGate = await RaceGate.BeforeRowAsync(
            fixture,
            "INSERT",
            "OutboxMessages",
            scenario.SlotOpenedRows
        );
        List<int> winners = [];

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            WaitlistOffer offer = await scenario.OfferAsync(i);
            await bookingGate.CloseAsync();
            await leaveGate.CloseAsync();
            Task<Reply> accept = scenario.AcceptAsync(offer);
            Task<Reply> leave = scenario.LeaveAsync(offer);
            await bookingGate.WaitUntilHeldAsync(1, [accept]);
            await leaveGate.WaitUntilHeldAsync(1, [leave]);

            // Both have read the open offer. Cycle through leave first, accept first, and both at once.
            switch (i % 3)
            {
                case 0:
                    await leaveGate.OpenAsync();
                    (await leave).Expect(HttpStatusCode.NoContent);
                    await bookingGate.OpenAsync();
                    break;
                case 1:
                    await bookingGate.OpenAsync();
                    (await accept).Expect(HttpStatusCode.OK);
                    await leaveGate.OpenAsync();
                    break;
                default:
                    await bookingGate.OpenAsync();
                    await leaveGate.OpenAsync();
                    break;
            }

            Reply accepted = await accept;
            Reply left = await leave;
            if (accepted.Status == HttpStatusCode.OK)
            {
                left.ExpectConflict();
                Assert.Equal("Claimed", await scenario.StatusAsync(offer.EntryId));
                Assert.Equal(1, await scenario.CountBookingsAsync(offer.EntryId));
                Assert.Equal(1, await scenario.CountSlotOpenedAsync(offer));
                winners.Add(accepted.Id);
            }
            else
            {
                accepted.ExpectConflict();
                left.Expect(HttpStatusCode.NoContent);
                Assert.Equal("Cancelled", await scenario.StatusAsync(offer.EntryId));
                Assert.Equal(0, await scenario.CountBookingsAsync(offer.EntryId));
                Assert.Equal(2, await scenario.CountSlotOpenedAsync(offer));
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Accept won {winners.Count}, leave won {RaceRequests.Repeats - winners.Count}."
        );
        await scenario.AssertWinnersPublishedOnceAsync(hub, winners);
    }

    // A sentinel event proves the silence: dispatch is in order, so an early event would have arrived first.
    [Fact]
    public async Task AcceptOffer_CommitHeld_PublishesNothingUntilItCommits()
    {
        WaitlistScenario scenario = await WaitlistScenario.CreateAsync(fixture);
        int otherClinicId = await fixture.CreateClinicAsync(TestContext.Current.CancellationToken);
        await using HubListener hub = await HubListener.ConnectAsync(fixture, scenario.Waiter.Token);
        await using RaceGate gate = await RaceGate.AtCommitAsync(
            fixture,
            "INSERT",
            "Bookings",
            string.Create(CultureInfo.InvariantCulture, $"NEW.\"ClinicId\" = {scenario.ClinicId}")
        );
        WaitlistOffer offer = await scenario.OfferAsync(0);
        await gate.CloseAsync();
        Task<Reply> accept = scenario.AcceptAsync(offer);
        await gate.WaitUntilHeldAsync(1, [accept]);

        int sentinel = await fixture.BookedIdAsync(scenario.Waiter.Token, otherClinicId, RaceRequests.Slot(0, 14));
        await hub.WaitForAsync(sentinel, "Scheduled");

        Assert.DoesNotContain(
            hub.Received,
            item => item.Change.ClinicId == scenario.ClinicId && item.Change.BookingId != scenario.WarmUpBookingId
        );
        await gate.OpenAsync();
        int bookingId = (await accept).Expect(HttpStatusCode.OK).Id;
        await hub.WaitForAsync(bookingId, "Scheduled");
        ReceivedBookingChange published = Assert.Single(hub.Received, item => item.Change.BookingId == bookingId);
        Assert.Equal("Scheduled", published.StoredStatus);
    }
}
