using System.Reflection;
using System.Text.Json;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The booking event contract and its schema files. No Docker needed.
public sealed class BookingEventContractTests
{
    private const string MinimalPayload =
        """
        {"eventId":"019b3f00-0000-7000-8000-000000000001","eventType":"booking.no-show.v1","schemaVersion":1,
         "occurredAtUtc":"2026-12-24T10:00:00+00:00","clinicId":1,"bookingId":2,"statusTo":"NoShow"
        """;

    [Theory]
    [InlineData("booking.created.v1")]
    [InlineData("booking.checked-in.v1")]
    [InlineData("booking.consultation-started.v1")]
    [InlineData("booking.completed.v1")]
    [InlineData("booking.cancelled.v1")]
    [InlineData("booking.no-show.v1")]
    public void Schema_ForEachEventType_IsClosedDescribedAndWithinTheContract(string eventType)
    {
        string[] contract =
        [
            .. typeof(BookingEvent)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
        ];

        JsonElement schema = BookingEventSchema.Load(eventType);
        JsonProperty[] properties = [.. schema.GetProperty("properties").EnumerateObject()];

        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(eventType, schema.GetProperty("properties").GetProperty("eventType").GetProperty("const").GetString());
        Assert.All(
            properties,
            p =>
            {
                Assert.Contains(p.Name, contract, StringComparer.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(p.Value.GetProperty("description").GetString()));
            }
        );
        BookingEventSchema.AssertNoDirectIdentifier(contract);
        BookingEventSchema.AssertNoDirectIdentifier(properties.Select(p => p.Name));
    }

    [Fact]
    public void Create_InstantFinerThanAMicrosecond_KeepsTheStoredPrecision()
    {
        DateTimeOffset stored = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset now = stored.AddTicks(7);
        var booking = Booking.Create(1, 1, "A001", now.AddDays(1), "key", isFirstTime: false, now);

        OutboxMessage row = BookingEventMessages.Create(booking, statusFrom: null, feeTotal: 500m, now);

        BookingEvent? read = JsonSerializer.Deserialize(row.Payload, BookingEventJsonContext.Default.BookingEvent);
        Assert.NotNull(read);
        Assert.Equal(stored, read.OccurredAtUtc);
        Assert.Equal(stored, row.CreatedAtUtc);
    }

    [Fact]
    public void Deserialize_PayloadWithUnknownProperty_IgnoresIt()
    {
        string payload = MinimalPayload + ""","addedLater":{"any":"thing"}}""";

        BookingEvent? read = JsonSerializer.Deserialize(payload, BookingEventJsonContext.Default.BookingEvent);

        Assert.NotNull(read);
        Assert.Equal(BookingStatus.NoShow, read.StatusTo);
        Assert.Null(read.StatusFrom);
        Assert.Null(read.FeeTotal);
    }

    [Theory]
    [InlineData("eventId")]
    [InlineData("occurredAtUtc")]
    [InlineData("clinicId")]
    [InlineData("statusTo")]
    public void Deserialize_PayloadMissingARequiredMember_Throws(string member)
    {
        var members = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(MinimalPayload + "}")!;
        Assert.True(members.Remove(member));
        string payload = JsonSerializer.Serialize(members);

        Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize(payload, BookingEventJsonContext.Default.BookingEvent)
        );
    }
}
