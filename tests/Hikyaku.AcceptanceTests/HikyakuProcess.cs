using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Runs the built Hikyaku application as a separate process with <c>--setup-and-run</c>, configured only through
/// environment variables, as in a container. Its console output is kept, so tests can check what it logged.
/// </summary>
sealed class HikyakuProcess : IAsyncDisposable
{
    static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    // Set by the project file: Hikyaku's own build output, see the comment there
    static readonly string HikyakuPath = typeof(HikyakuProcess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "HikyakuPath").Value!;

    readonly Process process;
    readonly ConcurrentQueue<string> output = new();

    HikyakuProcess(Process process) => this.process = process;

    public string Output => string.Join(Environment.NewLine, output);

    public static async Task<HikyakuProcess> Start(IReadOnlyDictionary<string, string> environment)
    {
        var url = new Uri($"http://127.0.0.1:{FreePort()}");

        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(HikyakuPath),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(HikyakuPath);
        startInfo.ArgumentList.Add("--setup-and-run");

        // Only the variables the test sets, not ones the developer may have exported for local runs
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("HIKYAKU_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        startInfo.Environment["ASPNETCORE_URLS"] = url.ToString();
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Production";
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // Debug level, so the check that nothing logs a secret covers every message
        startInfo.Environment["Logging__LogLevel__Default"] = "Debug";

        var hikyaku = new HikyakuProcess(new Process { StartInfo = startInfo });
        hikyaku.process.OutputDataReceived += (_, e) => hikyaku.Append(e.Data);
        hikyaku.process.ErrorDataReceived += (_, e) => hikyaku.Append(e.Data);
        hikyaku.process.Start();
        hikyaku.process.BeginOutputReadLine();
        hikyaku.process.BeginErrorReadLine();

        try
        {
            await hikyaku.WaitUntilHealthy(new Uri(url, "/health"));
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
        if (line is not null)
        {
            output.Enqueue(line);
        }
    }

    // The health endpoint answers once the web server is listening, which is after the NServiceBus endpoint has
    // started and subscribed to the events.
    async Task WaitUntilHealthy(Uri health)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow + StartTimeout;

        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"Hikyaku exited with code {process.ExitCode}:{Environment.NewLine}{Output}");
            }

            try
            {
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

    static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        process.Dispose();
    }
}
