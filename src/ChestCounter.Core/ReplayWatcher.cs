namespace ChestCounter.Core;

/// <summary>
/// Watches the Fortnite Demos folder and reports .replay files that may be ready to import.
/// Uses a file-system watcher for quick pickup plus a periodic rescan, since replays are written
/// over a whole match and the watcher alone can miss the moment a file is finished.
/// Only reads file names and timestamps; never touches the Fortnite process.
/// </summary>
public sealed class ReplayWatcher : IDisposable
{
    private readonly string _folder;
    private readonly FileSystemWatcher? _fsw;
    private readonly Timer _timer;

    public event Action<string>? CandidateFound;

    public ReplayWatcher(string folder, TimeSpan scanInterval)
    {
        _folder = folder;
        if (Directory.Exists(folder))
        {
            _fsw = new FileSystemWatcher(folder, "*.replay")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _fsw.Created += (_, e) => CandidateFound?.Invoke(e.FullPath);
            _fsw.Renamed += (_, e) => CandidateFound?.Invoke(e.FullPath);
        }
        _timer = new Timer(_ => Scan(), null, TimeSpan.FromSeconds(5), scanInterval);
    }

    public bool FolderExists => Directory.Exists(_folder);

    public void Scan()
    {
        if (!Directory.Exists(_folder)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_folder, "*.replay"))
            {
                CandidateFound?.Invoke(f);
            }
        }
        catch (IOException) { /* folder briefly unavailable */ }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _fsw?.Dispose();
    }
}
