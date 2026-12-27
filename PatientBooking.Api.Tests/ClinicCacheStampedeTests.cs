using System.Net;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Cold-cache stampede: many concurrent readers of one clinic reach the database once.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicCacheStampedeTests(ClinicCacheTestFixture fixture)
{
    private const int Readers = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetClinic_TwentyConcurrentColdReads_HitDatabaseOnce()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        HttpClient[] clients = [.. Enumerable.Range(0, Readers).Select(_ => fixture.CreateIsolatedClient())];
        fixture.Sql.Reset();

        HttpResponseMessage[] responses = await Task.WhenAll(
            clients.Select(client => ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}", Ct))
        );

        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(1, fixture.Sql.CountClinicSelects());
        }
        finally
        {
            DisposeAll(responses, clients);
        }
    }

    // Nobody else waits for this query, so it stops with its caller and the next reader starts a new one.
    [Fact]
    public async Task GetClinic_OnlyCallerCancelled_StopsItsQueryAndNextReaderGetsOk()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        HttpClient[] clients = [fixture.CreateIsolatedClient(), fixture.CreateIsolatedClient()];
        using CancellationTokenSource firstCaller = new();
        TaskCompletionSource never = new();
        HttpResponseMessage[] later = [];
        fixture.Sql.Reset();
        fixture.Sql.Hold = never.Task;

        try
        {
            Task<HttpResponseMessage> first = ClinicCacheRequests.GetAsync(clients[0], $"/api/Clinic/{clinicId}", firstCaller.Token);
            await BookingEventStream.WaitAsync(() => fixture.Sql.CountClinicSelects() == 1, Ct);
            await firstCaller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            await BookingEventStream.WaitAsync(() => fixture.Sql.CancelledWhileHeld == 1, Ct);
            fixture.Sql.Hold = null;
            later = [await ClinicCacheRequests.GetAsync(clients[1], $"/api/Clinic/{clinicId}", Ct)];

            Assert.Equal(HttpStatusCode.OK, Assert.Single(later).StatusCode);
            Assert.Equal(2, fixture.Sql.CountClinicSelects());
        }
        finally
        {
            fixture.Sql.Hold = null;
            DisposeAll(later, clients);
        }
    }

    // The query is held open until every other caller has joined it, so the cancelled caller is never the only one.
    [Fact]
    public async Task GetClinic_FirstCallerCancelled_OthersStillGetOkAndDatabaseIsHitOnce()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        HttpClient[] clients = [.. Enumerable.Range(0, Readers).Select(_ => fixture.CreateIsolatedClient())];
        using CancellationTokenSource firstCaller = new();
        using StampedeJoinListener joins = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        HttpResponseMessage[] others = [];
        fixture.Sql.Reset();
        fixture.Sql.Hold = release.Task;

        try
        {
            Task<HttpResponseMessage> first = ClinicCacheRequests.GetAsync(clients[0], $"/api/Clinic/{clinicId}", firstCaller.Token);
            await BookingEventStream.WaitAsync(() => fixture.Sql.CountClinicSelects() == 1, Ct);
            Task<HttpResponseMessage[]> rest = Task.WhenAll(
                clients.Skip(1).Select(client => ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}", Ct))
            );
            await BookingEventStream.WaitAsync(() => joins.Joined == Readers - 1, Ct);
            await firstCaller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            release.SetResult();
            others = await rest;

            Assert.All(others, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(1, fixture.Sql.CountClinicSelects());
        }
        finally
        {
            release.TrySetResult();
            fixture.Sql.Hold = null;
            DisposeAll(others, clients);
        }
    }

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses, IEnumerable<HttpClient> clients)
    {
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }

        foreach (HttpClient client in clients)
        {
            client.Dispose();
        }
    }
}
