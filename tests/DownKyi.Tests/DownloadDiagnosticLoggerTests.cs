using System.Text.RegularExpressions;
using DownKyi.Domain.Downloads;
using DownKyi.Services.Download;
using Microsoft.Extensions.Logging;

namespace DownKyi.Tests;

public sealed class DownloadDiagnosticLoggerTests
{
    [Fact]
    public void AriaTransfersKeepStableDownloadIdentityAcrossBackendRestarts()
    {
        using var settings = new TestSettingsStore();
        var recordingLogger = new RecordingLogger<DownloadDiagnosticLogger>();
        var logger = new DownloadDiagnosticLogger(recordingLogger);
        var taskId = new DownloadTaskId("persistent-download-task");

        logger.LogAriaTaskStart(
            "aria2-local",
            taskId,
            "first-aria-gid",
            1,
            settings.Store.Current.Network);
        logger.LogAriaTaskStart(
            "aria2-local",
            taskId,
            "second-aria-gid",
            1,
            settings.Store.Current.Network);

        var identities = recordingLogger.Messages
            .Select(message => Regex.Match(
                message,
                "task=(?<task>[0-9A-F]+); transfer=(?<transfer>[0-9A-F]+);"))
            .ToArray();
        Assert.All(identities, match => Assert.True(match.Success));
        Assert.Equal(identities[0].Groups["task"].Value, identities[1].Groups["task"].Value);
        Assert.NotEqual(
            identities[0].Groups["transfer"].Value,
            identities[1].Groups["transfer"].Value);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
