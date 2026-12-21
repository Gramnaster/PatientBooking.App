using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;
using Xunit;

namespace PatientBooking.Api.Tests;

// Shared request helpers for the clinic cache suites.
internal static class ClinicCacheRequests
{
    // Operating-hours days are serialized as enum names.
    private static readonly JsonSerializerOptions HoursJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static Task<HttpResponseMessage> GetAsync(HttpClient client, string path, CancellationToken ct) =>
        client.GetAsync(new Uri(path, UriKind.Relative), ct);

    public static async Task<GetClinicDto> GetClinicAsync(HttpClient client, int id, CancellationToken ct)
    {
        using HttpResponseMessage response = await GetAsync(client, $"/api/Clinic/{id}", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GetClinicDto>(ct))!;
    }

    public static async Task<List<GetClinicDto>> ListClinicsAsync(HttpClient client, CancellationToken ct)
    {
        using HttpResponseMessage response = await GetAsync(client, "/api/Clinic", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<GetClinicDto>>(ct))!;
    }

    public static async Task<List<GetClinicOperatingHoursDto>> GetHoursAsync(
        HttpClient client,
        int id,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await GetAsync(client, $"/api/Clinic/{id}/operating-hours", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<GetClinicOperatingHoursDto>>(HoursJson, ct))!;
    }

    public static List<UpdateClinicOperatingHoursDto> WeekOpening(TimeOnly open, TimeOnly close) =>
        [
            .. Enum
                .GetValues<DayOfWeek>()
                .Select(day => new UpdateClinicOperatingHoursDto
                {
                    DayOfWeek = day,
                    OpenTime = day == DayOfWeek.Sunday ? null : open,
                    CloseTime = day == DayOfWeek.Sunday ? null : close,
                }),
        ];
}
