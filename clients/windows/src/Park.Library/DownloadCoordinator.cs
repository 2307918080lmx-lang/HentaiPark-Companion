using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Park.Core.Configuration;
using Park.Core.Models;

namespace Park.Library;

public enum DownloadStatus
{
    Queued,
    Running,
    Paused,
    Completed,
    Failed,
    Cancelling,
}

public sealed class DownloadTaskItem
{
    public required string Uid { get; init; }
    public required WorkItem Work { get; init; }
    public required string ChapterId { get; init; }
    public required string ChapterTitle { get; init; }
    public required string DirectoryPath { get; init; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    private int _completedUnits;
    public int CompletedUnits
    {
        get => Volatile.Read(ref _completedUnits);
        set => Volatile.Write(ref _completedUnits, value);
    }
    public void MarkUnitCompleted() => Interlocked.Increment(ref _completedUnits);
    public int TotalUnits { get; set; }
    public string? ErrorMessage { get; set; }
    public long CreatedAt { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal CancellationTokenSource? ActiveCts { get; set; }
    internal TaskCompletionSource? Settled { get; set; }

    public double ProgressRatio => TotalUnits > 0 ? Math.Clamp((double)CompletedUnits / TotalUnits, 0.0, 1.0) : 0.0;
}

/// <summary>
/// Three-tier concurrency download scheduler aligned with DEVELOPMENT.md:
/// - downloadSiteConcurrency (default 3): max active sites simultaneously
/// - downloadTaskConcurrency (default 1): max active tasks per site
/// - downloadConcurrency (default 3): max concurrent pages inside a comic chapter task
/// Supports atomic pending.json -> pages.json publication and deletion intents.
/// </summary>
public sealed partial class DownloadCoordinator
{
    private readonly ParkDatabase _db;
    private readonly Lock _lock = new();
    private readonly List<DownloadTaskItem> _tasks = [];
    private readonly Dictionary<string, string> _invalid = new(StringComparer.Ordinal);
    private IReadOnlyList<StoredMovie> _movies = [];
    public sealed record StoredMovie(WorkItem Work, DownloadStatus Status, IReadOnlyList<ChapterInfo> Available, ChapterInfo? Next);
    public IReadOnlyList<StoredMovie> StoredMovies { get { lock (_lock) return _movies; } }
    private readonly SemaphoreSlim _recovering = new(1, 1);
    private readonly HashSet<string> _activeSites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _activeTasksPerSite = new(StringComparer.Ordinal);
    private bool _suspended;
    private readonly HashSet<string> _interrupted = new(StringComparer.Ordinal);

    public event Action? TasksChanged;

    public Func<DownloadTaskItem, int, CancellationToken, Task>? ExecuteAdapter { get; set; }

    public DownloadCoordinator(ParkDatabase db)
    {
        _db = db;
    }

    public IReadOnlyList<DownloadTaskItem> Snapshot()
    {
        lock (_lock) return [.. _tasks];
    }

    public Task<string> ExportEpisodeAsync(WorkItem work, ChapterInfo chapter, string directory, CancellationToken cancellation) =>
        _db.Progress.ExportVideoEpisodeAsync(new(work.Source, work.Id, chapter.Id), directory, cancellation);

    public async Task ChooseEpisodeLineAsync(StoredMovie movie, ChapterInfo chapter, Park.Native.Bindings.VideoLines lines, uint index)
    {
        await _db.Progress.ChooseEpisodeLineAsync(new(movie.Work.Source, movie.Work.Id, chapter.Id), lines, index).ConfigureAwait(false);
        // 共享事务将待重试状态改为排队，运行中的任务保留原状态。只更新此次操作的任务。
        lock (_lock)
            _movies = _movies.Select(m => m == movie && m.Status != DownloadStatus.Running
                ? m with { Status = DownloadStatus.Queued } : m).ToArray();
        TasksChanged?.Invoke();
    }

    public IReadOnlyList<KeyValuePair<string, string>> InvalidRecords()
    {
        lock (_lock) return [.. _invalid];
    }

    private static DownloadTaskItem? ReadRecord(Microsoft.Data.Sqlite.SqliteDataReader row) => ReadRecord(row, out _);

    private static DownloadTaskItem? ReadRecord(Microsoft.Data.Sqlite.SqliteDataReader row, out StoredMovie? movie)
    {
        movie = null;
        try
        {
            var uid = row.GetString(0);
            var source = row.GetString(1);
            using var doc = JsonDocument.Parse(row.GetString(2));
            var root = doc.RootElement;
            if (root.TryGetProperty("media", out var media) && media.GetString() == "video" &&
                root.TryGetProperty("item", out var item) && item.Deserialize<JsonObject>() is { } metadata &&
                metadata["source"]?.ToString() == source)
            {
                var stored = WorkItem.FromJson(source, metadata, "video");
                if (stored.Id.Length == 0 || uid != $"{source}:{stored.Id}") return null;
                var movieStatus = root.GetProperty("status").GetInt32();
                if (movieStatus is < 0 or > 4) return null;
                var chapters = root.GetProperty("chapters").EnumerateArray()
                    .Select(c => new ChapterInfo(c.GetProperty("id").GetString() ?? throw new JsonException(),
                        c.GetProperty("title").GetString() ?? throw new JsonException())).ToList();
                var completed = root.TryGetProperty("completed", out var done)
                    ? done.Deserialize<HashSet<string>>() ?? throw new JsonException() : [];
                bool removing = root.TryGetProperty("deletingChapters", out var deleting) && deleting.ValueKind != JsonValueKind.Null;
                if (removing)
                {
                    var removed = deleting.Deserialize<string[]>() ?? throw new JsonException();
                    if (removed.Length == 0) completed.Clear();
                    else completed.ExceptWith(removed);
                }
                var next = removing || movieStatus == (int)DownloadStatus.Completed ? null : chapters.FirstOrDefault(c => !completed.Contains(c.Id));
                movie = new StoredMovie(stored, (DownloadStatus)movieStatus, chapters.Where(c => completed.Contains(c.Id)).ToArray(), next);
                return null;
            }
            if (root.GetProperty("work").Deserialize<System.Text.Json.Nodes.JsonObject>() is not { } workData) return null;
            var work = WorkItem.FromJson(source, workData);
            var chapter = root.GetProperty("chapterId").GetString();
            if (string.IsNullOrEmpty(work.Id) || string.IsNullOrEmpty(chapter) || uid != $"{source}:{work.Id}:{chapter}") return null;
            var state = root.TryGetProperty("status", out var st) ? st.GetString() : null;
            var status = Enum.TryParse<DownloadStatus>(state, true, out var parsed) ? parsed : DownloadStatus.Paused;
            return new DownloadTaskItem
            {
                Uid = uid, Work = work, ChapterId = chapter,
                ChapterTitle = root.GetProperty("chapterTitle").GetString() ?? string.Empty,
                DirectoryPath = row.GetString(3), CreatedAt = row.GetInt64(4),
                CompletedUnits = root.TryGetProperty("completed", out var cu) ? cu.GetInt32() : 0,
                TotalUnits = root.TryGetProperty("total", out var tu) ? tu.GetInt32() : 0,
                Status = status == DownloadStatus.Running ? DownloadStatus.Queued : status,
            };
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    public async Task LoadFromDatabaseAsync(CancellationToken ct = default)
    {
        var (loaded, invalid, movies) = await _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT uid, source, json, dir, created_at FROM download_tasks ORDER BY created_at DESC;";
            var list = new List<DownloadTaskItem>();
            var damaged = new Dictionary<string, string>(StringComparer.Ordinal);
            var storedMovies = new List<StoredMovie>();
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (ReadRecord(r, out var movie) is { } task) list.Add(task);
                else if (movie is not null) storedMovies.Add(movie);
                else damaged.Add(r.GetString(0), r.GetString(1));
            }
            return (list, damaged, storedMovies);
        }, ct).ConfigureAwait(false);
        lock (_lock)
        {
            _movies = movies.AsReadOnly();
            _tasks.Clear();
            _tasks.AddRange(loaded);
            _invalid.Clear();
            foreach (var entry in invalid) _invalid.Add(entry.Key, entry.Value);
        }
        foreach (var pending in loaded.Where(t => t.Status == DownloadStatus.Cancelling))
        {
            var expected = OwnedDirectory(pending.Work.Source, pending.Uid);
            if (!string.Equals(Path.TrimEndingDirectorySeparator(pending.DirectoryPath), expected, StringComparison.OrdinalIgnoreCase))
                continue;
            try { await DeleteTaskAsync(pending.Uid, ct).ConfigureAwait(false); }
            catch (IOException) { /* 保留删除意图，允许从下载页重试。 */ }
            catch (UnauthorizedAccessException) { /* 下载目录可能暂时不可访问。 */ }
        }
        PumpQueue();
    }

    public async Task RecoverRecordAsync(string uid, bool remove, CancellationToken ct = default)
    {
        await _recovering.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_lock) { if (!_invalid.ContainsKey(uid)) return; }
            var restored = await _db.WriteTransactionAsync<DownloadTaskItem?>(async (conn, tx) =>
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.Parameters.AddWithValue("$uid", uid);
                cmd.CommandText = "SELECT uid, source, json, dir, created_at FROM download_tasks WHERE uid=$uid";
                await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
                    if (ReadRecord(reader, out var movie) is { } healthy) return healthy;
                    if (movie is not null) throw new InvalidOperationException();
                }
                if (!remove) throw new InvalidDataException();
                cmd.CommandText = "DELETE FROM download_tasks WHERE uid=$uid";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return null;
            }, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _invalid.Remove(uid);
                if (restored is not null) _tasks.Insert(0, restored);
            }
            TasksChanged?.Invoke();
            if (restored?.Status == DownloadStatus.Cancelling &&
                string.Equals(Path.TrimEndingDirectorySeparator(restored.DirectoryPath), OwnedDirectory(restored.Work.Source, uid), StringComparison.OrdinalIgnoreCase))
                await DeleteTaskAsync(uid, ct).ConfigureAwait(false);
            else if (restored is not null) PumpQueue();
        }
        finally { _recovering.Release(); }
    }

    public Task AdoptFavoriteChaptersAsync(WorkItem work, IReadOnlyList<string> chapters) =>
        AdoptChaptersAsync(work.Source, work.Id, chapters, DownloadStatus.Queued);

    public async Task ImportComicAsync(string path, string chapterTitle)
    {
        var id = await _db.Progress.ImportComicAsync(path, AppSettings.Instance.DownloadDirectory, chapterTitle).ConfigureAwait(false);
        await AdoptChaptersAsync("local", id, ["_"], DownloadStatus.Completed).ConfigureAwait(false);
    }

    private async Task AdoptChaptersAsync(string source, string id, IReadOnlyList<string> chapters, DownloadStatus status)
    {
        if (chapters.Count == 0) return;
        var added = await _db.ReadAsync(async conn =>
        {
            var records = new List<DownloadTaskItem>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT uid,source,json,dir,created_at FROM download_tasks WHERE uid=$uid AND source=$source";
            cmd.Parameters.AddWithValue("$source", source);
            var key = cmd.Parameters.Add("$uid", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var chapter in chapters)
            {
                key.Value = $"{source}:{id}:{chapter}";
                await using var rows = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                if (await rows.ReadAsync().ConfigureAwait(false) && ReadRecord(rows) is { } task && task.Status == status)
                    records.Add(task);
            }
            return records;
        }).ConfigureAwait(false);
        lock (_lock)
        {
            foreach (var task in added)
                if (_tasks.All(other => other.Uid != task.Uid)) _tasks.Insert(0, task);
        }
        TasksChanged?.Invoke();
        PumpQueue();
    }

    public async Task<DownloadTaskItem> EnqueueAsync(WorkItem work, string chapterId, string chapterTitle, CancellationToken ct = default)
    {
        var uid = $"{work.Source}:{work.Id}:{chapterId}";
        DownloadTaskItem? existing;
        lock (_lock)
        {
            if (_invalid.ContainsKey(uid)) throw new InvalidDataException();
            existing = _tasks.FirstOrDefault(t => t.Uid == uid);
            if (existing is not null)
            {
                if (existing.Status is DownloadStatus.Paused or DownloadStatus.Failed)
                {
                    existing.Status = DownloadStatus.Queued;
                    existing.ErrorMessage = null;
                }
            }
        }

        if (existing is not null)
        {
            await PersistTaskAsync(existing, ct).ConfigureAwait(false);
            TasksChanged?.Invoke();
            PumpQueue();
            return existing;
        }

        var item = new DownloadTaskItem
        {
            Uid = uid,
            Work = work,
            ChapterId = chapterId,
            ChapterTitle = chapterTitle,
            DirectoryPath = OwnedDirectory(work.Source, uid),
        };

        lock (_lock)
        {
            _tasks.Insert(0, item);
        }
        await PersistTaskAsync(item, ct).ConfigureAwait(false);
        TasksChanged?.Invoke();
        PumpQueue();
        return item;
    }

    private static string OwnedDirectory(string source, string uid)
    {
        var safeFolder = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uid)))[..24];
        return Path.Combine(AppSettings.Instance.DownloadDirectory, source, safeFolder);
    }

    public void Pause(string uid)
    {
        DownloadTaskItem? target;
        lock (_lock)
        {
            target = _tasks.FirstOrDefault(t => t.Uid == uid);
            if (target is null) return;
            if (target.Status == DownloadStatus.Queued)
            {
                target.Status = DownloadStatus.Paused;
            }
            else if (target.Status == DownloadStatus.Running)
            {
                target.Status = DownloadStatus.Paused;
                target.ActiveCts?.Cancel();
            }
        }
        _ = PersistTaskAsync(target);
        TasksChanged?.Invoke();
    }

    public void ResumeTask(string uid)
    {
        DownloadTaskItem? target;
        lock (_lock)
        {
            target = _tasks.FirstOrDefault(t => t.Uid == uid);
            if (target is null || target.Status is not (DownloadStatus.Paused or DownloadStatus.Failed)) return;
            target.Status = DownloadStatus.Queued;
            target.ErrorMessage = null;
        }
        _ = PersistTaskAsync(target);
        TasksChanged?.Invoke();
        PumpQueue();
    }

    public async Task<int> DeleteReadChaptersAsync(LibraryStore library, CancellationToken ct = default)
    {
        var candidates = Snapshot().Where(t => t.Status == DownloadStatus.Completed && t.Work.MediaKind == "comic"
            && t.Work.Source is not ("local" or "_local"));
        int removed = 0;
        foreach (var work in candidates.GroupBy(t => (t.Work.Source, t.Work.Id)))
        {
            var chapters = await library.GetChapterProgressAsync(work.Key.Source, work.Key.Id, ct).ConfigureAwait(false);
            foreach (var task in work.Where(t => chapters.GetValueOrDefault(t.ChapterId)?.Read == true))
            {
                await DeleteTaskAsync(task.Uid, ct).ConfigureAwait(false);
                removed++;
            }
        }
        return removed;
    }

    public async Task DeleteTaskAsync(string uid, CancellationToken ct = default)
    {
        DownloadTaskItem? target;
        Task settled;
        lock (_lock)
        {
            target = _tasks.FirstOrDefault(t => t.Uid == uid);
            if (target is null) return;
            target.Status = DownloadStatus.Cancelling;
            target.ActiveCts?.Cancel();
            settled = target.Settled?.Task ?? Task.CompletedTask;
        }
        TasksChanged?.Invoke();

        // Persist deletion intent before deleting files & DB row per DEVELOPMENT.md
        await PersistTaskAsync(target, ct).ConfigureAwait(false);
        await settled.WaitAsync(ct).ConfigureAwait(false);

        if (Directory.Exists(target.DirectoryPath))
        {
            var fullTarget = Path.GetFullPath(target.DirectoryPath);
            var allowedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppSettings.Instance.DownloadDirectory));
            var rel = Path.GetRelativePath(allowedRoot, fullTarget);
            if (Path.IsPathRooted(rel) || rel is "." or ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("下载目录不可用");
            for (var folder = new DirectoryInfo(fullTarget); !string.Equals(folder.FullName, allowedRoot, StringComparison.OrdinalIgnoreCase); folder = folder.Parent!)
                if (folder.LinkTarget is not null) throw new IOException("下载目录不可用");
            Directory.Delete(fullTarget, recursive: true);
        }

        await _db.WriteTransactionAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM download_tasks WHERE uid = $u;";
            cmd.Parameters.AddWithValue("$u", uid);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        lock (_lock)
        {
            _tasks.Remove(target);
        }
        TasksChanged?.Invoke();
    }

    public async Task SuspendAllAsync()
    {
        Task[] pending;
        lock (_lock)
        {
            _suspended = true;
            foreach (var item in _tasks.Where(t => t.Status == DownloadStatus.Running))
                _interrupted.Add(item.Uid);
            pending = _tasks.Where(t => t.ActiveCts is not null)
                .SelectMany(t => new[] { t.Settled!.Task, t.ActiveCts!.CancelAsync() }).Concat(SuspendGameJobs()).ToArray();
        }
        await Task.WhenAll(pending).ConfigureAwait(false);
    }

    public void ResumeAll()
    {
        lock (_lock)
        {
            foreach (var task in _tasks.Where(t => t.Status == DownloadStatus.Paused && _interrupted.Contains(t.Uid)))
                task.Status = DownloadStatus.Queued;
            _interrupted.Clear();
            ResumeGameJobs();
            _suspended = false;
        }
        PumpQueue();
    }

    private void PumpQueue()
    {
        var maxSites = AppSettings.Instance.DownloadSiteConcurrency;
        var maxTasksPerSite = AppSettings.Instance.DownloadTaskConcurrency;
        var pageConcurrency = AppSettings.Instance.DownloadConcurrency;

        var toStart = new List<(DownloadTaskItem Task, CancellationTokenSource Cts)>();
        var games = new List<GameJob>();
        lock (_lock)
        {
            if (_suspended || ExecuteAdapter is null) return;
            foreach (var candidate in _tasks.Where(t => t.Status == DownloadStatus.Queued && t.ActiveCts is null))
            {
                var src = candidate.Work.Source;
                if (!ReserveSite(src,maxSites,maxTasksPerSite)) continue;

                var cts = new CancellationTokenSource();
                candidate.Status = DownloadStatus.Running;
                candidate.ActiveCts = cts;
                candidate.Settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                toStart.Add((candidate, cts));
            }
            foreach (var job in _games.Values)
            {
                if (job.Cancel is not null || !ReserveSite(job.Key.Source,maxSites,maxTasksPerSite)) continue;
                job.Cancel = new CancellationTokenSource();
                games.Add(job);
            }
        }

        foreach (var (task, cts) in toStart)
        {
            TasksChanged?.Invoke();
            _ = RunSingleTaskAsync(task, pageConcurrency, cts);
        }
        foreach (var game in games) _ = Task.Run(() => RunGameAsync(game));
    }

    private bool ReserveSite(string site,int maxSites,int perSite)
    {
        _activeTasksPerSite.TryGetValue(site,out var count);
        if (count >= perSite || count == 0 && _activeSites.Count >= maxSites) return false;
        _activeSites.Add(site);
        _activeTasksPerSite[site] = count + 1;
        return true;
    }

    private void ReleaseSite(string site)
    {
        if (--_activeTasksPerSite[site] == 0)
        {
            _activeTasksPerSite.Remove(site);
            _activeSites.Remove(site);
        }
    }

    private async Task RunSingleTaskAsync(DownloadTaskItem task, int pageConcurrency, CancellationTokenSource cts)
    {
        try
        {
            var adapter = ExecuteAdapter;
            if (adapter is not null)
            {
                await adapter(task, pageConcurrency, cts.Token).ConfigureAwait(false);
                lock (_lock)
                {
                    if (task.Status == DownloadStatus.Running)
                        task.Status = DownloadStatus.Completed;
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_lock)
            {
                if (task.Status == DownloadStatus.Running)
                    task.Status = DownloadStatus.Paused;
            }
        }
        catch (Exception)
        {
            lock (_lock)
            {
                if (task.Status == DownloadStatus.Running)
                {
                    task.Status = DownloadStatus.Failed;
                    task.ErrorMessage = "下载失败";
                }
            }
        }
        finally
        {
            Exception? failure = null;
            try
            {
                if (task.Status != DownloadStatus.Cancelling)
                    await PersistTaskAsync(task).ConfigureAwait(false);
            }
            catch (Exception error) { failure = error; }
            lock (_lock)
            {
                if (failure is null) task.Settled!.TrySetResult();
                else task.Settled!.TrySetException(failure);
                task.Settled = null;
                task.ActiveCts = null;
                ReleaseSite(task.Work.Source);
            }
            cts.Dispose();
            TasksChanged?.Invoke();
            PumpQueue();
        }
    }

    public void NotifyProgress() => TasksChanged?.Invoke();

    private Task PersistTaskAsync(DownloadTaskItem item, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new
        {
            status = item.Status.ToString(),
            work = item.Work.RawJson,
            chapterId = item.ChapterId,
            chapterTitle = item.ChapterTitle,
            completed = item.CompletedUnits,
            total = item.TotalUnits,
        });

        return _db.WriteTransactionAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO download_tasks (uid, source, json, dir, created_at)
                VALUES ($u, $s, $j, $d, $c)
                ON CONFLICT(uid) DO UPDATE SET json = excluded.json, dir = excluded.dir;
                """;
            cmd.Parameters.AddWithValue("$u", item.Uid);
            cmd.Parameters.AddWithValue("$s", item.Work.Source);
            cmd.Parameters.AddWithValue("$j", payload);
            cmd.Parameters.AddWithValue("$d", item.DirectoryPath);
            cmd.Parameters.AddWithValue("$c", item.CreatedAt);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, ct);
    }
}
