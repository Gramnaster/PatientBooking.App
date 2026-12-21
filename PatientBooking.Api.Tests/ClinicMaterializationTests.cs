using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Clinic and ClinicOperatingHours are built through constructors, so EF Core must bind those to stored columns.
[Collection(BookingEndpointCollection.Name)]
public sealed class ClinicMaterializationTests(BookingEndpointTestFixture fixture)
{
    [Fact]
    public async Task LoadClinic_WithOperatingHours_MaterializesConstructorBoundValues()
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();

        Clinic clinic = await db
            .Clinics
            .Include(c => c.OperatingHours)
            .SingleAsync(c => c.Id == fixture.ClinicId, TestContext.Current.CancellationToken);

        Assert.Equal(("Endpoint Test Clinic", "1 Test Way"), (clinic.Name, clinic.Address));
        Assert.Equal(Enum.GetValues<DayOfWeek>().Order(), clinic.OperatingHours.Select(h => h.DayOfWeek).Order());
        Assert.All(
            clinic.OperatingHours,
            h => Assert.Equal(
                (TimeOnly.MinValue, BookingEndpointTestFixture.EndOfDay),
                (h.OpenTime!.Value, h.CloseTime!.Value)
            )
        );
    }
}
