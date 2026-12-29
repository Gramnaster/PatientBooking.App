using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Findings F7 and F9: revoking every session must not be outrun by a refresh or a login already in flight.
[Collection(ConformanceCollection.Name)]
public sealed class RefreshRevocationRaceTests(ConformanceFixture fixture)
{
    private const string LoginPath = "/api/Auth/login";
    private const string RefreshPath = "/api/Auth/refresh";
    private const string DisableTwoFactorPath = "/api/Auth/2fa/disable";
    private const string LogoutPath = "/api/Auth/logout";
    private const string EmployeesPath = "/api/Employees";

    [Fact]
    public Task Refresh_RacingTwoFactorDisable_LeavesNoLiveRefreshToken() =>
        AssertNothingSurvivesAsync(
            session => Task.FromResult(session.RefreshToken),
            session => fixture.SendAsync(
                HttpMethod.Post,
                DisableTwoFactorPath,
                session.AccessToken,
                new { currentPassword = session.Password }
            ),
            HttpStatusCode.NoContent
        );

    // The same revocation as reached by someone replaying a token that was already rotated away.
    [Fact]
    public Task Refresh_RacingReuseOfARotatedToken_LeavesNoLiveRefreshToken() =>
        AssertNothingSurvivesAsync(
            async session => (await RefreshAsync(session.RefreshToken))
                .Expect(HttpStatusCode.OK)
                .Property("refreshToken")
                .GetString()!,
            session => RefreshAsync(session.RefreshToken),
            // The API answers 403 auth.invalid-refresh-token to a dead token.
            HttpStatusCode.Forbidden
        );

    // The loser of a rotation race fails its save and must still commit the revocation it then makes.
    [Fact]
    public Task Refresh_RacingASecondRefreshOfTheSameToken_LeavesNoLiveRefreshToken() =>
        AssertNothingSurvivesAsync(
            session => Task.FromResult(session.RefreshToken),
            session => RefreshAsync(session.RefreshToken),
            HttpStatusCode.Forbidden
        );

    [Fact]
    public Task Logout_RacingARotationOfTheSameToken_LeavesNoLiveRefreshToken() =>
        AssertNothingSurvivesAsync(
            session => Task.FromResult(session.RefreshToken),
            session => fixture.SendAsync(
                HttpMethod.Post,
                LogoutPath,
                session.AccessToken,
                new { refreshToken = session.RefreshToken }
            ),
            HttpStatusCode.NoContent
        );

    [Fact]
    public Task RevokeSession_RacingItsRotation_EndsThatSessionAndNoOther() =>
        AssertNothingSurvivesAsync(
            session => Task.FromResult(session.RefreshToken),
            session => fixture.SendAsync(
                HttpMethod.Delete,
                string.Create(CultureInfo.InvariantCulture, $"/api/Auth/sessions/{session.Id}"),
                session.AccessToken
            ),
            HttpStatusCode.NoContent,
            keepsAnotherSession: true
        );

    // The refresh reads the employee before the deletion commits, then has to wait for it.
    [Fact]
    public async Task Refresh_WhileTheEmployeeDeletionIsCommitting_IsRefusedAsAnInvalidToken()
    {
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        int employeeId = (await fixture.SendAsync(
            HttpMethod.Post,
            EmployeesPath,
            fixture.Actors.AdminToken,
            new { email, password, firstName = "Racing", lastName = "Employee", clinicId = fixture.Actors.ClinicId }
        )).Expect(HttpStatusCode.OK).Id;
        string userId = (await fixture.Database.ScalarAsync<string>(
            """SELECT "UserId" FROM "Employees" WHERE "Id" = $1""",
            employeeId
        ))!;
        string refreshToken = (await LogInAsync(email, password))
            .Expect(HttpStatusCode.OK)
            .Property("refreshToken")
            .GetString()!;
        await using RaceGate gate = await RaceGate.AtCommitAsync(
            fixture,
            "UPDATE",
            "AspNetUsers",
            string.Create(CultureInfo.InvariantCulture, $"NEW.\"Id\" = '{Guid.Parse(userId):D}'")
        );

        await gate.CloseAsync();
        Task<Reply> deletion = fixture.SendAsync(
            HttpMethod.Delete,
            string.Create(CultureInfo.InvariantCulture, $"{EmployeesPath}/{employeeId}"),
            fixture.Actors.AdminToken
        );
        int deletionPid = Assert.Single(await gate.WaitUntilHeldAsync(1, [deletion]));
        Task<Reply> refresh = RefreshAsync(refreshToken);
        string observed = await WaitUntilDoneOrBlockedAsync(gate, deletionPid, refresh);
        TestContext.Current.TestOutputHelper?.WriteLine($"The refresh {observed}.");
        await gate.OpenAsync();
        (await deletion).Expect(HttpStatusCode.NoContent);

        Reply refused = (await refresh).Expect(HttpStatusCode.Forbidden);
        Assert.Equal("auth.invalid-refresh-token", refused.Property("code").GetString());
        Assert.Equal(0, await CountLiveTokensAsync(userId));
    }

    // The login reads the user before the change commits, so its password check passes on the old state.
    [Fact]
    public async Task Login_WhileATwoFactorChangeIsCommitting_LeavesNoLiveSession()
    {
        SignedInPatient patient = await fixture.SignInNewPatientAsync(TestContext.Current.CancellationToken);
        await using RaceGate gate = await RaceGate.AtCommitAsync(
            fixture,
            "UPDATE",
            "AspNetUsers",
            string.Create(CultureInfo.InvariantCulture, $"NEW.\"Id\" = '{Guid.Parse(patient.UserId):D}'")
        );

        await gate.CloseAsync();
        Task<Reply> change = fixture.SendAsync(
            HttpMethod.Post,
            DisableTwoFactorPath,
            patient.Token,
            new { currentPassword = patient.Password }
        );
        int changePid = Assert.Single(await gate.WaitUntilHeldAsync(1, [change]));
        Task<Reply> login = LogInAsync(patient.Email, patient.Password);
        string observed = await WaitUntilDoneOrBlockedAsync(gate, changePid, login);
        TestContext.Current.TestOutputHelper?.WriteLine($"The login {observed}.");
        await gate.OpenAsync();
        (await change).Expect(HttpStatusCode.NoContent);

        Reply refused = (await login).Expect(HttpStatusCode.Unauthorized);
        Assert.Equal("auth.invalid-credentials", refused.Property("code").GetString());
        Assert.Equal(0, await CountLiveTokensAsync(patient.UserId));
    }

    private Task<Reply> LogInAsync(string email, string password) =>
        fixture.SendAsync(HttpMethod.Post, LoginPath, token: null, new { email, password });

    private Task<Reply> RefreshAsync(string refreshToken) =>
        fixture.SendAsync(HttpMethod.Post, RefreshPath, token: null, new { refreshToken });

    private Task<long> CountLiveTokensAsync(string userId) =>
        fixture.Database.CountAsync(
            """
            SELECT count(*) FROM "RefreshTokens"
            WHERE "UserId" = $1 AND "RevokedAtUtc" IS NULL AND "ExpiresAtUtc" > now()
            """,
            userId
        );

    // The rotation is held at its commit, with both of its writes made, until the revocation finished or is waiting.
    private async Task AssertNothingSurvivesAsync(
        Func<Session, Task<string>> tokenToRotate,
        Func<Session, Task<Reply>> revoke,
        HttpStatusCode revoked,
        bool keepsAnotherSession = false
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignedInPatient patient = await fixture.SignInNewPatientAsync(ct);
        await using RaceGate gate = await RaceGate.AtCommitAsync(
            fixture,
            "INSERT",
            "RefreshTokens",
            string.Create(CultureInfo.InvariantCulture, $"NEW.\"UserId\" = '{Guid.Parse(patient.UserId):D}'")
        );
        long expected = keepsAnotherSession ? 1 : 0;
        int survivals = 0;
        string firstSurvival = string.Empty;

        for (int i = 0; i < RaceRequests.Repeats; i++)
        {
            // Only this repeat's sessions count, so the earlier ones and any survivor end here.
            await fixture.Database.ExecuteAsync(
                """UPDATE "RefreshTokens" SET "RevokedAtUtc" = now() WHERE "UserId" = $1 AND "RevokedAtUtc" IS NULL""",
                patient.UserId
            );
            Reply login = (await LogInAsync(patient.Email, patient.Password)).Expect(HttpStatusCode.OK);
            string issued = login.Property("refreshToken").GetString()!;
            Session session = new(
                await fixture.Database.ScalarAsync<int>(
                    """SELECT "Id" FROM "RefreshTokens" WHERE "TokenHash" = $1""",
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(issued)))
                ),
                patient.Password,
                login.Property("token").GetString()!,
                issued
            );
            string? bystander = keepsAnotherSession
                ? (await LogInAsync(patient.Email, patient.Password))
                    .Expect(HttpStatusCode.OK)
                    .Property("refreshToken")
                    .GetString()
                : null;
            string current = await tokenToRotate(session);

            await gate.CloseAsync();
            Task<Reply> rotation = RefreshAsync(current);
            int rotationPid = Assert.Single(await gate.WaitUntilHeldAsync(1, [rotation]));
            Task<Reply> revocation = revoke(session);
            string observed = await WaitUntilDoneOrBlockedAsync(gate, rotationPid, revocation);
            await gate.OpenAsync();
            Reply rotated = (await rotation).Expect(HttpStatusCode.OK);
            (await revocation).Expect(revoked);

            long active = await CountLiveTokensAsync(patient.UserId);
            // First, because presenting the dead replacement counts as reuse and ends every session.
            if (bystander is not null)
            {
                (await RefreshAsync(bystander)).Expect(HttpStatusCode.OK);
            }

            Reply reuse = await RefreshAsync(rotated.Property("refreshToken").GetString()!);
            if (active > expected || reuse.Status == HttpStatusCode.OK)
            {
                survivals++;
                if (firstSurvival.Length == 0)
                {
                    firstSurvival = $"Repeat {i}: the rotation was held at COMMIT; the revocation {observed}. " +
                        $"{active} active rows remained, and the replacement token then refreshed with " +
                        $"{(int)reuse.Status}.";
                }
            }
            else
            {
                Assert.Equal(expected, active);
                Assert.Equal(
                    "auth.invalid-refresh-token",
                    reuse.Expect(HttpStatusCode.Forbidden).Property("code").GetString()
                );
                if (i == 0)
                {
                    TestContext.Current.TestOutputHelper?.WriteLine($"The revocation {observed}.");
                }
            }
        }

        Assert.True(
            survivals == 0,
            $"A refresh token outlived the revocation in {survivals} of {RaceRequests.Repeats} repeats. {firstSurvival}"
        );
    }

    // Says what the racer did while the held transaction could not commit: finished, or which statement is waiting.
    private async Task<string> WaitUntilDoneOrBlockedAsync(RaceGate gate, int heldPid, Task<Reply> racer)
    {
        string observed = string.Empty;
        await Eventually.TrueAsync(
            async () =>
            {
                if (racer.IsCompleted)
                {
                    observed = "finished while the held transaction was uncommitted";
                    return true;
                }

                if (await gate.BlockedByAsync(heldPid) is not [var pid, ..])
                {
                    return false;
                }

                string? query = await fixture.Database.ScalarAsync<string>(
                    "SELECT query FROM pg_stat_activity WHERE pid = $1",
                    pid
                );
                observed = $"waited on the held transaction's row lock in: {query}";
                return true;
            },
            "the racer finished or is blocked by the held transaction"
        );
        return observed;
    }

    private sealed record Session(int Id, string Password, string AccessToken, string RefreshToken);
}
