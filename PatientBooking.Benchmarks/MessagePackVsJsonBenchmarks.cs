using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using MessagePack;
using Microsoft.AspNetCore.SignalR;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Benchmarks;

// Payload only; the hub invocation envelope is not measured.
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class MessagePackVsJsonBenchmarks
{
    private const int SlotCount = 60;
    private const string Serialization = "Serialize";
    private const string Deserialization = "Deserialize";

    // Taken from SignalR itself so the resolver and security settings cannot drift.
    private readonly MessagePackSerializerOptions messagePackOptions = new MessagePackHubProtocolOptions().SerializerOptions;

    private ClinicBoardSnapshotDto snapshot = null!;
    private byte[] json = [];
    private byte[] messagePack = [];

    [GlobalSetup]
    public void Setup()
    {
        snapshot = CreateSnapshot();
        json = SerializeJson();
        messagePack = SerializeMessagePack();

        // Guards against the source-gen context drifting from the options the hub configures.
        var hubJsonOptions = new JsonHubProtocolOptions().PayloadSerializerOptions;
        hubJsonOptions.Converters.Add(new JsonStringEnumConverter());
        if (!json.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(snapshot, hubJsonOptions)))
        {
            throw new InvalidOperationException("Source-generated JSON differs from the hub's JSON protocol.");
        }

        if (DeserializeJson()?.Slots.Count != SlotCount || DeserializeMessagePack().Slots.Count != SlotCount)
        {
            throw new InvalidOperationException("A format did not round-trip every slot.");
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"// JSON UTF-8 bytes: {json.Length}"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"// MessagePack bytes: {messagePack.Length}"));
        Console.WriteLine($"// MessagePack resolver: {messagePackOptions.Resolver.GetType().FullName}");
        Console.WriteLine(
            $"// MessagePack untrusted data: {ReferenceEquals(messagePackOptions.Security, MessagePackSecurity.UntrustedData)}"
        );
        Console.WriteLine($"// MessagePack compression: {messagePackOptions.Compression}");
        Console.WriteLine(
            $"// MessagePack sample: {MessagePackSerializer.ConvertToJson(messagePack, messagePackOptions)[..200]}"
        );
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory(Serialization)]
    public byte[] SerializeJson() =>
        JsonSerializer.SerializeToUtf8Bytes(snapshot, ClinicBoardJsonContext.Default.ClinicBoardSnapshotDto);

    [Benchmark]
    [BenchmarkCategory(Serialization)]
    public byte[] SerializeMessagePack() => MessagePackSerializer.Serialize(snapshot, messagePackOptions);

    [Benchmark(Baseline = true)]
    [BenchmarkCategory(Deserialization)]
    public ClinicBoardSnapshotDto? DeserializeJson() =>
        JsonSerializer.Deserialize(json, ClinicBoardJsonContext.Default.ClinicBoardSnapshotDto);

    [Benchmark]
    [BenchmarkCategory(Deserialization)]
    public ClinicBoardSnapshotDto DeserializeMessagePack() =>
        MessagePackSerializer.Deserialize<ClinicBoardSnapshotDto>(messagePack, messagePackOptions);

    // A mid-day board: earlier slots finished or missed, a live queue, then future bookings.
    private static ClinicBoardSnapshotDto CreateSnapshot()
    {
        var date = new DateOnly(2026, 12, 1);
        var open = new TimeOnly(8, 0);
        var opensAtUtc = new DateTimeOffset(date, open, TimeSpan.Zero);
        var slots = new ClinicBoardSlotSnapshotDto[SlotCount];

        for (var index = 0; index < slots.Length; index++)
        {
            var status = index switch
            {
                < 22 when index % 9 == 8 => BookingStatus.NoShow,
                < 22 => BookingStatus.Completed,
                < 26 => BookingStatus.InConsultation,
                < 38 => BookingStatus.CheckedIn,
                _ => BookingStatus.Scheduled,
            };
            var start = opensAtUtc.AddMinutes(index * 10);
            var arrived = status is BookingStatus.CheckedIn or BookingStatus.InConsultation or BookingStatus.Completed;
            var seen = status is BookingStatus.InConsultation or BookingStatus.Completed;

            slots[index] = new ClinicBoardSlotSnapshotDto(
                BookingId: 1000 + index,
                BookingNumber: string.Create(CultureInfo.InvariantCulture, $"A{index + 1:000}"),
                Status: status,
                AppointmentStartUtc: start,
                AppointmentEndUtc: start.AddMinutes(10),
                CheckedInAtUtc: arrived ? start.AddMinutes(-7) : null,
                ConsultationStartedAtUtc: seen ? start.AddMinutes(2) : null,
                CompletedAtUtc: status is BookingStatus.Completed ? start.AddMinutes(9) : null,
                QueuePosition: status is BookingStatus.CheckedIn ? index - 25 : null
            );
        }

        return new ClinicBoardSnapshotDto(
            ClinicId: 3,
            Date: date,
            OpenTime: open,
            CloseTime: new TimeOnly(18, 0),
            Slots: slots
        );
    }
}
