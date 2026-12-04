using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace InterviewScheduler.Tests;

public sealed record LogEntry(
    string Category, LogLevel Level, int EventId, string Message, string? Exception, IReadOnlyDictionary<string, object?> Scopes)
{
    /// <summary>Everything a log sink would write: the message and the full exception, inner exceptions included.</summary>
    public string FullText => Exception is null ? Message : Message + Environment.NewLine + Exception;
}

/// <summary>Captures every log written by the app under test, with its scope values (such as CorrelationId).</summary>
public sealed class TestLogSink : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public IReadOnlyList<LogEntry> WithEventId(int eventId) => Entries.Where(e => e.EventId == eventId).ToList();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class Logger(string category, TestLogSink sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => sink._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var scopes = new Dictionary<string, object?>();
            sink._scopes.ForEachScope((scope, values) =>
            {
                if (scope is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    foreach (var (key, value) in pairs)
                    {
                        values[key] = value;
                    }
                }
                else if (scope is IEnumerable<KeyValuePair<string, object>> objectPairs)
                {
                    foreach (var (key, value) in objectPairs)
                    {
                        values[key] = value;
                    }
                }
            }, scopes);

            sink._entries.Enqueue(new LogEntry(category, logLevel, eventId.Id, formatter(state, exception), exception?.ToString(), scopes));
        }
    }
}
