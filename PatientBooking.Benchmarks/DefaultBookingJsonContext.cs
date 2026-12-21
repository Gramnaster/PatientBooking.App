using System.Text.Json.Serialization;
using PatientBooking.Api.Application.Features.Bookings.Common;

namespace PatientBooking.Benchmarks;

// Matches the Phase 8 HotPathBenchmarks baseline: default JsonSerializerOptions, no naming policy.
[JsonSourceGenerationOptions]
[JsonSerializable(typeof(GetBookingDto))]
internal sealed partial class DefaultBookingJsonContext : JsonSerializerContext;
