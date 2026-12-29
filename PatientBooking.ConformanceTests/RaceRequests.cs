using System.Globalization;
using System.Net;

namespace PatientBooking.ConformanceTests;

// The slots and requests the race tests share.
internal static class RaceRequests
{
    // How often each race runs. An acceptance run sets CONFORMANCE_RACE_REPEATS=100.
    public static readonly int Repeats = ReadRepeats();

    // The n-th day a new clinic is open, so every repeat gets slots of its own.
    public static DateOnly Day(int index)
    {
        DateOnly day = TestBookings.BookableDay();
        for (int remaining = index; remaining > 0; remaining--)
        {
            day = day.AddDays(day.DayOfWeek == DayOfWeek.Saturday ? 2 : 1);
        }

        return day;
    }

    public static DateTime Slot(int day, int hour, int minute = 0) =>
        Day(day).ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Utc);

    public static Task<Reply> BookAsync(
        this ConformanceFixture fixture,
        string token,
        int clinicId,
        DateTime appointmentStartUtc,
        string? idempotencyKey = null,
        int? durationMinutes = null
    ) =>
        fixture.SendAsync(
            HttpMethod.Post,
            "/api/Booking",
            token,
            new { clinicId, appointmentStartUtc, durationMinutes },
            idempotencyKey ?? Guid.NewGuid().ToString()
        );

    public static async Task<int> BookedIdAsync(
        this ConformanceFixture fixture,
        string token,
        int clinicId,
        DateTime appointmentStartUtc
    ) => (await fixture.BookAsync(token, clinicId, appointmentStartUtc)).Expect(HttpStatusCode.OK).Id;

    public static Task<Reply> CancelAsync(this ConformanceFixture fixture, string token, int bookingId) =>
        fixture.SendAsync(
            HttpMethod.Delete,
            string.Create(CultureInfo.InvariantCulture, $"/api/Booking/{bookingId}"),
            token
        );

    // The clinic staff transitions: check-in, start, complete and no-show.
    public static Task<Reply> TransitionAsync(
        this ConformanceFixture fixture,
        int clinicId,
        int bookingId,
        string action
    ) =>
        fixture.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"/api/clinic/{clinicId}/booking/{bookingId}/{action}"),
            fixture.Actors.AdminToken
        );

    // A value that would run no repeat must fail, not pass with nothing raced.
    private static int ReadRepeats()
    {
        string? value = Environment.GetEnvironmentVariable("CONFORMANCE_RACE_REPEATS");
        int repeats = string.IsNullOrEmpty(value) ? 20 : int.Parse(value, CultureInfo.InvariantCulture);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeats);
        return repeats;
    }
}
