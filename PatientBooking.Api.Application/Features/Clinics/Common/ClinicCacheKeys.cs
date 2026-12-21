using System.Globalization;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

// Keys and tags for the public clinic catalog (non-PII). The "v1" segment retires entries if a cached DTO changes shape.
public static class ClinicCacheKeys
{
    // Carried by every clinic entry, so evicting it drops the whole catalog (the list changes with any clinic).
    public const string AllTag = "clinics";

    public const string ListKey = "clinics:v1:list";

    public static string ClinicKey(int clinicId) =>
        string.Create(CultureInfo.InvariantCulture, $"clinics:v1:{clinicId}");

    public static string OperatingHoursKey(int clinicId) =>
        string.Create(CultureInfo.InvariantCulture, $"clinics:v1:{clinicId}:hours");
}
