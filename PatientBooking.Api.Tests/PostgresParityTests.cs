using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Behavior that changed with the SQL Server to PostgreSQL move: nondeterministic ICU collation, partial
// unique indexes, xmin concurrency tokens, SQLSTATE mapping, and timestamptz precision.
[Collection(BookingEndpointCollection.Name)]
public sealed class PostgresParityTests(BookingEndpointTestFixture fixture)
{
    private const string TrimPredicateExplain =
        """EXPLAIN (ANALYZE, COSTS OFF) SELECT 1 FROM "Clinics" c WHERE c."DeletedAtUtc" IS NULL AND btrim(c."Name") = btrim($1)""";

    private const string EqualityPredicateExplain =
        """EXPLAIN (ANALYZE, COSTS OFF) SELECT 1 FROM "Clinics" c WHERE c."DeletedAtUtc" IS NULL AND c."Name" = $1""";

    private static void Observe(string message) => TestContext.Current.TestOutputHelper?.WriteLine(message);

    private static string[] PlanLines(string plan) =>
        [.. plan.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim())];

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private static async Task<HttpResponseMessage> CreateClinicViaApiAsync(
        HttpClient admin,
        string name,
        CancellationToken ct
    ) => await admin.PostAsJsonAsync("/api/Clinic", new CreateClinicDto { Name = name, Address = "1 Parity Road" }, ct);

    private static Booking NewBooking(
        int clinicId,
        int patientId,
        bool isFirstTime,
        DateTimeOffset appointmentStartUtc
    ) =>
        Booking.Create(
            clinicId,
            patientId,
            $"PG-{Guid.NewGuid():N}",
            appointmentStartUtc,
            Guid.NewGuid().ToString("N"),
            isFirstTime,
            DateTimeOffset.UtcNow
        );

    // Clinic names

    [Fact]
    public async Task CreateClinic_NameDiffersByCaseAndPadding_ReturnsConflict()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        string name = $"Parity-{Guid.NewGuid():N}";
        using HttpResponseMessage first = await CreateClinicViaApiAsync(admin, name, ct);
        first.EnsureSuccessStatusCode();

        using HttpResponseMessage second = await CreateClinicViaApiAsync(admin, $"  {name.ToUpperInvariant()} ", ct);

        await ProblemDetailsAssertions.AssertProblemAsync(second, HttpStatusCode.Conflict, "clinics.name-taken", ct);
    }

    [Fact]
    public async Task CreateClinic_NameDiffersByTrailingSpace_ReturnsConflict()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        string name = $"Foo-{Guid.NewGuid():N}";
        using HttpResponseMessage first = await CreateClinicViaApiAsync(admin, name, ct);
        first.EnsureSuccessStatusCode();

        using HttpResponseMessage second = await CreateClinicViaApiAsync(admin, $"{name} ", ct);

        await ProblemDetailsAssertions.AssertProblemAsync(second, HttpStatusCode.Conflict, "clinics.name-taken", ct);
    }

    [Fact]
    public async Task SaveChangesAsync_TrailingSpaceNameVariant_IsNotRejectedByIndexAlone()
    {
        // Characterization: the Trim() pre-check carries trailing-space uniqueness; the ICU index does not.
        CancellationToken ct = TestContext.Current.CancellationToken;
        string name = $"Bar-{Guid.NewGuid():N}";
        await using PatientBookingDbContext db1 = fixture.CreateRawDbContext();
        db1.Clinics.Add(new Clinic(name, "1 Parity Road"));
        await db1.SaveChangesAsync(ct);
        await using PatientBookingDbContext db2 = fixture.CreateRawDbContext();
        db2.Clinics.Add(new Clinic($"{name} ", "1 Parity Road"));

        int written = await db2.SaveChangesAsync(ct);

        Assert.Equal(1, written);
        Observe(
            "Clinics.Name index accepted 'X' and 'X ' side by side (trailing space is significant under und-u-ks-level2)."
        );
    }

    [Fact]
    public async Task SaveChangesAsync_DuplicateClinicNameDifferingByCase_ThrowsUniqueViolation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string name = $"Dup-{Guid.NewGuid():N}";
        await using PatientBookingDbContext db1 = fixture.CreateRawDbContext();
        db1.Clinics.Add(new Clinic(name, "1 Parity Road"));
        await db1.SaveChangesAsync(ct);
        await using PatientBookingDbContext db2 = fixture.CreateRawDbContext();
        db2.Clinics.Add(new Clinic(name.ToUpperInvariant(), "1 Parity Road"));

        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync(ct));

        PostgresException pgEx = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
        Assert.Equal("IX_Clinics_Name", pgEx.ConstraintName);
    }

    [Fact]
    public async Task CreateClinic_NameOfSoftDeletedClinic_Succeeds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        string name = $"Reuse-{Guid.NewGuid():N}";
        using HttpResponseMessage created = await CreateClinicViaApiAsync(admin, name, ct);
        created.EnsureSuccessStatusCode();
        GetClinicDto clinic = (await created.Content.ReadFromJsonAsync<GetClinicDto>(ct))!;
        using HttpResponseMessage deleted = await admin.DeleteAsync(
            new Uri($"/api/Clinic/{clinic.Id}", UriKind.Relative),
            ct
        );
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using HttpResponseMessage recreated = await CreateClinicViaApiAsync(admin, name, ct);

        recreated.EnsureSuccessStatusCode();
        GetClinicDto replacement = (await recreated.Content.ReadFromJsonAsync<GetClinicDto>(ct))!;
        Assert.NotEqual(clinic.Id, replacement.Id);
    }

    [Fact]
    public async Task ExplainAnalyze_ClinicNameTrimPredicate_RunsAsFilterWhilePlainEqualityUsesIndex()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string name = $"Plan-{Guid.NewGuid():N}";
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            db.Clinics.Add(new Clinic(name, "1 Parity Road"));
            await db.SaveChangesAsync(ct);
        }

        // Index use is forced so the plan shows what the predicate can do, not what a tiny table's cost model prefers.
        string trimPlan = await ExplainAsync(useTrim: true, name, ct);
        string equalityPlan = await ExplainAsync(useTrim: false, name, ct);
        Observe($"btrim predicate (ClinicNameQueries):{Environment.NewLine}{trimPlan}");
        Observe($"plain equality:{Environment.NewLine}{equalityPlan}");

        Assert.Contains("Execution Time", trimPlan, StringComparison.Ordinal);
        Assert.Contains(
            PlanLines(trimPlan),
            line => line.StartsWith("Filter:", StringComparison.Ordinal) && line.Contains(
                "btrim",
                StringComparison.Ordinal
            )
        );
        Assert.DoesNotContain(
            PlanLines(trimPlan),
            line => line.StartsWith("Index Cond:", StringComparison.Ordinal) && line.Contains(
                "btrim",
                StringComparison.Ordinal
            )
        );
        Assert.Contains("IX_Clinics_Name", equalityPlan, StringComparison.Ordinal);
        Assert.Contains("Index Cond", equalityPlan, StringComparison.Ordinal);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100", Justification = "Both statements are compile-time constants; the value travels as a parameter.")]
    private async Task<string> ExplainAsync(bool useTrim, string parameter, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        await using (NpgsqlCommand setup = new("SET LOCAL enable_seqscan = off", connection, transaction))
        {
            await setup.ExecuteNonQueryAsync(ct);
        }

        await using NpgsqlCommand explain = new(
            useTrim ? TrimPredicateExplain : EqualityPredicateExplain,
            connection,
            transaction
        );
        explain.Parameters.AddWithValue(parameter);
        StringBuilder plan = new();
        await using DbDataReader reader = await explain.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            plan.AppendLine(reader.GetString(0));
        }

        return plan.ToString();
    }

    // Refresh-token rotation

    [Fact]
    public async Task SaveChangesAsync_RefreshTokenRevokedConcurrently_ThrowsConcurrencyException()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tokenHash = HashToken(await SeedRefreshTokenAsync(ct));
        await using PatientBookingDbContext db1 = fixture.CreateRawDbContext();
        await using PatientBookingDbContext db2 = fixture.CreateRawDbContext();
        RefreshToken first = await db1.RefreshTokens.SingleAsync(t => t.TokenHash == tokenHash, ct);
        RefreshToken second = await db2.RefreshTokens.SingleAsync(t => t.TokenHash == tokenHash, ct);
        first.Revoke(DateTimeOffset.UtcNow, "winner");
        second.Revoke(DateTimeOffset.UtcNow, "loser");
        await db1.SaveChangesAsync(ct);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync(ct));

        await using PatientBookingDbContext verify = fixture.CreateRawDbContext();
        RefreshToken stored = await verify.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == tokenHash, ct);
        Assert.Equal("winner", stored.ReplacedByTokenHash);
    }

    [Fact]
    public async Task RefreshTokenAsync_ParallelRotationOfOneToken_YieldsSingleWinnerAndNoServerError()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const int Attempts = 8;
        string rawToken = await SeedRefreshTokenAsync(ct);
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HttpStatusCode>[] calls =
        [
            .. Enumerable.Range(0, Attempts).Select(_ => RefreshAfterGateAsync(rawToken, gate.Task, ct))
        ];

        gate.SetResult();
        HttpStatusCode[] statuses = await Task.WhenAll(calls);

        Observe($"Parallel refresh statuses: {string.Join(", ", statuses)}");
        Assert.Single(statuses, status => status == HttpStatusCode.OK);
        Assert.All(
            statuses,
            status => Assert.True(
                status is HttpStatusCode.OK or HttpStatusCode.Forbidden,
                $"Unexpected status {status}."
            )
        );
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        string tokenHash = HashToken(rawToken);
        RefreshToken original = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == tokenHash, ct);
        Assert.NotNull(original.RevokedAtUtc);
    }

    private async Task<HttpStatusCode> RefreshAfterGateAsync(string rawToken, Task gate, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        await gate;

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = rawToken },
            ct
        );
        return response.StatusCode;
    }

    private async Task<string> SeedRefreshTokenAsync(CancellationToken ct)
    {
        (HttpClient patientClient, string userId) = await fixture.CreatePatientClientAsync("Parity", "Refresh", ct);
        patientClient.Dispose();

        string rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(
            RefreshToken.Issue(userId, HashToken(rawToken), now, TimeSpan.FromDays(1), now.AddDays(7))
        );
        await db.SaveChangesAsync(ct);
        return rawToken;
    }

    // Email dedup

    [Fact]
    public async Task SaveChangesAsync_DuplicateSentEmailNotification_ThrowsUniqueViolationAndKeepsOneRow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid id = Guid.CreateVersion7();
        await using PatientBookingDbContext db1 = fixture.CreateRawDbContext();
        db1.Add(new SentEmailNotification { Id = id, SentAtUtc = DateTimeOffset.UtcNow });
        await db1.SaveChangesAsync(ct);
        await using PatientBookingDbContext db2 = fixture.CreateRawDbContext();
        db2.Add(new SentEmailNotification { Id = id, SentAtUtc = DateTimeOffset.UtcNow });

        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync(ct));

        PostgresException pgEx = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
        Assert.Equal("PK_SentEmailNotifications", pgEx.ConstraintName);
        await using PatientBookingDbContext verify = fixture.CreateRawDbContext();
        Assert.Equal(1, await verify.SentEmailNotifications.CountAsync(n => n.Id == id, ct));
    }

    // First-time booking partial unique index

    [Fact]
    public async Task SaveChangesAsync_SecondFirstTimeBookingAtClinic_ThrowsUniqueViolation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(10);
        await using PatientBookingDbContext db1 = fixture.CreateRawDbContext();
        db1.Bookings.Add(NewBooking(clinicId, patientId, isFirstTime: true, start));
        await db1.SaveChangesAsync(ct);
        await using PatientBookingDbContext db2 = fixture.CreateRawDbContext();
        db2.Bookings.Add(NewBooking(clinicId, patientId, isFirstTime: true, start.AddHours(2)));

        DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync(ct));

        PostgresException pgEx = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
        Assert.Equal("IX_Bookings_PatientId_ClinicId", pgEx.ConstraintName);
    }

    [Fact]
    public async Task SaveChangesAsync_ReturningPatientBookingAfterFirstTime_Succeeds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(10);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        db.Bookings.Add(NewBooking(clinicId, patientId, isFirstTime: true, start));
        db.Bookings.Add(NewBooking(clinicId, patientId, isFirstTime: false, start.AddHours(2)));

        int written = await db.SaveChangesAsync(ct);

        Assert.True(written > 0);
    }

    [Fact]
    public async Task SaveChangesAsync_FirstTimeBookingAfterCancellingFirst_Succeeds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(10);
        Booking original = NewBooking(clinicId, patientId, isFirstTime: true, start);
        await using (PatientBookingDbContext seed = fixture.CreateRawDbContext())
        {
            seed.Bookings.Add(original);
            await seed.SaveChangesAsync(ct);
        }

        await using (PatientBookingDbContext cancel = fixture.CreateRawDbContext())
        {
            Booking tracked = await cancel.Bookings.Include(b => b.LineItems).SingleAsync(b => b.Id == original.Id, ct);
            Outcome cancelled = tracked.Cancel(DateTimeOffset.UtcNow);
            Assert.True(cancelled is Success);
            await cancel.SaveChangesAsync(ct);
        }

        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Booking rebooked = NewBooking(clinicId, patientId, isFirstTime: true, start.AddHours(2));
        db.Bookings.Add(rebooked);

        int written = await db.SaveChangesAsync(ct);

        Assert.True(written > 0);
        Assert.NotEqual(original.Id, rebooked.Id);
    }

    // Routing and exception mapping

    [Fact]
    public async Task Get_PostOnlyRoute_Returns405ProblemDetailsWithAllowHeader()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/Auth/login", UriKind.Relative), ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.MethodNotAllowed, ct);
        Assert.Equal(["POST"], response.Content.Headers.Allow);
    }

    public static TheoryData<string> ConcurrencyFailureKinds =>
        ["concurrency", "serialization", "deadlock", "wrapped-serialization"];

    [Theory]
    [MemberData(nameof(ConcurrencyFailureKinds))]
    public async Task Request_DatabaseConcurrencyFailure_Returns409ProblemDetailsWithStableCode(string kind)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = CreateFactoryThrowing(
            () => CreateConcurrencyFailure(kind)
        );
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/Clinic", UriKind.Relative), ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Conflict,
            "database.concurrency-conflict",
            ct
        );
    }

    [Fact]
    public async Task Request_UnrelatedDatabaseFailure_Returns500WithoutConflictCode()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = CreateFactoryThrowing(
            () => new PostgresException("boom", "ERROR", "ERROR", PostgresErrorCodes.UndefinedTable)
        );
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/Clinic", UriKind.Relative), ct);

        System.Text.Json.JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
            response,
            HttpStatusCode.InternalServerError,
            ct
        );
        Assert.False(problem.TryGetProperty("code", out _));
    }

    private static Exception CreateConcurrencyFailure(string kind) => kind switch
    {
        "concurrency" => new DbUpdateConcurrencyException("xmin mismatch"),
        "serialization" =>
            new PostgresException("could not serialize", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure),
        "deadlock" => new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected),
        "wrapped-serialization" =>
            new DbUpdateException(
                "save failed",
                new PostgresException("could not serialize", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure)
            ),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    // Makes the first database command of any request throw, so the failure travels the real middleware pipeline.
    private WebApplicationFactory<Program> CreateFactoryThrowing(Func<Exception> exceptionFactory) =>
        fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PatientBookingDbContext>>();
            services.AddDbContext<PatientBookingDbContext>(
                options => options
                    .UseNpgsql(fixture.DataSource)
                    .AddInterceptors(new ThrowingCommandInterceptor(exceptionFactory))
                    .EnableServiceProviderCaching(false)
            );
        }));

    private sealed class ThrowingCommandInterceptor(Func<Exception> exceptionFactory) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken
        ) => throw exceptionFactory();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result
        ) => throw exceptionFactory();
    }

    // timestamptz

    [Fact]
    public async Task SetLockoutEndDateAsync_MaxValue_RoundTripsAsFarFutureLockout()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient patientClient, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Lock",
            "Out",
            ct
        );
        patientClient.Dispose();
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
            IdentityResult result = await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            Assert.True(result.Succeeded);
        }

        await using AsyncServiceScope reloadScope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> reloadManager = reloadScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser reloaded = (await reloadManager.FindByIdAsync(userId))!;
        // The right password still fails with the shared invalid-credentials code, which only a lockout explains.
        using HttpClient anonymous = fixture.CreateClient();
        using HttpResponseMessage login = await anonymous.PostAsJsonAsync(
            "/api/Auth/login",
            new LoginUserDto { Email = email, Password = BookingEndpointTestFixture.PatientPassword },
            ct
        );

        await using NpgsqlCommand rawCommand = fixture.DataSource.CreateCommand(
            """SELECT "LockoutEnd"::text FROM "AspNetUsers" WHERE "Id" = $1"""
        );
        rawCommand.Parameters.AddWithValue(userId);
        Observe($"LockoutEnd column text: {await rawCommand.ExecuteScalarAsync(ct)}");

        Assert.NotNull(reloaded.LockoutEnd);
        Observe(
            $"LockoutEnd stored {DateTimeOffset.MaxValue.Ticks}, reloaded {reloaded.LockoutEnd.Value.Ticks} ({DateTimeOffset.MaxValue.Ticks - reloaded.LockoutEnd.Value.Ticks} ticks lost)."
        );
        Assert.True(reloaded.LockoutEnd.Value > DateTimeOffset.UtcNow.AddYears(1000));
        Assert.True(await reloadManager.IsLockedOutAsync(reloaded));
        await ProblemDetailsAssertions.AssertProblemAsync(
            login,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            ct
        );
    }
}
