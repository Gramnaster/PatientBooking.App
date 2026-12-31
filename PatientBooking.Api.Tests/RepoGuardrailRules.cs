using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Application.Features.Auth.DeleteUser;

namespace PatientBooking.Api.Tests;

// Each rule takes its input and returns violations, so the repo tests and their positive controls run the same code.
internal static partial class RepoGuardrailRules
{
    private const string ApplicationSourcePrefix = "PatientBooking.Api.Application/";

    private static readonly string[] BannedPackages =
    [
        "MediatR",
        "AutoMapper",
        "FluentAssertions",
        "MassTransit",
        "Swashbuckle.AspNetCore",
        "Microsoft.EntityFrameworkCore.InMemory",
        "Microsoft.EntityFrameworkCore.Sqlite",
        "Moq",
        "NSubstitute",
        "FakeItEasy",
        "TngTech.ArchUnitNET.xUnitV3",
        "Aspire.AppHost.Sdk",
    ];

    private static readonly string[] CentralProperties =
    [
        "TargetFramework",
        "TargetFrameworks",
        "LangVersion",
        "Nullable",
        "TreatWarningsAsErrors",
    ];

    private static readonly string[] KnownExtensions =
    [
        ".md",
        ".cs",
        ".csproj",
        ".slnx",
        ".props",
        ".json",
        ".toml",
        ".yml",
        ".yaml",
        ".sh",
        ".py",
        ".ps1",
    ];

    // Named in prose on purpose while absent from the repo.
    private static readonly HashSet<string> AbsentPathAllowlist = new(StringComparer.Ordinal)
    {
        // security.md names it as a file never to commit.
        "credentials.json",

        // MEMORY.md points at a note in JP's Obsidian vault.
        "00-Recreate-v2.md",
    };

    private static readonly string[] SkippedDirectories = [".git", "bin", "obj", "node_modules", ".spannercg", "artifacts"];

    public static List<string> EndpointViolations(IEnumerable<RouteEndpoint> endpoints)
    {
        List<string> violations = [];
        HashSet<string> names = new(StringComparer.Ordinal);

        foreach (RouteEndpoint endpoint in endpoints)
        {
            EndpointMetadataCollection metadata = endpoint.Metadata;
            string route = endpoint.RoutePattern.RawText ?? string.Empty;
            IReadOnlyList<string> methods = metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            string label = $"{string.Join(',', methods)} {route}";

            if (metadata.GetMetadata<IAuthorizeData>() is null && metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                violations.Add($"{label}: unmarked, needs IAuthorizeData or IAllowAnonymous.");
            }

            string? name = metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName;
            if (string.IsNullOrWhiteSpace(name))
            {
                violations.Add($"{label}: missing endpoint name (WithName).");
            }
            else if (!names.Add(name))
            {
                violations.Add($"{label}: duplicate endpoint name '{name}'.");
            }

            if (string.IsNullOrWhiteSpace(metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary))
            {
                violations.Add($"{label}: missing summary (WithSummary).");
            }

            IReadOnlyList<string> tags = metadata.GetMetadata<ITagsMetadata>()?.Tags ?? [];
            if (tags.Count == 0 || tags.Any(string.IsNullOrWhiteSpace))
            {
                violations.Add($"{label}: missing tags (WithTags).");
            }

            if (!route.StartsWith("/api/", StringComparison.Ordinal))
            {
                violations.Add($"{label}: route must start with /api/.");
            }
        }

        return violations;
    }

    public static List<string> BannedPackageViolations(string path, XDocument document)
    {
        List<string> violations = [];
        foreach (XElement element in document.Descendants())
        {
            string kind = element.Name.LocalName;
            IEnumerable<string> ids = kind switch
            {
                "PackageReference" or "PackageVersion" or "GlobalPackageReference" =>
                    Split(Attribute(element, "Include")).Concat(Split(Attribute(element, "Update"))),
                "Project" or "Import" => Split(Attribute(element, "Sdk")),
                "Sdk" => Split(Attribute(element, "Name")),
                _ => [],
            };

            violations.AddRange(
                ids.Select(id => id.Split('/')[0])
                    .Where(IsBanned)
                    .Select(id => $"{path}:{Line(element)}: banned package '{id}' in <{kind}>.")
            );
        }

        return violations;
    }

    public static List<string> ProjectFileViolations(string path, XDocument document)
    {
        List<string> violations = BannedPackageViolations(path, document);
        foreach (XElement element in document.Descendants())
        {
            string kind = element.Name.LocalName;
            if (CentralProperties.Contains(kind, StringComparer.OrdinalIgnoreCase))
            {
                violations.Add($"{path}:{Line(element)}: <{kind}> duplicates Directory.Build.props.");
            }
            else if (string.Equals(kind, "PackageReference", StringComparison.Ordinal))
            {
                violations.AddRange(
                    element
                        .Attributes()
                        .Select(attribute => attribute.Name.LocalName)
                        .Concat(element.Elements().Select(child => child.Name.LocalName))
                        .Where(IsVersionMetadata)
                        .Select(
                            name =>
                                $"{path}:{Line(element)}: PackageReference sets {name}; versions belong in Directory.Packages.props."
                        )
                );
            }
        }

        return violations;
    }

    public static List<string> SourceViolations(string relativePath, string source)
    {
        string code = CSharpCodeMasker.Mask(source);
        List<(Regex Pattern, string Rule)> rules =
        [
            (ClockPattern(), "use TimeProvider, not DateTime/DateTimeOffset Now or UtcNow"),
            (HttpClientPattern(), "use IHttpClientFactory, not new HttpClient"),
            (RetryPattern(), "EnableRetryOnFailure breaks explicit transactions"),
            (ILikePattern(), "ILike fails on the nondeterministic collation of Clinic.Name"),
            (AnyOriginPattern(), "AllowAnyOrigin opens CORS to every origin"),
        ];
        if (relativePath.StartsWith(ApplicationSourcePrefix, StringComparison.Ordinal))
        {
            rules.Add((CachePattern(), "Application caches through HybridCache only"));
        }

        return
        [
            .. rules.SelectMany(
                rule => rule.Pattern
                    .Matches(code)
                    .Select(match => $"{relativePath}:{code.AsSpan(0, match.Index).Count('\n') + 1}: {rule.Rule}.")
            ),
        ];
    }

    // Handlers with a soft and a hard delete entrypoint in place of one HandleAsync.
    private static readonly HashSet<string> DualVerbHandlers = new(StringComparer.Ordinal)
    {
        typeof(DeleteAccountHandler).FullName!,
        typeof(DeleteUserHandler).FullName!,
    };

    public static List<string> HandlerAndServiceViolations(
        IEnumerable<Type> types,
        IReadOnlySet<string>? dualVerbHandlers = null
    )
    {
        dualVerbHandlers ??= DualVerbHandlers;
        List<string> violations = [];
        foreach (Type type in types.Where(type => !IsCompilerGenerated(type)))
        {
            if (type.Name.EndsWith("Service", StringComparison.Ordinal))
            {
                violations.Add($"{type.FullName}: per-area *Service types are not allowed; add a slice handler.");
            }

            if (!type.IsClass || !type.Name.EndsWith("Handler", StringComparison.Ordinal))
            {
                continue;
            }

            if (!type.IsPublic && !type.IsNestedPublic)
            {
                violations.Add($"{type.FullName}: handler must be public.");
            }

            if (!type.IsSealed)
            {
                violations.Add($"{type.FullName}: handler must be sealed.");
            }

            bool dualVerb = dualVerbHandlers.Contains(type.FullName ?? string.Empty);
            MethodInfo[] entrypoints =
            [
                .. type
                    .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Where(
                        method => dualVerb
                            ? method.IsPublic && method.Name.EndsWith("Async", StringComparison.Ordinal)
                            : string.Equals(method.Name, "HandleAsync", StringComparison.Ordinal)
                    ),
            ];
            if (!entrypoints.Any(method => method.IsPublic))
            {
                string required = dualVerb ? "*Async method" : "HandleAsync";
                violations.Add($"{type.FullName}: handler needs a public {required}.");
            }

            violations.AddRange(
                entrypoints
                    .Where(method => method.GetParameters().LastOrDefault()?.ParameterType != typeof(CancellationToken))
                    .Select(method => $"{type.FullName}: {method.Name} must take CancellationToken last.")
            );
        }

        return violations;
    }

    public static List<string> UnsealedContractViolations(IEnumerable<Type> types) =>
        [
            .. types
                .Where(type => type is { IsClass: true, IsSealed: false } && !IsCompilerGenerated(type))
                .Where(
                    type => type.Name.EndsWith("Request", StringComparison.Ordinal) ||
                        type.Name.EndsWith("Response", StringComparison.Ordinal) ||
                        type.Name.EndsWith("Dto", StringComparison.Ordinal)
                )
                .Select(type => $"{type.FullName}: request, response and DTO types must be sealed."),
        ];

    public static List<string> MirrorViolations(string left, string right)
    {
        HashSet<string> leftFiles = RelativeFiles(left);
        HashSet<string> rightFiles = RelativeFiles(right);
        List<string> violations =
        [
            .. leftFiles.Except(rightFiles, StringComparer.Ordinal).Select(file => $"{file}: missing from {right}."),
            .. rightFiles.Except(leftFiles, StringComparer.Ordinal).Select(file => $"{file}: missing from {left}."),
        ];

        violations.AddRange(
            leftFiles
                .Intersect(rightFiles, StringComparer.Ordinal)
                .Where(
                    file => !File
                        .ReadAllBytes(Path.Combine(left, file))
                        .AsSpan()
                        .SequenceEqual(File.ReadAllBytes(Path.Combine(right, file)))
                )
                .Select(file => $"{file}: bytes differ between {left} and {right}.")
        );

        return violations;
    }

    // Relative paths with '/' separators; directories end in '/'.
    public static HashSet<string> ReadRepoEntries(string root)
    {
        HashSet<string> entries = new(StringComparer.Ordinal);
        Stack<string> pending = new([root]);
        while (pending.TryPop(out string? directory))
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                entries.Add(Relative(root, file));
            }

            foreach (string child in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(child);
                if (!SkippedDirectories.Contains(name, StringComparer.Ordinal) &&
                    !name.StartsWith(".tmp-", StringComparison.Ordinal))
                {
                    entries.Add(Relative(root, child) + "/");
                    pending.Push(child);
                }
            }
        }

        return entries;
    }

    // Inline code spans and link targets outside fenced blocks that look like repo paths.
    public static List<(int Line, string Path)> ExtractPathReferences(string markdown, IReadOnlySet<string> entries)
    {
        List<(int Line, string Path)> references = [];
        string[] lines = markdown.Split('\n');
        bool fenced = false;

        for (int index = 0; index < lines.Length; index++)
        {
            ReadOnlySpan<char> trimmed = lines[index].AsSpan().TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced)
            {
                continue;
            }

            IEnumerable<string> candidates = InlineCodePattern()
                .Matches(lines[index])
                .Select(match => match.Groups["value"].Value)
                .Concat(
                    LinkPattern().Matches(lines[index]).Select(match => match.Groups["value"].Value.Split('#')[0])
                );
            references.AddRange(
                candidates.Where(value => IsPathLike(value, entries)).Select(value => (index + 1, value))
            );
        }

        return references;
    }

    public static List<string> PathViolations(string document, string markdown, IReadOnlySet<string> entries) =>
        [
            .. ExtractPathReferences(markdown, entries)
                .Where(reference => !Resolves(document, reference.Path, entries))
                .Select(reference => $"{document}:{reference.Line}: path '{reference.Path}' does not exist."),
        ];

    private static bool IsPathLike(string value, IReadOnlySet<string> entries)
    {
        if (!PathCharactersPattern().IsMatch(value) ||
            value[0] is '/' or '-' ||
            value.Contains("...", StringComparison.Ordinal) ||
            value.Contains("phase-N", StringComparison.Ordinal))
        {
            return false;
        }

        if (value[^1] == '/')
        {
            return true;
        }

        string name = value[(value.AsSpan().LastIndexOf('/') + 1)..];
        if (KnownExtensions.Contains(Path.GetExtension(name), StringComparer.Ordinal) &&
            Path.GetFileNameWithoutExtension(name).Length > 0)
        {
            return true;
        }

        string[] segments = value.Split('/');
        return segments.Length > 1 && (entries.Contains(segments[0]) || entries.Contains(segments[0] + "/"));
    }

    // Repo root, then the document's directory, then any whole-segment suffix.
    private static bool Resolves(string document, string path, IReadOnlySet<string> entries)
    {
        if (AbsentPathAllowlist.Contains(path))
        {
            return true;
        }

        string fromDocument = Normalize(document[..(document.AsSpan().LastIndexOf('/') + 1)] + path);
        string[] forms = path[^1] == '/' ? [path] : [path, path + "/"];

        return forms.Any(entries.Contains) ||
            entries.Contains(fromDocument) ||
            entries.Contains(fromDocument + "/") ||
            entries.Any(entry => forms.Any(form => entry.EndsWith("/" + form, StringComparison.Ordinal)));
    }

    private static string Normalize(string path)
    {
        List<string> segments = [];
        foreach (string segment in path.Split('/'))
        {
            if (string.Equals(segment, "..", StringComparison.Ordinal) && segments.Count > 0)
            {
                segments.RemoveAt(segments.Count - 1);
            }
            else if (!string.Equals(segment, ".", StringComparison.Ordinal))
            {
                segments.Add(segment);
            }
        }

        return string.Join('/', segments);
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static HashSet<string> RelativeFiles(string directory) =>
        Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Relative(directory, file))
            .ToHashSet(StringComparer.Ordinal);

    private static bool IsCompilerGenerated(Type type) =>
        type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ||
        type.Name.Contains('<', StringComparison.Ordinal);

    private static string? Attribute(XElement element, string name) => (string?)element.Attribute(name);

    private static string[] Split(string? value) =>
        value?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static int Line(XElement element) => ((IXmlLineInfo)element).LineNumber;

    private static bool IsBanned(string id) =>
        BannedPackages.Any(
            banned => string.Equals(id, banned, StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(banned + ".", StringComparison.OrdinalIgnoreCase)
        );

    private static bool IsVersionMetadata(string name) =>
        string.Equals(name, "Version", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "VersionOverride", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(?:DateTime|DateTimeOffset)\s*\.\s*(?:Now|UtcNow)\b")]
    private static partial Regex ClockPattern();

    [GeneratedRegex(
        @"\bnew\s+(?:global\s*::\s*)?(?:System\s*\.\s*Net\s*\.\s*Http\s*\.\s*)?HttpClient\s*[({]|\bHttpClient\s*\??\s+\w+\s*=\s*new\s*\("
    )]
    private static partial Regex HttpClientPattern();

    [GeneratedRegex(@"\bEnableRetryOnFailure\s*\(")]
    private static partial Regex RetryPattern();

    [GeneratedRegex(@"\.\s*ILike\s*\(")]
    private static partial Regex ILikePattern();

    [GeneratedRegex(@"\bAllowAnyOrigin\s*\(")]
    private static partial Regex AnyOriginPattern();

    [GeneratedRegex(@"\b(?:IMemoryCache|IDistributedCache)\b")]
    private static partial Regex CachePattern();

    [GeneratedRegex("`(?<value>[^`]+)`")]
    private static partial Regex InlineCodePattern();

    [GeneratedRegex(@"\]\((?<value>[^)\s]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._/\-]+\z")]
    private static partial Regex PathCharactersPattern();
}
