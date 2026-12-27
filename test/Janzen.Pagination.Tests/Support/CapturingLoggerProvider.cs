using Microsoft.Extensions.Logging;

using System.Collections.Concurrent;

namespace Janzen.Pagination.Tests.Support;

public sealed record LogEntry(string Category, LogLevel Level, EventId Event, string Message, Exception? Exception);

/// <summary>Keeps every log entry it is handed, so a test can read what a real <see cref="ILoggerFactory" /> let through.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider {

	/// <summary>Concurrent, because a host goes on logging a request after the client has its response.</summary>
	public ConcurrentQueue<LogEntry> Entries { get; } = [];

	public ILogger CreateLogger(string categoryName) { return new Logger(categoryName, Entries); }

	public void Dispose() { }

	private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger {

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull { return null; }

		public bool IsEnabled(LogLevel logLevel) { return true; }

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
			entries.Enqueue(new LogEntry(category, logLevel, eventId, formatter(state, exception), exception));
		}

	}

}
