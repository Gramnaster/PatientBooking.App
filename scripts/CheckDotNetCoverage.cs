// Prints a Markdown coverage summary from one Cobertura report; it enforces no threshold.
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

#pragma warning disable MA0048 // A file-based app is named for its command, not the generated Program class.

if (args is not [var reportPath])
{
    await Console.Error.WriteLineAsync("usage: dotnet run scripts/CheckDotNetCoverage.cs -- <report.cobertura.xml>");
    return 1;
}

try
{
    var summary = Summarize(Load(reportPath));
    await Console.Out.WriteAsync(summary);

    if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summaryPath)
        await File.AppendAllTextAsync(summaryPath, summary);

    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
{
    await Console.Error.WriteLineAsync($"Cannot summarize coverage from '{reportPath}': {ex.Message}");
    return 1;
}

static XDocument Load(string path)
{
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
    using var stream = File.OpenRead(path);
    using var reader = XmlReader.Create(stream, settings);
    return XDocument.Load(reader);
}

static string Summarize(XDocument report)
{
    if (report.Root is not { Name.LocalName: "coverage" } root)
        throw new InvalidDataException("not a Cobertura report");

    var table = new StringBuilder("## Code coverage\n\n| Assembly | Line | Branch |\n| --- | ---: | ---: |\n");
    (int CoveredLines, int Lines, int CoveredBranches, int Branches) total = default;

    var assemblies = root
        .Descendants("package")
        .GroupBy(package => Required(package, "name"), StringComparer.Ordinal)
        .Where(group => !group.Key.EndsWith("Tests", StringComparison.Ordinal))
        .OrderBy(group => group.Key, StringComparer.Ordinal);

    foreach (var assembly in assemblies)
    {
        var counts = Count(assembly);
        if (counts.Lines == 0)
            continue;

        AppendRow(table, assembly.Key, counts);
        total = Add(total, counts);
    }

    if (total.Lines == 0)
        throw new InvalidDataException("no production code in the report");

    AppendRow(table, "**Total**", total);
    return table.Append('\n').ToString();
}

// A source line repeats across methods and compiler-generated classes, so count each one once.
static (int CoveredLines, int Lines, int CoveredBranches, int Branches) Count(IEnumerable<XElement> packages)
{
    var lines = new Dictionary<(string File, int Number), (int Hit, int CoveredBranches, int Branches)>();

    foreach (var type in packages.Descendants("class"))
    {
        var file = Required(type, "filename").Replace('\\', '/');
        if (IsExcluded(file))
            continue;

        foreach (var line in type.Descendants("line"))
        {
            var key = (file, Number(Required(line, "number")));
            var seen = lines.GetValueOrDefault(key);
            var (coveredBranches, branches) = Branches(line);
            var hit = Required(line, "hits") is "0" ? 0 : 1;

            lines[key] =
                (Math.Max(seen.Hit, hit), Math.Max(seen.CoveredBranches, coveredBranches), Math.Max(
                    seen.Branches,
                    branches
                ));
        }
    }

    return lines.Values.Aggregate(
        default((int, int, int, int)),
        (sum, line) => Add(sum, (line.Hit, 1, line.CoveredBranches, line.Branches))
    );
}

static (int CoveredLines, int Lines, int CoveredBranches, int Branches) Add(
    (int CoveredLines, int Lines, int CoveredBranches, int Branches) left,
    (int CoveredLines, int Lines, int CoveredBranches, int Branches) right
) =>
    (left.CoveredLines + right.CoveredLines, left.Lines + right.Lines, left.CoveredBranches + right.CoveredBranches, left.Branches + right.Branches);

static bool IsExcluded(string file) =>
    file.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || $"/{file}".Contains(
        "/obj/",
        StringComparison.OrdinalIgnoreCase
    ) || $"/{file}".Contains("/Migrations/", StringComparison.OrdinalIgnoreCase);

// Reads "50% (1/2)"; lines without branches carry no condition-coverage attribute.
static (int Covered, int Total) Branches(XElement line)
{
    if (line.Attribute("condition-coverage")?.Value is not { } value)
        return (0, 0);

    return value.Split('(', '/', ')') is [_, var covered, var total, _]
        ? (Number(covered), Number(total))
        : throw new InvalidDataException($"unreadable condition-coverage '{value}'");
}

static string Required(XElement element, string name) =>
    element.Attribute(name)?.Value ??
        throw new InvalidDataException($"<{element.Name.LocalName}> has no '{name}' attribute");

static int Number(string value) =>
    int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number
        : throw new InvalidDataException($"'{value}' is not a count");

static void AppendRow(
    StringBuilder table,
    string name,
    (int CoveredLines, int Lines, int CoveredBranches, int Branches) counts
) =>
    table.Append(CultureInfo.InvariantCulture, $"| {name} | {Percent(counts.CoveredLines, counts.Lines)} ").Append(
        CultureInfo.InvariantCulture,
        $"| {Percent(counts.CoveredBranches, counts.Branches)} |\n"
    );

static string Percent(int covered, int total) =>
    total == 0
        ? "n/a"
        : string.Create(CultureInfo.InvariantCulture, $"{100d * covered / total:F1}% ({covered}/{total})");
