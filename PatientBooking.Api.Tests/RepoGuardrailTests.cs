using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Application.Features.Auth.DeleteUser;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Endpoints;
using Xunit;
using ClrAssembly = System.Reflection.Assembly;

namespace PatientBooking.Api.Tests;

// Prose rules enforced in code; needs no Docker and never starts the host.
public sealed class RepoGuardrailTests
{
    private const string ApplicationFeatures = "PatientBooking.Api.Application.Features";
    private const string ApiFeatures = "PatientBooking.Api.Features";

    private static readonly string[] ProductionSourceProjects =
    [
        "PatientBooking.Api",
        "PatientBooking.Api.Application",
        "PatientBooking.Api.Common",
        "PatientBooking.Api.Domain",
        "PatientBooking.Api.Infrastructure",
        "PatientBooking.ServiceDefaults",
    ];

    [Fact]
    public async Task MapApi_EveryEndpoint_MeetsTheContract()
    {
        WebApplicationBuilder builder = CreateBuilder();
        builder.Services.AddApplication();
        builder.Services.AddApi(isBuildTimeTooling: true);
        await using WebApplication app = builder.Build();
        app.MapApi();

        List<RouteEndpoint> endpoints = RouteEndpoints(app);
        int endpointClasses = typeof(IEndpoint)
            .Assembly
            .GetTypes()
            .Count(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type));

        Assert.True(endpointClasses > 0, "No IEndpoint implementations found.");
        Assert.True(endpoints.Count >= endpointClasses, $"{endpoints.Count} routes for {endpointClasses} IEndpoints.");
        AssertClean(RepoGuardrailRules.EndpointViolations(endpoints));
    }

    [Fact]
    public async Task EndpointViolations_EachBrokenEndpoint_ReportsExactlyThatRule()
    {
        await using WebApplication app = CreateBuilder().Build();
        Map(app, "/api/ok", "Ok").AllowAnonymous().WithSummary("s").WithTags("t");
        Map(app, "/api/unmarked", "Unmarked").WithSummary("s").WithTags("t");
        Map(app, "/api/policy-only", "PolicyOnly")
            .WithMetadata(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .WithSummary("s")
            .WithTags("t");
        app.MapGet("/api/no-name", () => "x").AllowAnonymous().WithSummary("s").WithTags("t");
        Map(app, "/api/no-summary", "NoSummary").AllowAnonymous().WithTags("t");
        Map(app, "/api/no-tags", "NoTags").AllowAnonymous().WithSummary("s");
        Map(app, "/other/route", "Other").AllowAnonymous().WithSummary("s").WithTags("t");
        Map(app, "/api/duplicate", "Ok").AllowAnonymous().WithSummary("s").WithTags("t");

        List<string> violations = RepoGuardrailRules.EndpointViolations(RouteEndpoints(app));

        Assert.Equal(
            [
                "GET /api/unmarked: unmarked, needs IAuthorizeData or IAllowAnonymous.",
                "GET /api/policy-only: unmarked, needs IAuthorizeData or IAllowAnonymous.",
                "GET /api/no-name: missing endpoint name (WithName).",
                "GET /api/no-summary: missing summary (WithSummary).",
                "GET /api/no-tags: missing tags (WithTags).",
                "GET /other/route: route must start with /api/.",
                "GET /api/duplicate: duplicate endpoint name 'Ok'.",
            ],
            violations
        );
    }

    // Records what the lambda overload adds on the pinned SDK; a change here affects the OpenAPI Bearer transformer.
    [Fact]
    public async Task RequireAuthorization_PolicyBuilderLambda_AddsAuthorizeData()
    {
        await using WebApplication app = CreateBuilder().Build();
        app.MapGet("/api/lambda", () => "x").RequireAuthorization(policy => policy.RequireAuthenticatedUser());

        RouteEndpoint endpoint = Assert.Single(RouteEndpoints(app));

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());
    }

    [Fact]
    public void PackagesAndProjects_SolutionFiles_FollowCentralGovernance()
    {
        string root = ArchitectureTests.FindSolutionRoot();
        List<string> projects =
        [
            .. XDocument
                .Load(Path.Combine(root, "PatientBooking.App.slnx"))
                .Descendants("Project")
                .Select(project => ((string?)project.Attribute("Path") ?? string.Empty).Replace('\\', '/')),
        ];
        Assert.NotEmpty(projects);

        List<string> violations = [];
        foreach (string props in (string[])["Directory.Packages.props", "Directory.Build.props"])
        {
            XDocument document = XDocument.Load(Path.Combine(root, props), LoadOptions.SetLineInfo);
            Assert.Contains(document.Descendants(), e => e.Name.LocalName.StartsWith("Package", StringComparison.Ordinal));
            violations.AddRange(RepoGuardrailRules.BannedPackageViolations(props, document));
        }

        foreach (string project in projects)
        {
            XDocument document = XDocument.Load(Path.Combine(root, project), LoadOptions.SetLineInfo);
            violations.AddRange(RepoGuardrailRules.ProjectFileViolations(project, document));
        }

        AssertClean(violations);
    }

    [Theory]
    [InlineData("""<Project><ItemGroup><PackageReference Include="MediatR" /></ItemGroup></Project>""", "'MediatR'")]
    [InlineData("""<Project><ItemGroup><PackageVersion Include="masstransit.RabbitMQ" /></ItemGroup></Project>""", "'masstransit.RabbitMQ'")]
    [InlineData("""<Project><ItemGroup><GlobalPackageReference Update="Swashbuckle.AspNetCore.SwaggerGen" /></ItemGroup></Project>""", "'Swashbuckle.AspNetCore.SwaggerGen'")]
    [InlineData("""<Project Sdk="Aspire.AppHost.Sdk/9.0.0" />""", "'Aspire.AppHost.Sdk'")]
    [InlineData("""<Project><Sdk Name="Aspire.AppHost.Sdk" Version="9.0.0" /></Project>""", "'Aspire.AppHost.Sdk'")]
    [InlineData("""<Project><Import Project="Sdk.props" Sdk="Aspire.AppHost.Sdk" /></Project>""", "'Aspire.AppHost.Sdk'")]
    [InlineData("""<Project><ItemGroup><PackageReference Include="A" Version="1.0.0" /></ItemGroup></Project>""", "sets Version;")]
    [InlineData("""<Project><ItemGroup><PackageReference Include="A" VersionOverride="1.0.0" /></ItemGroup></Project>""", "sets VersionOverride;")]
    [InlineData("""<Project><ItemGroup><PackageReference Include="A"><Version>1.0.0</Version></PackageReference></ItemGroup></Project>""", "sets Version;")]
    [InlineData("""<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""", "<TargetFramework>")]
    [InlineData("""<Project><PropertyGroup><TargetFrameworks>net11.0</TargetFrameworks></PropertyGroup></Project>""", "<TargetFrameworks>")]
    [InlineData("""<Project><PropertyGroup><LangVersion>15.0</LangVersion></PropertyGroup></Project>""", "<LangVersion>")]
    [InlineData("""<Project><PropertyGroup><Nullable>disable</Nullable></PropertyGroup></Project>""", "<Nullable>")]
    [InlineData("""<Project><PropertyGroup><TreatWarningsAsErrors>false</TreatWarningsAsErrors></PropertyGroup></Project>""", "<TreatWarningsAsErrors>")]
    public void ProjectFileViolations_BrokenProject_IsReported(string xml, string expected)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.SetLineInfo);

        string violation = Assert.Single(RepoGuardrailRules.ProjectFileViolations("Sample.csproj", document));

        Assert.StartsWith("Sample.csproj:1:", violation, StringComparison.Ordinal);
        Assert.Contains(expected, violation, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectFileViolations_CleanProject_ReportsNothing()
    {
        XDocument document = XDocument.Parse(
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- <PackageReference Include="Moq" /> -->
              <ItemGroup>
                <PackageReference Include="Moqueta" />
                <Compile Include="obj/$(TargetFramework)/A.cs" />
              </ItemGroup>
            </Project>
            """,
            LoadOptions.SetLineInfo
        );

        Assert.Empty(RepoGuardrailRules.ProjectFileViolations("Sample.csproj", document));
    }

    [Fact]
    public void SourceViolations_ProductionSources_ReportsNothing()
    {
        string root = ArchitectureTests.FindSolutionRoot();
        List<string> violations = [];

        foreach (string project in ProductionSourceProjects)
        {
            List<string> files =
            [
                .. Directory
                    .EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                    .Where(file => !file.Split('/').Any(segment => segment is "Migrations" or "bin" or "obj")),
            ];
            Assert.NotEmpty(files);
            violations.AddRange(
                files.SelectMany(
                    file => RepoGuardrailRules.SourceViolations(file, File.ReadAllText(Path.Combine(root, file)))
                )
            );
        }

        AssertClean(violations);
    }

    [Theory]
    [InlineData("var a = <NOW>;", "TimeProvider")]
    [InlineData("var a = DateTime . UtcNow;", "TimeProvider")]
    [InlineData("var a = DateTimeOffset.Now;", "TimeProvider")]
    [InlineData("var a = System.DateTimeOffset.UtcNow;", "TimeProvider")]
    [InlineData("var a = <HTTP>;", "IHttpClientFactory")]
    [InlineData("HttpClient client = new ();", "IHttpClientFactory")]
    [InlineData("options.EnableRetryOnFailure(3);", "EnableRetryOnFailure")]
    [InlineData("EF.Functions.ILike(c.Name, term);", "ILike")]
    [InlineData("policy.AllowAnyOrigin();", "AllowAnyOrigin")]
    [InlineData("IMemoryCache cache;", "HybridCache")]
    [InlineData("IDistributedCache cache;", "HybridCache")]
    [InlineData("""var a = $"{<UTCNOW>}";""", "TimeProvider")]
    [InlineData("""var a = $"{{ {<UTCNOW>:yyyy} }}";""", "TimeProvider")]
    [InlineData(""""var a = $@"x ""{F($"{<NOW>}")}""";"""", "TimeProvider")]
    [InlineData(""""var a = $$"""{ "at": "{{<UTCNOW>}}" }""";"""", "TimeProvider")]
    public void SourceViolations_ViolatingSnippet_IsReportedWithItsLine(string snippet, string expected)
    {
        List<string> violations = RepoGuardrailRules.SourceViolations(
            "PatientBooking.Api.Application/Sample.cs",
            "// header\n" + ExpandSnippet(snippet)
        );

        string violation = Assert.Single(violations);
        Assert.StartsWith("PatientBooking.Api.Application/Sample.cs:2:", violation, StringComparison.Ordinal);
        Assert.Contains(expected, violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("// <NOW>, new HttpClient( and IMemoryCache")]
    [InlineData("/* EnableRetryOnFailure(\n .ILike( AllowAnyOrigin( */")]
    [InlineData("/// <summary>Works without an IDistributedCache.</summary>")]
    [InlineData("""var a = "<UTCNOW> \" new HttpClient(";""")]
    [InlineData(""""var a = @"c:\ ""<NOW>""";"""")]
    [InlineData(""""var a = """AllowAnyOrigin( "IMemoryCache" """;"""")]
    [InlineData("""""var a = """" x """ <NOW> """";""""")]
    [InlineData(""""var a = $$"""{<NOW>} {{1}}""";"""")]
    [InlineData("""var a = $"{{<NOW>}} {b:<NOW>}";""")]
    [InlineData("""var a = '"'; var b = '\''; var c = "<NOW>";""")]
    [InlineData("#region Bob's clock\nvar c = \"<NOW>\";\n#endregion")]
    [InlineData("#pragma warning disable CA1031 // <NOW> isn't code")]
    public void SourceViolations_TokensInCommentsAndLiterals_ReportsNothing(string snippet)
    {
        Assert.Empty(
            RepoGuardrailRules.SourceViolations("PatientBooking.Api.Application/Sample.cs", ExpandSnippet(snippet))
        );
    }

    [Fact]
    public void SourceViolations_CacheOutsideApplication_ReportsNothing()
    {
        Assert.Empty(
            RepoGuardrailRules.SourceViolations("PatientBooking.Api.Infrastructure/Sample.cs", "IDistributedCache cache;")
        );
    }

    [Theory]
    [InlineData("a /* x\r\ny */ b")]
    [InlineData("var a = @\"x\ny\"; // z\r\n")]
    [InlineData("var a = \"unterminated\nvar b = 1;")]
    [InlineData("/* unterminated\n")]
    public void Mask_AnySource_PreservesLengthAndNewlines(string source)
    {
        string masked = CSharpCodeMasker.Mask(source);

        Assert.Equal(source.Length, masked.Length);
        Assert.Equal(Newlines(source), Newlines(masked));
    }

    [Fact]
    public void Mask_CodeAroundLiterals_IsKept()
    {
        Assert.Equal("a =    ; b =    ;    x  ;", CSharpCodeMasker.Mask("a = \"q\"; b = 'q'; $\"{x}\";"));
    }

    [Fact]
    public void HandlerAndServiceViolations_ApplicationFeatures_ReportsNothing()
    {
        List<Type> application = FeatureTypes(typeof(ApplicationModule).Assembly, ApplicationFeatures);
        Assert.Contains(application, type => type.Name.EndsWith("Handler", StringComparison.Ordinal));

        AssertClean(RepoGuardrailRules.HandlerAndServiceViolations(application));
    }

    [Fact]
    public void UnsealedContractViolations_FeatureNamespaces_ReportsNothing()
    {
        List<Type> application = FeatureTypes(typeof(ApplicationModule).Assembly, ApplicationFeatures);
        List<Type> api = FeatureTypes(typeof(Program).Assembly, ApiFeatures);
        Assert.NotEmpty(application);
        Assert.NotEmpty(api);

        AssertClean(RepoGuardrailRules.UnsealedContractViolations(application.Concat(api)));
    }

    [Theory]
    [InlineData(typeof(UnsealedHandler), "handler must be sealed")]
    [InlineData(typeof(HiddenHandler), "handler must be public")]
    [InlineData(typeof(NoHandleAsyncHandler), "needs a public HandleAsync")]
    [InlineData(typeof(TokenFirstHandler), "CancellationToken last")]
    [InlineData(typeof(SampleService), "*Service types")]
    public void HandlerAndServiceViolations_BrokenType_IsReported(Type type, string expected)
    {
        Assert.Contains(
            RepoGuardrailRules.HandlerAndServiceViolations([type]),
            violation => violation.Contains(expected, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void HandlerAndServiceViolations_DualVerbHandlers_ReportNothing()
    {
        Assert.Empty(
            RepoGuardrailRules.HandlerAndServiceViolations([typeof(DeleteAccountHandler), typeof(DeleteUserHandler)])
        );
    }

    [Theory]
    [InlineData(typeof(DualVerbMissingTokenHandler), "HardDeleteAsync must take CancellationToken last")]
    [InlineData(typeof(DualVerbTokenFirstHandler), "HardDeleteAsync must take CancellationToken last")]
    [InlineData(typeof(NoHandleAsyncHandler), "needs a public *Async method")]
    public void HandlerAndServiceViolations_BrokenDualVerbHandler_IsReported(Type type, string expected)
    {
        List<string> violations = RepoGuardrailRules.HandlerAndServiceViolations(
            [type],
            new HashSet<string>([type.FullName!], StringComparer.Ordinal)
        );

        Assert.Single(violations, violation => violation.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(violations, violation => violation.Contains("SoftDeleteAsync", StringComparison.Ordinal));
    }

    // The same shape outside the carve-out still needs HandleAsync.
    [Fact]
    public void HandlerAndServiceViolations_DualVerbShapeNotCarvedOut_NeedsHandleAsync()
    {
        Assert.Contains(
            RepoGuardrailRules.HandlerAndServiceViolations([typeof(DualVerbMissingTokenHandler)]),
            violation => violation.Contains("needs a public HandleAsync", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void SliceRules_CompliantTypes_ReportNothing()
    {
        Assert.Empty(RepoGuardrailRules.HandlerAndServiceViolations([typeof(LoginHandler)]));
        Assert.Empty(RepoGuardrailRules.UnsealedContractViolations([typeof(LoginUserDto)]));
    }

    [Fact]
    public void UnsealedContractViolations_UnsealedDto_IsReported()
    {
        Assert.Single(RepoGuardrailRules.UnsealedContractViolations([typeof(UnsealedDto)]));
    }

    [Fact]
    public void MirrorViolations_RepoSkillDirectories_AreIdentical()
    {
        string root = ArchitectureTests.FindSolutionRoot();
        string claude = Path.Combine(root, ".claude", "skills");
        string agents = Path.Combine(root, ".agents", "skills");
        Assert.NotEmpty(Directory.EnumerateFiles(claude, "*", SearchOption.AllDirectories));

        AssertClean(RepoGuardrailRules.MirrorViolations(claude, agents));
    }

    [Theory]
    [InlineData("missing", "b.md: missing from")]
    [InlineData("extra", "c.md: missing from")]
    [InlineData("byte", "b.md: bytes differ")]
    public void MirrorViolations_DifferingDirectories_IsReported(string difference, string expected)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("mirror-");
        try
        {
            string left = temp.CreateSubdirectory("left").FullName;
            string right = temp.CreateSubdirectory("right").FullName;
            foreach (string side in (string[])[left, right])
            {
                File.WriteAllText(Path.Combine(side, "a.md"), "a");
                File.WriteAllText(Path.Combine(side, "b.md"), "b");
            }

            switch (difference)
            {
                case "missing":
                    File.Delete(Path.Combine(right, "b.md"));
                    break;
                case "extra":
                    File.WriteAllText(Path.Combine(right, "c.md"), "c");
                    break;
                default:
                    File.WriteAllText(Path.Combine(right, "b.md"), "B");
                    break;
            }

            string violation = Assert.Single(RepoGuardrailRules.MirrorViolations(left, right));
            Assert.StartsWith(expected, violation, StringComparison.Ordinal);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void PathViolations_RulesAndMemory_ReferenceExistingPaths()
    {
        string root = ArchitectureTests.FindSolutionRoot();
        HashSet<string> entries = RepoGuardrailRules.ReadRepoEntries(root);
        List<string> documents =
        [
            "MEMORY.md",
            .. entries.Where(
                entry => entry.StartsWith(".claude/rules/", StringComparison.Ordinal) &&
                    entry.EndsWith(".md", StringComparison.Ordinal)
            ),
        ];
        Assert.True(documents.Count > 1, "No rule documents found.");

        int references = 0;
        List<string> violations = [];
        foreach (string document in documents)
        {
            string markdown = File.ReadAllText(Path.Combine(root, document));
            references += RepoGuardrailRules.ExtractPathReferences(markdown, entries).Count;
            violations.AddRange(RepoGuardrailRules.PathViolations(document, markdown, entries));
        }

        Assert.True(references > 0, "No path references extracted.");
        AssertClean(violations);
    }

    [Fact]
    public void ExtractPathReferences_MixedMarkdown_KeepsOnlyRepoPaths()
    {
        const string markdown = """
            `a/b.cs` `Errors/` [doc](docs/x.md#part) `docs/sub`
            `/api/Booking/x` `/hooks` `.csproj` `xunit.v3` `Bash/Service/E_ACCESSDENIED` `~/x.md` `-x.md`
            `<Area>/x.cs` `*.cs` `src/...` `phase-N.md` `dotnet test` [web](https://example.com/a.md)
            ```sh
            `fenced.cs`
            ```
            """;

        List<(int Line, string Path)> references = RepoGuardrailRules.ExtractPathReferences(
            markdown,
            new HashSet<string>(["docs/"], StringComparer.Ordinal)
        );

        Assert.Equal([(1, "a/b.cs"), (1, "Errors/"), (1, "docs/sub"), (1, "docs/x.md")], references);
    }

    [Fact]
    public void PathViolations_ResolvableAndMissingPaths_ReportsOnlyTheMissingOne()
    {
        HashSet<string> entries = new(
            ["root.md", "docs/", "docs/near.md", "src/", "src/Errors/", "src/Errors/Problems.cs"],
            StringComparer.Ordinal
        );

        List<string> violations = RepoGuardrailRules.PathViolations(
            "docs/guide.md",
            "`root.md` `near.md` `Errors/` `Errors/Problems.cs` `credentials.json`\n`rrors/Problems.cs`",
            entries
        );

        Assert.Equal(["docs/guide.md:2: path 'rrors/Problems.cs' does not exist."], violations);
    }

    private static WebApplicationBuilder CreateBuilder() =>
        WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = AppContext.BaseDirectory }
        );

    private static RouteHandlerBuilder Map(WebApplication app, string route, string name) =>
        app.MapGet(route, () => "x").WithName(name);

    private static List<RouteEndpoint> RouteEndpoints(IEndpointRouteBuilder app) =>
        [.. app.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()];

    private static List<Type> FeatureTypes(ClrAssembly assembly, string prefix) =>
        [
            .. assembly
                .GetTypes()
                .Where(type => type.Namespace?.StartsWith(prefix + ".", StringComparison.Ordinal) == true),
        ];

    // Builds forbidden-API samples at runtime so the pre-commit grep hook does not match string literals here.
    private static string ExpandSnippet(string template) =>
        template
            .Replace("<NOW>", "DateTime" + ".Now", StringComparison.Ordinal)
            .Replace("<UTCNOW>", "DateTime" + ".UtcNow", StringComparison.Ordinal)
            .Replace("<HTTP>", "new Http" + "Client()", StringComparison.Ordinal);

    private static int Newlines(string value) => value.Count(c => c is '\r' or '\n');

    private static void AssertClean(List<string> violations) =>
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));

    // Positive-control samples, inspected by reflection and never instantiated.
    [SuppressMessage("Performance", "CA1852", Justification = "Being unsealed is the sample.")]
    private class UnsealedHandler
    {
        public static Task HandleAsync(CancellationToken cancellationToken) => Task.FromCanceled(cancellationToken);
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class HiddenHandler
    {
        public static Task HandleAsync(CancellationToken cancellationToken) => Task.FromCanceled(cancellationToken);
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class NoHandleAsyncHandler;

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class TokenFirstHandler
    {
        [SuppressMessage("Design", "CA1068", Justification = "The misplaced token is the sample.")]
        public static Task HandleAsync(CancellationToken cancellationToken, int value) =>
            value > 0 ? Task.CompletedTask : Task.FromCanceled(cancellationToken);
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class DualVerbMissingTokenHandler
    {
        public static Task SoftDeleteAsync(CancellationToken cancellationToken) => Task.FromCanceled(cancellationToken);

        public static Task HardDeleteAsync() => Task.CompletedTask;
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class DualVerbTokenFirstHandler
    {
        public static Task SoftDeleteAsync(CancellationToken cancellationToken) => Task.FromCanceled(cancellationToken);

        [SuppressMessage("Design", "CA1068", Justification = "The misplaced token is the sample.")]
        public static Task HardDeleteAsync(CancellationToken cancellationToken, int value) =>
            value > 0 ? Task.CompletedTask : Task.FromCanceled(cancellationToken);
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    private sealed class SampleService;

    [SuppressMessage("Performance", "CA1812", Justification = "Reflection-only sample.")]
    [SuppressMessage("Performance", "CA1852", Justification = "Being unsealed is the sample.")]
    private class UnsealedDto;
}
