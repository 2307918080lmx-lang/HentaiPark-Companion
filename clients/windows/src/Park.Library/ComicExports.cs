using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Native.Bindings;
using System.Text.Json;

namespace Park.Library;

public sealed partial class DownloadCoordinator
{
    public sealed record ComicExport(Guid Id, string Source, string Work, string Title, bool Pdf, int? FileCount);

    private readonly List<ComicExport> _exports = [];
    private readonly SemaphoreSlim _exportDirectoryGate = new(1, 1);
    public event Action? ExportsChanged;

    private static HashSet<string> SavedExportDirectories()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(AppPaths.ExportDirectoriesFile)) return roots;
        var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(AppPaths.ExportDirectoriesFile));
        if (paths is null) throw new InvalidDataException();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new InvalidDataException();
            roots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }
        return roots;
    }

    private async Task RememberExportDirectoryAsync(string downloads)
    {
        await _exportDirectoryGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var roots = SavedExportDirectories();
            if (roots.Add(Path.GetFullPath(Path.Combine(downloads, "exports"))))
                await AppPaths.WriteTextAtomicAsync(AppPaths.ExportDirectoriesFile, JsonSerializer.Serialize(roots)).ConfigureAwait(false);
        }
        finally { _exportDirectoryGate.Release(); }
    }

    public static FileInfo[] ExportedFiles()
    {
        var roots = SavedExportDirectories();
        roots.Add(Path.GetFullPath(Path.Combine(AppSettings.Instance.DownloadDirectory, "exports")));
        return roots.Select(path => new DirectoryInfo(path))
            .Where(dir => dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .SelectMany(dir => dir.EnumerateFiles())
            .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                (file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".cbz", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public void RemoveExportedFile(FileInfo selected)
    {
        var current = ExportedFiles().FirstOrDefault(file => file.FullName.Equals(selected.FullName, StringComparison.OrdinalIgnoreCase));
        if (current is null || current.Length != selected.Length || current.LastWriteTimeUtc != selected.LastWriteTimeUtc)
            throw new IOException();
        current.Delete();
        ExportsChanged?.Invoke();
    }

    public IReadOnlyList<ComicExport> ExportJobs()
    {
        lock (_lock) return [.. _exports];
    }

    public void RemoveExport(Guid id)
    {
        lock (_lock) _exports.RemoveAll(job => job.Id == id && job.FileCount.HasValue);
        ExportsChanged?.Invoke();
    }

    public async Task ExportComicAsync(DownloadTaskItem target, int? pdfPages)
    {
        var work = target.Work;
        var pdf = pdfPages.HasValue;
        var job = new ComicExport(Guid.NewGuid(), work.Source, work.Id, work.Title, pdf, null);
        string[] chapters;
        lock (_lock)
        {
            if (_exports.Any(existing => existing.Source == work.Source && existing.Work == work.Id &&
                existing.Pdf == pdf && existing.FileCount is null)) return;
            chapters = _tasks.Where(t => t.Status == DownloadStatus.Completed && t.Work.Source == work.Source &&
                t.Work.Id == work.Id && t.Work.MediaKind == "comic").OrderBy(t => t.CreatedAt)
                .ThenBy(t => t.ChapterId, StringComparer.Ordinal).Select(t => t.ChapterId).ToArray();
            _exports.Insert(0, job);
        }
        ExportsChanged?.Invoke();
        var count = -1;
        try
        {
            if (pdfPages is int limit) AppSettings.Instance.PdfPagesPerFile = limit;
            var downloads = AppSettings.Instance.DownloadDirectory;
            await RememberExportDirectoryAsync(downloads).ConfigureAwait(false);
            var files = await _db.Progress.ExportComicAsync(work.Source, work.Id, chapters, pdf ? ComicFormat.Pdf : ComicFormat.Cbz,
                pdfPages ?? 0, downloads, L.CurrentLocale).ConfigureAwait(false);
            count = files.Length;
        }
        finally
        {
            lock (_lock)
            {
                var index = _exports.FindIndex(existing => existing.Id == job.Id);
                _exports[index] = job with { FileCount = count };
            }
            ExportsChanged?.Invoke();
        }
    }
}
