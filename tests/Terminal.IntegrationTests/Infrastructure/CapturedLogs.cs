using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Terminal.IntegrationTests.Infrastructure;

public sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<string> entries = new();
    private readonly List<(Func<string, bool> Match, TaskCompletionSource<string> Found)> waiters = [];
    private readonly Lock gate = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

    public IReadOnlyList<string> Snapshot() => [.. entries];

    public void Dispose()
    {
    }

    public Task<string> WaitForAsync(Func<string, bool> match, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (entries.FirstOrDefault(match) is { } existing)
            {
                return Task.FromResult(existing);
            }

            var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((match, found));
            return found.Task.WaitAsync(cancellationToken);
        }
    }

    private void Add(string entry)
    {
        lock (gate)
        {
            entries.Enqueue(entry);
            foreach (var waiter in waiters.Where(w => w.Match(entry)).ToList())
            {
                waiter.Found.TrySetResult(entry);
                waiters.Remove(waiter);
            }
        }
    }

    private sealed class CapturingLogger(CapturedLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            owner.Add($"{formatter(state, exception)}{Environment.NewLine}{exception}");
    }
}
