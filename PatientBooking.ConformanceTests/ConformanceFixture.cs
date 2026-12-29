using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Real dependencies in containers and the built API in Production mode, with every actor created over HTTP.
[SuppressMessage("Usage", "CA2213", Justification = "DisposeAsync releases every field through its list of steps.")]
public sealed class ConformanceFixture : IAsyncLifetime
{
    private const string RabbitMqUser = "conformance";
    private const int SmtpPort = 25;
    private const int SmtpWebPort = 80;

    // Far above any id the shared database reaches, because both publish to one Kafka topic keyed by clinic id.
    private const int IsolatedFirstClinicId = 1_000_000;

    private static readonly TimeSpan ContainerTimeout = TimeSpan.FromMinutes(3);

    private readonly string rabbitMqPassword;
    private readonly DeadEndProxy internet;
    private readonly PostgreSqlContainer postgres;
    private readonly RedisContainer valkey;
    private readonly RabbitMqContainer rabbitMq;
    private readonly KafkaContainer kafka;
    private readonly IContainer smtp;
    private readonly bool ownsContainers;

    private DirectoryInfo? workingDirectory;
    private ApiProcess? api;
    private Dictionary<string, string>? settings;
    private NpgsqlDataSource? database;
    private NpgsqlDataSource? lockHolders;
    private HttpClient? shared;
    private int clientCounter;

    public ConformanceFixture()
    {
        ownsContainers = true;
        rabbitMqPassword = NewPassword();
        internet = new DeadEndProxy();
        postgres = new PostgreSqlBuilder("postgres:18.7-alpine")
            .WithDatabase("PatientBookingDb")
            .WithPassword(NewPassword())
            .Build();
        valkey = new RedisBuilder("valkey/valkey:9.2.2-alpine").Build();
        rabbitMq = new RabbitMqBuilder("rabbitmq:4.3.4-management-alpine")
            .WithUsername(RabbitMqUser)
            .WithPassword(rabbitMqPassword)
            .Build();
        kafka = new KafkaBuilder("apache/kafka:4.4.0").Build();
        smtp = new ContainerBuilder("rnwood/smtp4dev")
            .WithPortBinding(SmtpPort, true)
            .WithPortBinding(SmtpWebPort, true)
            .WithWaitStrategy(
                Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(SmtpWebPort).ForPath("/api/messages"))
            )
            .Build();
    }

    // Borrows the containers, which the owner starts and disposes.
    private ConformanceFixture(ConformanceFixture owner)
    {
        rabbitMqPassword = owner.rabbitMqPassword;
        internet = owner.internet;
        postgres = owner.postgres;
        valkey = owner.valkey;
        rabbitMq = owner.rabbitMq;
        kafka = owner.kafka;
        smtp = owner.smtp;
    }

    public ConformanceActors Actors { get; private set; } = null!;

    public Uri BaseAddress => api!.BaseAddress;

    // For the assertions and triggers that have to reach PostgreSQL directly.
    internal NpgsqlDataSource Database => database!;

    // Unpooled, so disposing a connection really ends its session and frees its advisory locks.
    internal NpgsqlDataSource LockHolders => lockHolders!;

    internal string KafkaBootstrapServers => settings!["ConnectionStrings__kafka"];

    public async ValueTask InitializeAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        try
        {
            await StartContainersAsync(ct);
            workingDirectory = Directory.CreateTempSubdirectory("pb-conformance-");
            settings = CreateSettings(workingDirectory.FullName);
            await ApiProcess.MigrateAsync(settings, workingDirectory.FullName, ct);
            api = await ApiProcess.StartAsync(settings, workingDirectory.FullName, ct);
            await ConnectAsync(ct);
        }
        catch
        {
            // xUnit does not have to dispose a fixture whose initialization failed.
            await DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        shared?.Dispose();
        List<Func<Task>> steps =
        [
            () => api?.DisposeAsync().AsTask() ?? Task.CompletedTask,
            () => lockHolders?.DisposeAsync().AsTask() ?? Task.CompletedTask,
            () => database?.DisposeAsync().AsTask() ?? Task.CompletedTask,
        ];
        if (ownsContainers)
        {
            steps.Add(() => internet.DisposeAsync().AsTask());
            steps.Add(() => postgres.DisposeAsync().AsTask());
            steps.Add(() => valkey.DisposeAsync().AsTask());
            steps.Add(() => rabbitMq.DisposeAsync().AsTask());
            steps.Add(() => kafka.DisposeAsync().AsTask());
            steps.Add(() => smtp.DisposeAsync().AsTask());
            steps.Add(DeleteWorkingDirectoryAsync);
        }

        List<Exception> failures = [];
        foreach (Func<Task> step in steps)
        {
            try
            {
                await step();
            }
#pragma warning disable CA1031 // Every resource must be released, so failures are collected and rethrown together.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                failures.Add(ex);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The fixture did not release every resource.", failures);
        }
    }

    // 198.18.0.0/15 is reserved for benchmarking, so it can never be a real caller.
    internal string NextClientAddress()
    {
        int id = Interlocked.Increment(ref clientCounter);
        return string.Create(CultureInfo.InvariantCulture, $"198.18.{(id >> 8) & 0xFF}.{id & 0xFF}");
    }

    // One pooled client for request bursts. Every request still gets its own forwarded address.
    internal async Task<Reply> SendAsync(
        HttpMethod method,
        string path,
        string? token,
        object? body = null,
        string? idempotencyKey = null
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Forwarded-For", NextClientAddress());
        request.Headers.Add("X-Forwarded-Proto", "https");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using HttpResponseMessage response = await shared!.SendAsync(request, ct);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    // A clinic of its own keeps one test's slots and events apart from every other test's.
    internal async Task<int> CreateClinicAsync(CancellationToken ct)
    {
        using HttpClient admin = CreateClient(Actors.AdminToken);
        return await CreateClinicAsync(admin, ct);
    }

    // A second API on the same containers and keys, for settings the shared one cannot have. The caller disposes it.
    internal Task<ApiProcess> StartApiAsync(IReadOnlyDictionary<string, string> overrides, CancellationToken ct)
    {
        // Its own directory, so the two processes never open the same log file.
        DirectoryInfo directory = workingDirectory!.CreateSubdirectory(Path.GetRandomFileName());
        return ApiProcess.StartAsync(Merge(overrides), directory.FullName, ct);
    }

    // Its own database and vhost, so no consumer of this fixture's API ever sees its work. The caller disposes it.
    internal async Task<ConformanceFixture> StartIsolatedAsync(
        IReadOnlyDictionary<string, string> overrides,
        CancellationToken ct
    )
    {
        string name = $"isolated_{Guid.NewGuid():N}";
        await Database.ExecuteAsync($"CREATE DATABASE {name}");
        await RunRabbitMqCtlAsync(["add_vhost", name], ct);
        await RunRabbitMqCtlAsync(["set_permissions", "-p", name, RabbitMqUser, ".*", ".*", ".*"], ct);
        NpgsqlConnectionStringBuilder connection = new(postgres.GetConnectionString()) { Database = name };
        Dictionary<string, string> own = new(overrides, StringComparer.Ordinal)
        {
            ["ConnectionStrings__PatientBookingDbConnectionString"] = connection.ConnectionString,
            ["RabbitMq__VirtualHost"] = name,
            // A separate key space, so neither API reads the other's cached clinics.
            ["ConnectionStrings__cache"] = $"{valkey.GetConnectionString()},defaultDatabase=1",
        };

        ConformanceFixture isolated = new(this) { settings = Merge(own) };
        try
        {
            await ApiProcess.MigrateAsync(isolated.settings, workingDirectory!.FullName, ct);
            isolated.api = await StartApiAsync(own, ct);
            await isolated.ConnectAsync(ct);
            return isolated;
        }
        catch
        {
            await isolated.DisposeAsync();
            throw;
        }
    }

    // No forwarded headers, so a test can choose them for each request.
    internal static HttpClient CreateBareClient(Uri baseAddress)
    {
#pragma warning disable CA2000 // The returned client owns the handler and disposes it.
        SocketsHttpHandler handler = new() { AllowAutoRedirect = false, UseProxy = false };
        return new HttpClient(handler, disposeHandler: true) { BaseAddress = baseAddress };
#pragma warning restore CA2000
    }

    // Each client has its own forwarded address, so one test never spends another's rate-limit window.
    public HttpClient CreateClient(string? token = null)
    {
        HttpClient client = CreateBareClient(BaseAddress);

        client.DefaultRequestHeaders.Add("X-Forwarded-For", NextClientAddress());
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    // Long enough for the 15-character policy, and generated so no secret lives in the repository.
    private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static string NewEmail() => $"{Guid.NewGuid():N}@patientbooking.test";

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object body, CancellationToken ct)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, ct);
        string content = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"POST {path} returned {new Reply(response.StatusCode, content)}");
        }

        using JsonDocument document = JsonDocument.Parse(content);
        return document.RootElement.Clone();
    }

    // Opens the direct database access and creates the actors, once the API is up.
    private async Task ConnectAsync(CancellationToken ct)
    {
        string connectionString = settings!["ConnectionStrings__PatientBookingDbConnectionString"];
        database = NpgsqlDataSource.Create(connectionString);
        lockHolders = NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString
        );
        shared = CreateBareClient(api!.BaseAddress);
        if (!ownsContainers)
        {
            await database.ExecuteAsync(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"""ALTER TABLE "Clinics" ALTER COLUMN "Id" RESTART WITH {IsolatedFirstClinicId}"""
                )
            );
        }

        Actors = await CreateActorsAsync(settings["AdminSeed__Email"], settings["AdminSeed__Password"], ct);
    }

    private Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> overrides)
    {
        Dictionary<string, string> merged = new(settings!, StringComparer.Ordinal);
        foreach ((string name, string value) in overrides)
        {
            merged[name] = value;
        }

        return merged;
    }

    private async Task RunRabbitMqCtlAsync(string[] arguments, CancellationToken ct)
    {
        ExecResult result = await rabbitMq.ExecAsync(["rabbitmqctl", .. arguments], ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"rabbitmqctl {arguments[0]} failed: {result.Stderr}");
        }
    }

    private Task DeleteWorkingDirectoryAsync()
    {
        if (workingDirectory is { } directory && Directory.Exists(directory.FullName))
        {
            directory.Delete(recursive: true);
        }

        return Task.CompletedTask;
    }

    private async Task StartContainersAsync(CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ContainerTimeout);
        await Task.WhenAll(
            postgres.StartAsync(timeout.Token),
            valkey.StartAsync(timeout.Token),
            rabbitMq.StartAsync(timeout.Token),
            kafka.StartAsync(timeout.Token),
            smtp.StartAsync(timeout.Token)
        );
    }

    // The same settings the api service gets in docker-compose.yml, pointed at the containers.
    private Dictionary<string, string> CreateSettings(string directory) =>
        new(StringComparer.Ordinal)
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["ConnectionStrings__PatientBookingDbConnectionString"] = postgres.GetConnectionString(),
            ["JwtSettings__Key"] = NewKey(),
            ["LookupProtection__Key"] = NewKey(),
            ["DataProtection__KeyPath"] = Path.Combine(directory, "keys"),
            ["App__PublicBaseUrl"] = "https://public.test",
            ["EmailSettings__SmtpHost"] = smtp.Hostname,
            ["EmailSettings__SmtpPort"] = smtp.GetMappedPublicPort(SmtpPort).ToString(CultureInfo.InvariantCulture),
            ["EmailSettings__Username"] = string.Empty,
            ["EmailSettings__Password"] = string.Empty,
            ["Authentication__Google__ClientId"] = "conformance.apps.googleusercontent.com",
            ["RabbitMq__HostName"] = rabbitMq.Hostname,
            ["RabbitMq__Port"] = rabbitMq
                .GetMappedPublicPort(RabbitMqBuilder.RabbitMqPort)
                .ToString(CultureInfo.InvariantCulture),
            ["RabbitMq__UserName"] = RabbitMqUser,
            ["RabbitMq__Password"] = rabbitMqPassword,
            ["RabbitMq__VirtualHost"] = "/",
            ["ConnectionStrings__cache"] = valkey.GetConnectionString(),
            ["ConnectionStrings__kafka"] = string.Create(
                CultureInfo.InvariantCulture,
                $"{kafka.Hostname}:{kafka.GetMappedPublicPort(KafkaBuilder.KafkaPort)}"
            ),
            ["Kafka__RetentionMs"] = "-1",
            ["Kafka__RetentionBytes"] = "1073741824",
            ["ForwardedHeaders__TrustedProxies__0"] = "127.0.0.1",
            ["AdminSeed__Email"] = NewEmail(),
            ["AdminSeed__Password"] = NewPassword(),
            ["AdminSeed__FirstName"] = "Conformance",
            ["AdminSeed__LastName"] = "Admin",
            // The breached-password lookup fails open without reaching the internet.
            ["HTTPS_PROXY"] = internet.Address,
        };

    private async Task<ConformanceActors> CreateActorsAsync(string adminEmail, string adminPassword, CancellationToken ct)
    {
        string adminToken = await SignInAsync(adminEmail, adminPassword, ct);
        using HttpClient admin = CreateClient(adminToken);
        int clinicId = await CreateClinicAsync(admin, ct);
        int otherClinicId = await CreateClinicAsync(admin, ct);

        SignedInPatient patient = await SignInNewPatientAsync(ct);
        SignedInPatient otherPatient = await SignInNewPatientAsync(ct);

        string email = NewEmail();
        string password = NewPassword();
        await PostAsync(
            admin,
            "/api/Employees",
            new { email, password, firstName = "Conformance", lastName = "Employee", clinicId },
            ct
        );

        return new ConformanceActors(
            adminToken,
            patient.Token,
            otherPatient.Token,
            await SignInAsync(email, password, ct),
            clinicId,
            otherClinicId
        );
    }

    private static async Task<int> CreateClinicAsync(HttpClient admin, CancellationToken ct)
    {
        JsonElement clinic = await PostAsync(
            admin,
            "/api/Clinic",
            new { name = $"Clinic {Guid.NewGuid():N}", address = "1 Conformance Way" },
            ct
        );
        return clinic.GetProperty("id").GetInt32();
    }

    // Registered over HTTP, for the actors and for a test that needs a session of its own.
    internal async Task<SignedInPatient> SignInNewPatientAsync(CancellationToken ct)
    {
        string email = NewEmail();
        string password = NewPassword();
        using HttpClient client = CreateClient();
        JsonElement registered = await PostAsync(
            client,
            "/api/Auth/register",
            new { email, password, firstName = "Conformance", lastName = "Patient" },
            ct
        );
        string userId = registered.GetProperty("id").GetString()!;
        await ConfirmEmailAsync(userId);
        JsonElement login = await LogInAsync(email, password, ct);
        return new SignedInPatient(
            email,
            password,
            userId,
            login.GetProperty("token").GetString()!,
            login.GetProperty("refreshToken").GetString()!
        );
    }

    // The confirmation link is only in an email, and reading it back is not what this suite tests.
    private async Task ConfirmEmailAsync(string userId)
    {
        int updated = await Database.ExecuteAsync(
            """UPDATE "AspNetUsers" SET "EmailConfirmed" = TRUE WHERE "Id" = $1""",
            userId
        );
        if (updated != 1)
        {
            throw new InvalidOperationException($"Email confirmation updated {updated} rows instead of 1.");
        }
    }

    private async Task<string> SignInAsync(string email, string password, CancellationToken ct) =>
        (await LogInAsync(email, password, ct)).GetProperty("token").GetString()!;

    private async Task<JsonElement> LogInAsync(string email, string password, CancellationToken ct)
    {
        using HttpClient client = CreateClient();
        return await PostAsync(client, "/api/Auth/login", new { email, password }, ct);
    }
}
