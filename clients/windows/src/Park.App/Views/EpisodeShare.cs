using Park.Core.Models;
using Park.Library;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Park.App.Views;

internal static class EpisodeShare
{
    internal static async Task<StorageFile> CreateAsync(DownloadCoordinator downloads, WorkItem work,
        ChapterInfo chapter, CancellationToken cancellation)
    {
        var directory = Directory.CreateTempSubdirectory("park-episode-");
        var spool = Path.Combine(Path.GetTempPath(), "park-share-" + Guid.NewGuid().ToString("N"));
        bool moved = false;
        try
        {
            var exported = await downloads.ExportEpisodeAsync(work, chapter, directory.FullName, cancellation);
            var name = Path.GetFileName(exported);
            File.Move(exported, spool);
            moved = true;
            // 接收端可以在下载页关闭后多次读取同一份快照。最后一个流引用释放时，系统回收暂存文件。
            var handle = File.OpenHandle(spool, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            moved = false;
            try
            {
                return await StorageFile.CreateStreamedFileAsync(name, async request =>
                {
                    try
                    {
                        var output = request.AsStreamForWrite();
                        var buffer = new byte[65536];
                        long offset = 0;
                        int count;
                        while ((count = await RandomAccess.ReadAsync(handle, buffer, offset)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, count));
                            offset += count;
                        }
                        await output.FlushAsync();
                        output.Dispose();
                    }
                    catch { request.FailAndClose(StreamedFileFailureMode.Failed); }
                }, null).AsTask(cancellation);
            }
            catch { handle.Dispose(); throw; }
        }
        finally
        {
            try { if (moved) File.Delete(spool); }
            finally { directory.Delete(true); }
        }
    }
}
