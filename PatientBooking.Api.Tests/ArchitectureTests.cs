using System.Text.RegularExpressions;
using System.Xml.Linq;
using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
using ArchUnitNET.Loader;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ArchArchitecture = ArchUnitNET.Domain.Architecture;
using ClrAssembly = System.Reflection.Assembly;

namespace PatientBooking.Api.Tests;

// Runs with no Docker: bytecode rules (ArchUnitNET), the .csproj reference graph, and a static SQL boundary scan.
public sealed class ArchitectureTests
{
    private const string SolutionFileName = "PatientBooking.App.slnx";

    private const string NpgsqlNamespace = @"^Npgsql(\.|$)";
    private const string EfCoreNamespace = @"^Microsoft\.EntityFrameworkCore(\.|$)";
    private const string SignalRNamespace = @"^Microsoft\.AspNetCore\.SignalR(\.|$)";
    private const string MessagePackNamespace = @"^MessagePack(\.|$)";

    // Identity types sit in Microsoft.Extensions.Identity.* assemblies under the Microsoft.AspNetCore.Identity namespace, so exclude them.
    private const string AspNetCoreWebNamespace = @"^Microsoft\.AspNetCore\.(?!Identity(\.|$))";

    private static readonly ClrAssembly CommonAssembly = typeof(AppError).Assembly;
    private static readonly ClrAssembly DomainAssembly = typeof(Booking).Assembly;
    private static readonly ClrAssembly ApplicationAssembly = typeof(PatientBooking.Api.Application.Abstractions.Persistence.IPatientBookingDbContext).Assembly;
    private static readonly ClrAssembly InfrastructureAssembly = typeof(PatientBookingDbContext).Assembly;
    private static readonly ClrAssembly ApiAssembly = typeof(Program).Assembly;

    // Lazy so a load failure surfaces per test instead of as a type-initializer error for the whole class.
    private static readonly Lazy<ArchArchitecture> Production = new(
        () => new ArchLoader().LoadAssemblies(
            CommonAssembly,
            DomainAssembly,
            ApplicationAssembly,
            InfrastructureAssembly,
            ApiAssembly
        ).Build()
    );

    private static readonly string[] NonProductionProjects = ["PatientBooking.Api.Tests", "PatientBooking.Benchmarks"];

    private static readonly string[] ExcludedSourceDirectories = ["Migrations", "bin", "obj"];

    [Fact]
    public void Domain_Dependencies_AvoidInfrastructureApiProviderAndWebFramework()
    {
        // NotDependOnAnyTypesThat judges each dependency target, including external types that are referenced but not loaded.
        AssertNoViolations(
            Types()
                .That()
                .ResideInAssembly(DomainAssembly)
                .Should()
                .NotDependOnAnyTypesThat()
                .ResideInAssembly(InfrastructureAssembly)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInAssembly(ApiAssembly)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(NpgsqlNamespace)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(EfCoreNamespace)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(AspNetCoreWebNamespace)
        );
    }

    [Fact]
    public void Application_Dependencies_AvoidInfrastructureApiAndWebFramework()
    {
        AssertNoViolations(
            Types()
                .That()
                .ResideInAssembly(ApplicationAssembly)
                .Should()
                .NotDependOnAnyTypesThat()
                .ResideInAssembly(InfrastructureAssembly)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInAssembly(ApiAssembly)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(AspNetCoreWebNamespace)
        );
    }

    [Fact]
    public void RealtimeAndProvider_InnerLayers_NeverReferenceSignalRMessagePackOrNpgsql()
    {
        AssertNoViolations(
            Types()
                .That()
                .ResideInAssembly(ApplicationAssembly)
                .Should()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(SignalRNamespace)
                .AndShould()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(MessagePackNamespace)
        );
        AssertNoViolations(
            Types()
                .That()
                .ResideInAssembly(DomainAssembly)
                .Should()
                .NotDependOnAnyTypesThat()
                .ResideInNamespaceMatching(NpgsqlNamespace)
        );
    }

    [Theory]
    [InlineData("Api", "SignalR namespace")]
    [InlineData("Api", "MessagePack namespace")]
    [InlineData("Api", "Infrastructure assembly")]
    [InlineData("Infrastructure", "EF Core namespace")]
    [InlineData("Infrastructure", "Npgsql namespace")]
    [InlineData("Api", "ASP.NET Core web namespace")]
    [InlineData("Domain", "ASP.NET Core Identity namespace")]
    public void ForbiddenTargets_KnownDependency_IsDetectedByTheRules(string source, string target)
    {
        // Positive controls: a "never depends on" rule proves nothing unless the matchers see these real dependencies.
        ClrAssembly sourceAssembly = source switch
        {
            "Api" => ApiAssembly,
            "Infrastructure" => InfrastructureAssembly,
            _ => DomainAssembly,
        };
        var from = Types().That().ResideInAssembly(sourceAssembly).Should();
        IArchRule rule = target switch
        {
            "Infrastructure assembly" => from.NotDependOnAnyTypesThat().ResideInAssembly(InfrastructureAssembly),
            "SignalR namespace" => from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(SignalRNamespace),
            "MessagePack namespace" => from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(MessagePackNamespace),
            "EF Core namespace" => from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(EfCoreNamespace),
            "Npgsql namespace" => from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(NpgsqlNamespace),
            "ASP.NET Core web namespace" =>
                from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(AspNetCoreWebNamespace),
            _ => from.NotDependOnAnyTypesThat().ResideInNamespaceMatching(@"^Microsoft\.AspNetCore\.Identity(\.|$)"),
        };

        Assert.NotEmpty(Violations(rule));
    }

    [Fact]
    public void Endpoints_AllImplementations_AreInternalSealedInFeaturesNamespace()
    {
        // IEndpoint is internal to the Api assembly, so it is matched by full name.
        var endpoints = Classes()
            .That()
            .ImplementAnyInterfaces(Interfaces().That().HaveFullName("PatientBooking.Api.Endpoints.IEndpoint"))
            .As("IEndpoint implementations");
        Assert.NotEmpty(endpoints.GetObjects(Production.Value));

        AssertNoViolations(
            Classes()
                .That()
                .Are(endpoints)
                .Should()
                .BeInternal()
                .AndShould()
                .BeSealed()
                .AndShould()
                .ResideInNamespaceMatching(@"^PatientBooking\.Api\.Features(\.|$)")
        );
    }

    [Fact]
    public void Controllers_ProductionTypes_DoNotDependOnControllerBase()
    {
        // External types are not in Types(), so the rule targets them as dependencies by full name.
        AssertNoViolations(NoDependencyOn("Microsoft.AspNetCore.Mvc.ControllerBase"));
    }

    [Fact]
    public void NoDependencyOn_KnownExternalBaseType_IsDetected()
    {
        // Positive control: the same matcher shape must see an external base class, or the ControllerBase rule is vacuous.
        Assert.NotEmpty(Violations(NoDependencyOn("Microsoft.Extensions.Hosting.BackgroundService")));
    }

    [Fact]
    public void Dtos_FeatureNamespaces_DoNotExposeDomainTypes()
    {
        var dtos = Classes()
            .That()
            .HaveNameEndingWith("Dto")
            .And()
            .ResideInNamespaceMatching(@"^PatientBooking\.Api(\.Application)?\.Features(\.|$)")
            .As("Feature DTOs");
        Assert.NotEmpty(dtos.GetObjects(Production.Value));

        // Stricter than "no public property of a Domain type": a DTO that touches Domain at all is a leak.
        AssertNoViolations(
            Classes().That().Are(dtos).Should().NotDependOnAny(Types().That().ResideInAssembly(DomainAssembly))
        );
    }

    [Fact]
    public void ProjectReferences_ProductionProjects_AreAcyclicAndNeverPointAtThePresentationProject()
    {
        Dictionary<string, List<string>> graph = ReadProductionProjectGraph();

        Assert.Contains("PatientBooking.Api", graph.Keys);
        Assert.Equivalent(ReadSolutionProductionProjects(FindSolutionRoot()), graph.Keys);
        Assert.True(graph.Count >= 5, $"Expected at least the five layer projects, found {graph.Count}.");
        Assert.Null(FindCycle(graph));
        Assert.DoesNotContain(graph, edge => edge.Value.Contains("PatientBooking.Api", StringComparer.Ordinal));
    }

    // CI names test projects one by one, so a new one would otherwise be skipped silently.
    [Fact]
    public void CiWorkflow_SolutionTestProjects_EachHaveADotnetTestLine()
    {
        string root = FindSolutionRoot();
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci-cd.yml"));
        List<string> testProjects =
        [
            .. ReadSolutionProjects(root).Where(name => name.EndsWith("Tests", StringComparison.Ordinal)),
        ];

        Assert.NotEmpty(testProjects);
        Assert.All(
            testProjects,
            name => Assert.Matches($@"dotnet test --project {Regex.Escape(name)}(\s|$)", workflow)
        );
    }

    [Fact]
    public void FindCycle_GraphWithBackEdge_ReportsThePath()
    {
        Dictionary<string, List<string>> graph = new(StringComparer.Ordinal)
        {
            ["A"] = ["B"],
            ["B"] = ["C"],
            ["C"] = ["A"],
        };

        IReadOnlyList<string>? cycle = FindCycle(graph);

        Assert.NotNull(cycle);
        Assert.Equal(["A", "B", "C", "A"], cycle);
    }

    [Fact]
    public void FindCycle_DiamondGraph_ReportsNoCycle()
    {
        Dictionary<string, List<string>> graph = new(StringComparer.Ordinal)
        {
            ["A"] = ["B", "C"],
            ["B"] = ["D"],
            ["C"] = ["D"],
            ["D"] = [],
        };

        Assert.Null(FindCycle(graph));
    }

    [Fact]
    public void RawSql_ProductionSources_UseQuotedPascalCaseIdentifiers()
    {
        string root = FindSolutionRoot();
        List<string> sourceFiles = [.. ProductionSourceFiles(root)];
        Assert.NotEmpty(sourceFiles);

        // Scans only literal arguments to raw-SQL APIs and HasFilter fragments, not variables, concatenation, interpolation holes or migrationBuilder.Sql.
        List<string> violations = [];
        foreach (string file in sourceFiles)
        {
            foreach (string sql in StaticSqlScanner.ExtractSqlLiterals(File.ReadAllText(file)))
            {
                violations.AddRange(
                    StaticSqlScanner.Scan(sql).Select(v => $"{Path.GetRelativePath(root, file)}: {v} in [{sql}]")
                );
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("""SELECT "Id" FROM "Bookings" WHERE "ClinicId" = @clinicId FOR UPDATE""")]
    [InlineData("""SELECT "Id" FROM "Bookings" WHERE "DeletedAtUtc" IS NULL ORDER BY "Id" LIMIT 1 FOR UPDATE SKIP LOCKED""")]
    [InlineData("""SELECT "B"."Id" FROM "Bookings" AS "B" FOR NO KEY UPDATE OF "B" NOWAIT""")]
    [InlineData("""INSERT INTO "SentEmailNotifications" ("MessageId", "SentAtUtc") VALUES (@id, now()) ON CONFLICT ("MessageId") DO UPDATE SET "SentAtUtc" = EXCLUDED."SentAtUtc" RETURNING "Id" """)]
    [InlineData("""INSERT INTO "SentEmailNotifications" ("MessageId") VALUES ($1) ON CONFLICT ("MessageId") DO NOTHING""")]
    [InlineData("""UPDATE "Bookings" SET "UpdatedAtUtc" = @now::timestamptz WHERE "Id" = @id""")]
    [InlineData("""SELECT b."Id" FROM "Bookings" b JOIN "Clinics" AS c ON c."Id" = b."ClinicId" WHERE b."DeletedAtUtc" IS NULL""")]
    [InlineData("""SELECT 'it''s unquoted text in a string' AS "Note" FROM "Clinics" -- trailing comment about bookings""")]
    [InlineData("""SELECT "Id" FROM "Bookings" ORDER BY "IX_Bookings_ClinicId" """)]
    [InlineData("""INSERT INTO "Bookings" ("Id") VALUES (1) ON CONFLICT ON CONSTRAINT "UQ_x" DO NOTHING""")]
    [InlineData("""SELECT "Id" FROM "Bookings" WHERE "Id" IN (SELECT "Value" FROM unnest(@ids) AS "U")""")]
    [InlineData("""SELECT "Value" FROM generate_series(1, 5) AS "G" """)]
    [InlineData("""SELECT "Id" FROM "Bookings" ORDER BY "Id" NULLS LAST FETCH FIRST 5 ROWS ONLY""")]
    [InlineData("""SELECT CASE WHEN "Id" > 1 THEN 1 ELSE 2 END AS "Flag" FROM "Bookings" """)]
    [InlineData("""WITH RECURSIVE "Chain" AS (SELECT "Id" FROM "Bookings") SELECT "Id" FROM "Chain" """)]
    public void Scan_FullyQuotedStatement_ReportsNoViolations(string sql)
    {
        Assert.Empty(StaticSqlScanner.Scan(sql));
    }

    [Fact]
    public void Scan_UnquotedTableReference_IsFlagged()
    {
        IReadOnlyList<string> violations = StaticSqlScanner.Scan("""SELECT "Id" FROM bookings WHERE "ClinicId" = 1""");

        string violation = Assert.Single(violations);
        Assert.Contains("'bookings'", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_UnquotedInsertTargetWithColumnList_IsFlagged()
    {
        IReadOnlyList<string> violations = StaticSqlScanner.Scan("""INSERT INTO bookings ("Id") VALUES (1)""");

        Assert.Contains(violations, v => v.Contains("'bookings'", StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_UnquotedColumn_IsFlagged()
    {
        IReadOnlyList<string> violations = StaticSqlScanner.Scan("""SELECT "Id" FROM "Bookings" WHERE clinicid = 1""");

        string violation = Assert.Single(violations);
        Assert.Contains("'clinicid'", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""SELECT "Id" FROM "Bookings" WHERE key = 1""", "'key'")]
    [InlineData("""SELECT key FROM "Bookings" """, "'key'")]
    [InlineData("""SELECT "Id" FROM "Bookings" WHERE first = 1 AND skip = 2""", "'first'")]
    [InlineData("""SELECT b.id AS id FROM "Bookings" b""", "'id'")]
    [InlineData("""SELECT b FROM "Bookings" b""", "'b'")]
    public void Scan_ClauseWordUsedAsColumnOrAliasAsColumn_IsFlagged(string sql, string expected)
    {
        IReadOnlyList<string> violations = StaticSqlScanner.Scan(sql);

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_AliasQualifierWithQuotedColumn_IsClean()
    {
        Assert.Empty(StaticSqlScanner.Scan("""SELECT b."Id" AS "BookingId" FROM "Bookings" b"""));
    }

    [Fact]
    public void Scan_QuotedLowerCaseIdentifier_IsFlagged()
    {
        IReadOnlyList<string> violations = StaticSqlScanner.Scan("""SELECT "id" FROM "Bookings" """);

        Assert.Contains(violations, v => v.Contains("\"id\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractSqlLiterals_FilterRawAndInterpolatedCalls_ReturnsUnescapedSql()
    {
        // Four-quote delimiter → the sample's own `"""` runs cannot close the literal.
        const string source =
            """"
            builder.HasIndex(a => a.X).HasFilter("\"DeletedAtUtc\" IS NULL");
            db.Database.ExecuteSqlAsync($"UPDATE \"Bookings\" SET \"Id\" = {id}", ct);
            db.Database.SqlQuery<int>(@"SELECT ""Id"" FROM ""Bookings""");
            builder.ToTable(t => t.HasCheckConstraint("CK_Name", "\"Price\" > 0"));
            var unrelated = "SELECT nothing FROM here";
            """";

        IReadOnlyList<string> literals = StaticSqlScanner.ExtractSqlLiterals(source);

        Assert.Equal(
            [
                "\"DeletedAtUtc\" IS NULL",
                "UPDATE \"Bookings\" SET \"Id\" = {id}",
                "SELECT \"Id\" FROM \"Bookings\"",
                "\"Price\" > 0",
            ],
            literals
        );
    }

    [Fact]
    public void ExtractSqlLiterals_RawLiteralEndingInQuotedNameAndNamedArgument_KeepsClosingQuote()
    {
        const string source =
            """""
            db.Database.ExecuteSqlRaw("""
                SELECT "Id" FROM "Bookings"
                """);
            db.Database.ExecuteSqlRaw(sql: "DELETE FROM \"Bookings\"");
            """"";

        IReadOnlyList<string> literals = StaticSqlScanner.ExtractSqlLiterals(source);

        Assert.Equal(2, literals.Count);
        Assert.Equal("SELECT \"Id\" FROM \"Bookings\"", literals[0].Trim());
        Assert.Equal("DELETE FROM \"Bookings\"", literals[1]);
        Assert.All(literals, sql => Assert.Empty(StaticSqlScanner.Scan(sql)));
    }

    [Fact]
    public void ExtractSqlLiterals_SingleLineRawLiteral_StripsOnlyTheDelimiters()
    {
        IReadOnlyList<string> literals = StaticSqlScanner.ExtractSqlLiterals(
            """""x.HasFilter(""""\"A\" = '"""' """");"""""
        );

        Assert.Equal("\\\"A\\\" = '\"\"\"' ", Assert.Single(literals));
    }

    private static TypesShouldConjunction NoDependencyOn(string fullName) =>
        Types().Should().NotDependOnAnyTypesThat().HaveFullName(fullName);

    private static List<string> Violations(IArchRule rule) =>
        [.. rule.Evaluate(Production.Value).Where(result => !result.Passed).Select(result => result.Description)];

    private static void AssertNoViolations(IArchRule rule)
    {
        List<string> failures = Violations(rule);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal static string FindSolutionRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ??
            throw new InvalidOperationException($"{SolutionFileName} not found above {AppContext.BaseDirectory}.");
    }

    private static IEnumerable<string> ProductionSourceFiles(string root) =>
        Directory
            .EnumerateDirectories(root)
            .Where(project => !NonProductionProjects.Contains(Path.GetFileName(project), StringComparer.Ordinal))
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Where(
                file =>
                    !Path
                        .GetRelativePath(root, file)
                        .Split(Path.DirectorySeparatorChar)
                        .Any(segment => ExcludedSourceDirectories.Contains(segment, StringComparer.Ordinal))
            );

    // Production projects listed in the solution file; reading the list there means a missing .csproj fails loudly instead of vanishing.
    private static List<string> ReadSolutionProductionProjects(string root) =>
        [.. ReadSolutionProjects(root).Where(name => !NonProductionProjects.Contains(name, StringComparer.Ordinal))];

    private static List<string> ReadSolutionProjects(string root) =>
        [
            .. XDocument
                .Load(Path.Combine(root, SolutionFileName))
                .Descendants("Project")
                .Select(
                    project => Path.GetFileNameWithoutExtension(
                        ((string?)project.Attribute("Path") ?? string.Empty).Replace('\\', '/').Split('/')[^1]
                    )
                )
                .Where(name => name.Length > 0),
        ];

    // ReferenceOutputAssembly="false" edges (the AppHost → Api launch edge) are not code dependencies.
    private static Dictionary<string, List<string>> ReadProductionProjectGraph()
    {
        string root = FindSolutionRoot();
        Dictionary<string, List<string>> graph = new(StringComparer.Ordinal);

        foreach (string name in ReadSolutionProductionProjects(root))
        {
            string projectFile = Path.Combine(root, name, name + ".csproj");

            graph[name] =
            [
                .. XDocument
                    .Load(projectFile)
                    .Descendants("ProjectReference")
                    .Where(
                        reference =>
                            !string.Equals(
                                (string?)reference.Attribute("ReferenceOutputAssembly"),
                                "false",
                                StringComparison.OrdinalIgnoreCase
                            )
                    )
                    .Select(
                        reference => Path.GetFileNameWithoutExtension(
                            ((string?)reference.Attribute("Include") ?? string.Empty).Replace('\\', '/').Split('/')[^1]
                        )
                    ),
            ];
        }

        return graph;
    }

    // Depth-first search; returns the first cycle as a path that ends where it began, or null when the graph is acyclic.
    private static List<string>? FindCycle(Dictionary<string, List<string>> graph)
    {
        HashSet<string> done = new(StringComparer.Ordinal);
        List<string> path = [];

        foreach (string start in graph.Keys)
        {
            if (Visit(start) is { } cycle)
            {
                return cycle;
            }
        }

        return null;

        List<string>? Visit(string node)
        {
            int onPath = path.IndexOf(node);
            if (onPath >= 0)
            {
                return [.. path[onPath..], node];
            }

            if (!done.Add(node))
            {
                return null;
            }

            path.Add(node);
            foreach (string next in graph.GetValueOrDefault(node) ?? [])
            {
                if (Visit(next) is { } cycle)
                {
                    return cycle;
                }
            }

            path.RemoveAt(path.Count - 1);
            return null;
        }
    }
}
