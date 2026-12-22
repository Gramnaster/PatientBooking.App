using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The visit lifecycle, the partial GiST slot constraint, idempotent replay, and the clinic board,
// through the real pipeline and PostgreSQL. Every test seeds its own clinic, so none collide.
[Collection(BookingEndpointCollection.Name)]
public sealed class BookingLifecycleAndGistTests(BookingEndpointTestFixture fixture)
{
    private const string SlotUnavailable = "bookings.slot-unavailable";
    private const string ClinicClosed = "bookings.clinic-closed";
    private const string InvalidTransition = "bookings.invalid-status-transition";
    private const string ConcurrencyConflict = "database.concurrency-conflict";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] TransitionActions = ["check-in", "start", "complete", "no-show"];

    private static readonly string[] BoardSlotProperties =
    [
        "appointmentEndUtc",
        "appointmentStartUtc",
        "bookingId",
        "bookingNumber",
        "checkedInAtUtc",
        "completedAtUtc",
        "consultationStartedAtUtc",
        "queuePosition",
        "status",
    ];

    [Fact]
    public async Task CreateBooking_OverlappingAdjacentAndPastClosing_EnforcesHalfOpenSlotsAndCloseTime()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset day = FutureMonday();
        await BookAsync(admin, clinicId, day.AddHours(10), ct);

        using HttpResponseMessage overlapping = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(10).AddMinutes(15),
            null,
            ct
        );
        using HttpResponseMessage adjacent = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(10).AddMinutes(30),
            null,
            ct
        );
        using HttpResponseMessage pastClosing = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(21).AddMinutes(45),
            null,
            ct
        );
        using HttpResponseMessage endingAtClosing = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(21).AddMinutes(30),
            null,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(overlapping, HttpStatusCode.Conflict, SlotUnavailable, ct);
        Assert.Equal(HttpStatusCode.OK, adjacent.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(pastClosing, HttpStatusCode.Conflict, ClinicClosed, ct);
        Assert.Equal(HttpStatusCode.OK, endingAtClosing.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_ScheduledBooking_FreesTheSlotImmediately()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset start = FutureMonday().AddHours(10);
        GetBookingDto first = await BookAsync(admin, clinicId, start, ct);

        using HttpResponseMessage cancel = await admin.DeleteAsync(ClinicBookingUri(clinicId, first.Id), ct);
        GetBookingDto rebooked = await BookAsync(admin, clinicId, start, ct);

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        Assert.NotEqual(first.Id, rebooked.Id);
        Assert.Equal(BookingStatus.Cancelled, (await StoredAsync(first.Id, ct)).Status);
    }

    [Theory]
    [InlineData(BookingStatus.CheckedIn)]
    [InlineData(BookingStatus.InConsultation)]
    [InlineData(BookingStatus.Completed)]
    public async Task CancelBooking_BookingPastScheduled_ReturnsInvalidStatusTransition(BookingStatus reached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Lifecycle", "Canceller", ct);
        using HttpClient patient = client;
        GetBookingDto booking = await BookOwnAsync(patient, clinicId, FutureMonday().AddHours(10), ct);
        foreach (string action in TransitionActions.Take((int)reached))
        {
            await TransitionAsync(admin, clinicId, booking.Id, action, ct);
        }

        using HttpResponseMessage byPatient = await patient.DeleteAsync(
            new Uri($"/api/Booking/{booking.Id}", UriKind.Relative),
            ct
        );
        using HttpResponseMessage byStaff = await admin.DeleteAsync(ClinicBookingUri(clinicId, booking.Id), ct);

        await ProblemDetailsAssertions.AssertProblemAsync(byPatient, HttpStatusCode.Conflict, InvalidTransition, ct);
        await ProblemDetailsAssertions.AssertProblemAsync(byStaff, HttpStatusCode.Conflict, InvalidTransition, ct);
        (BookingStatus status, DateTimeOffset? deletedAtUtc) = await StoredAsync(booking.Id, ct);
        Assert.Equal(reached, status);
        Assert.Null(deletedAtUtc);
    }

    [Fact]
    public async Task MarkNoShow_BeforeAppointmentStart_ReturnsInvalidStatusTransition()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto booking = await BookAsync(admin, clinicId, FutureMonday().AddHours(10), ct);

        using HttpResponseMessage response = await PostTransitionAsync(admin, clinicId, booking.Id, "no-show", ct);

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.Conflict, InvalidTransition, ct);
        Assert.Equal(BookingStatus.Scheduled, (await StoredAsync(booking.Id, ct)).Status);
    }

    [Fact]
    public async Task MarkNoShow_AfterAppointmentStart_StaysOnBoardAndFreesTheSlot()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await CreateAlwaysOpenClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        // Started already and still running, so a future start can fall inside it at any time of day.
        DateTimeOffset started = FloorToQuarterHour(TimeProvider.System.GetUtcNow());
        int bookingId = await SeedBookingAsync(clinicId, started, Booking.MaximumDurationMinutes, ct);
        DateTimeOffset inside = started.AddMinutes(30);
        if (inside.TimeOfDay == new TimeSpan(23, 45, 0))
        {
            // A 15 minute slot here would end on the next date.
            inside = inside.AddMinutes(15);
        }

        using HttpResponseMessage whileScheduled = await PostNewPatientBookingAsync(admin, clinicId, inside, 15, ct);
        BookingLifecycleDto marked = await TransitionAsync(admin, clinicId, bookingId, "no-show", ct);
        ClinicBoardDto board = await GetBoardAsync(admin, clinicId, DateOnly.FromDateTime(started.UtcDateTime), ct);
        using HttpResponseMessage afterNoShow = await PostNewPatientBookingAsync(admin, clinicId, inside, 15, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(whileScheduled, HttpStatusCode.Conflict, SlotUnavailable, ct);
        Assert.Equal(BookingStatus.NoShow, marked.Status);
        Assert.Equal(bookingId, marked.BookingId);
        ClinicBoardSlotDto slot = Assert.Single(board.Slots, s => s.BookingId == bookingId);
        Assert.Equal(BookingStatus.NoShow, slot.Status);
        Assert.Null(slot.QueuePosition);
        Assert.Equal(HttpStatusCode.OK, afterNoShow.StatusCode);
        Assert.Null((await StoredAsync(bookingId, ct)).DeletedAtUtc);
    }

    [Fact]
    public async Task Transitions_FullVisit_ReturnTimestampsAndShowStatusToThePatient()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient staffClient, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = staffClient;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Lifecycle", "Visitor", ct);
        using HttpClient patient = client;
        DateTimeOffset start = FutureMonday().AddHours(10);
        GetBookingDto booking = await BookOwnAsync(patient, clinicId, start, ct);
        Assert.Equal(BookingStatus.Scheduled, booking.Status);

        BookingLifecycleDto checkedIn = await TransitionAsync(employee, clinicId, booking.Id, "check-in", ct);
        BookingLifecycleDto consulting = await TransitionAsync(employee, clinicId, booking.Id, "start", ct);
        BookingLifecycleDto completed = await TransitionAsync(employee, clinicId, booking.Id, "complete", ct);
        using HttpResponseMessage repeated = await PostTransitionAsync(employee, clinicId, booking.Id, "complete", ct);
        JsonElement single = await patient.GetFromJsonAsync<JsonElement>(
            new Uri($"/api/Booking/{booking.Id}", UriKind.Relative),
            ct
        );
        JsonElement mine = await patient.GetFromJsonAsync<JsonElement>(new Uri("/api/Booking", UriKind.Relative), ct);

        Assert.Equal(BookingStatus.CheckedIn, checkedIn.Status);
        Assert.NotNull(checkedIn.CheckedInAtUtc);
        Assert.Null(checkedIn.ConsultationStartedAtUtc);
        Assert.Equal(BookingStatus.InConsultation, consulting.Status);
        Assert.NotNull(consulting.ConsultationStartedAtUtc);
        Assert.Null(consulting.CompletedAtUtc);
        Assert.Equal(BookingStatus.Completed, completed.Status);
        Assert.NotNull(completed.CompletedAtUtc);
        Assert.True(completed.CheckedInAtUtc <= completed.ConsultationStartedAtUtc);
        Assert.True(completed.ConsultationStartedAtUtc <= completed.CompletedAtUtc);
        Assert.Equal(start, completed.AppointmentStartUtc);
        Assert.Equal(start.AddMinutes(30), completed.AppointmentEndUtc);
        await ProblemDetailsAssertions.AssertProblemAsync(repeated, HttpStatusCode.Conflict, InvalidTransition, ct);
        foreach (JsonElement read in new[] { single, Assert.Single(mine.EnumerateArray()) })
        {
            Assert.Equal("Completed", read.GetProperty("status").GetString());
            Assert.Equal(start.AddMinutes(30), read.GetProperty("appointmentEndUtc").GetDateTimeOffset());
        }
    }

    [Theory]
    [MemberData(nameof(TransitionRoutes))]
    public async Task Transition_NoToken_ReturnsUnauthorized(string action)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient anonymous = fixture.CreateClient();

        using HttpResponseMessage response = await PostTransitionAsync(anonymous, fixture.ClinicId, 1, action, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Unauthorized, ct);
    }

    public static TheoryData<string> TransitionRoutes => new(TransitionActions);

    [Fact]
    public async Task CreateBooking_ParallelRequestsWithOneIdempotencyKey_AllReturnTheSameBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Replay", "Racer", ct);
        using HttpClient patient = client;

        // Several slots, because which constraint PostgreSQL reports first depends on timing.
        int fullyOverlapped = 0;
        for (int slot = 0; slot < 3; slot++)
        {
            DateTimeOffset start = FutureMonday().AddHours(9 + slot);
            string key = Guid.NewGuid().ToString("N");

            // SHARE allows reads and blocks inserts, so every request passes the replay lookup before any can insert.
            await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
            await BlockBookingInsertsAsync(connection, transaction, ct);
            Task<HttpResponseMessage>[] pending =
            [
                .. Enumerable.Range(0, 4).Select(_ => PostOwnBookingAsync(patient, clinicId, start, null, key, ct)),
            ];
            if (await AreBookingInsertsBlockedAsync(pending.Length, ct))
            {
                fullyOverlapped++;
            }

            await transaction.CommitAsync(ct);
            HttpResponseMessage[] responses = await Task.WhenAll(pending);

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            GetBookingDto[] bookings = await Task.WhenAll(responses.Select(r => ReadBookingAsync(r, ct)));
            Assert.Single(bookings.Select(b => b.Id).Distinct());
            Assert.Single(bookings.Select(b => b.BookingNumber).Distinct(StringComparer.Ordinal));
            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            Assert.Equal(1, await db.Bookings.CountAsync(b => b.IdempotencyKey == key, ct));
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }

        // The shared rate limiter can hold part of one round until its next window, never two.
        Assert.InRange(fullyOverlapped, 2, 3);
    }

    [Fact]
    public async Task CreateBooking_ParallelOverlappingSlotsWithDifferentKeys_AdmitsExactlyOne()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int[] patientIds = new int[6];
        for (int i = 0; i < patientIds.Length; i++)
        {
            patientIds[i] = await fixture.CreatePatientProfileAsync(ct);
        }

        for (int week = 0; week < 3; week++)
        {
            DateTimeOffset day = FutureMonday().AddDays(7 * week);
            // Starts 10:00, 10:15 and 10:30 with 45 minutes each, so every pair overlaps.
            HttpResponseMessage[] responses = await Task.WhenAll(
                patientIds.Select(
                    (patientId, i) => PostStaffBookingAsync(
                        admin,
                        clinicId,
                        patientId,
                        day.AddHours(10).AddMinutes(15 * (i % 3)),
                        45,
                        Guid.NewGuid().ToString("N"),
                        ct
                    )
                )
            );

            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            foreach (HttpResponseMessage response in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
            {
                await ProblemDetailsAssertions.AssertProblemAsync(
                    response,
                    HttpStatusCode.Conflict,
                    SlotUnavailable,
                    ct
                );
            }

            var date = DateOnly.FromDateTime(day.UtcDateTime);
            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            Assert.Equal(
                1,
                await db.Bookings.CountAsync(
                    b => b.ClinicId == clinicId && b.AppointmentDateUtc == date && b.DeletedAtUtc == null,
                    ct
                )
            );
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task CreateClinicBooking_IdempotencyKeyReusedAtAnotherClinic_ReturnsConflictWithoutTheOtherBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        string key = Guid.NewGuid().ToString("N");
        DateTimeOffset start = FutureMonday().AddHours(10);
        using HttpResponseMessage first = await PostStaffBookingAsync(admin, clinicA, patientId, start, null, key, ct);
        GetBookingDto inA = await ReadBookingAsync(first, ct);

        using HttpResponseMessage reused = await PostStaffBookingAsync(admin, clinicB, patientId, start, null, key, ct);

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(reused, HttpStatusCode.Conflict, ct);
        Assert.Equal(SlotUnavailable, problem.GetProperty("code").GetString());
        Assert.False(problem.TryGetProperty("bookingNumber", out _));
        Assert.DoesNotContain(inA.ClinicName, problem.GetRawText(), StringComparison.Ordinal);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.False(await db.Bookings.AnyAsync(b => b.ClinicId == clinicB, ct));
    }

    [Fact]
    public async Task Transition_BookingOfAnotherClinic_ReturnsNotFoundOrForbiddenAndLeavesItUntouched()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicA, ct);
        using HttpClient employeeA = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto bookingB = await BookAsync(admin, clinicB, FutureMonday().AddHours(10), ct);

        foreach (string action in TransitionActions)
        {
            using HttpResponseMessage ownRoute = await PostTransitionAsync(employeeA, clinicA, bookingB.Id, action, ct);
            using HttpResponseMessage otherRoute = await PostTransitionAsync(
                employeeA,
                clinicB,
                bookingB.Id,
                action,
                ct
            );

            await ProblemDetailsAssertions.AssertProblemAsync(
                ownRoute,
                HttpStatusCode.NotFound,
                "bookings.not-found",
                ct
            );
            await ProblemDetailsAssertions.ReadProblemAsync(otherRoute, HttpStatusCode.Forbidden, ct);
        }

        Assert.Equal(BookingStatus.Scheduled, (await StoredAsync(bookingB.Id, ct)).Status);
    }

    [Fact]
    public async Task CheckIn_RowChangedAfterItWasRead_ReturnsConcurrencyConflict()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto booking = await BookAsync(admin, clinicId, FutureMonday().AddHours(10), ct);

        // An uncommitted write lets the API read the old row version and then block on its own update.
        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        await using NpgsqlCommand competing = new(
            """UPDATE "Bookings" SET "UpdatedAtUtc" = now() WHERE "Id" = @id""",
            connection,
            transaction
        );
        competing.Parameters.AddWithValue("id", booking.Id);
        Assert.Equal(1, await competing.ExecuteNonQueryAsync(ct));

#pragma warning disable CA2025 // The request is awaited below, before the client is disposed.
        Task<HttpResponseMessage> pending = PostTransitionAsync(admin, clinicId, booking.Id, "check-in", ct);
#pragma warning restore CA2025
        await WaitForBlockedBookingUpdateAsync(ct);
        await transaction.CommitAsync(ct);
        using HttpResponseMessage response = await pending;

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.Conflict, ConcurrencyConflict, ct);
        Assert.Equal(BookingStatus.Scheduled, (await StoredAsync(booking.Id, ct)).Status);
    }

    [Fact]
    public async Task CheckIn_ParallelRequestsForOneBooking_SucceedsExactlyOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto booking = await BookAsync(admin, clinicId, FutureMonday().AddHours(10), ct);

        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => PostTransitionAsync(admin, clinicId, booking.Id, "check-in", ct))
        );

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (HttpResponseMessage response in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
                response,
                HttpStatusCode.Conflict,
                ct
            );
            Assert.Contains(problem.GetProperty("code").GetString(), new[] { ConcurrencyConflict, InvalidTransition });
        }

        Assert.Equal(BookingStatus.CheckedIn, (await StoredAsync(booking.Id, ct)).Status);
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task GetClinicBoard_DayWithBookings_ReturnsHoursSlotsAndQueueWithoutPatientData()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient staffClient, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = staffClient;
        (HttpClient client, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Zyxwvfirst",
            "Qponmlast",
            ct
        );
        using HttpClient patient = client;
        DateTimeOffset day = FutureMonday();
        GetBookingDto waiting = await BookOwnAsync(patient, clinicId, day.AddHours(9), ct);
        GetBookingDto earlierId = await BookOwnAsync(patient, clinicId, day.AddHours(11), ct);
        GetBookingDto laterId = await BookOwnAsync(patient, clinicId, day.AddHours(10), ct);
        GetBookingDto cancelled = await BookOwnAsync(patient, clinicId, day.AddHours(12), ct);
        using HttpResponseMessage cancel = await employee.DeleteAsync(ClinicBookingUri(clinicId, cancelled.Id), ct);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        // Check-in order is the reverse of booking order, so the queue cannot be following Id.
        await TransitionAsync(employee, clinicId, laterId.Id, "check-in", ct);
        await TransitionAsync(employee, clinicId, earlierId.Id, "check-in", ct);
        var date = DateOnly.FromDateTime(day.UtcDateTime);

        using HttpResponseMessage response = await employee.GetAsync(BoardUri(clinicId, date), ct);
        string raw = await response.Content.ReadAsStringAsync(ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ClinicBoardDto board = JsonSerializer.Deserialize<ClinicBoardDto>(raw, JsonOptions)!;
        Assert.Equal(clinicId, board.ClinicId);
        Assert.Equal(date, board.Date);
        Assert.Equal(new TimeOnly(6, 0), board.OpenTime);
        Assert.Equal(new TimeOnly(22, 0), board.CloseTime);
        Assert.Equal([waiting.Id, laterId.Id, earlierId.Id], board.Slots.Select(s => s.BookingId));
        Assert.Equal([null, 1, 2], board.Slots.Select(s => s.QueuePosition));

        using (var document = JsonDocument.Parse(raw))
        {
            Assert.All(
                document.RootElement.GetProperty("slots").EnumerateArray(),
                slot => Assert.Equal(
                    BoardSlotProperties,
                    slot.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
                )
            );
        }

        string[] forbidden = ["Zyxwvfirst", "Qponmlast", email, "patient", "medicalRecord"];
        Assert.All(forbidden, value => Assert.DoesNotContain(value, raw, StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrEmpty(waiting.MedicalRecordNumber));
        Assert.DoesNotContain(waiting.MedicalRecordNumber, raw, StringComparison.Ordinal);

        // Equal check-in instants fall back to Id.
        DateTimeOffset tie = day.AddHours(8);
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db
                .Bookings
                .Where(b => b.Id == earlierId.Id || b.Id == laterId.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(b => b.CheckedInAtUtc, tie), ct);
        }

        ClinicBoardDto tied = await GetBoardAsync(employee, clinicId, date, ct);
        Assert.Equal(1, Assert.Single(tied.Slots, s => s.BookingId == earlierId.Id).QueuePosition);
        Assert.Equal(2, Assert.Single(tied.Slots, s => s.BookingId == laterId.Id).QueuePosition);
    }

    [Fact]
    public async Task GetClinicBoard_CallerAndClinicVariants_EnforcesAccessAndReportsClosedDays()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient staffClient, _) = await fixture.CreateEmployeeClientAsync(otherClinicId, ct);
        using HttpClient otherEmployee = staffClient;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Board", "Outsider", ct);
        using HttpClient patient = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        using HttpClient anonymous = fixture.CreateClient();
        // The seeded week has no Sunday hours.
        var sunday = DateOnly.FromDateTime(FutureMonday().AddDays(-1).UtcDateTime);

        using HttpResponseMessage unauthenticated = await anonymous.GetAsync(BoardUri(clinicId, sunday), ct);
        using HttpResponseMessage asPatient = await patient.GetAsync(BoardUri(clinicId, sunday), ct);
        using HttpResponseMessage asOtherClinic = await otherEmployee.GetAsync(BoardUri(clinicId, sunday), ct);
        using HttpResponseMessage unknownClinic = await admin.GetAsync(BoardUri(int.MaxValue, sunday), ct);
        ClinicBoardDto closed = await GetBoardAsync(admin, clinicId, sunday, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(unauthenticated, HttpStatusCode.Unauthorized, ct);
        await ProblemDetailsAssertions.ReadProblemAsync(asPatient, HttpStatusCode.Forbidden, ct);
        await ProblemDetailsAssertions.ReadProblemAsync(asOtherClinic, HttpStatusCode.Forbidden, ct);
        await ProblemDetailsAssertions.AssertProblemAsync(
            unknownClinic,
            HttpStatusCode.NotFound,
            "clinics.not-found",
            ct
        );
        Assert.Null(closed.OpenTime);
        Assert.Null(closed.CloseTime);
        Assert.Empty(closed.Slots);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?date=not-a-date")]
    [InlineData("?date=2027-13-45")]
    public async Task GetClinicBoard_MissingOrMalformedDate_ReturnsValidationProblem(string query)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);

        using HttpResponseMessage response = await admin.GetAsync(
            new Uri($"/api/clinic/{fixture.ClinicId}/board{query}", UriKind.Relative),
            ct
        );

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty("date", out _));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(15, 15)]
    [InlineData(45, 45)]
    [InlineData(120, 120)]
    public async Task CreateBooking_AllowedDuration_SetsTheAppointmentEnd(int? durationMinutes, int expectedMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Duration", "Allowed", ct);
        using HttpClient patient = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset day = FutureMonday();

        using HttpResponseMessage own = await PostOwnBookingAsync(
            patient,
            clinicId,
            day.AddHours(10),
            durationMinutes,
            Guid.NewGuid().ToString("N"),
            ct
        );
        using HttpResponseMessage staff = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(14),
            durationMinutes,
            ct
        );

        GetBookingDto byPatient = await ReadBookingAsync(own, ct);
        GetBookingDto byStaff = await ReadBookingAsync(staff, ct);
        Assert.Equal(day.AddHours(10).AddMinutes(expectedMinutes), byPatient.AppointmentEndUtc);
        Assert.Equal(day.AddHours(14).AddMinutes(expectedMinutes), byStaff.AppointmentEndUtc);
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(14)]
    [InlineData(20)]
    [InlineData(121)]
    [InlineData(135)]
    public async Task CreateBooking_DisallowedDuration_ReturnsValidationProblem(int durationMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Duration", "Rejected", ct);
        using HttpClient patient = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset start = FutureMonday().AddHours(10);

        using HttpResponseMessage own = await PostOwnBookingAsync(
            patient,
            fixture.ClinicId,
            start,
            durationMinutes,
            Guid.NewGuid().ToString("N"),
            ct
        );
        using HttpResponseMessage staff = await PostNewPatientBookingAsync(
            admin,
            fixture.ClinicId,
            start,
            durationMinutes,
            ct
        );

        await AssertValidationErrorAsync(own, nameof(CreateBookingDto.DurationMinutes), ct);
        await AssertValidationErrorAsync(staff, nameof(CreateBookingForPatientDto.DurationMinutes), ct);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(15, 0)]
    [InlineData(30, 0)]
    [InlineData(45, 0)]
    [InlineData(0, 345)]
    public async Task CreateBooking_QuarterHourStart_IsAccepted(int minute, int offsetMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset start = FutureMonday().AddHours(10).AddMinutes(minute);

        GetBookingDto booking = await BookAsync(
            admin,
            clinicId,
            start.ToOffset(TimeSpan.FromMinutes(offsetMinutes)),
            ct
        );

        Assert.Equal(start, booking.AppointmentStartUtc);
    }

    [Theory]
    [InlineData(1 * TimeSpan.TicksPerMinute, 0)]
    [InlineData(10 * TimeSpan.TicksPerMinute, 0)]
    [InlineData(15 * TimeSpan.TicksPerMinute + TimeSpan.TicksPerSecond, 0)]
    [InlineData(TimeSpan.TicksPerMillisecond, 0)]
    [InlineData(1L, 0)]
    // Reads as 10:07 at +00:07, and is accepted because the UTC instant is on the boundary.
    [InlineData(0L, 7)]
    // Reads as a tidy 10:00 at +00:07, but the instant is 09:53 UTC.
    [InlineData(-7 * TimeSpan.TicksPerMinute, 7)]
    public async Task CreateBooking_OffBoundaryStart_IsValidatedAgainstTheUtcInstant(long extraTicks, int offsetMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset start = FutureMonday()
            .AddHours(10)
            .AddTicks(extraTicks)
            .ToOffset(TimeSpan.FromMinutes(offsetMinutes));

        using HttpResponseMessage response = await PostNewPatientBookingAsync(
            admin,
            await fixture.CreateClinicAsync(ct),
            start,
            null,
            ct
        );

        // An odd offset over a quarter-hour instant is fine. The same offset over any other instant is not.
        if (start.UtcTicks % (15 * TimeSpan.TicksPerMinute) == 0)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        else
        {
            await AssertValidationErrorAsync(response, nameof(CreateBookingForPatientDto.AppointmentStartUtc), ct);
        }
    }

    [Theory]
    [InlineData(23, 45, 15)]
    [InlineData(23, 45, 30)]
    [InlineData(23, 0, 120)]
    public async Task CreateBooking_EndingOnTheNextUtcDate_IsRejected(int hour, int minute, int durationMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await CreateAlwaysOpenClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateTimeOffset day = FutureMonday();

        using HttpResponseMessage crossing = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(hour).AddMinutes(minute),
            durationMinutes,
            ct
        );
        using HttpResponseMessage sameDay = await PostNewPatientBookingAsync(
            admin,
            clinicId,
            day.AddHours(23).AddMinutes(30),
            15,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(crossing, HttpStatusCode.Conflict, ClinicClosed, ct);
        Assert.Equal(HttpStatusCode.OK, sameDay.StatusCode);
    }

    [Theory]
    [InlineData("""UPDATE "Bookings" SET "DeletedAtUtc" = now() WHERE "Id" = @id""")]
    [InlineData("""UPDATE "Bookings" SET "Status" = 'Cancelled' WHERE "Id" = @id""")]
    public async Task Bookings_CancelledStatusAndDeletionDisagree_IsRejectedByTheCheckConstraint(string sql)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int bookingId = await SeedBookingAsync(clinicId, FutureMonday().AddHours(10), 30, ct);
        await using NpgsqlCommand command = fixture.DataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", bookingId);

        PostgresException error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(ct));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("CK_Bookings_CancelledIffDeleted", error.ConstraintName);
    }

    // A Monday inside the default 06:00 to 22:00 window, far enough out to clear the cancellation cutoff.
    private static DateTimeOffset FutureMonday()
    {
        DateTime day = TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(60);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return new DateTimeOffset(day, TimeSpan.Zero);
    }

    private static DateTimeOffset FloorToQuarterHour(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % (15 * TimeSpan.TicksPerMinute)), TimeSpan.Zero);

    private static Uri ClinicBookingUri(int clinicId, int bookingId) =>
        new($"/api/clinic/{clinicId}/booking/{bookingId}", UriKind.Relative);

    private static Uri BoardUri(int clinicId, DateOnly date) =>
        new(
            string.Create(CultureInfo.InvariantCulture, $"/api/clinic/{clinicId}/board?date={date:yyyy-MM-dd}"),
            UriKind.Relative
        );

    private static async Task<HttpResponseMessage> PostStaffBookingAsync(
        HttpClient staff,
        int clinicId,
        int patientId,
        DateTimeOffset start,
        int? durationMinutes,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(
            HttpMethod.Post,
            new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative)
        )
        {
            Content = JsonContent.Create(new CreateBookingForPatientDto
            {
                PatientId = patientId,
                AppointmentStartUtc = start,
                DurationMinutes = durationMinutes,
            }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await staff.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> PostOwnBookingAsync(
        HttpClient patient,
        int clinicId,
        DateTimeOffset start,
        int? durationMinutes,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Booking", UriKind.Relative))
        {
            Content = JsonContent.Create(new CreateBookingDto
            {
                ClinicId = clinicId,
                AppointmentStartUtc = start,
                DurationMinutes = durationMinutes,
            }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await patient.SendAsync(request, ct);
    }

    private static async Task<GetBookingDto> ReadBookingAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GetBookingDto>(JsonOptions, ct))!;
    }

    private static async Task<GetBookingDto> BookOwnAsync(
        HttpClient patient,
        int clinicId,
        DateTimeOffset start,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await PostOwnBookingAsync(
            patient,
            clinicId,
            start,
            null,
            Guid.NewGuid().ToString("N"),
            ct
        );
        return await ReadBookingAsync(response, ct);
    }

    private static Task<HttpResponseMessage> PostTransitionAsync(
        HttpClient client,
        int clinicId,
        int bookingId,
        string action,
        CancellationToken ct
    ) =>
        client.PostAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{bookingId}/{action}", UriKind.Relative),
            content: null,
            ct
        );

    private static async Task<BookingLifecycleDto> TransitionAsync(
        HttpClient staff,
        int clinicId,
        int bookingId,
        string action,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await PostTransitionAsync(staff, clinicId, bookingId, action, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingLifecycleDto>(JsonOptions, ct))!;
    }

    private static async Task<ClinicBoardDto> GetBoardAsync(
        HttpClient staff,
        int clinicId,
        DateOnly date,
        CancellationToken ct
    ) => (await staff.GetFromJsonAsync<ClinicBoardDto>(BoardUri(clinicId, date), JsonOptions, ct))!;

    private static async Task AssertValidationErrorAsync(
        HttpResponseMessage response,
        string field,
        CancellationToken ct
    )
    {
        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    private async Task<HttpResponseMessage> PostNewPatientBookingAsync(
        HttpClient staff,
        int clinicId,
        DateTimeOffset start,
        int? durationMinutes,
        CancellationToken ct
    )
    {
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        return await PostStaffBookingAsync(
            staff,
            clinicId,
            patientId,
            start,
            durationMinutes,
            Guid.NewGuid().ToString("N"),
            ct
        );
    }

    private async Task<GetBookingDto> BookAsync(
        HttpClient staff,
        int clinicId,
        DateTimeOffset start,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await PostNewPatientBookingAsync(staff, clinicId, start, null, ct);
        return await ReadBookingAsync(response, ct);
    }

    private async Task<(BookingStatus Status, DateTimeOffset? DeletedAtUtc)> StoredAsync(
        int bookingId,
        CancellationToken ct
    )
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        var row = await db
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == bookingId)
            .Select(b => new { b.Status, b.DeletedAtUtc })
            .SingleAsync(ct);
        return (row.Status, row.DeletedAtUtc);
    }

    // Writes straight to the database, for starts the API refuses because they are not in the future.
    private async Task<int> SeedBookingAsync(
        int clinicId,
        DateTimeOffset start,
        int durationMinutes,
        CancellationToken ct
    )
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
            TimeProvider.System.GetUtcNow(),
            durationMinutes
        );
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);
        return booking.Id;
    }

    private async Task<int> CreateAlwaysOpenClinicAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Clinic clinic = new($"Always Open {Guid.NewGuid():N}", "1 Night Street");
        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            clinic.OperatingHours.Add(
                new ClinicOperatingHours(day, TimeOnly.MinValue, BookingEndpointTestFixture.EndOfDay)
            );
        }

        db.Clinics.Add(clinic);
        await db.SaveChangesAsync(ct);
        return clinic.Id;
    }

    private static async Task BlockBookingInsertsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct
    )
    {
        await using NpgsqlCommand command = new("""LOCK TABLE "Bookings" IN SHARE MODE""", connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    // False when the rate limiter held a request back. Gives up well inside the API's 30 s command timeout.
    private async Task<bool> AreBookingInsertsBlockedAsync(int expected, CancellationToken ct)
    {
        await using NpgsqlCommand command = fixture.DataSource.CreateCommand(
            """SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%INSERT INTO "Bookings"%'"""
        );

        for (int poll = 0; poll < 300; poll++)
        {
            if (await command.ExecuteScalarAsync(ct) is long blocked && blocked >= expected)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }

        return false;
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
