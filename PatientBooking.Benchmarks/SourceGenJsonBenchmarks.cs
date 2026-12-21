using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Benchmarks;

// Same payload as HotPathBenchmarks. Each pair differs only in reflection metadata versus a source-generated JsonTypeInfo.
[MemoryDiagnoser]
public class SourceGenJsonBenchmarks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly JsonSerializerOptions webReflectionOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private GetBookingDto dto = null!;
    private string defaultJson = string.Empty;
    private string webJson = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        dto = new GetBookingDto(
            Id: 42,
            BookingNumber: "A001",
            AppointmentStartUtc: Now.AddDays(3),
            GetBookingLineItemsDto: [
                new GetBookingLineItemDto(75.00m, LineItemType.Standard),
                new GetBookingLineItemDto(20.00m, LineItemType.FirstTime),
            ],
            TotalPrice: 95.00m,
            MedicalRecordNumber: "MRN-0001",
            PatientId: 7,
            PatientFullName: "Jane Example",
            ClinicName: "Example Clinic"
        );
        defaultJson = JsonSerializer.Serialize(dto);
        webJson = JsonSerializer.Serialize(dto, webReflectionOptions);
    }

    [Benchmark(Baseline = true)]
    public string SerializeReflectionDefault() => JsonSerializer.Serialize(dto);

    [Benchmark]
    public string SerializeSourceGenDefault() =>
        JsonSerializer.Serialize(dto, DefaultBookingJsonContext.Default.GetBookingDto);

    [Benchmark]
    public GetBookingDto? DeserializeReflectionDefault() => JsonSerializer.Deserialize<GetBookingDto>(defaultJson);

    [Benchmark]
    public GetBookingDto? DeserializeSourceGenDefault() =>
        JsonSerializer.Deserialize(defaultJson, DefaultBookingJsonContext.Default.GetBookingDto);

    [Benchmark]
    public string SerializeReflectionWeb() => JsonSerializer.Serialize(dto, webReflectionOptions);

    [Benchmark]
    public string SerializeSourceGenWeb() => JsonSerializer.Serialize(dto, WebBookingJsonContext.Default.GetBookingDto);

    [Benchmark]
    public GetBookingDto? DeserializeReflectionWeb() =>
        JsonSerializer.Deserialize<GetBookingDto>(webJson, webReflectionOptions);

    [Benchmark]
    public GetBookingDto? DeserializeSourceGenWeb() =>
        JsonSerializer.Deserialize(webJson, WebBookingJsonContext.Default.GetBookingDto);
}
