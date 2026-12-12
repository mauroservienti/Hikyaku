using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Hikyaku.ApiTests;

/// <summary>What Hikyaku logs, for tests that check what an operator would read.</summary>
sealed class CapturedLogs : ILoggerProvider
{
    readonly ConcurrentQueue<Entry> entries = new();

    public IReadOnlyList<Entry> Entries => [.. entries];

    /// <summary>Waits for an entry that matches, since some come from background services.</summary>
    public async Task<Entry?> WaitFor(Func<Entry, bool> match, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            var entry = entries.FirstOrDefault(match);
            if (entry is not null)
            {
                return entry;
            }

            await Task.Delay(50);
        }

        return null;
    }

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, entries);

    public void Dispose()
    {
    }

    public sealed record Entry(string Category, LogLevel Level, string Message);

    sealed class Logger(string category, ConcurrentQueue<Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                entries.Enqueue(new Entry(category, logLevel, formatter(state, exception)));
            }
        }
    }
}
