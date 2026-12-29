using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;

namespace PatientBooking.ConformanceTests;

// The built API as a child process, so a test sees what a deployed client sees.
public sealed partial class ApiProcess : IAsyncDisposable
{
    private const int OutputLineLimit = 200;

    private static readonly TimeSpan MigrationTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReadyPollInterval = TimeSpan.FromMilliseconds(200);

    // Only what the runtime needs, so a developer's ASPNETCORE_, proxy, or connection variables never reach the API.
    private static readonly string[] InheritedVariables =
    [
        "PATH",
        "PATHEXT",
        "SystemRoot",
        "SystemDrive",
        "windir",
        "TEMP",
        "TMP",
        "TMPDIR",
        "HOME",
        "USERPROFILE",
        "LOCALAPPDATA",
        "APPDATA",
        "ProgramData",
        "ProgramFiles",
        "DOTNET_ROOT",
        "DOTNET_ROOT_X64",
        "LANG",
        "LC_ALL",
    ];

    private readonly Process process;
    private readonly Queue<string> output = new();
    private readonly Lock outputLock = new();
    private readonly TaskCompletionSource<Uri> listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool disposed;

    private ApiProcess(ProcessStartInfo startInfo)
    {
        process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, line) => Capture(line.Data);
        process.ErrorDataReceived += (_, line) => Capture(line.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public Uri BaseAddress { get; private set; } = null!;

    private string OutputTail
    {
        get
        {
            lock (outputLock)
            {
                return string.Join(Environment.NewLine, output);
            }
        }
    }

    // Runs the same binary in its migration mode and waits for it to exit.
    public static async Task MigrateAsync(
        IReadOnlyDictionary<string, string> settings,
        string workingDirectory,
        CancellationToken ct
    )
    {
        await using ApiProcess migrator = new(CreateStartInfo(settings, workingDirectory, ["--migrate"]));
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MigrationTimeout);
        try
        {
            await migrator.process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException ex)
        {
            throw migrator.Failure("The migration did not finish in time.", ex);
        }

        if (migrator.process.ExitCode != 0)
        {
            throw migrator.Failure($"The migration exited with code {migrator.process.ExitCode}.");
        }
    }

    // Returns once /health/ready answers 200. Port 0 lets the OS pick, so two instances never collide.
    public static async Task<ApiProcess> StartAsync(
        IReadOnlyDictionary<string, string> settings,
        string workingDirectory,
        CancellationToken ct
    )
    {
        ApiProcess api = new(CreateStartInfo(settings, workingDirectory, ["--urls", "http://127.0.0.1:0"]));
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StartTimeout);
        try
        {
            api.BaseAddress = await api.WaitForAddressAsync(timeout.Token);
            await api.WaitForReadyAsync(timeout.Token);
            return api;
        }
        catch (Exception ex)
        {
            await api.DisposeAsync();
            throw api.Failure("The API did not become ready.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It exited between the check and the kill.
        }

        // Also drains the redirected streams, and releases the file locks before the temp directory goes.
        await process.WaitForExitAsync(CancellationToken.None);
        process.Dispose();
    }

    private static ProcessStartInfo CreateStartInfo(
        IReadOnlyDictionary<string, string> settings,
        string workingDirectory,
        string[] arguments
    )
    {
        string assemblyPath = ApiAssemblyPath();
        ProcessStartInfo startInfo = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            // Logs/ is relative to the working directory, while appsettings.json sits beside the assembly.
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (
            string argument in (string[])[assemblyPath, "--contentRoot", Path.GetDirectoryName(assemblyPath)!, .. arguments]
        )
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Clear();
        foreach (string name in InheritedVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                startInfo.Environment[name] = value;
            }
        }

        foreach ((string name, string value) in settings)
        {
            startInfo.Environment[name] = value;
        }

        // A crashed or killed test host must not leave the API running.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            startInfo.KillOnParentExit = true;
        }

        return startInfo;
    }

    private static string ApiAssemblyPath()
    {
        string path = Path.GetFullPath(
            typeof(ApiProcess)
                .Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => string.Equals(attribute.Key, "ApiAssemblyPath", StringComparison.Ordinal))
                .Value!
        );

        return File.Exists(path) ? path : throw new FileNotFoundException("Build PatientBooking.Api first.", path);
    }

    [GeneratedRegex("""Now listening on: "?(?<address>http://[^\s"]+)""", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ListeningPattern();

    private void Capture(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (outputLock)
        {
            output.Enqueue(line);
            if (output.Count > OutputLineLimit)
            {
                output.Dequeue();
            }
        }

        if (ListeningPattern().Match(line) is { Success: true } match)
        {
            listening.TrySetResult(new Uri(match.Groups["address"].Value));
        }
    }

    private async Task<Uri> WaitForAddressAsync(CancellationToken ct)
    {
        Task exited = process.WaitForExitAsync(ct);
        Task first = await Task.WhenAny(listening.Task, exited);
        await first;
        return listening.Task.IsCompletedSuccessfully
            ? await listening.Task
            : throw new InvalidOperationException($"The API exited with code {process.ExitCode}.");
    }

    private async Task WaitForReadyAsync(CancellationToken ct)
    {
        using SocketsHttpHandler handler = new() { UseProxy = false };
        using HttpClient client = new(handler, disposeHandler: false) { BaseAddress = BaseAddress };
        while (true)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return;
            }

            await Task.Delay(ReadyPollInterval, ct);
        }
    }

    // The captured output is the only evidence of a startup failure in CI.
    private InvalidOperationException Failure(string message, Exception? inner = null) =>
        new($"{message}{Environment.NewLine}Last API output:{Environment.NewLine}{OutputTail}", inner);
}
