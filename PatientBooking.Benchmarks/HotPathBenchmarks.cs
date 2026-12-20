using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Microsoft.AspNetCore.DataProtection;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Security;

namespace PatientBooking.Benchmarks;

// Baseline for Phase 9: reflection-based System.Text.Json versus source generation later.
[MemoryDiagnoser]
public class HotPathBenchmarks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private GetBookingDto dto = null!;
    private string json = string.Empty;
    private PersonalDataProtector protector = null!;
    private string ciphertext = string.Empty;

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
        json = JsonSerializer.Serialize(dto);

        // Ephemeral in-memory key ring, same purpose string as production.
        protector = new PersonalDataProtector(new EphemeralDataProtectionProvider());
        ciphertext = protector.Protect("jane.example@example.com")!;
    }

    [Benchmark]
    public string JsonSerialize() => JsonSerializer.Serialize(dto);

    [Benchmark]
    public GetBookingDto? JsonDeserialize() => JsonSerializer.Deserialize<GetBookingDto>(json);

    [Benchmark]
    public string? PersonalDataProtect() => protector.Protect("jane.example@example.com");

    [Benchmark]
    public string? PersonalDataUnprotect() => protector.Unprotect(ciphertext);

    [Benchmark]
    public Booking BookingCreate() => Booking.Create(1, 7, "A001", Now.AddDays(3), "key-1", isFirstTime: true, Now);

    [Benchmark]
    public Outcome BookingCancel()
    {
        // Create is inside the measurement because Cancel mutates the booking and cannot repeat.
        Booking booking = Booking.Create(1, 7, "A001", Now.AddDays(3), "key-1", isFirstTime: true, Now);
        return booking.Cancel(Now);
    }
}
