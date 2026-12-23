using System.Text.Json.Serialization;

namespace PatientBooking.Api.Application.Messaging;

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(SlotOpened))]
[JsonSerializable(typeof(OfferExpiry))]
public sealed partial class WorkflowJsonContext : JsonSerializerContext;
