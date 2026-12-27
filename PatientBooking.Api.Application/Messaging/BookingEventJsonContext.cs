using System.Text.Json.Serialization;

namespace PatientBooking.Api.Application.Messaging;

// Unmapped members stay ignored, so a consumer keeps reading events that gained properties.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(BookingEvent))]
public sealed partial class BookingEventJsonContext : JsonSerializerContext;
