using System.Text.Json;
using System.Text.Json.Serialization;
using PatientBooking.Api.Application.Features.Bookings.Common;

namespace PatientBooking.Benchmarks;

// Matches the API's runtime options: camelCase and string enums.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(GetBookingDto))]
internal sealed partial class WebBookingJsonContext : JsonSerializerContext;
