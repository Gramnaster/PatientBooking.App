using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace PatientBooking.Api.Tests;

// Plain-xUnit golden files: Snapshots/<name>.verified.txt beside the sources; UPDATE_SNAPSHOTS=1 rewrites them.
internal static class GoldenFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void AssertMatches(string name, string actual, [CallerFilePath] string callerFile = "")
    {
        string directory = Path.Combine(Path.GetDirectoryName(callerFile)!, "Snapshots");
        string path = Path.Combine(directory, name + ".verified.txt");
        string normalized = actual.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n') + "\n";

        if (Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, normalized, Utf8NoBom);
            return;
        }

        string? expected = File.Exists(path)
            ? File.ReadAllText(path, Utf8NoBom).Replace("\r\n", "\n", StringComparison.Ordinal)
            : null;
        if (!string.Equals(expected, normalized, StringComparison.Ordinal))
        {
            Assert.Fail(
                $"Snapshot mismatch: {path}\n--- expected ---\n{expected ?? "<missing file>"}\n--- actual ---\n{normalized}\n"
                    + "Rerun with UPDATE_SNAPSHOTS=1 to accept the new output."
            );
        }
    }
}
