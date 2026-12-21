using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The hand-written Npgsql read model against the EF projection.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicReadStoreTests(ClinicCacheTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetClinicDetailsAsync_DefaultClinic_MatchesEfProjectionAndClosedSundayHasNullTimes()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        await fixture.SeedFutureBookingAsync(clinicId, Ct);
        IClinicReadStore store = fixture.Services.GetRequiredService<IClinicReadStore>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        ClinicDetailsReadModel? model = await store.GetClinicDetailsAsync(clinicId, now, Ct);

        Assert.NotNull(model);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Clinic expected = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == clinicId, Ct);
        List<GetClinicOperatingHoursDto> expectedHours = await db
            .ClinicOperatingHours
            .AsNoTracking()
            .Where(h => h.ClinicId == clinicId)
            .Select(h => new GetClinicOperatingHoursDto(h.DayOfWeek, h.OpenTime, h.CloseTime))
            .ToListAsync(Ct);
        expectedHours.Sort((a, b) => a.DayOfWeek.CompareTo(b.DayOfWeek));
        int expectedUpcoming = await db
            .Bookings
            .CountAsync(b => b.ClinicId == clinicId && b.DeletedAtUtc == null && b.AppointmentStartUtc >= now, Ct);

        Assert.Equal(1, expectedUpcoming);
        Assert.Equal(expected.Id, model.Clinic.Id);
        Assert.Equal(expected.Name, model.Clinic.Name);
        Assert.Equal(expected.Address, model.Clinic.Address);
        Assert.Equal(expectedUpcoming, model.UpcomingBookingCount);
        Assert.Equal(expectedHours.Count, model.OperatingHours.Count);
        for (int index = 0; index < expectedHours.Count; index++)
        {
            Assert.Equal(expectedHours[index], model.OperatingHours[index]);
        }

        GetClinicOperatingHoursDto sunday = Assert.Single(model.OperatingHours, h => h.DayOfWeek == DayOfWeek.Sunday);
        Assert.Null(sunday.OpenTime);
        Assert.Null(sunday.CloseTime);
        Assert.All(
            model.OperatingHours.Where(h => h.DayOfWeek != DayOfWeek.Sunday),
            h =>
            {
                Assert.Equal(new TimeOnly(6, 0), h.OpenTime);
                Assert.Equal(new TimeOnly(22, 0), h.CloseTime);
            }
        );
    }

    [Fact]
    public async Task GetClinicDetailsAsync_AnyClinic_UsesOneCommandRoundTrip()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        IClinicReadStore store = fixture.Services.GetRequiredService<IClinicReadStore>();
        int commands = 0;
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => string.Equals(source.Name, "Npgsql", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                // Count only the clinic read, so background polling on other tables cannot inflate it.
                string? text =
                    activity.GetTagItem("db.query.text") as string ?? activity.GetTagItem("db.statement") as string;
                if (text is not null && text.Contains("\"Clinics\"", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref commands);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        ClinicDetailsReadModel? model = await store.GetClinicDetailsAsync(clinicId, DateTimeOffset.UtcNow, Ct);

        Assert.NotNull(model);
        Assert.Equal(1, Volatile.Read(ref commands));
    }

    [Fact]
    public async Task GetClinicDetailsAsync_UnknownOrSoftDeletedClinic_ReturnsNull()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        IClinicReadStore store = fixture.Services.GetRequiredService<IClinicReadStore>();
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: true, Ct);

        Assert.Null(await store.GetClinicDetailsAsync(int.MaxValue, DateTimeOffset.UtcNow, Ct));
        Assert.Null(await store.GetClinicDetailsAsync(clinicId, DateTimeOffset.UtcNow, Ct));
    }
}
