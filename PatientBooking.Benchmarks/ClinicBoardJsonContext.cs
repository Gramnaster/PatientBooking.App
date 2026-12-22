using System.Text.Json;
using System.Text.Json.Serialization;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Benchmarks;

// Matches the hub's JSON protocol: camelCase and string enums.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ClinicBoardSnapshotDto))]
internal sealed partial class ClinicBoardJsonContext : JsonSerializerContext;
