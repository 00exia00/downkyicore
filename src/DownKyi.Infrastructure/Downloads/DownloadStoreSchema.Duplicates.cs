using Microsoft.Data.Sqlite;

namespace DownKyi.Infrastructure.Downloads;

internal static partial class DownloadStoreSchema
{
    private static async Task ApplyVersionFourAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DateTimeOffset appliedAtUtc,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_download_base_cid
                ON download_base(cid);
            CREATE INDEX IF NOT EXISTS ix_download_base_episode_id
                ON download_base(episode_id);
            CREATE INDEX IF NOT EXISTS ix_download_base_bvid_nocase
                ON download_base(bvid COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_download_base_avid
                ON download_base(avid);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await RecordMigrationAsync(connection, transaction, 4, appliedAtUtc, cancellationToken)
            .ConfigureAwait(false);
    }
}
