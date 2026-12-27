using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// No broker runs here, so staged outbox rows stay put and can be asserted. Each test uses its own clinic.
[Collection(BookingEndpointCollection.Name)]
public sealed class WaitlistEndpointTests(BookingEndpointTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // Seeded clinics open Monday to Saturday, 06:00 to 22:00 UTC.
    private static readonly DateTimeOffset Slot = FutureOpenDayAtTen();
    private static readonly DateOnly SlotDate = DateOnly.FromDateTime(Slot.UtcDateTime);

    [Theory]
    [InlineData("POST", "/api/clinic/1/waitlist")]
    [InlineData("GET", "/api/clinic/1/waitlist")]
    [InlineData("GET", "/api/waitlist/mine")]
    [InlineData("DELETE", "/api/waitlist/1")]
    [InlineData("POST", "/api/waitlist/1/accept")]
    public async Task WaitlistRoutes_NoBearerToken_ReturnUnauthorized(string method, string path)
    {
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task JoinWaitlist_ValidRequest_ReturnsWaitingEntryListedAsMine()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Wendy", "Abad", ct);

        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);

        Assert.Equal(WaitlistStatus.Waiting, joined.Status);
        Assert.Equal(clinicId, joined.ClinicId);
        Assert.Equal(SlotDate, joined.PreferredDateUtc);
        Assert.Equal(Booking.DefaultDurationMinutes, joined.DurationMinutes);
        Assert.Null(joined.OfferExpiresAtUtc);
        List<WaitlistEntryDto> mine =
            (await client.GetFromJsonAsync<List<WaitlistEntryDto>>("/api/waitlist/mine", JsonOptions, ct))!;
        Assert.Equal(joined.Id, Assert.Single(mine).Id);
    }

    [Theory]
    [InlineData(-2, null)]
    [InlineData(10, 20)]
    public async Task JoinWaitlist_InvalidInput_ReturnsValidationProblem(int daysFromToday, int? durationMinutes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Xena", "Bravo", ct);
        JoinWaitlistDto dto = new()
        {
            PreferredDateUtc = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime).AddDays(daysFromToday),
            DurationMinutes = durationMinutes,
        };

        using HttpResponseMessage response = await client.PostAsJsonAsync($"/api/clinic/{clinicId}/waitlist", dto, ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation-failed", ct);
    }

    [Fact]
    public async Task JoinWaitlist_UnknownClinic_ReturnsNotFound()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Yara", "Cinco", ct);

        using HttpResponseMessage response = await PostJoinAsync(client, int.MaxValue, ct);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "clinics.not-found", ct);
    }

    [Fact]
    public async Task JoinWaitlist_AlreadyWaitingThatDay_ReturnsConflict()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Zoe", "Dizon", ct);
        await JoinAsync(client, clinicId, ct);

        using HttpResponseMessage response = await PostJoinAsync(client, clinicId, ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "waitlist.already-joined", ct);
    }

    [Fact]
    public async Task ListClinicWaitlist_EmployeeOfClinic_ReturnsEntriesInJoinOrderWithNames()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient first, _) = await fixture.CreatePatientClientAsync("Aldo", "Uno", ct);
        (HttpClient second, _) = await fixture.CreatePatientClientAsync("Bea", "Dos", ct);
        await JoinAsync(first, clinicId, ct);
        await JoinAsync(second, clinicId, ct);
        (HttpClient employee, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);

        List<ClinicWaitlistEntryDto> entries = (await employee.GetFromJsonAsync<List<ClinicWaitlistEntryDto>>(
            $"/api/clinic/{clinicId}/waitlist",
            JsonOptions,
            ct
        ))!;

        Assert.Equal(["Uno, Aldo", "Dos, Bea"], entries.Select(e => e.PatientFullName));
    }

    [Fact]
    public async Task ListClinicWaitlist_PatientOrOtherClinicsEmployee_ReturnsForbidden()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient patient, _) = await fixture.CreatePatientClientAsync("Cora", "Tres", ct);
        (HttpClient otherEmployee, _) = await fixture.CreateEmployeeClientAsync(otherClinicId, ct);
        Uri path = new($"/api/clinic/{clinicId}/waitlist", UriKind.Relative);

        using HttpResponseMessage asPatient = await patient.GetAsync(path, ct);
        using HttpResponseMessage asOtherEmployee = await otherEmployee.GetAsync(path, ct);

        Assert.Equal(HttpStatusCode.Forbidden, asPatient.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asOtherEmployee.StatusCode);
    }

    [Fact]
    public async Task LeaveAndAccept_AnotherPatientsEntry_ReturnNotFoundAndLeaveOfferOpen()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient owner, _) = await fixture.CreatePatientClientAsync("Dina", "Cuatro", ct);
        (HttpClient other, _) = await fixture.CreatePatientClientAsync("Eli", "Cinco", ct);
        WaitlistEntryDto entry = await JoinAsync(owner, clinicId, ct);
        await OfferAsync(entry.Id, ct);

        using HttpResponseMessage left = await LeaveAsync(other, entry.Id, ct);
        using HttpResponseMessage accepted = await AcceptAsync(other, entry.Id, ct);

        await AssertProblemAsync(left, HttpStatusCode.NotFound, "waitlist.not-found", ct);
        await AssertProblemAsync(accepted, HttpStatusCode.NotFound, "waitlist.not-found", ct);
        Assert.Equal(WaitlistStatus.Offered, (await FindEntryAsync(entry.Id, ct)).Status);
    }

    [Fact]
    public async Task LeaveWaitlist_WaitingEntry_CancelsWithoutReleasingASlot()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Fina", "Seis", ct);
        WaitlistEntryDto entry = await JoinAsync(client, clinicId, ct);

        using HttpResponseMessage first = await LeaveAsync(client, entry.Id, ct);
        using HttpResponseMessage second = await LeaveAsync(client, entry.Id, ct);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        await AssertProblemAsync(second, HttpStatusCode.Conflict, "waitlist.invalid-status-transition", ct);
        Assert.Empty(await FindSlotMessagesAsync(clinicId, ct));
        // The active-entry index no longer covers the cancelled row.
        await JoinAsync(client, clinicId, ct);
    }

    [Fact]
    public async Task LeaveWaitlist_OfferedEntry_ReleasesOfferedSlotForNextPatient()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Gino", "Siete", ct);
        WaitlistEntryDto entry = await JoinAsync(client, clinicId, ct);
        await OfferAsync(entry.Id, ct);

        using HttpResponseMessage response = await LeaveAsync(client, entry.Id, ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        SlotOpened released = Assert.Single(await FindSlotMessagesAsync(clinicId, ct));
        Assert.Equal(new SlotOpened(clinicId, Slot, Slot.AddMinutes(Booking.DefaultDurationMinutes)), released);
    }

    [Fact]
    public async Task AcceptWaitlistOffer_LiveOffer_BooksSlotOnceAndClaimsEntry()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _, string email) = await fixture.CreatePatientClientWithEmailAsync("Hana", "Ocho", ct);
        WaitlistEntryDto entry = await JoinAsync(client, clinicId, ct);
        await OfferAsync(entry.Id, ct);

        // Two at once, then a retry. All three must return the same booking.
        HttpResponseMessage[] concurrent = await Task.WhenAll(
            Enumerable.Range(0, 2).Select(_ => AcceptAsync(client, entry.Id, ct))
        );
        using HttpResponseMessage first = concurrent[0];
        using HttpResponseMessage second = concurrent[1];
        using HttpResponseMessage retry = await AcceptAsync(client, entry.Id, ct);

        GetBookingDto booking = await ReadBookingAsync(first, ct);
        Assert.Equal(Slot, booking.AppointmentStartUtc);
        Assert.Equal(booking.Id, (await ReadBookingAsync(second, ct)).Id);
        Assert.Equal(booking.Id, (await ReadBookingAsync(retry, ct)).Id);
        Assert.Equal(WaitlistStatus.Claimed, (await FindEntryAsync(entry.Id, ct)).Status);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.Equal(1, await db.Bookings.CountAsync(b => b.ClinicId == clinicId, ct));
        Assert.Equal(
            1,
            await db.EmailOutboxMessages.CountAsync(m => m.Recipient == email && m.Kind == "BookingConfirmation", ct)
        );
    }

    [Fact]
    public async Task AcceptWaitlistOffer_SeenExpiry_BooksOnlyTheMatchingOffer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Pia", "Dieciseis", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        WaitlistEntryDto listed = Assert.Single(
            (await client.GetFromJsonAsync<List<WaitlistEntryDto>>(
                new Uri("/api/waitlist/mine", UriKind.Relative),
                JsonOptions,
                ct
            ))!
        );
        DateTimeOffset seen = listed.OfferExpiresAtUtc!.Value;
        Uri accept = new($"/api/waitlist/{joined.Id}/accept", UriKind.Relative);

        using HttpResponseMessage stale = await client.PostAsJsonAsync(
            accept,
            new { offerExpiresAtUtc = seen.AddMilliseconds(-1) },
            ct
        );
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "waitlist.offer-changed", ct);
        Assert.Equal(WaitlistStatus.Offered, (await FindEntryAsync(joined.Id, ct)).Status);

        // The same instant written with another offset still matches, and so does a replay.
        var body = new { offerExpiresAtUtc = seen.ToOffset(TimeSpan.FromHours(8)) };
        using HttpResponseMessage first = await client.PostAsJsonAsync(accept, body, ct);
        using HttpResponseMessage replay = await client.PostAsJsonAsync(accept, body, ct);

        Assert.Equal((await ReadBookingAsync(first, ct)).Id, (await ReadBookingAsync(replay, ct)).Id);
    }

    [Fact]
    public async Task AcceptWaitlistOffer_MillisecondTruncatedExpiry_BooksSlot()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Tess", "Milli", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);

        // Gives the stored expiry digits below the millisecond.
        long now = TimeProvider.System.GetUtcNow().UtcTicks;
        DateTimeOffset offeredAt = new(now - (now % TimeSpan.TicksPerSecond) + 1_234_560, TimeSpan.Zero);
        await OfferAsync(joined.Id, ct, offeredAt);
        DateTimeOffset stored = (await FindEntryAsync(joined.Id, ct)).OfferExpiresAtUtc!.Value;
        DateTimeOffset echoed = DateTimeOffset.FromUnixTimeMilliseconds(stored.ToUnixTimeMilliseconds());
        Assert.NotEqual(stored, echoed);

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri($"/api/waitlist/{joined.Id}/accept", UriKind.Relative),
            new { offerExpiresAtUtc = echoed },
            ct
        );

        await ReadBookingAsync(response, ct);
    }

    // Numbering sorts as text, so once A999 and A1000 exist every attempt allocates A1000 again.
    [Fact]
    public async Task PlaceOfferAsync_AttemptsExhaustedAndOfferExpired_ReturnsOfferExpired()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Uma", "Agotado", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        WaitlistEntry offered = await FindEntryAsync(joined.Id, ct);
        int otherPatientId = await fixture.CreatePatientProfileAsync(ct);
        await using (PatientBookingDbContext seed = fixture.CreateRawDbContext())
        {
            DateTimeOffset now = TimeProvider.System.GetUtcNow();
            seed.Bookings.AddRange(
                Booking.Create(clinicId, otherPatientId, "A999", Slot.AddHours(3), "seed-999", true, now),
                Booking.Create(clinicId, otherPatientId, "A1000", Slot.AddHours(4), "seed-1000", false, now)
            );
            await seed.SaveChangesAsync(ct);
        }

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        ShiftableClock clock = new();
        ExpiringClassifier classifier = new(
            scope.ServiceProvider.GetRequiredService<IPersistenceErrorClassifier>(),
            onThirdConflict: () => clock.Shift = TimeSpan.FromHours(1)
        );
        BookingPlacement placement = new(
            scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>(),
            classifier,
            scope.ServiceProvider.GetRequiredService<BookingRealtimePublisher>(),
            scope.ServiceProvider.GetRequiredService<IOutboxWakeUp>(),
            clock
        );

        var placed = await placement.PlaceOfferAsync(
            offered,
            offered.OfferedSlotStartUtc!.Value,
            offered.OfferExpiresAtUtc!.Value,
            string.Create(CultureInfo.InvariantCulture, $"waitlist:{offered.Id}:{offered.OfferExpiresAtUtc.Value.UtcTicks}"),
            ct
        );

        Assert.Equal(3, classifier.ConflictCount);
        Assert.Equal(WaitlistErrors.OfferExpired, placed.Value);
        Assert.Equal(WaitlistStatus.Offered, (await FindEntryAsync(joined.Id, ct)).Status);
    }

    [Fact]
    public async Task AcceptWaitlistOffer_NoOfferYet_ReturnsConflict()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Iris", "Nueve", ct);
        WaitlistEntryDto entry = await JoinAsync(client, clinicId, ct);

        using HttpResponseMessage response = await AcceptAsync(client, entry.Id, ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "waitlist.invalid-status-transition", ct);
    }

    [Fact]
    public async Task AcceptWaitlistOffer_ExpiredOffer_ReturnsConflictWithoutBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Jose", "Diez", ct);
        WaitlistEntryDto entry = await JoinAsync(client, clinicId, ct);
        await OfferAsync(entry.Id, ct, offeredAt: DateTimeOffset.UtcNow.AddHours(-1));

        using HttpResponseMessage response = await AcceptAsync(client, entry.Id, ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "waitlist.offer-expired", ct);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.False(await db.Bookings.AnyAsync(b => b.ClinicId == clinicId, ct));
    }

    [Fact]
    public async Task AcceptWaitlistOffer_SlotBookedByAnother_ReturnsConflictAndKeepsPlaceInLine()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient waiting, _) = await fixture.CreatePatientClientAsync("Kara", "Once", ct);
        (HttpClient faster, _) = await fixture.CreatePatientClientAsync("Leo", "Doce", ct);
        WaitlistEntryDto entry = await JoinAsync(waiting, clinicId, ct);
        await OfferAsync(entry.Id, ct);
        await BookAsync(faster, clinicId, ct);

        using HttpResponseMessage response = await AcceptAsync(waiting, entry.Id, ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "bookings.slot-unavailable", ct);
        WaitlistEntry stored = await FindEntryAsync(entry.Id, ct);
        Assert.Equal(WaitlistStatus.Waiting, stored.Status);
        Assert.Null(stored.OfferedSlotStartUtc);
        Assert.Equal(entry.CreatedAtUtc, stored.CreatedAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelBooking_ByPatientOrStaff_StagesFreedSlotAndCancellationEmail(bool byStaff)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _, string email) = await fixture.CreatePatientClientWithEmailAsync("Mia", "Trece", ct);
        GetBookingDto booking = await BookAsync(client, clinicId, ct);
        HttpClient caller = byStaff ? (await fixture.CreateEmployeeClientAsync(clinicId, ct)).Client : client;
        string path = byStaff ? $"/api/clinic/{clinicId}/booking/{booking.Id}" : $"/api/Booking/{booking.Id}";

        using HttpResponseMessage response = await caller.DeleteAsync(new Uri(path, UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        SlotOpened freed = Assert.Single(await FindSlotMessagesAsync(clinicId, ct));
        Assert.Equal(new SlotOpened(clinicId, booking.AppointmentStartUtc, booking.AppointmentEndUtc), freed);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        EmailOutboxMessage mail = await db.EmailOutboxMessages.SingleAsync(
            m => m.Recipient == email && m.Kind == "BookingCancellation",
            ct
        );
        Assert.Contains("Trece, Mia", mail.Payload, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task PlaceOfferAsync_EntryMovedToNewerOffer_DoesNotClaimIt(int newerSlotHoursLater, bool keepsExpiry)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Nora", "Catorce", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        WaitlistEntry stale = await FindEntryAsync(joined.Id, ct);
        DateTimeOffset newerSlot = Slot.AddHours(newerSlotHoursLater);
        DateTimeOffset newerExpiry;
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            WaitlistEntry entry = await db.WaitlistEntries.SingleAsync(e => e.Id == joined.Id, ct);
            Assert.IsType<Common.Results.Success>(entry.ReturnToWaiting().Value);
            DateTimeOffset now = TimeProvider.System.GetUtcNow();
            DateTimeOffset expiry = keepsExpiry ? stale.OfferExpiresAtUtc!.Value : now.AddMinutes(20);
            Assert.IsType<Common.Results.Success>(entry.OfferSlot(newerSlot, expiry, now).Value);
            newerExpiry = entry.OfferExpiresAtUtc!.Value;
            await db.SaveChangesAsync(ct);
        }

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        var placement = scope.ServiceProvider.GetRequiredService<BookingPlacement>();
        var placed = await placement.PlaceOfferAsync(
            stale,
            stale.OfferedSlotStartUtc!.Value,
            stale.OfferExpiresAtUtc!.Value,
            string.Create(CultureInfo.InvariantCulture, $"waitlist:{stale.Id}:{stale.OfferExpiresAtUtc.Value.UtcTicks}"),
            ct
        );

        Assert.Equal(WaitlistErrors.InvalidStatusTransition, placed.Value);
        WaitlistEntry stored = await FindEntryAsync(joined.Id, ct);
        Assert.Equal(WaitlistStatus.Offered, stored.Status);
        Assert.Equal(newerSlot, stored.OfferedSlotStartUtc);
        Assert.Equal(newerExpiry, stored.OfferExpiresAtUtc);
        await using PatientBookingDbContext check = fixture.CreateRawDbContext();
        Assert.False(await check.Bookings.AnyAsync(b => b.ClinicId == clinicId, ct));
    }

    // The second click read a live offer, then the first one committed before the second claimed.
    [Fact]
    public async Task AcceptWaitlistOffer_OtherClickCommitsMidRequest_ReturnsTheSameBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Olga", "Quince", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);

        // Pauses the request after its idempotency lookup and before its claim.
        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction gate = await connection.BeginTransactionAsync(ct);
        await using (NpgsqlCommand lockHours = new(
            """LOCK TABLE "ClinicOperatingHours" IN ACCESS EXCLUSIVE MODE""",
            connection
        ))
        {
            await lockHours.ExecuteNonQueryAsync(ct);
        }

        Task<HttpResponseMessage> accept = client.PostAsync(
            new Uri($"/api/waitlist/{joined.Id}/accept", UriKind.Relative),
            content: null,
            ct
        );
        await WaitForSessionBlockedByAsync(connection.ProcessID, ct);

        int winnerId;
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            WaitlistEntry entry = await db.WaitlistEntries.SingleAsync(e => e.Id == joined.Id, ct);
            DateTimeOffset now = TimeProvider.System.GetUtcNow();
            Booking winner = Booking.Create(
                clinicId,
                entry.PatientId,
                "A001",
                Slot,
                string.Create(CultureInfo.InvariantCulture, $"waitlist:{entry.Id}:{entry.OfferExpiresAtUtc!.Value.UtcTicks}"),
                true,
                now,
                entry.DurationMinutes
            );
            Assert.IsType<Common.Results.Success>(entry.Accept(now).Value);
            db.Bookings.Add(winner);
            await db.SaveChangesAsync(ct);
            winnerId = winner.Id;
        }

        await gate.RollbackAsync(ct);
        using HttpResponseMessage response = await accept;

        Assert.Equal(winnerId, (await ReadBookingAsync(response, ct)).Id);
    }

    // The offer is replaced after the request read it and before the claim.
    [Theory]
    [InlineData(true, "waitlist.offer-changed")]
    [InlineData(false, "waitlist.invalid-status-transition")]
    public async Task AcceptWaitlistOffer_OfferReplacedMidRequest_NamesTheChangeOnlyToACallerWhoSentOne(
        bool sendsExpiry,
        string code
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Rey", "Palit", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        DateTimeOffset seen = (await FindEntryAsync(joined.Id, ct)).OfferExpiresAtUtc!.Value;

        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction gate = await connection.BeginTransactionAsync(ct);
        await using (NpgsqlCommand lockHours = new(
            """LOCK TABLE "ClinicOperatingHours" IN ACCESS EXCLUSIVE MODE""",
            connection
        ))
        {
            await lockHours.ExecuteNonQueryAsync(ct);
        }

        async Task<HttpResponseMessage> SendAcceptAsync() =>
            sendsExpiry
                ? await client.PostAsJsonAsync(
                    new Uri($"/api/waitlist/{joined.Id}/accept", UriKind.Relative),
                    new { offerExpiresAtUtc = seen },
                    ct
                )
                : await AcceptAsync(client, joined.Id, ct);

        Task<HttpResponseMessage> accept = SendAcceptAsync();
        await WaitForSessionBlockedByAsync(connection.ProcessID, ct);

        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            WaitlistEntry entry = await db.WaitlistEntries.SingleAsync(e => e.Id == joined.Id, ct);
            Assert.IsType<Common.Results.Success>(entry.ReturnToWaiting().Value);
            DateTimeOffset now = TimeProvider.System.GetUtcNow();
            Assert.IsType<Common.Results.Success>(entry.OfferSlot(Slot.AddHours(1), now.AddMinutes(20), now).Value);
            await db.SaveChangesAsync(ct);
        }

        await gate.RollbackAsync(ct);
        using HttpResponseMessage response = await accept;

        await AssertProblemAsync(response, HttpStatusCode.Conflict, code, ct);
    }

    // Clients that send no body often still label it.
    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    public async Task AcceptWaitlistOffer_EmptyBodyWithNonJsonContentType_BooksSlot(string contentType)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Vic", "Walang", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        using ByteArrayContent content = new([]);
        content.Headers.ContentType = new(contentType);

        using HttpResponseMessage response = await client.PostAsync(
            new Uri($"/api/waitlist/{joined.Id}/accept", UriKind.Relative),
            content,
            ct
        );

        await ReadBookingAsync(response, ct);
    }

    [Fact]
    public async Task AcceptWaitlistOffer_NonEmptyNonJsonBody_ReturnsUnsupportedMediaType()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Wil", "Teksto", ct);
        WaitlistEntryDto joined = await JoinAsync(client, clinicId, ct);
        await OfferAsync(joined.Id, ct);
        using StringContent content = new("not json");

        using HttpResponseMessage response = await client.PostAsync(
            new Uri($"/api/waitlist/{joined.Id}/accept", UriKind.Relative),
            content,
            ct
        );

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(WaitlistStatus.Offered, (await FindEntryAsync(joined.Id, ct)).Status);
    }

    [Theory]
    [InlineData(false, "waitlist:1:638000000000000000")]
    [InlineData(false, "WAITLIST:anything")]
    [InlineData(true, "waitlist:1:638000000000000000")]
    [InlineData(true, "WaitList:anything")]
    public async Task CreateBooking_ReservedIdempotencyKey_ReturnsBadRequest(bool byStaff, string key)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        HttpClient caller;
        object body;
        if (byStaff)
        {
            caller = (await fixture.CreateEmployeeClientAsync(clinicId, ct)).Client;
            int patientId = await fixture.CreatePatientProfileAsync(ct);
            body = new CreateBookingForPatientDto { PatientId = patientId, AppointmentStartUtc = Slot };
        }
        else
        {
            caller = (await fixture.CreatePatientClientAsync("Pia", "Dieciseis", ct)).Client;
            body = new CreateBookingDto { ClinicId = clinicId, AppointmentStartUtc = Slot };
        }

        using HttpRequestMessage request = new(
            HttpMethod.Post,
            new Uri(byStaff ? $"/api/clinic/{clinicId}/booking" : "/api/Booking", UriKind.Relative)
        )
        {
            Content = JsonContent.Create(body, body.GetType()),
        };
        request.Headers.Add("Idempotency-Key", key);
        using HttpResponseMessage response = await caller.SendAsync(request, ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "bookings.invalid-idempotency-key", ct);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.False(await db.Bookings.AnyAsync(b => b.ClinicId == clinicId, ct));
    }

    [Theory]
    [InlineData("deleted-patient")]
    [InlineData("deleted-user")]
    [InlineData("unconfirmed")]
    public async Task CancelBooking_StaffForClosedOrUnverifiedAccount_StagesNoCancellationEmail(string state)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, string userId, string email) =
            await fixture.CreatePatientClientWithEmailAsync("Quin", "Diecisiete", ct);
        GetBookingDto booking = await BookAsync(client, clinicId, ct);
        HttpClient staff = (await fixture.CreateEmployeeClientAsync(clinicId, ct)).Client;
        await ChangeAccountAsync(userId, state, ct);

        using HttpResponseMessage response = await staff.DeleteAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{booking.Id}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Single(await FindSlotMessagesAsync(clinicId, ct));
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.False(
            await db.EmailOutboxMessages.AnyAsync(m => m.Recipient == email && m.Kind == "BookingCancellation", ct)
        );
    }

    [Theory]
    [InlineData("deleted-patient")]
    [InlineData("deleted-user")]
    public async Task ListClinicWaitlist_SoftDeletedAccount_IsExcluded(string state)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient gone, string goneUserId) = await fixture.CreatePatientClientAsync("Rita", "Gone", ct);
        (HttpClient stays, _) = await fixture.CreatePatientClientAsync("Sam", "Stays", ct);
        await JoinAsync(gone, clinicId, ct);
        await JoinAsync(stays, clinicId, ct);
        HttpClient employee = (await fixture.CreateEmployeeClientAsync(clinicId, ct)).Client;
        await ChangeAccountAsync(goneUserId, state, ct);

        List<ClinicWaitlistEntryDto> entries = (await employee.GetFromJsonAsync<List<ClinicWaitlistEntryDto>>(
            $"/api/clinic/{clinicId}/waitlist",
            JsonOptions,
            ct
        ))!;

        Assert.Equal(["Stays, Sam"], entries.Select(e => e.PatientFullName));
    }

    private sealed class ShiftableClock : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Shift;
    }

    // Delegates to the real classifier and acts once the last booking attempt has failed.
    private sealed class ExpiringClassifier(IPersistenceErrorClassifier inner, Action onThirdConflict)
        : IPersistenceErrorClassifier
    {
        private readonly HashSet<DbUpdateException> _conflicts = [];

        public int ConflictCount => _conflicts.Count;

        public PersistenceConflictKind Classify(DbUpdateException exception)
        {
            if (_conflicts.Add(exception) && _conflicts.Count == 3)
            {
                onThirdConflict();
            }

            return inner.Classify(exception);
        }
    }

    private async Task ChangeAccountAsync(string userId, string state, CancellationToken ct)
    {
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        int changed = state switch
        {
            "deleted-patient" => await db
                .Patients
                .Where(p => p.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAtUtc, now), ct),
            "deleted-user" => await db
                .Users
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAtUtc, now), ct),
            "unconfirmed" => await db
                .Users
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, false), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown account state."),
        };
        Assert.Equal(1, changed);
    }

    private async Task WaitForSessionBlockedByAsync(int blockerProcessId, CancellationToken ct)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(start) < TimeSpan.FromSeconds(20))
        {
            await using NpgsqlCommand command = fixture.DataSource.CreateCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE @blocker = ANY(pg_blocking_pids(pid))"
            );
            command.Parameters.Add(new NpgsqlParameter<int>("blocker", blockerProcessId));
            if ((long)(await command.ExecuteScalarAsync(ct))! > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, ct);
        }

        Assert.Fail("The accept never blocked.");
    }

    private static DateTimeOffset FutureOpenDayAtTen()
    {
        DateTimeOffset day = new(TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(10), TimeSpan.Zero);
        return (day.DayOfWeek == DayOfWeek.Sunday ? day.AddDays(1) : day).AddHours(10);
    }

    private static Task<HttpResponseMessage> PostJoinAsync(HttpClient client, int clinicId, CancellationToken ct) =>
        client.PostAsJsonAsync(
            $"/api/clinic/{clinicId}/waitlist",
            new JoinWaitlistDto { PreferredDateUtc = SlotDate },
            ct
        );

    private static async Task<WaitlistEntryDto> JoinAsync(HttpClient client, int clinicId, CancellationToken ct)
    {
        using HttpResponseMessage response = await PostJoinAsync(client, clinicId, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WaitlistEntryDto>(JsonOptions, ct))!;
    }

    private static Task<HttpResponseMessage> LeaveAsync(HttpClient client, int entryId, CancellationToken ct) =>
        client.DeleteAsync(new Uri($"/api/waitlist/{entryId}", UriKind.Relative), ct);

    private static Task<HttpResponseMessage> AcceptAsync(HttpClient client, int entryId, CancellationToken ct) =>
        client.PostAsync(new Uri($"/api/waitlist/{entryId}/accept", UriKind.Relative), content: null, ct);

    private static async Task<GetBookingDto> ReadBookingAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
        return (await response.Content.ReadFromJsonAsync<GetBookingDto>(JsonOptions, ct))!;
    }

    private static async Task<GetBookingDto> BookAsync(HttpClient client, int clinicId, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/Booking")
        {
            Content = JsonContent.Create(new CreateBookingDto { ClinicId = clinicId, AppointmentStartUtc = Slot }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using HttpResponseMessage response = await client.SendAsync(request, ct);
        return await ReadBookingAsync(response, ct);
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code,
        CancellationToken ct
    )
    {
        Assert.Equal(status, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    // Makes the offer the matching worker would make.
    private async Task OfferAsync(int entryId, CancellationToken ct, DateTimeOffset? offeredAt = null)
    {
        DateTimeOffset now = offeredAt ?? DateTimeOffset.UtcNow;
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        WaitlistEntry entry = await db.WaitlistEntries.SingleAsync(e => e.Id == entryId, ct);
        Assert.IsType<Common.Results.Success>(entry.OfferSlot(Slot, now.AddMinutes(15), now).Value);
        await db.SaveChangesAsync(ct);
    }

    private async Task<WaitlistEntry> FindEntryAsync(int entryId, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.WaitlistEntries.AsNoTracking().SingleAsync(e => e.Id == entryId, ct);
    }

    private async Task<List<SlotOpened>> FindSlotMessagesAsync(int clinicId, CancellationToken ct)
    {
        string key = clinicId.ToString(CultureInfo.InvariantCulture);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        List<string> payloads = await db
            .OutboxMessages
            .Where(m => m.Destination == WorkflowRoutingKeys.SlotOpened && m.MessageKey == key)
            .Select(m => m.Payload)
            .ToListAsync(ct);
        return [.. payloads.Select(p => JsonSerializer.Deserialize(p, WorkflowJsonContext.Default.SlotOpened)!)];
    }
}
