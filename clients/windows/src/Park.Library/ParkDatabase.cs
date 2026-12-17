using Microsoft.Data.Sqlite;
using Park.Core.Configuration;
using Park.Native;

namespace Park.Library;

public sealed class ParkDatabase : IAsyncDisposable, IDisposable
{
    public const int CurrentSchemaVersion = 10;
    internal WindowProgress Progress { get; private set; } = null!;
    public Task<Park.Native.Bindings.NovelNote[]> NovelWorkNotesAsync(string source, string work, CancellationToken ct) =>
        Progress.NovelWorkNotesAsync(source, work, ct);
    public Task ChangeNovelNoteAsync(Park.Native.Bindings.ChapterKey chapter, Park.Native.Bindings.NovelNote entry,
        long? expectedTime, bool remove, CancellationToken ct) => Progress.ChangeNovelNoteAsync(chapter, entry, expectedTime, remove, ct);
    public Task<Park.Native.Bindings.TavernEntry[]> TavernCatalogAsync(CancellationToken ct=default) => Progress.TavernCatalogAsync(ct);
    public async Task<TavernBookLine[]> TavernBookAsync(string id,CancellationToken ct=default) =>
        TavernBookLine.Read(await Progress.SavedTavernBookAsync(id,ct).ConfigureAwait(false));
    public async Task<TavernLorePreview> PreviewTavernLoreAsync(string id,string sample,CancellationToken ct=default)
    {
        var content=await Progress.SavedTavernBookAsync(id,ct).ConfigureAwait(false);
        var preview=await Task.Run(()=>TavernLorePreview.Evaluate(content,sample),ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return preview;
    }
    public Task<Park.Native.Bindings.TavernEditor> TavernCharacterAsync(string id,CancellationToken ct=default) =>
        Progress.SavedTavernCharacterAsync(id,ct);
    public async Task<string> ImportTavernCardAsync(Stream input,CancellationToken ct=default) =>
        await Progress.ImportTavernCardAsync(await ReadTavernFileAsync(input,12*1024*1024,ct).ConfigureAwait(false),ct).ConfigureAwait(false);
    public Task PinTavernAsync(string id,bool pinned,CancellationToken ct=default) => Progress.PinTavernAsync(id,pinned,ct);
    public Task DeleteTavernAsync(string id,CancellationToken ct=default) => Progress.DeleteTavernAsync(id,ct);
    public async Task<string> ImportTavernBookAsync(Stream input,CancellationToken ct=default) =>
        await Progress.ImportTavernBookAsync(await ReadTavernFileAsync(input,12*1024*1024,ct).ConfigureAwait(false),ct).ConfigureAwait(false);
    public async Task ImportTavernFileAsync(Stream input,CancellationToken ct=default) =>
        await Progress.ImportTavernFileAsync(await ReadTavernFileAsync(input,32*1024*1024,ct).ConfigureAwait(false),ct).ConfigureAwait(false);
    public async Task<TavernLoreDraft> OpenLoreDraftAsync(string? id,CancellationToken ct=default){
        var scope=AppSettings.Instance.BeginPlaybackHistory();
        var raw=await Progress.ReadEditableLoreAsync(id,!scope.Enabled,ct).ConfigureAwait(false);
        return new TavernLoreDraft(id,scope,raw,Progress);
    }
    public async Task<TavernSessionEditor> OpenTavernSessionEditorAsync(string id,CancellationToken ct=default)
    {
        var scope=AppSettings.Instance.BeginPlaybackHistory();
        var temporary=await Progress.OpenTemporaryTavernChatAsync(id,ct).ConfigureAwait(false);
        try{return new TavernSessionEditor(id,scope,temporary,Progress);}
        catch{temporary.Dispose();throw;}
    }
    public Task<string> ReadTavernSessionAsync(string id,CancellationToken ct=default) => Progress.ReadTavernSessionAsync(id,ct);
    public Task<byte[]> ExportTavernSessionAsync(string id,CancellationToken ct=default) => Progress.ExportTavernSessionAsync(id,ct);
    internal static async Task<byte[]> ReadTavernFileAsync(Stream input,int limit,CancellationToken ct)
    {
        if (!input.CanSeek || input.Length<=0 || input.Length>limit) throw new InvalidDataException();
        var bytes=new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes,ct).ConfigureAwait(false);
        if(input.ReadByte()!=-1)throw new InvalidDataException();
        return bytes;
    }
    public async Task<RecordingRow[]> RecordingsAsync(CancellationToken ct=default)=>
        RecordingRow.Parse(await Progress.LiveRecordingsAsync(ct).ConfigureAwait(false));
    public async Task RemoveRecordingAsync(RecordingRow selection,CancellationToken ct=default){
        if(!selection.CanDelete||!await Progress.DeleteRecordingAsync(selection.Id,raw=>selection.Matches(RecordingRow.Parse(raw)),ct).ConfigureAwait(false))throw new InvalidOperationException("recording_changed");
    }
    public Task<string> DictionaryInventoryAsync(CancellationToken ct) => Progress.DictionaryInventoryAsync(ct);
    public Task<byte[]?> DictionaryAsync(string source, string locale, CancellationToken ct) => Progress.DictionaryAsync(source, locale, ct);
    public Task InstallDictionaryAsync(string source, string locale, byte[] bytes, CancellationToken ct) =>
        Progress.InstallDictionaryAsync(source, locale, bytes, ct);
    public Task RemoveDictionaryAsync(string source, string locale, CancellationToken ct) => Progress.RemoveDictionaryAsync(source, locale, ct);
    public Task<string> SaveSubscriptionAsync(string source, string dimension, string target, string label, CancellationToken ct) =>
        Progress.SaveSubscriptionAsync(source, dimension, target, label, ct);
    public Task<bool> CheckSubscriptionAsync(string id, long hours, bool force, Park.Native.Bindings.SubscriptionReader reader, CancellationToken ct) =>
        Progress.CheckSubscriptionAsync(id, hours, force, reader, ct);
    public Task<string> SubscriptionUpdatesAsync(CancellationToken ct) => Progress.SubscriptionUpdatesAsync(ct);
    public async Task<string[]> KeywordsAsync(string[] scope,Park.Native.Bindings.KeywordHistoryEdit edit,
        AppSettings.PlaybackHistoryScope privacy,CancellationToken ct=default)
    {
        var settings=AppSettings.Instance;
        if(!settings.MaySavePlayback(privacy))return [];
        string[]? result=null;
        if(edit is Park.Native.Bindings.KeywordHistoryEdit.Read)
            result=await Progress.KeywordsAsync(scope,edit,ct).ConfigureAwait(false);
        else
            // Core edits settings.json atomically; serialize this with the Windows preference writer
            // and reload it before any later flush can put the old buckets back.
            await settings.RestoreAsync(async ()=>{
                if(settings.MaySavePlayback(privacy))
                    result=await Progress.KeywordsAsync(scope,edit,ct,commit=>settings.CommitPlaybackIfAllowed(privacy,commit)).ConfigureAwait(false);
            },ct).ConfigureAwait(false);
        return settings.MaySavePlayback(privacy)?result??[]:[];
    }
    public Task<string> SubscriptionTargetsAsync(CancellationToken ct) => Progress.SubscriptionTargetsAsync(ct);
    public Task<string> SubscriptionEventsAsync(long? time, string key, CancellationToken ct) => Progress.SubscriptionEventsAsync(time,key,ct);
    public Task ReadAllSubscriptionEventsAsync(CancellationToken ct) => Progress.ReadAllEventsAsync(ct);
    public Task MarkChaptersReadAsync(string source, string work, IEnumerable<Park.Core.Models.ChapterInfo> chapters, bool read, CancellationToken ct = default) =>
        Progress.MarkChaptersReadAsync(source, work, chapters.Select(ch => new Park.Native.Bindings.OfflineChapter(ch.Id, ch.Title)).ToArray(), read, ct);
    public Task RemoveSubscriptionEventsAsync(string? key, CancellationToken ct) => Progress.RemoveEventsAsync(key,ct);
    public Task<string?> SubscriptionPostTargetAsync(string key, string source, CancellationToken ct) =>
        Progress.SubscriptionPostTargetAsync(key, source, ct);
    public Task<string> DueSubscriptionsAsync(CancellationToken ct) => Progress.DueSubscriptionsAsync(ct);
    public Task<bool> EditSubscriptionAsync(string id, string source, string dimension, string target, string label, CancellationToken ct) =>
        Progress.EditSubscriptionAsync(id, source, dimension, target, label, ct);
    public Task SetSubscriptionOptionAsync(string id,bool? check,bool? notify,CancellationToken ct) =>
        Progress.SetSubscriptionOptionAsync(id,check,notify,ct);
    public Task RemoveSubscriptionAsync(string id, CancellationToken ct) => Progress.RemoveSubscriptionAsync(id,ct);
    public Task ReadSubscriptionEventAsync(string id, CancellationToken ct) => Progress.ReadEventAsync(id,ct);
    public Task ClearStorageCacheAsync(string directory, bool home, CancellationToken ct = default) =>
        Progress.ClearStorageCacheAsync(directory, home, ct);
    private readonly string _path;

    private readonly string _connectionString;
    private SqliteConnection? _connection;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public ParkDatabase(string? dbFilePath = null)
    {
        var path = _path = Path.GetFullPath(dbFilePath ?? AppPaths.DatabaseFile);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        Progress = await Task.Run(() => new WindowProgress(_path), ct).ConfigureAwait(false);
        try
        {
            _connection = new SqliteConnection(_connectionString);
            await _connection.OpenAsync(ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(_connection, "PRAGMA foreign_keys = ON;", ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(_connection, "PRAGMA busy_timeout = 5000;", ct).ConfigureAwait(false);
        }
        catch
        {
            if (_connection is not null) await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
            await Progress.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<T> ReadAsync<T>(Func<SqliteConnection, Task<T>> reader, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await ExecuteNonQueryAsync(conn, "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;", ct).ConfigureAwait(false);
        return await reader(conn).ConfigureAwait(false);
    }

    public async Task<T> WriteTransactionAsync<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> writer, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var conn = _connection ?? throw new ObjectDisposedException(nameof(ParkDatabase));
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            var result = await writer(conn, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task WriteTransactionAsync(Func<SqliteConnection, SqliteTransaction, Task> writer, CancellationToken ct = default) =>
        WriteTransactionAsync(async (conn, tx) =>
        {
            await writer(conn, tx).ConfigureAwait(false);
            return true;
        }, ct);

    internal static async Task<int> ExecuteNonQueryAsync(SqliteConnection conn, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is not null)
            {
                await _connection.CloseAsync().ConfigureAwait(false);
                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }
            if (Progress is not null) await Progress.DisposeAsync().ConfigureAwait(false);
            SqliteConnection.ClearAllPools();
        }
        finally
        {
            _writeGate.Release();
            _writeGate.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
