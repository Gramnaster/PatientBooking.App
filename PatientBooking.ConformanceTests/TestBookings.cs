using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Booking setup over HTTP. Tests share the clinics, so each picks its own time of day and cancels afterwards.
internal static class TestBookings
{
    // Read once, so a run that crosses UTC midnight keeps one day.
    private static readonly DateOnly Bookable = FirstBookableDay();

    public static DateOnly BookableDay() => Bookable;

    public static async Task<HttpResponseMessage> SendAsync(HttpClient patient, int clinicId, TimeOnly time)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Booking", UriKind.Relative));
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(new
        {
            clinicId,
            appointmentStartUtc = BookableDay().ToDateTime(time, DateTimeKind.Utc),
        });
        return await patient.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<int> CreateAsync(HttpClient patient, int clinicId, TimeOnly time)
    {
        using HttpResponseMessage response = await SendAsync(patient, clinicId, time);
        return await ReadIdAsync(response);
    }

    private static async Task<int> ReadIdAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"Setup failed with {Reply.Describe(response.StatusCode, body)}");
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetInt32();
    }

    // Three days out clears the cancellation window, and new clinics are closed on Sundays.
    private static DateOnly FirstBookableDay()
    {
        DateOnly day = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime).AddDays(3);
        return day.DayOfWeek == DayOfWeek.Sunday ? day.AddDays(1) : day;
    }
}
