using System.Text.Json.Nodes;
using Park.Core.Configuration;
using Park.Native.Bindings;

namespace Park.Library;

public sealed record GameKey(string Source, string Work, string Edition, string Channel)
{
    public string[] Parts => [Source, Work, Edition, Channel];
}

public sealed partial class DownloadCoordinator
{
    private sealed class GameJob(GameKey key, GameLinks? grant)
    {
        internal GameKey Key { get; } = key;
        internal GameLinks? Grant { get; } = grant;
        internal CancellationTokenSource? Cancel { get; set; }
        internal TaskCompletionSource Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<GameKey, GameJob> _games = [];
    private readonly HashSet<GameKey> _interruptedGames = [];
    private readonly Lazy<ProgressStore> _gameStore = new(() => ProgressStore.OpenWindowsDatabase(Path.GetFullPath(AppPaths.DatabaseFile)));
    public Func<GameKey, CancellationToken, Task<GameLinks>>? ResolveGame { get; set; }
    public event Action? GamesChanged;

    public JsonArray GameRecords() => JsonNode.Parse(_gameStore.Value.GameDownloads())!.AsArray();

    public void QueueGame(GameKey key, string title, GameLinks grant)
    {
        lock (_lock)
        {
            if (_suspended) throw new OperationCanceledException();
            if (_games.ContainsKey(key)) return;
            var accepted = grant.EnqueueDownload(_gameStore.Value, AppSettings.Instance.DownloadDirectory, title);
            _games.Add(key, new GameJob(key, accepted));
        }
        GamesChanged?.Invoke();
        PumpQueue();
    }

    public async Task ChangeGameAsync(GameKey key, string action)
    {
        if (action=="resume")
        {
            Task? pending;
            lock (_lock) pending=_games.TryGetValue(key,out var prior) && prior.Cancel?.IsCancellationRequested==true ? prior.Settled.Task : null;
            if(pending is not null) await pending.ConfigureAwait(false);
        }
        Task? settled = null;
        lock (_lock)
        {
            if (_suspended) throw new OperationCanceledException();
            if (action=="resume" && _games.ContainsKey(key)) return;
            _interruptedGames.Remove(key);
            _gameStore.Value.ChangeGameDownload(key.Parts, action);
            if (action == "resume") _games.Add(key,new GameJob(key,null));
            if (action == "pause" && _games.TryGetValue(key,out var job))
            {
                if (job.Cancel is not null)
                {
                    job.Cancel.Cancel();
                    settled=job.Settled.Task;
                }
                else { _games.Remove(key); job.Grant?.Dispose(); }
            }
        }
        if (settled is not null) await settled.ConfigureAwait(false);
        GamesChanged?.Invoke();
        PumpQueue();
    }

    private async Task RunGameAsync(GameJob job)
    {
        var cancel=job.Cancel!;
        try
        {
            using var request=new Request();
            using var register=cancel.Token.Register(request.Cancel);
            cancel.Token.ThrowIfCancellationRequested();
            using var transfer=_gameStore.Value.ClaimGameDownload(job.Key.Parts,request);
            GamesChanged?.Invoke();
            using var renewed = job.Grant is null ? await ResolveGame!(job.Key,cancel.Token).ConfigureAwait(false) : null;
            cancel.Token.ThrowIfCancellationRequested();
            transfer.Save(job.Grant ?? renewed!);
        }
        catch (Exception)
        {
            // 共享传输在释放时按同一次 claim 写回失败或暂停。列表从磁盘读取其状态。
        }
        finally
        {
            job.Grant?.Dispose();
            lock (_lock)
            {
                _games.Remove(job.Key);
                ReleaseSite(job.Key.Source);
                job.Settled.TrySetResult();
            }
            cancel.Dispose();
            GamesChanged?.Invoke();
            PumpQueue();
        }
    }

    private IEnumerable<Task> SuspendGameJobs()
    {
        foreach (var job in _games.Values.ToArray())
        {
            _interruptedGames.Add(job.Key);
            if (job.Cancel is not null)
            {
                yield return job.Cancel.CancelAsync();
                yield return job.Settled.Task;
            }
        }
    }

    private void ResumeGameJobs()
    {
        if (_interruptedGames.Count==0) return;
        foreach (var row in GameRecords().OfType<JsonObject>())
        {
            if (row["key"] is not JsonArray { Count:4 } parts) continue;
            var key=new GameKey(parts[0]!.ToString(),parts[1]!.ToString(),parts[2]!.ToString(),parts[3]!.ToString());
            if (!_interruptedGames.Contains(key) || _games.ContainsKey(key)) continue;
            var status=row["status"]?.ToString();
            if (status=="paused") _gameStore.Value.ChangeGameDownload(key.Parts,"resume");
            else if (status!="queued") continue;
            _games.Add(key,new GameJob(key,null));
        }
        _interruptedGames.Clear();
    }

    public void CloseGameStore()
    {
        lock (_lock)
        {
            foreach (var job in _games.Values) job.Grant?.Dispose();
            _games.Clear();
            if (_gameStore.IsValueCreated) _gameStore.Value.Dispose();
        }
    }
}
