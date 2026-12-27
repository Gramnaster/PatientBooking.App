using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PatientBooking.Api.Application.Messaging;
using Xunit;

namespace PatientBooking.Api.Tests;

// What a consumer accepts from the topic. No Docker needed.
public sealed class BookingEventReaderTests
{
    [Theory]
    [InlineData("booking.created.v1", null, "Scheduled")]
    [InlineData("booking.checked-in.v1", "Scheduled", "CheckedIn")]
    [InlineData("booking.consultation-started.v1", "CheckedIn", "InConsultation")]
    [InlineData("booking.completed.v1", "InConsultation", "Completed")]
    [InlineData("booking.cancelled.v1", "Scheduled", "Cancelled")]
    [InlineData("booking.no-show.v1", "Scheduled", "NoShow")]
    public void Read_EachEventTypeWithItsTransition_ReturnsTheEvent(string eventType, string? from, string to)
    {
        BookingEvent? read = Read(Payload(eventType, from, to));

        Assert.NotNull(read);
        Assert.Equal(eventType, read.EventType);
        Assert.Equal(to, read.StatusTo.ToString());
    }

    [Theory]
    [InlineData("booking.created.v1", "Scheduled", "Scheduled")]
    [InlineData("booking.checked-in.v1", null, "CheckedIn")]
    [InlineData("booking.checked-in.v1", "Scheduled", "Completed")]
    [InlineData("booking.cancelled.v1", "CheckedIn", "Cancelled")]
    [InlineData("booking.completed.v2", "InConsultation", "Completed")]
    public void Read_TypeAndStatusThatDoNotMatch_ReturnsNull(string eventType, string? from, string to) =>
        Assert.Null(Read(Payload(eventType, from, to)));

    [Theory]
    [InlineData("eventId", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("schemaVersion", "2")]
    [InlineData("clinicId", "0")]
    [InlineData("bookingId", "-1")]
    [InlineData("bookingId", "2147483648")]
    [InlineData("occurredAtUtc", "\"2026-12-24T10:00:00+08:00\"")]
    [InlineData("occurredAtUtc", "\"1999-12-31T23:59:59+00:00\"")]
    [InlineData("occurredAtUtc", "\"9999-12-31T23:59:59.9999999+00:00\"")]
    [InlineData("durationMinutes", "0")]
    [InlineData("waitTimeSeconds", "-1")]
    [InlineData("waitTimeSeconds", "2147483648")]
    [InlineData("feeTotal", "null")]
    [InlineData("feeTotal", "-0.01")]
    [InlineData("feeTotal", "10000000000.00")]
    [InlineData("feeTotal", "1.005")]
    [InlineData("statusTo", "1")]
    [InlineData("statusTo", "99")]
    [InlineData("statusTo", "\"Unknown\"")]
    public void Read_OneInvalidValue_ReturnsNull(string member, string json)
    {
        JsonObject payload = Payload("booking.completed.v1", "InConsultation", "Completed");
        payload[member] = JsonNode.Parse(json);

        Assert.Null(Read(payload));
    }

    [Theory]
    [InlineData("occurredAtUtc", "\"2000-01-01T00:00:00Z\"")]
    [InlineData("waitTimeSeconds", "0")]
    [InlineData("waitTimeSeconds", "2147483647")]
    [InlineData("feeTotal", "0")]
    [InlineData("feeTotal", "9999999999.99")]
    [InlineData("statusTo", "3")]
    [InlineData("addedLater", "{\"any\":\"thing\"}")]
    public void Read_ValueAtTheLimitOrUnknownMember_ReturnsTheEvent(string member, string json)
    {
        JsonObject payload = Payload("booking.completed.v1", "InConsultation", "Completed");
        payload[member] = JsonNode.Parse(json);

        Assert.NotNull(Read(payload));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("not json")]
    public void Read_NotAnEvent_ReturnsNull(string payload) =>
        Assert.Null(BookingEventReader.Read(Encoding.UTF8.GetBytes(payload)));

    [Fact]
    public void Read_NullOrInvalidUtf8Payload_ReturnsNull()
    {
        byte[]? missing = null;

        Assert.Null(BookingEventReader.Read(missing));
        Assert.Null(BookingEventReader.Read([0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x3A, 0x31, 0x7D]));
    }

    private static BookingEvent? Read(JsonObject payload) =>
        BookingEventReader.Read(JsonSerializer.SerializeToUtf8Bytes(payload));

    private static JsonObject Payload(string eventType, string? from, string to) =>
        new()
        {
            ["eventId"] = "019b3f00-0000-7000-8000-000000000001",
            ["eventType"] = eventType,
            ["schemaVersion"] = 1,
            ["occurredAtUtc"] = "2026-12-24T10:00:00+00:00",
            ["clinicId"] = 1,
            ["bookingId"] = 2,
            ["statusFrom"] = from,
            ["statusTo"] = to,
            ["feeTotal"] = 95.00m,
        };
}
