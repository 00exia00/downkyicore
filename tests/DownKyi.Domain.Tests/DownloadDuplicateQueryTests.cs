using System.Collections.Immutable;
using DownKyi.Domain.Downloads;

namespace DownKyi.Domain.Tests;

public sealed class DownloadDuplicateQueryTests
{
    [Theory]
    [InlineData(true, false, 64, "HEVC", 30280, true)]
    [InlineData(true, false, 80, "AVC", 30232, true)]
    [InlineData(false, true, 80, "AVC", 30232, true)]
    [InlineData(false, true, 64, "HEVC", 30280, true)]
    [InlineData(false, false, 64, "HEVC", 30232, true)]
    public void MediaQualitiesDoNotChangeDuplicateIdentity(
        bool audio, bool video, int quality, string codec, int audioQuality, bool expected)
    {
        var media = new DownloadMediaIdentity("BV-same", 20, 30, 40, 1, 1);
        var assets = new Dictionary<string, bool>
        {
            ["downloadAudio"] = audio,
            ["downloadVideo"] = video,
            ["downloadSubtitle"] = true
        }.ToImmutableDictionary(StringComparer.Ordinal);
        var query = CreateQuery(media) with { RequestedAssets = assets };

        Assert.Equal(expected, query.Matches(media, quality, codec, new DownloadQuality(audioQuality, "fixture"), assets));
    }

    [Fact]
    public void RequestedContentEqualityCoversEverySelectionAndRejectsEachMutatedSelection()
    {
        var media = new DownloadMediaIdentity("BV-same", 20, 30, 40, 1, 1);
        string[] keys = ["downloadAudio", "downloadVideo", "downloadDanmaku", "downloadSubtitle", "downloadCover"];
        for (var requestedMask = 0; requestedMask < 32; requestedMask++)
        {
            var requested = keys.Select((key, bit) => KeyValuePair.Create(key, (requestedMask & (1 << bit)) != 0))
                .ToImmutableDictionary(StringComparer.Ordinal);
            var query = CreateQuery(media) with { RequestedAssets = requested };
            for (var candidateMask = 0; candidateMask < 32; candidateMask++)
            {
                var candidate = keys.Select((key, bit) => KeyValuePair.Create(key, (candidateMask & (1 << bit)) != 0))
                    .ToImmutableDictionary(StringComparer.Ordinal);
                var task = DownloadTask.Create(new DownloadTaskId("content-state"), CreateTask(media).Metadata,
                    new DownloadPlan(candidate, [], 0), new DownloadOutput("output", null), DateTimeOffset.UnixEpoch);

                Assert.Equal(requestedMask == candidateMask, query.Matches(task));
            }
        }
    }

    [Fact]
    public void CidRemainsAuthoritativeWhenLegacyMetadataIsIncomplete()
    {
        var query = CreateQuery(new DownloadMediaIdentity("BV-request", 20, 30, 40, 2, 2));
        var task = CreateTask(new DownloadMediaIdentity(string.Empty, 0, 30, 0, 1, 0));

        Assert.True(query.Matches(task));
    }

    [Fact]
    public void IdentityFallbackUsesPageAndOrderToSeparateParts()
    {
        var query = CreateQuery(new DownloadMediaIdentity("BV-same", 20, 0, 0, 2, 2));
        var task = CreateTask(new DownloadMediaIdentity("bv-SAME", 20, 0, 0, 1, 1));

        Assert.False(query.Matches(task));
    }

    [Fact]
    public void QualityAndCodecDifferencesRemainDuplicates()
    {
        var media = new DownloadMediaIdentity("BV-same", 20, 30, 40, 1, 1);
        var task = CreateTask(media);

        Assert.True(CreateQuery(media, resolutionId: 64).Matches(task));
        Assert.True(CreateQuery(media, videoCodec: "HEVC").Matches(task));
        Assert.True(CreateQuery(media, audioCodec: new DownloadQuality(30232, "132K")).Matches(task));
    }

    [Fact]
    public void NonDashQueryPreservesLegacyBehaviorAndIgnoresAudioCodec()
    {
        var media = new DownloadMediaIdentity("BV-same", 20, 30, 40, 1, 1);
        var query = CreateQuery(
            media,
            audioCodec: new DownloadQuality(30232, "132K"),
            matchAudioCodec: false);

        Assert.True(query.Matches(CreateTask(media)));
    }

    private static DownloadDuplicateQuery CreateQuery(
        DownloadMediaIdentity media,
        int resolutionId = 80,
        string videoCodec = "AVC",
        DownloadQuality? audioCodec = null,
        bool matchAudioCodec = true)
    {
        return new DownloadDuplicateQuery(
            media,
            resolutionId,
            videoCodec,
            audioCodec ?? new DownloadQuality(30280, "192K"),
            matchAudioCodec);
    }

    private static DownloadTask CreateTask(DownloadMediaIdentity media)
    {
        return DownloadTask.Create(
            new DownloadTaskId("task"),
            new DownloadTaskMetadata(
                media,
                "main",
                "page",
                "00:10",
                "AVC",
                new DownloadQuality(80, "1080P"),
                new DownloadQuality(30280, "192K"),
                string.Empty,
                string.Empty,
                0),
            new DownloadPlan([], [], 0),
            new DownloadOutput("output", null),
            DateTimeOffset.UnixEpoch);
    }
}
