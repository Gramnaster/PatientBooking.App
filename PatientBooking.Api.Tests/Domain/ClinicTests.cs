using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests.Domain;

public sealed class ClinicTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly TimeOnly Five = new(17, 0);

    [Fact]
    public void Create_NewClinic_OpensMondayToSaturdayAndClosesSunday()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);

        Assert.Equal(7, clinic.OperatingHours.Count);
        ClinicOperatingHours sunday = Assert.Single(clinic.OperatingHours, h => h.DayOfWeek == DayOfWeek.Sunday);
        Assert.Equal((null, null), (sunday.OpenTime, sunday.CloseTime));
        Assert.All(
            clinic.OperatingHours.Where(h => h.DayOfWeek != DayOfWeek.Sunday),
            h => Assert.Equal((new TimeOnly(6, 0), new TimeOnly(22, 0)), (h.OpenTime!.Value, h.CloseTime!.Value))
        );
        Assert.Equal(Now, clinic.CreatedAtUtc);
    }

    [Fact]
    public void UpdateDetails_NewNameAndAddress_StampsUpdateTime()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);

        clinic.UpdateDetails("South", "2 Side St", Now.AddHours(1));

        Assert.Equal(("South", "2 Side St", Now.AddHours(1)), (clinic.Name, clinic.Address, clinic.UpdatedAtUtc));
    }

    [Fact]
    public void ReplaceOperatingHours_ValidWeek_AppliesEveryDay()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);
        List<OperatingWindow> week = [.. Enum.GetValues<DayOfWeek>().Select(d => new OperatingWindow(d, Nine, Five))];

        Outcome outcome = clinic.ReplaceOperatingHours(week);

        Assert.IsType<Success>(outcome.Value);
        Assert.All(clinic.OperatingHours, h => Assert.Equal((Nine, Five), (h.OpenTime!.Value, h.CloseTime!.Value)));
    }

    [Fact]
    public void ReplaceOperatingHours_DuplicateDay_ReturnsBadRequestAndKeepsHours()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);
        List<OperatingWindow> week =
        [
            .. Enum.GetValues<DayOfWeek>().Skip(1).Select(d => new OperatingWindow(d, Nine, Five)),
            new OperatingWindow(DayOfWeek.Monday, Nine, Five),
        ];

        Outcome outcome = clinic.ReplaceOperatingHours(week);

        Assert.Equal("clinics.operating-hours-incomplete-week", Assert.IsType<BadRequestError>(outcome.Value).Code);
        AssertDefaultWeek(clinic);
    }

    [Fact]
    public void ReplaceOperatingHours_OnlyOneTimeSet_ReturnsBadRequestAndKeepsHours()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);

        Outcome outcome = clinic.ReplaceOperatingHours(WeekWith(new OperatingWindow(DayOfWeek.Friday, Nine, null)));

        BadRequestError error = Assert.IsType<BadRequestError>(outcome.Value);
        Assert.Equal("clinics.operating-hours-partial", error.Code);
        Assert.Equal("Friday OpenTime and CloseTime must both be set or both be null.", error.Detail);
        AssertDefaultWeek(clinic);
    }

    [Fact]
    public void ReplaceOperatingHours_OpenNotBeforeClose_ReturnsBadRequestAndKeepsHours()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);

        Outcome outcome = clinic.ReplaceOperatingHours(WeekWith(new OperatingWindow(DayOfWeek.Friday, Five, Five)));

        Assert.Equal("clinics.operating-hours-out-of-order", Assert.IsType<BadRequestError>(outcome.Value).Code);
        AssertDefaultWeek(clinic);
    }

    [Fact]
    public void SoftDelete_ActiveClinic_StampsDeleteAndUpdateTimes()
    {
        Clinic clinic = Clinic.Create("North", "1 Main St", Now);

        clinic.SoftDelete(Now.AddHours(2));

        Assert.Equal((Now.AddHours(2), Now.AddHours(2)), (clinic.DeletedAtUtc, clinic.UpdatedAtUtc));
    }

    // Monday to Thursday and the weekend are valid 09:00-17:00; Friday is the window under test.
    private static List<OperatingWindow> WeekWith(OperatingWindow friday) =>
        [
            .. Enum
                .GetValues<DayOfWeek>()
                .Where(d => d != DayOfWeek.Friday)
                .Select(d => new OperatingWindow(d, Nine, Five)),
            friday,
        ];

    private static void AssertDefaultWeek(Clinic clinic) =>
        Assert.All(
            clinic.OperatingHours.Where(h => h.DayOfWeek != DayOfWeek.Sunday),
            h => Assert.Equal(new TimeOnly(6, 0), h.OpenTime)
        );
}
