using System.Globalization;

namespace PatientBooking.Api.Realtime;

internal static class HubGroups
{
    public const string Admins = "admins";

    public static string Clinic(int clinicId) => string.Create(CultureInfo.InvariantCulture, $"clinic:{clinicId}");
}
