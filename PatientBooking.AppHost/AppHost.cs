using Aspire.Hosting.Dotnet;

var builder = DistributedApplication.CreateBuilder(args);

const string ApiProjectPath = "../PatientBooking.Api/PatientBooking.Api.csproj";

// Local orchestration only: Dokploy deploys the hand-written root docker-compose.yml (ADR 008).
// A generated default persists in user-secrets, so a data volume keeps matching its password across restarts.
IResourceBuilder<ParameterResource> SecretParameter(string name) =>
    builder.AddParameter(
        name,
        new GenerateParameterDefault { MinLength = 24, MinLower = 1, MinUpper = 1, MinNumeric = 1, Special = false, },
        secret: true,
        persist: true
    );

var postgresUser = builder.AddParameter("postgres-user", "patientbooking");
var postgresPassword = SecretParameter("postgres-password");
var postgres = builder
    .AddPostgres("postgres", postgresUser, postgresPassword)
    // Before WithDataVolume, which picks the mount path (/var/lib/postgresql for 18+) from this tag.
    .WithImageTag("18.7-alpine")
    .WithDataVolume("postgres-data");
var database = postgres.AddDatabase("PatientBookingDb");

var rabbitUser = builder.AddParameter("rabbitmq-user", "patientbooking");
var rabbitPassword = SecretParameter("rabbitmq-password");
var rabbitmq = builder
    .AddRabbitMQ("rabbitmq", rabbitUser, rabbitPassword)
    .WithManagementPlugin()
    // After the plugin helper, which would otherwise swap in its own management tag.
    .WithImageTag("4.3.4-management-alpine")
    .WithDataVolume("rabbitmq-data");

// Valkey L2 for HybridCache: bounded memory, evicts least-recently-used keys instead of failing writes.
var valkeyPassword = SecretParameter("valkey-password");
var cache = builder
    .AddValkey("cache", password: valkeyPassword)
    .WithImageTag("9.2.2-alpine")
    .WithArgs("--maxmemory", "128mb", "--maxmemory-policy", "allkeys-lru", "--save", "", "--appendonly", "no");

// Booking event stream. No data volume, so events last at most as long as the container.
var kafka = builder.AddKafka("kafka").WithKafkaUI();

// Local unauthenticated sink: empty credentials override user-secrets to skip AUTH; its tag floats on purpose.
var smtp4dev = builder
    .AddContainer("smtp4dev", "rnwood/smtp4dev")
    .WithHttpEndpoint(targetPort: 80, name: "web")
    .WithEndpoint(targetPort: 25, name: "smtp");

// Shared by api and migrator; JWT, lookup, Google, and AdminSeed values stay in the Api's user-secrets.
IResourceBuilder<DotnetProjectResource> WithDatabase(IResourceBuilder<DotnetProjectResource> project) =>
    project
        .WithReference(database, "PatientBookingDbConnectionString")
        .WaitFor(database)
        .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development");

var api = WithDatabase(builder.AddDotnetProject("api", ApiProjectPath));

// Migrations stay manual: this resource starts only when asked, never on `aspire start`.
WithDatabase(builder.AddDotnetProject("migrator", ApiProjectPath, options =>
{
    options.ExcludeLaunchProfile = true;
    options.ExcludeKestrelEndpoints = true;
})).WithArgs("--migrate").WithExplicitStart();

// No WaitFor(rabbitmq): bookings must still save while the broker is down, because the outbox retries.
// No WaitFor(cache) either: the cache fails open to L1, and the migrator never references it.
// No WaitFor(kafka) for the same reason as rabbitmq: events wait in the outbox.
api
    .WithReference(cache)
    .WithReference(kafka)
    // Local default only (ADR 015): no age limit, at most 1 GiB per partition.
    .WithEnvironment("Kafka__RetentionMs", "-1")
    .WithEnvironment("Kafka__RetentionBytes", "1073741824")
    .WithEnvironment("RabbitMq__HostName", rabbitmq.GetEndpoint("tcp").Property(EndpointProperty.Host))
    .WithEnvironment("RabbitMq__Port", rabbitmq.GetEndpoint("tcp").Property(EndpointProperty.Port))
    .WithEnvironment("RabbitMq__UserName", rabbitUser)
    .WithEnvironment("RabbitMq__Password", rabbitPassword)
    .WithEnvironment("RabbitMq__VirtualHost", "/")
    .WithEnvironment("EmailSettings__SmtpHost", smtp4dev.GetEndpoint("smtp").Property(EndpointProperty.Host))
    .WithEnvironment("EmailSettings__SmtpPort", smtp4dev.GetEndpoint("smtp").Property(EndpointProperty.Port))
    .WithEnvironment("EmailSettings__Username", string.Empty)
    .WithEnvironment("EmailSettings__Password", string.Empty)
    // The fresh Aspire database has no admin; empty values skip the seed even when the Api's user-secrets are partial.
    .WithEnvironment("AdminSeed__Email", string.Empty)
    .WithEnvironment("AdminSeed__Password", string.Empty);

await builder.Build().RunAsync();
