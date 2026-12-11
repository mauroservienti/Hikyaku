using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Runs the built Hikyaku application as a separate process with <c>--setup-and-run</c>, configured only through
/// environment variables, as in a container. Its console output is kept, so tests can check what it logged.
/// </summary>
sealed class HikyakuProcess : IAsyncDisposable
{
    static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// On SQL Server, SQL Persistence's saga scripts deadlock when several setups run at once, even in different
    /// schemas. Production runs one setup at a time, so the tests do too.
    /// </summary>
    static readonly SemaphoreSlim SqlServerSetup = new(1, 1);

    // Set by the project file: Hikyaku's own build output, see the comment there
    static readonly string HikyakuPath = typeof(HikyakuProcess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "HikyakuPath").Value!;

    const string ListeningMessage = "Now listening on: ";
    const string UnsubscribeCommand = "--unsubscribe";

    /// <summary>Runs <c>--unsubscribe</c> to the end, and returns its exit code.</summary>
    public static Task<(int ExitCode, string Output)> Unsubscribe(IReadOnlyDictionary<string, string> environment) =>
        Run(environment, UnsubscribeCommand);

    readonly Process process;
    bool holdsSetupLock;
    bool disposed;
    readonly ConcurrentQueue<string> output = new();
    readonly TaskCompletionSource<Uri> listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    HikyakuProcess(Process process) => this.process = process;

    /// <summary>Where Hikyaku listens, for its API.</summary>
    public Uri Url { get; private set; } = null!;

    public string Output => string.Join(Environment.NewLine, output);

    /// <summary>Runs a command that exits by itself, such as <c>--setup</c>, to the end.</summary>
    public static async Task<(int ExitCode, string Output)> Run(IReadOnlyDictionary<string, string> environment, string command)
    {
        await using var hikyaku = await Start(environment, command, waitUntilHealthy: false);
        using var timeout = new CancellationTokenSource(StartTimeout);
        await hikyaku.process.WaitForExitAsync(timeout.Token);
        hikyaku.ReleaseSetupLock();
        // The output is read asynchronously, and complete once the process has exited and the streams are closed
        await hikyaku.process.WaitForExitAsync(CancellationToken.None);
        return (hikyaku.process.ExitCode, hikyaku.Output);
    }

    public static async Task<HikyakuProcess> Start(IReadOnlyDictionary<string, string> environment, string command = "--setup-and-run", bool waitUntilHealthy = true)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(HikyakuPath),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(HikyakuPath);
        startInfo.ArgumentList.Add(command);

        // Only the variables the test sets, not ones the developer may have exported for local runs
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("HIKYAKU_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        // Port 0 lets the OS pick a free port when Kestrel binds, and Hikyaku logs which one. Picking one here and
        // passing it on would leave a window in which another test could take it.
        startInfo.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Production";
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // Debug level, so the check that nothing logs a secret covers every message
        startInfo.Environment["Logging__LogLevel__Default"] = "Debug";

        var hikyaku = new HikyakuProcess(new Process { StartInfo = startInfo });
        if (command.Contains("setup", StringComparison.OrdinalIgnoreCase)
            && environment.TryGetValue("HIKYAKU_STORAGETYPE", out var storageType)
            && storageType.Equals("SQLServer", StringComparison.OrdinalIgnoreCase))
        {
            await SqlServerSetup.WaitAsync();
            hikyaku.holdsSetupLock = true;
        }

        hikyaku.process.OutputDataReceived += (_, e) => hikyaku.Append(e.Data);
        hikyaku.process.ErrorDataReceived += (_, e) => hikyaku.Append(e.Data);
        hikyaku.process.Start();
        hikyaku.process.BeginOutputReadLine();
        hikyaku.process.BeginErrorReadLine();

        if (!waitUntilHealthy)
        {
            return hikyaku;
        }

        try
        {
            await hikyaku.WaitUntilHealthy();
            hikyaku.ReleaseSetupLock();
            hikyaku.Url = await hikyaku.listening.Task;
        }
        catch
        {
            await hikyaku.DisposeAsync();
            throw;
        }

        return hikyaku;
    }

    void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        output.Enqueue(line);

        var listeningAt = line.IndexOf(ListeningMessage, StringComparison.Ordinal);
        if (listeningAt >= 0 && Uri.TryCreate(line[(listeningAt + ListeningMessage.Length)..].Trim(), UriKind.Absolute, out var url))
        {
            listening.TrySetResult(url);
        }
    }

    // The health endpoint answers once the web server is listening, which is after the NServiceBus endpoint has
    // started and subscribed to the events.
    async Task WaitUntilHealthy()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow + StartTimeout;

        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"Hikyaku exited with code {process.ExitCode}:{Environment.NewLine}{Output}");
            }

            if (!listening.Task.IsCompleted)
            {
                await Task.Delay(200);
                continue;
            }

            try
            {
                var health = new Uri(await listening.Task, "/health");
                using var response = await client.GetAsync(health);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException)
            {
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"Hikyaku didn't become healthy within {StartTimeout}:{Environment.NewLine}{Output}");
    }

    /// <summary>Lets the next setup start: this one is done, or failed.</summary>
    void ReleaseSetupLock()
    {
        if (holdsSetupLock)
        {
            holdsSetupLock = false;
            SqlServerSetup.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        // A scenario stops Hikyaku early to run another command, then disposes it again at the end
        if (disposed)
        {
            return;
        }

        disposed = true;
        ReleaseSetupLock();
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        process.Dispose();
    }
}
