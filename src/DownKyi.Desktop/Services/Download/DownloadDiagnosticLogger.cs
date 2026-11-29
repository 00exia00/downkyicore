using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DownKyi.Application.Diagnostics;
using DownKyi.Core.Aria2cNet.Server;
using DownKyi.Core.Settings;
using DownKyi.Core.Utils;
using DownKyi.Domain.Downloads;
using Microsoft.Extensions.Logging;

namespace DownKyi.Services.Download;

internal sealed class DownloadDiagnosticLogger
{
    private static readonly TimeSpan SpeedLogInterval = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSpeedLogTimes = new();
    private readonly ILogger<DownloadDiagnosticLogger> _logger;

    public DownloadDiagnosticLogger(ILogger<DownloadDiagnosticLogger> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void LogAriaServerConfig(
        string source,
        AriaConfig config,
        NetworkApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _logger.LogInformationMessage(
            $"source={source}; Aria config " +
            $"highSpeed={IsHighSpeedEnabled(settings)}; " +
            $"maxTasks={config.MaxConcurrentDownloads}; " +
            $"split={config.Split}; " +
            $"maxConnectionPerServer={config.MaxConnectionPerServer}; " +
            $"minSplitSize={config.MinSplitSize}MB; " +
            $"globalLimit={FormatLimit(config.MaxOverallDownloadLimit)}; " +
            $"taskLimit={FormatLimit(config.MaxDownloadLimit)}; " +
            $"fileAllocation={config.FileAllocation}");
    }

    public void LogAriaTaskStart(
        string source,
        DownloadTaskId downloadTaskId,
        string? gid,
        int urlCount,
        NetworkApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(downloadTaskId);
        ArgumentNullException.ThrowIfNull(settings);
        var taskId = GetSafeId(downloadTaskId.Value);
        var transferId = GetSafeId(gid);
        using var scope = _logger.BeginOperationScope(transferId, taskId);
        _logger.LogInformationMessage(
            $"source={source}; Aria task started " +
            $"task={taskId}; " +
            $"transfer={transferId}; " +
            $"highSpeed={IsHighSpeedEnabled(settings)}; " +
            $"urlCount={urlCount}; " +
            $"split={settings.AriaSplit}; " +
            $"maxConnectionPerServer={settings.AriaMaxConnectionPerServer}; " +
            $"minSplitSize={settings.AriaMinSplitSize}MB; " +
            $"globalLimit={settings.AriaMaxOverallDownloadLimit}KB/s; " +
            $"taskLimit={settings.AriaMaxDownloadLimit}KB/s");
    }

    public void LogBuiltInTaskStart(
        string source,
        DownloadTaskId downloadTaskId,
        string transferIdentity,
        int urlCount,
        int chunkCount,
        int parallelCount,
        NetworkApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(downloadTaskId);
        ArgumentNullException.ThrowIfNull(settings);
        var safeTaskId = GetSafeId(downloadTaskId.Value);
        var transferId = GetSafeId(transferIdentity);
        using var scope = _logger.BeginOperationScope(transferId, safeTaskId);
        _logger.LogInformationMessage(
            $"source={source}; Built-in task started " +
            $"task={safeTaskId}; " +
            $"transfer={transferId}; " +
            $"highSpeed={IsHighSpeedEnabled(settings)}; " +
            $"urlCount={urlCount}; " +
            $"chunkCount={chunkCount}; " +
            $"parallelCount={parallelCount}");
    }

    public void LogSpeed(
        string source,
        DownloadTaskId downloadTaskId,
        string transferIdentity,
        long completedLength,
        long totalLength,
        long bytesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(downloadTaskId);
        var key = $"{source}:{transferIdentity}";
        var now = DateTimeOffset.UtcNow;

        if (_lastSpeedLogTimes.TryGetValue(key, out var last) && now - last < SpeedLogInterval)
        {
            return;
        }

        _lastSpeedLogTimes[key] = now;
        var safeTaskId = GetSafeId(downloadTaskId.Value);
        var transferId = GetSafeId(transferIdentity);
        using var scope = _logger.BeginOperationScope(transferId, safeTaskId);
        _logger.LogInformationMessage(
            $"source={source}; Download speed " +
            $"task={safeTaskId}; " +
            $"transfer={transferId}; " +
            $"speed={Format.FormatSpeedWithBandwidth(bytesPerSecond)}; " +
            $"progress={Format.FormatFileSize(completedLength)}/{Format.FormatFileSize(totalLength)}");
    }

    private static bool IsHighSpeedEnabled(NetworkApplicationSettings settings)
    {
        return settings.HighSpeedDownloadMode == AllowStatus.Yes;
    }

    private static string FormatLimit(long bytesPerSecond)
    {
        return bytesPerSecond <= 0 ? "unlimited" : Format.FormatSpeedWithBandwidth(bytesPerSecond);
    }

    internal static string GetSafeId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash, 0, 6);
    }
}
