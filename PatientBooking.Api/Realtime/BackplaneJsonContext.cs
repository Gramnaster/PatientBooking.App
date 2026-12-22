using System.Text.Json.Serialization;

namespace PatientBooking.Api.Realtime;

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BackplaneMessage))]
internal sealed partial class BackplaneJsonContext : JsonSerializerContext;
