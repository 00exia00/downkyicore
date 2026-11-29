using DownKyi.Domain.Downloads;
using Microsoft.Data.Sqlite;

namespace DownKyi.Infrastructure.Downloads;

public sealed partial class SqliteDownloadTaskStore
{
    private const string MediaCandidatesCte = """
        WITH media_candidates(id) AS (
            SELECT id FROM download_base
            WHERE @has_cid = 1 AND cid = @cid
            UNION
            SELECT id FROM download_base
            WHERE @has_episode_id = 1 AND (@has_cid = 0 OR cid <= 0)
                AND episode_id = @episode_id
            UNION
            SELECT id FROM download_base
            WHERE @has_bvid = 1 AND (@has_cid = 0 OR cid <= 0)
                AND bvid = @bvid COLLATE NOCASE
            UNION
            SELECT id FROM download_base
            WHERE @has_avid = 1 AND (@has_cid = 0 OR cid <= 0)
                AND avid = @avid
        )
        """;

    public async Task<DownloadDuplicateMatches> FindDuplicatesAsync(
        DownloadDuplicateQuery duplicateQuery,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(duplicateQuery);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var activeIds = await ReadDuplicateCandidateIdsAsync(
            connection,
            completed: false,
            duplicateQuery,
            cancellationToken).ConfigureAwait(false);
        var active = await FindFirstMatchingAsync(
            activeIds,
            duplicateQuery,
            cancellationToken).ConfigureAwait(false);

        var completedIds = await ReadDuplicateCandidateIdsAsync(
            connection,
            completed: true,
            duplicateQuery,
            cancellationToken).ConfigureAwait(false);
        var completed = await FindFirstMatchingAsync(
            completedIds,
            duplicateQuery,
            cancellationToken).ConfigureAwait(false);

        return new DownloadDuplicateMatches(active, completed);
    }

    private async Task<DownloadTask?> FindFirstMatchingAsync(
        IReadOnlyList<DownloadTaskId> candidateIds,
        DownloadDuplicateQuery duplicateQuery,
        CancellationToken cancellationToken)
    {
        foreach (var candidateId in candidateIds)
        {
            var candidate = await FindAsync(candidateId, cancellationToken).ConfigureAwait(false);
            if (candidate != null && duplicateQuery.Matches(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async Task<IReadOnlyList<DownloadTaskId>> ReadDuplicateCandidateIdsAsync(
        SqliteConnection connection,
        bool completed,
        DownloadDuplicateQuery duplicateQuery,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        if (!completed)
        {
            command.CommandText = MediaCandidatesCte + """
                SELECT db.id
                FROM media_candidates candidate
                INNER JOIN download_base db ON db.id = candidate.id
                INNER JOIN downloading dl ON dl.id = db.id
                WHERE NOT EXISTS (
                    SELECT 1 FROM download_quarantine q
                    WHERE q.source_table = 'downloading' AND q.record_id = db.id)
                ORDER BY db.id ASC
                """;
        }
        else
        {
            command.CommandText = MediaCandidatesCte + """
                SELECT db.id
                FROM media_candidates candidate
                INNER JOIN download_base db ON db.id = candidate.id
                INNER JOIN downloaded d ON d.id = db.id
                WHERE NOT EXISTS (
                    SELECT 1 FROM download_quarantine q
                    WHERE q.source_table = 'downloaded' AND q.record_id = db.id)
                ORDER BY d.finished_timestamp DESC, d.id DESC
                """;
        }

        BindMediaCandidateParameters(command, duplicateQuery);
        var ids = new List<DownloadTaskId>();
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(new DownloadTaskId(reader.GetString(0)));
        }

        return ids;
    }

    private static async Task<bool> HasActiveDuplicateCoreAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DownloadDuplicateQuery duplicateQuery,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = MediaCandidatesCte + """
            SELECT
                db.bvid, db.avid, db.cid, db.episode_id, db.page, db.[order],
                db.video_codec_name, db.resolution, db.audio_codec, db.need_download_content
            FROM media_candidates candidate
            INNER JOIN download_base db ON db.id = candidate.id
            INNER JOIN downloading dl ON dl.id = db.id
            WHERE NOT EXISTS (
                SELECT 1 FROM download_quarantine q
                WHERE q.source_table = 'downloading' AND q.record_id = db.id)
            """;
        BindMediaCandidateParameters(command, duplicateQuery);

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            DownloadQuality resolution;
            DownloadQuality audioCodec;
            IReadOnlyDictionary<string, bool> requestedAssets;
            try
            {
                resolution = DownloadStoreJson.ReadQuality(reader.GetString(7), "resolution");
                audioCodec = DownloadStoreJson.ReadQuality(
                    await reader.IsDBNullAsync(8, cancellationToken).ConfigureAwait(false)
                        ? null
                        : reader.GetString(8),
                    "audio_codec");
                requestedAssets = DownloadStoreJson.ReadBooleanMap(reader.GetString(9), "need_download_content");
            }
            catch (DownloadRecordCorruptException)
            {
                // The normal load path quarantines corrupt rows. Admission cannot mutate
                // quarantine state while its immediate transaction is deciding ownership.
                continue;
            }

            var media = new DownloadMediaIdentity(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt64(3),
                reader.GetInt32(4),
                reader.GetInt32(5));
            if (duplicateQuery.Matches(
                    media,
                    resolution.Id,
                    reader.GetString(6),
                    audioCodec,
                    requestedAssets))
            {
                return true;
            }
        }

        return false;
    }

    private static void BindMediaCandidateParameters(
        SqliteCommand command,
        DownloadDuplicateQuery duplicateQuery)
    {
        var media = duplicateQuery.Media;
        ArgumentNullException.ThrowIfNull(media);
        command.Parameters.AddWithValue("@has_cid", media.Cid > 0 ? 1 : 0);
        command.Parameters.AddWithValue("@has_episode_id", media.EpisodeId > 0 ? 1 : 0);
        command.Parameters.AddWithValue("@has_bvid", string.IsNullOrWhiteSpace(media.Bvid) ? 0 : 1);
        command.Parameters.AddWithValue("@has_avid", media.Avid > 0 ? 1 : 0);
        command.Parameters.AddWithValue("@cid", media.Cid);
        command.Parameters.AddWithValue("@episode_id", media.EpisodeId);
        command.Parameters.AddWithValue("@bvid", media.Bvid);
        command.Parameters.AddWithValue("@avid", media.Avid);
    }
}
