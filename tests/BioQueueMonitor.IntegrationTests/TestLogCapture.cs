using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace BioQueueMonitor.IntegrationTests;

/// <summary>
/// Minimal in-memory <see cref="ILoggerProvider"/> for asserting on structured log output in
/// HTTP-level tests — parity for pytest's <c>caplog</c> fixture used by
/// `tests/test_api_endpoints.py::test_poll_now_logs_actor` and the actor-audit-log assertions in
/// `tests/test_config_endpoints.py` (`test_test_connection_logs_actor`, `test_delete_override_logs_actor`).
/// Register via <c>factory.WithWebHostBuilder(b =&gt; b.ConfigureLogging(l =&gt; l.AddProvider(capture)))</c>
/// on a per-test factory instance so captured entries never leak between tests.
/// </summary>
internal sealed class TestLogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<string> messages = new();

    public IReadOnlyCollection<string> Messages => messages;

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(TestLogCapture owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            owner.messages.Enqueue(formatter(state, exception));
    }
}
