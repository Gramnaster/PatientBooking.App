using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Every booking state change stages exactly one Kafka outbox row, in the transaction that makes it
// true. Every test seeds its own clinic, which is the message key, so none collide.
[Collection(BookingEndpointCollection.Name)]
public sealed class BookingEventStagingTests(BookingEndpointTestFixture fixture)
{
    private const string Created = "booking.created.v1";
    private const string CheckedIn = "booking.checked-in.v1";
    private const string ConsultationStarted = "booking.consultation-started.v1";
    private const string Completed = "booking.completed.v1";
    private const string Cancelled = "booking.cancelled.v1";
    private const string NoShow = "booking.no-show.v1";

    // A first booking at a clinic: the standard fee plus the first-time surcharge.
    private const decimal FirstBookingFee = 95.00m;

    private static readonly string[] Envelope =
    [
        "eventId",
        "eventType",
        "schemaVersion",
        "occurredAtUtc",
        "clinicId",
        "bookingId",
        "statusTo",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Lifecycle_CreateToCompletion_StagesOneValidEventPerChange()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        string traceId = ActivityTraceId.CreateRandom().ToHexString();

        using HttpRequestMessage request = StaffBookingRequest(clinicId, patientId, FutureMonday().AddHours(10), 45);
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");
        using HttpResponseMessage booked = await admin.SendAsync(request, ct);
        int bookingId = await ReadBookingIdAsync(booked, ct);

        (OutboxMessage Row, JsonElement Payload) created = await NewEventAsync(clinicId, 1, Created, ct);
        AssertEvent(created, clinicId, bookingId, (await StoredAsync(bookingId, ct)).CreatedAtUtc);
        AssertMembers(created.Payload, "durationMinutes", "feeTotal");
        AssertStatus(created.Payload, from: null, BookingStatus.Scheduled);
        Assert.Equal(45, created.Payload.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(FirstBookingFee, created.Payload.GetProperty("feeTotal").GetDecimal());
        Assert.NotNull(created.Row.TraceParent);
        Assert.Contains(traceId, created.Row.TraceParent, StringComparison.Ordinal);

        await TransitionAsync(admin, clinicId, bookingId, "check-in", ct);
        (OutboxMessage Row, JsonElement Payload) checkedIn = await NewEventAsync(clinicId, 2, CheckedIn, ct);
        AssertEvent(checkedIn, clinicId, bookingId, (await StoredAsync(bookingId, ct)).CheckedInAtUtc);
        AssertMembers(checkedIn.Payload, "statusFrom");
        AssertStatus(checkedIn.Payload, BookingStatus.Scheduled, BookingStatus.CheckedIn);

        await SetCheckedInAtAsync(bookingId, TimeProvider.System.GetUtcNow().AddSeconds(-125), ct);
        await TransitionAsync(admin, clinicId, bookingId, "start", ct);
        (OutboxMessage Row, JsonElement Payload) started = await NewEventAsync(clinicId, 3, ConsultationStarted, ct);
        Booking inConsultation = await StoredAsync(bookingId, ct);
        AssertEvent(started, clinicId, bookingId, inConsultation.ConsultationStartedAtUtc);
        AssertMembers(started.Payload, "statusFrom", "waitTimeSeconds");
        AssertStatus(started.Payload, BookingStatus.CheckedIn, BookingStatus.InConsultation);
        long waited = started.Payload.GetProperty("waitTimeSeconds").GetInt64();
        Assert.True(waited >= 125);
        Assert.Equal(
            (long)(inConsultation.ConsultationStartedAtUtc!.Value - inConsultation.CheckedInAtUtc!.Value).TotalSeconds,
            waited
        );

        await TransitionAsync(admin, clinicId, bookingId, "complete", ct);
        (OutboxMessage Row, JsonElement Payload) completed = await NewEventAsync(clinicId, 4, Completed, ct);
        AssertEvent(completed, clinicId, bookingId, (await StoredAsync(bookingId, ct)).CompletedAtUtc);
        AssertMembers(completed.Payload, "statusFrom", "durationMinutes", "feeTotal");
        AssertStatus(completed.Payload, BookingStatus.InConsultation, BookingStatus.Completed);
        Assert.Equal(45, completed.Payload.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(FirstBookingFee, completed.Payload.GetProperty("feeTotal").GetDecimal());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(3600, 0L)]
    public async Task Start_CheckInTimeMissingOrAhead_OmitsOrFloorsTheWait(int? checkInOffsetSeconds, long? expected)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int bookingId = await BookForNewPatientAsync(admin, clinicId, ct);
        await TransitionAsync(admin, clinicId, bookingId, "check-in", ct);
        DateTimeOffset? checkedInAt = checkInOffsetSeconds is { } offset
            ? TimeProvider.System.GetUtcNow().AddSeconds(offset)
            : null;
        await SetCheckedInAtAsync(bookingId, checkedInAt, ct);

        await TransitionAsync(admin, clinicId, bookingId, "start", ct);

        (OutboxMessage _, JsonElement payload) = await NewEventAsync(clinicId, 3, ConsultationStarted, ct);
        long? wait = payload.TryGetProperty("waitTimeSeconds", out JsonElement value) ? value.GetInt64() : null;
        Assert.Equal(expected, wait);
    }

    [Fact]
    public async Task Cancel_OwnBooking_StagesOneEventAndARejectedRepeatStagesNone()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, string _, string email) =
            await fixture.CreatePatientClientWithEmailAsync("Event", "Canceller", ct);
        using HttpClient patient = client;
        using HttpResponseMessage booked = await PostOwnBookingAsync(patient, clinicId, ct);
        int bookingId = await ReadBookingIdAsync(booked, ct);
        Uri bookingUri = new($"/api/Booking/{bookingId}", UriKind.Relative);

        using HttpResponseMessage cancelled = await patient.DeleteAsync(bookingUri, ct);
        using HttpResponseMessage repeated = await patient.DeleteAsync(bookingUri, ct);

        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.False(repeated.IsSuccessStatusCode);
        (OutboxMessage Row, JsonElement Payload) stagedCancel = await NewEventAsync(clinicId, 2, Cancelled, ct);
        AssertEvent(stagedCancel, clinicId, bookingId, (await StoredAsync(bookingId, ct)).DeletedAtUtc);
        AssertMembers(stagedCancel.Payload, "statusFrom");
        AssertStatus(stagedCancel.Payload, BookingStatus.Scheduled, BookingStatus.Cancelled);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.Equal(
            1,
            await db.EmailOutboxMessages.CountAsync(m => m.Recipient == email && m.Kind == "BookingConfirmation", ct)
        );
    }

    [Fact]
    public async Task MarkNoShow_PastBooking_StagesOneEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        DateTimeOffset yesterday = new(now.UtcDateTime.Date.AddDays(-1).AddHours(10), TimeSpan.Zero);
        int bookingId = await SeedBookingAsync(clinicId, yesterday, ct);

        await TransitionAsync(admin, clinicId, bookingId, "no-show", ct);

        (OutboxMessage Row, JsonElement Payload) marked = await NewEventAsync(clinicId, 1, NoShow, ct);
        AssertEvent(marked, clinicId, bookingId, (await StoredAsync(bookingId, ct)).UpdatedAtUtc);
        AssertMembers(marked.Payload, "statusFrom");
        AssertStatus(marked.Payload, BookingStatus.Scheduled, BookingStatus.NoShow);
    }

    [Fact]
    public async Task CreateBooking_ReplayedOrSlotTaken_StagesNoSecondEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        int otherPatientId = await fixture.CreatePatientProfileAsync(ct);
        DateTimeOffset start = FutureMonday().AddHours(10);
        string key = Guid.NewGuid().ToString("N");

        using HttpRequestMessage first = StaffBookingRequest(clinicId, patientId, start, 30, key);
        using HttpResponseMessage original = await admin.SendAsync(first, ct);
        using HttpRequestMessage second = StaffBookingRequest(clinicId, patientId, start, 30, key);
        using HttpResponseMessage replayed = await admin.SendAsync(second, ct);
        using HttpRequestMessage third = StaffBookingRequest(clinicId, otherPatientId, start, 30);
        using HttpResponseMessage taken = await admin.SendAsync(third, ct);

        Assert.Equal(await ReadBookingIdAsync(original, ct), await ReadBookingIdAsync(replayed, ct));
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        await NewEventAsync(clinicId, 1, Created, ct);
    }

    [Fact]
    public async Task CreateBooking_CommitFails_LeavesNeitherBookingNorEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        CommitFailureInterceptor interceptor = new();
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(
            builder => builder.ConfigureTestServices(
                services => services.ConfigureDbContext<PatientBookingDbContext>(
                    options => options.AddInterceptors(interceptor)
                )
            )
        );
        using HttpClient failing = host.CreateClient();
        failing.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        DateTimeOffset start = FutureMonday().AddHours(10);
        string key = Guid.NewGuid().ToString("N");
        interceptor.Armed = true;

        using HttpRequestMessage request = StaffBookingRequest(clinicId, patientId, start, 30, key);
        using HttpResponseMessage response = await failing.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(1, interceptor.Failures);
        Assert.Empty(await StagedAsync(clinicId, ct));
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.False(await db.Bookings.IgnoreQueryFilters().AnyAsync(b => b.ClinicId == clinicId, ct));

        // The same request succeeds once commits work again, so the injected failure caused the error.
        interceptor.Armed = false;
        using HttpRequestMessage retry = StaffBookingRequest(clinicId, patientId, start, 30, key);
        using HttpResponseMessage retried = await failing.SendAsync(retry, ct);
        await ReadBookingIdAsync(retried, ct);
        await NewEventAsync(clinicId, 1, Created, ct);
    }

    [Fact]
    public async Task Transition_NotAllowedFromTheCurrentStatus_StagesNoEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int bookingId = await BookForNewPatientAsync(admin, clinicId, ct);

        using HttpResponseMessage response = await PostTransitionAsync(admin, clinicId, bookingId, "complete", ct);

        Assert.False(response.IsSuccessStatusCode);
        await NewEventAsync(clinicId, 1, Created, ct);
    }

    [Theory]
    [InlineData("check-in")]
    [InlineData("cancel")]
    public async Task Change_RowChangedAfterItWasRead_ConflictsAndStagesNoEvent(string change)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int bookingId = await BookForNewPatientAsync(admin, clinicId, ct);

        // An uncommitted write lets the API read the old row version and then block on its own update.
        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        await using NpgsqlCommand competing = new(
            """UPDATE "Bookings" SET "UpdatedAtUtc" = now() WHERE "Id" = @id""",
            connection,
            transaction
        );
        competing.Parameters.AddWithValue("id", bookingId);
        Assert.Equal(1, await competing.ExecuteNonQueryAsync(ct));

#pragma warning disable CA2025 // The request is awaited below, before the client is disposed.
        Task<HttpResponseMessage> pending = change == "cancel"
            ? admin.DeleteAsync(new Uri($"/api/clinic/{clinicId}/booking/{bookingId}", UriKind.Relative), ct)
            : PostTransitionAsync(admin, clinicId, bookingId, change, ct);
#pragma warning restore CA2025
        await WaitForBlockedBookingUpdateAsync(ct);
        await transaction.CommitAsync(ct);
        using HttpResponseMessage response = await pending;

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await NewEventAsync(clinicId, 1, Created, ct);
    }

    [Fact]
    public async Task CreateBooking_PatientWithoutADeliverableAddress_StillStagesTheEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, string userId, string email) =
            await fixture.CreatePatientClientWithEmailAsync("Event", "Unconfirmed", ct);
        using HttpClient patient = client;
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.Equal(
            1,
            await db.Users
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, false), ct)
        );

        using HttpResponseMessage booked = await PostOwnBookingAsync(patient, clinicId, ct);
        int bookingId = await ReadBookingIdAsync(booked, ct);

        (OutboxMessage Row, JsonElement Payload) staged = await NewEventAsync(clinicId, 1, Created, ct);
        Assert.Equal(bookingId, staged.Payload.GetProperty("bookingId").GetInt32());
        Assert.False(
            await db.EmailOutboxMessages.AnyAsync(m => m.Recipient == email && m.Kind == "BookingConfirmation", ct)
        );
    }

    // UTC, at least 60 days out, so it is always in the future and open.
    private static DateTimeOffset FutureMonday()
    {
        DateTime day = TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(60);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return new DateTimeOffset(day, TimeSpan.Zero);
    }

    // Exact, because the event is cut to the microseconds timestamptz keeps.
    private static void AssertSameInstant(DateTimeOffset? stored, DateTimeOffset actual)
    {
        Assert.NotNull(stored);
        Assert.Equal(stored.Value, actual);
    }

    private static void AssertEvent(
        (OutboxMessage Row, JsonElement Payload) staged,
        int clinicId,
        int bookingId,
        DateTimeOffset? stored
    )
    {
        (OutboxMessage row, JsonElement payload) = staged;
        Assert.Equal(row.Id, payload.GetProperty("eventId").GetGuid());
        Assert.Equal(row.EventType, payload.GetProperty("eventType").GetString());
        Assert.Equal(clinicId, payload.GetProperty("clinicId").GetInt32());
        Assert.Equal(bookingId, payload.GetProperty("bookingId").GetInt32());
        Assert.NotNull(stored);
        AssertSameInstant(stored, payload.GetProperty("occurredAtUtc").GetDateTimeOffset());
        AssertSameInstant(stored, row.CreatedAtUtc);
    }

    // The envelope plus exactly the named optional members.
    private static void AssertMembers(JsonElement payload, params string[] optional) =>
        Assert.Equal(
            Envelope.Concat(optional).Order(StringComparer.Ordinal),
            payload.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
        );

    private static void AssertStatus(JsonElement payload, BookingStatus? from, BookingStatus to)
    {
        Assert.Equal(to.ToString(), payload.GetProperty("statusTo").GetString());
        Assert.Equal(
            from?.ToString(),
            payload.TryGetProperty("statusFrom", out JsonElement value) ? value.GetString() : null
        );
    }

    private static HttpRequestMessage StaffBookingRequest(
        int clinicId,
        int patientId,
        DateTimeOffset start,
        int durationMinutes,
        string? idempotencyKey = null
    )
    {
        HttpRequestMessage request = new(HttpMethod.Post, new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreateBookingForPatientDto
            {
                PatientId = patientId,
                AppointmentStartUtc = start,
                DurationMinutes = durationMinutes,
            }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString("N"));
        return request;
    }

    private static async Task<HttpResponseMessage> PostOwnBookingAsync(
        HttpClient patient,
        int clinicId,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Booking", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreateBookingDto
            {
                ClinicId = clinicId,
                AppointmentStartUtc = FutureMonday().AddHours(10),
                DurationMinutes = 30,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return await patient.SendAsync(request, ct);
    }

    private static async Task<int> ReadBookingIdAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetBookingDto? booking = await response.Content.ReadFromJsonAsync<GetBookingDto>(JsonOptions, ct);
        Assert.NotNull(booking);
        return booking.Id;
    }

    private static Task<HttpResponseMessage> PostTransitionAsync(
        HttpClient staff,
        int clinicId,
        int bookingId,
        string action,
        CancellationToken ct
    ) =>
        staff.PostAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{bookingId}/{action}", UriKind.Relative),
            content: null,
            ct
        );

    private static async Task TransitionAsync(
        HttpClient staff,
        int clinicId,
        int bookingId,
        string action,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await PostTransitionAsync(staff, clinicId, bookingId, action, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<int> BookForNewPatientAsync(HttpClient staff, int clinicId, CancellationToken ct)
    {
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        using HttpRequestMessage request = StaffBookingRequest(clinicId, patientId, FutureMonday().AddHours(10), 30);
        using HttpResponseMessage response = await staff.SendAsync(request, ct);
        return await ReadBookingIdAsync(response, ct);
    }

    // Writes a past booking the API would refuse to create, so it has no created event.
    private async Task<int> SeedBookingAsync(int clinicId, DateTimeOffset start, CancellationToken ct)
    {
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        var booking = Booking.Create(
            clinicId,
            patientId,
            "A900",
            start,
            Guid.NewGuid().ToString("N"),
            isFirstTime: false,
            TimeProvider.System.GetUtcNow()
        );
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);
        return booking.Id;
    }

    private async Task<List<OutboxMessage>> StagedAsync(int clinicId, CancellationToken ct)
    {
        string key = clinicId.ToString(CultureInfo.InvariantCulture);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .OutboxMessages
            .AsNoTracking()
            .Where(m => m.Transport == OutboxTransport.Kafka && m.MessageKey == key)
            .ToListAsync(ct);
    }

    // Asserts the clinic's total event count and returns the single row of the given type, validated.
    private async Task<(OutboxMessage Row, JsonElement Payload)> NewEventAsync(
        int clinicId,
        int expectedCount,
        string eventType,
        CancellationToken ct
    )
    {
        List<OutboxMessage> rows = await StagedAsync(clinicId, ct);
        Assert.Equal(expectedCount, rows.Count);
        OutboxMessage row = Assert.Single(rows, m => m.EventType == eventType);
        Assert.Equal("patientbooking.booking-events", row.Destination);
        Assert.Equal(1, row.SchemaVersion);
        Assert.Null(row.DispatchedAtUtc);

        using var document = JsonDocument.Parse(row.Payload);
        JsonElement payload = document.RootElement.Clone();
        BookingEventSchema.AssertValid(eventType, payload);
        return (row, payload);
    }

    private async Task<Booking> StoredAsync(int bookingId, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.Bookings.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == bookingId, ct);
    }

    private async Task SetCheckedInAtAsync(int bookingId, DateTimeOffset? checkedInAt, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        int updated = await db
            .Bookings
            .Where(b => b.Id == bookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.CheckedInAtUtc, checkedInAt), ct);
        Assert.Equal(1, updated);
    }

    private async Task WaitForBlockedBookingUpdateAsync(CancellationToken ct)
    {
        // Generous, because the shared rate limiter can hold a request until its next window.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using NpgsqlCommand command = fixture.DataSource.CreateCommand(
            """SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%UPDATE "Bookings"%')"""
        );

        while (await command.ExecuteScalarAsync(timeout.Token) is not true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
    }
}
