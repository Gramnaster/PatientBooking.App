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

    [Fact]
    public async Task GetClinic_FirstCallerCancelled_OthersStillGetOkAndDatabaseIsHitOnce()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        HttpClient[] clients = [.. Enumerable.Range(0, Readers).Select(_ => fixture.CreateIsolatedClient())];
        using CancellationTokenSource firstCaller = new();
        fixture.Sql.Reset();

        Task<HttpResponseMessage> first = ClinicCacheRequests.GetAsync(clients[0], $"/api/Clinic/{clinicId}", firstCaller.Token);
        firstCaller.CancelAfter(TimeSpan.FromMilliseconds(1));
        HttpResponseMessage[] others = await Task.WhenAll(
            clients.Skip(1).Select(client => ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}", Ct))
        );

        try
        {
            // The first caller either got its response before the cancel landed or was cancelled; both are fine.
            try
            {
                using HttpResponseMessage firstResponse = await first;
                Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            }
            catch (OperationCanceledException)
            {
                Assert.True(first.IsCanceled || first.IsFaulted);
            }

            Assert.All(others, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(1, fixture.Sql.CountClinicSelects());
        }
        finally
        {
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
