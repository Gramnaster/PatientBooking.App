using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Kafka is optional: bookings and readiness never depend on it.
[Collection(BookingEndpointCollection.Name)]
public sealed class KafkaStartupTests(BookingEndpointTestFixture fixture)
{
    // Port 1 refuses connections, so the broker is configured and unreachable.
    private const string DeadBroker = "127.0.0.1:1";

    [Fact]
    public void Startup_BrokerNotConfigured_RegistersNoKafkaService()
    {
        Assert.DoesNotContain(
            fixture.Services.GetServices<IHostedService>(),
            s => s is KafkaOutboxDispatcher or ClinicAnalyticsProjectorWorker or ClinicSlaMonitorWorker
        );
    }

    [Theory]
    [InlineData("Window", "00:00:00")]
    [InlineData("Window", "2.00:00:00")]
    [InlineData("MaxAverageWait", "-00:00:01")]
    public async Task Startup_SlaSettingOutOfRange_RefusesToStart(string name, string value)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Configuration["ConnectionStrings:kafka"] = DeadBroker;
        builder.Configuration[$"ClinicSla:{name}"] = value;
        builder.AddKafka(isBuildTimeOpenApi: false, migrateOnly: false);
        await using ServiceProvider services = builder.Services.BuildServiceProvider();

        // The host runs this before any background service starts.
        OptionsValidationException refused = await Assert.ThrowsAsync<OptionsValidationException>(
            () => services
                .GetRequiredService<IAsyncStartupValidator>()
                .ValidateAsync(TestContext.Current.CancellationToken)
        );

        Assert.Contains(name, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_BrokerUnreachable_IsReadyAndStillTakesBookings()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(
            builder => builder.UseSetting("ConnectionStrings:kafka", DeadBroker)
        );
        using HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;

        using HttpResponseMessage ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreateBookingForPatientDto
            {
                PatientId = patientId,
                AppointmentStartUtc = FutureMonday().AddHours(10),
                DurationMinutes = 30,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using HttpResponseMessage booked = await client.SendAsync(request, ct);

        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is KafkaOutboxDispatcher);
        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is ClinicAnalyticsProjectorWorker);
        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is ClinicSlaMonitorWorker);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, booked.StatusCode);
        string key = clinicId.ToString(CultureInfo.InvariantCulture);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        OutboxMessage row = await db
            .OutboxMessages
            .AsNoTracking()
            .SingleAsync(m => m.Transport == OutboxTransport.Kafka && m.MessageKey == key, ct);
        Assert.Null(row.DispatchedAtUtc);
        Assert.Equal(0, row.DispatchAttempts);
    }

    // UTC, at least 60 days out, so it is always in the future and open.
    private static DateTimeOffset FutureMonday()
    {
        DateTime day = TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(60);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return new DateTimeOffset(day, TimeSpan.Zero);
    }
}
