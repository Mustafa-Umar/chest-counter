using System.Globalization;
using System.IO;
using System.Media;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChestCounter.Core;
using ChestCounter.ReplayReader;
using Microsoft.Win32;

namespace ChestCounter.App;

public partial class MainWindow : Window
{
    private ChestDatabase _db = null!;
    private AppSettings _settings = null!;
    private ReplayImporter _importer = null!;
    private ReplayCleanup _cleanup = null!;
    private ReplayWatcher? _watcher;
    private GlobalHotkey? _hotkey;
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _announcedRecording = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _cleanupTimer = new() { Interval = TimeSpan.FromHours(1) };
    private bool _settingsConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => { _watcher?.Dispose(); _hotkey?.Dispose(); };
    }

    // ---- startup ---------------------------------------------------------------------------

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _db = new ChestDatabase(App.DbPathOverride ?? ChestDatabase.DefaultPath);
        _settingsConfirmed = _db.HasSavedSettings();
        _settings = _db.LoadSettings();
        if (App.DemosOverride != null) _settings.DemosFolder = App.DemosOverride;

        _importer = new ReplayImporter(_db);
        _cleanup = new ReplayCleanup(_db);

        ManualTypeBox.ItemsSource = ChestTypes.ManualTypes;
        HotkeyTypeBox.ItemsSource = ChestTypes.ManualTypes;
        ManualTypeBox.SelectedItem = ChestTypes.Regular;

        LoadSettingsIntoForm();
        DbPathText.Text = "Your chest history is saved in: " + _db.FilePath;

        if (!_settingsConfirmed)
        {
            FirstRunBanner.Visibility = Visibility.Visible;
            Tabs.SelectedItem = SettingsTab;
        }

        ApplyHotkey();
        StartWatcher();
        Refresh();

        _cleanupTimer.Tick += (_, _) => RunAutoCleanup();
        _cleanupTimer.Start();

        // Catch up on matches played while the app was closed, then tidy up.
        await ImportFolder(_settings.DemosFolder, retryFailed: false, announce: false);
        RunAutoCleanup();
    }

    private void StartWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!_settings.AutoImport)
        {
            WatcherStatusText.Text = "Automatic counting is off";
            return;
        }

        _watcher = new ReplayWatcher(_settings.DemosFolder, TimeSpan.FromSeconds(30));
        _watcher.CandidateFound += path => Dispatcher.InvokeAsync(() => _ = QueueImport(path));
        WatcherStatusText.Text = _watcher.FolderExists
            ? "Watching for new replays"
            : "Replay folder not found. Turn on replays in Fortnite, or check Settings";
    }

    // ---- importing -------------------------------------------------------------------------

    private async Task QueueImport(string path, bool retryFailed = false)
    {
        if (!_inFlight.Add(path)) return;
        try
        {
            var result = await _importer.ImportAsync(path, retryFailed);
            HandleImportResult(result, announce: true);
            if (result.Outcome == ImportOutcome.Imported) RunAutoCleanup();
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't import {Path.GetFileName(path)}: {ex.Message}", error: true);
        }
        finally
        {
            _inFlight.Remove(path);
        }
    }

    private void HandleImportResult(ImportResult r, bool announce)
    {
        var name = Path.GetFileName(r.FilePath);
        switch (r.Outcome)
        {
            case ImportOutcome.Imported:
                _announcedRecording.Remove(r.FilePath);
                var n = CountedChests(r.Match!);
                if (announce) SetStatus($"Counted {name}: {n} chest{(n == 1 ? "" : "s")} opened by you.");
                Refresh();
                break;
            case ImportOutcome.Failed:
                if (announce) SetStatus(r.Message == ReplayAnalyzer.UnfinishedMessage
                    ? $"{name}: {r.Message}"
                    : $"Couldn't read {name}. It's kept so it can be retried later. ({r.Message})", error: true);
                Refresh();
                break;
            case ImportOutcome.StillRecording:
                if (_announcedRecording.Add(r.FilePath))
                    WatcherStatusText.Text = "Match in progress. It will be counted when it ends";
                break;
        }
    }

    private async Task<List<ImportResult>> ImportFolder(string folder, bool retryFailed, bool announce)
    {
        if (!Directory.Exists(folder)) return new();
        SetStatus("Reading replays…");
        var files = Directory.EnumerateFiles(folder, "*.replay").OrderBy(File.GetLastWriteTimeUtc).ToList();
        var results = new List<ImportResult>();
        for (var i = 0; i < files.Count; i++)
        {
            if (!_inFlight.Add(files[i])) continue;
            try
            {
                SetStatus($"Reading replays… {i + 1} of {files.Count}");
                var r = await _importer.ImportAsync(files[i], retryFailed);
                results.Add(r);
                HandleImportResult(r, announce: false);
            }
            finally
            {
                _inFlight.Remove(files[i]);
            }
        }
        Refresh();
        SetStatus(Summarise(results));
        return results;
    }

    private static string Summarise(List<ImportResult> results)
    {
        var imported = results.Where(r => r.Outcome == ImportOutcome.Imported).ToList();
        var failed = results.Count(r => r.Outcome is ImportOutcome.Failed or ImportOutcome.KnownFailed);
        var counted = results.Count(r => r.Outcome == ImportOutcome.AlreadyCounted);
        var recording = results.Count(r => r.Outcome == ImportOutcome.StillRecording);
        var parts = new List<string>();
        if (imported.Count > 0) parts.Add($"{imported.Count} new match{(imported.Count == 1 ? "" : "es")} counted ({imported.Sum(r => CountedChests(r.Match!))} chests)");
        if (counted > 0) parts.Add($"{counted} already counted");
        if (failed > 0) parts.Add($"{failed} couldn't be read (kept for retry)");
        if (recording > 0) parts.Add($"{recording} still recording");
        return parts.Count == 0 ? "No replays found." : string.Join(" · ", parts);
    }

    private static int CountedChests(MatchRecord m) => m.Chests.Where(c => ChestTypes.IsChest(c.ChestType)).Sum(c => c.Count);

    private async void ImportFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Fortnite replays (*.replay)|*.replay", Multiselect = true, InitialDirectory = Directory.Exists(_settings.DemosFolder) ? _settings.DemosFolder : null };
        if (dlg.ShowDialog(this) != true) return;
        var results = new List<ImportResult>();
        foreach (var f in dlg.FileNames)
        {
            SetStatus($"Reading {Path.GetFileName(f)}…");
            var r = await _importer.ImportAsync(f, retryFailed: true);
            results.Add(r);
        }
        Refresh();
        SetStatus(Summarise(results), error: results.Any(r => r.Outcome == ImportOutcome.Failed));
    }

    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder of .replay files" };
        if (dlg.ShowDialog(this) != true) return;
        await ImportFolder(dlg.FolderName, retryFailed: true, announce: true);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(_settings.DemosFolder))
        {
            SetStatus("The replay folder doesn't exist yet. Turn on replays in Fortnite (Settings → Game → Replays) and play a match.", error: true);
            return;
        }
        await ImportFolder(_settings.DemosFolder, retryFailed: false, announce: true);
    }

    private async void RetryFailed_Click(object sender, RoutedEventArgs e)
    {
        var failed = _db.GetMatches().Where(m => m.Status == MatchStatus.Failed && File.Exists(m.FilePath)).ToList();
        if (failed.Count == 0) { SetStatus("No failed replays to retry."); return; }
        var results = new List<ImportResult>();
        foreach (var m in failed)
        {
            SetStatus($"Retrying {m.FileName}…");
            results.Add(await _importer.ImportAsync(m.FilePath, retryFailed: true));
        }
        Refresh();
        SetStatus("Retry: " + Summarise(results), error: results.Any(r => r.Outcome == ImportOutcome.Failed));
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"chest-counter-{DateTime.Now:yyyy-MM-dd}.csv" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, CsvExporter.Export(_db));
        SetStatus("Exported to " + dlg.FileName);
    }

    // ---- manual count ----------------------------------------------------------------------

    private void ManualPlus_Click(object sender, RoutedEventArgs e) => AddManual(+1, "manual");
    private void ManualMinus_Click(object sender, RoutedEventArgs e) => AddManual(-1, "manual");

    private void AddManual(int delta, string note, string? type = null)
    {
        type ??= ManualTypeBox.SelectedItem as string ?? ChestTypes.Regular;
        _db.AddAdjustment(type, delta, note);
        Refresh();
        SetStatus($"{(delta > 0 ? "Added" : "Removed")} 1 {type} ({note}).");
    }

    private void UndoAdjustment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: long id })
        {
            _db.DeleteAdjustment(id);
            Refresh();
            SetStatus("Manual change undone.");
        }
    }

    private void ApplyHotkey()
    {
        _hotkey?.Dispose();
        _hotkey = null;
        if (!_settings.HotkeyEnabled)
        {
            HotkeyHint.Text = "Hotkey is off (see Settings).";
            return;
        }

        _hotkey = new GlobalHotkey(this, ModifierKeys.Control | ModifierKeys.Alt, Key.C, () =>
        {
            AddManual(+1, "hotkey", _settings.HotkeyChestType);
            SystemSounds.Asterisk.Play();
        });
        HotkeyHint.Text = _hotkey.IsRegistered
            ? $"Tip: press {_hotkey.Description} anywhere, even in Fortnite, to add +1 {_settings.HotkeyChestType}. You'll hear a ding."
            : $"{_hotkey.Description} is already used by another app, so the hotkey is off.";
    }

    // ---- chest types -----------------------------------------------------------------------

    private void ClassInclude_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string path } cb) return;
        var include = cb.IsChecked == true;
        var byDefault = ChestTypes.IsChest(ChestTypes.Classify(path, null));
        _db.SetClassOverride(path, include == byDefault ? null : include);
        Refresh();
    }

    // ---- cleanup ---------------------------------------------------------------------------

    private void RunAutoCleanup()
    {
        if (!_settingsConfirmed || !_settings.CleanupEnabled) return;
        var result = _cleanup.RunIfEnabled(_settings, DateTime.Now);
        if (result.Deleted > 0)
        {
            SetStatus($"Cleanup: deleted {result.Deleted} old replay{(result.Deleted == 1 ? "" : "s")}, freed {FormatSize(result.BytesFreed)}. Your total didn't change.");
        }
        if (result.Errors.Count > 0) SetStatus("Cleanup problem: " + result.Errors[0], error: true);
        Refresh();
    }

    private void CleanupNow_Click(object sender, RoutedEventArgs e)
    {
        var plan = _cleanup.Plan(_settings, DateTime.Now);
        if (plan.Items.Count == 0)
        {
            SetStatus("Nothing to clean up right now.");
            return;
        }

        var how = _settings.DeleteMode == DeleteMode.Permanent ? "permanently delete" : "move to the Recycle Bin";
        var ok = MessageBox.Show(this,
            $"This will {how} {plan.Items.Count} replay file{(plan.Items.Count == 1 ? "" : "s")} ({FormatSize(plan.TotalBytes)}).\n\nYour chest total and match history won't change.",
            "Clean up replays", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        var result = _cleanup.Run(plan, _settings.DeleteMode, DateTime.Now);
        Refresh();
        SetStatus($"Deleted {result.Deleted} replay(s), freed {FormatSize(result.BytesFreed)}. Your total didn't change."
                  + (result.Errors.Count > 0 ? " Problems: " + string.Join("; ", result.Errors) : ""), error: result.Errors.Count > 0);
    }

    // ---- settings --------------------------------------------------------------------------

    private void LoadSettingsIntoForm()
    {
        StartingCountBox.Text = _settings.StartingCount.ToString(CultureInfo.CurrentCulture);
        DemosFolderBox.Text = _settings.DemosFolder;
        AutoImportBox.IsChecked = _settings.AutoImport;
        CleanupEnabledBox.IsChecked = _settings.CleanupEnabled;
        MaxAgeBox.Text = _settings.MaxAgeDays.ToString(CultureInfo.CurrentCulture);
        MaxGbBox.Text = _settings.MaxTotalGb.ToString("0.##", CultureInfo.CurrentCulture);
        FailedAgeBox.Text = _settings.FailedMaxAgeDays.ToString(CultureInfo.CurrentCulture);
        DeletePermanentRadio.IsChecked = _settings.DeleteMode == DeleteMode.Permanent;
        DeleteRecycleRadio.IsChecked = _settings.DeleteMode == DeleteMode.RecycleBin;
        HotkeyEnabledBox.IsChecked = _settings.HotkeyEnabled;
        HotkeyTypeBox.SelectedItem = ChestTypes.ManualTypes.Contains(_settings.HotkeyChestType) ? _settings.HotkeyChestType : ChestTypes.Regular;
    }

    private void BrowseDemos_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Fortnite replay folder (FortniteGame\\Saved\\Demos)" };
        if (Directory.Exists(DemosFolderBox.Text)) dlg.InitialDirectory = DemosFolderBox.Text;
        if (dlg.ShowDialog(this) == true) DemosFolderBox.Text = dlg.FolderName;
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();
        int ParseInt(TextBox box, string label, int min)
        {
            if (int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) && v >= min) return v;
            errors.Add($"{label} must be a whole number ≥ {min}.");
            return min;
        }

        var starting = ParseInt(StartingCountBox, "Starting count", 0);
        var maxAge = ParseInt(MaxAgeBox, "Days before deleting", 0);
        var failedAge = ParseInt(FailedAgeBox, "Days to keep unreadable replays", 1);
        if (!double.TryParse(MaxGbBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var maxGb) || maxGb < 0)
        {
            errors.Add("GB limit must be a number ≥ 0.");
        }
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors), "Check your settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var folderChanged = !string.Equals(_settings.DemosFolder, DemosFolderBox.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        var autoImportChanged = _settings.AutoImport != (AutoImportBox.IsChecked == true);

        _settings.StartingCount = starting;
        _settings.DemosFolder = DemosFolderBox.Text.Trim();
        _settings.AutoImport = AutoImportBox.IsChecked == true;
        _settings.CleanupEnabled = CleanupEnabledBox.IsChecked == true;
        _settings.MaxAgeDays = maxAge;
        _settings.MaxTotalGb = maxGb;
        _settings.FailedMaxAgeDays = failedAge;
        _settings.DeleteMode = DeleteRecycleRadio.IsChecked == true ? DeleteMode.RecycleBin : DeleteMode.Permanent;
        _settings.HotkeyEnabled = HotkeyEnabledBox.IsChecked == true;
        _settings.HotkeyChestType = HotkeyTypeBox.SelectedItem as string ?? ChestTypes.Regular;

        _db.SaveSettings(_settings);
        var firstSave = !_settingsConfirmed;
        _settingsConfirmed = true;
        FirstRunBanner.Visibility = Visibility.Collapsed;
        SettingsSavedText.Text = $"  Saved at {DateTime.Now:HH:mm:ss}";

        ApplyHotkey();
        if (folderChanged || autoImportChanged) StartWatcher();
        Refresh();

        if (folderChanged || firstSave) await ImportFolder(_settings.DemosFolder, retryFailed: false, announce: true);
        RunAutoCleanup();
    }

    // ---- view ------------------------------------------------------------------------------

    private void Refresh()
    {
        var totals = _db.GetTotals(_settings.StartingCount);
        TotalText.Text = totals.Total.ToString("N0", CultureInfo.CurrentCulture);
        var brokenNote = totals.BrokenFromReplays > 0 ? $" ({totals.BrokenFromReplays:N0} broken)" : "";
        TotalBreakdownText.Text = $"{totals.StartingCount:N0} starting  +  {totals.FromReplays:N0} from replays{brokenNote}  {(totals.FromManual >= 0 ? "+" : "−")}  {Math.Abs(totals.FromManual):N0} manual";
        TypeChips.ItemsSource = totals.ByType.Select(t => new { Name = t.ChestType, Count = t.Count.ToString("N0", CultureInfo.CurrentCulture) }).ToList();

        var overrides = _db.GetClassOverrides();
        var matches = _db.GetMatches();
        MatchesGrid.ItemsSource = matches.Select(m => MatchRow.From(m, overrides)).ToList();
        var failed = matches.Count(m => m.Status == MatchStatus.Failed);
        MatchesHint.Text = matches.Count == 0
            ? "No matches yet. Turn on Fortnite → Settings → Game → Replays (Battle Royale) and play a match. It's counted automatically when the match ends. You can also import replay files with the buttons above."
            : $"{matches.Count} match{(matches.Count == 1 ? "" : "es")} · chests you opened or broke are counted. Teammates' and enemies' chests are ignored, including while you spectate"
              + (failed > 0 ? $" · {failed} couldn't be read and are NOT in the total. Try 'Retry failed replays' after an app update" : "");

        AdjustmentsGrid.ItemsSource = _db.GetAdjustments().Select(a => new
        {
            a.Id,
            When = a.At.ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture),
            a.ChestType,
            Change = a.Delta > 0 ? $"+{a.Delta}" : $"−{-a.Delta}",
            Note = a.Note,
        }).ToList();

        ClassesGrid.ItemsSource = _db.GetContainerClasses().Select(c => new
        {
            c.ClassPath,
            c.ChestType,
            c.Included,
            ShortName = ChestTypes.ShortName(c.ClassPath),
            OverrideNote = c.IsOverridden ? "changed by you" : "",
        }).OrderByDescending(c => c.Included).ThenBy(c => c.ChestType).ToList();

        RefreshCleanup();
    }

    private void RefreshCleanup()
    {
        var s = _settings;
        CleanupRulesText.Text = (s.CleanupEnabled ? "Automatic cleanup is ON. " : "Automatic cleanup is OFF (you can still clean up by hand). ")
            + $"Counted replays are deleted {(s.MaxAgeDays == 0 ? "as soon as they're counted" : $"after {s.MaxAgeDays} day(s)")}"
            + (s.MaxTotalGb > 0 ? $", or sooner to stay under {s.MaxTotalGb:0.#} GB" : "")
            + $". Replays that couldn't be read are kept {s.FailedMaxAgeDays} days for a retry. Only replays in your Fortnite replay folder that this app has counted are ever deleted, and your total never changes. Mode: "
            + (s.DeleteMode == DeleteMode.Permanent ? "delete permanently." : "move to Recycle Bin.");

        var plan = _cleanup.Plan(s, DateTime.Now);
        CleanupPreviewGrid.ItemsSource = plan.Items.Select(i => new { i.Match.FileName, Size = FormatSize(i.Bytes), i.Reason }).ToList();
        CleanupPreviewText.Text = plan.Items.Count == 0
            ? "Nothing to delete right now."
            : $"{plan.Items.Count} replay(s) can be deleted, freeing {FormatSize(plan.TotalBytes)}.";
        CleanupNowButton.IsEnabled = plan.Items.Count > 0;

        CleanupLogGrid.ItemsSource = _db.GetCleanupLog().Select(l => new
        {
            When = l.At.ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture),
            l.FileName,
            Size = FormatSize(l.Bytes),
            Chests = l.Chests?.ToString(CultureInfo.CurrentCulture) ?? "-",
            Mode = l.Mode == DeleteMode.Permanent ? "Deleted" : "Recycle Bin",
            l.Reason,
        }).ToList();
    }

    private void SetStatus(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = error ? (Brush)FindResource("Danger") : (Brush)FindResource("Ink");
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };
}

/// <summary>One row of the Matches table.</summary>
public sealed class MatchRow
{
    public string Date { get; init; } = "";
    public string Mode { get; init; } = "";
    public string YourChests { get; init; } = "";
    public string Breakdown { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Error { get; init; }
    public bool IsFailed { get; init; }
    public string FileState { get; init; } = "";

    public static MatchRow From(MatchRecord m, IReadOnlyDictionary<string, bool> overrides)
    {
        var counted = m.Chests.Where(c => ChestDatabase.IsIncluded(c.ClassPath, overrides))
            .GroupBy(c => c.ChestType).Select(g => (Type: g.Key, Count: g.Sum(c => c.Count), Broken: g.Sum(c => c.Broken))).ToList();
        var notCounted = m.Chests.Where(c => !ChestDatabase.IsIncluded(c.ClassPath, overrides)).Sum(c => c.Count);

        var breakdown = string.Join(" · ", counted.Select(c =>
            $"{c.Type.Replace(" Chest", "")} {c.Count}" + (c.Broken > 0 ? $" ({c.Broken} broken)" : "")));
        if (notCounted > 0) breakdown += (breakdown.Length > 0 ? "   " : "") + $"(+{notCounted} other containers, not counted)";

        var fileState = m.FileDeletedAt is { } d
            ? $"Deleted {d:d MMM}"
            : File.Exists(m.FilePath) ? "Kept" : "Gone";

        return new MatchRow
        {
            Date = FormatDate(m.RecordedAt ?? m.ImportedAt),
            Mode = PrettyPlaylist(m.Playlist),
            YourChests = m.Status == MatchStatus.Ok ? counted.Sum(c => c.Count).ToString(CultureInfo.CurrentCulture) : "?",
            Breakdown = m.Status == MatchStatus.Ok ? (breakdown.Length > 0 ? breakdown : "none") : "",
            Status = m.Status == MatchStatus.Ok ? "Counted"
                : m.Error == ReplayAnalyzer.UnfinishedMessage ? "Game crashed: add chests with +1"
                : "Couldn't read (not counted)",
            Error = m.Error,
            IsFailed = m.Status == MatchStatus.Failed,
            FileState = fileState,
        };
    }

    private static string FormatDate(DateTime d) =>
        d.ToString(d.Year == DateTime.Now.Year ? "ddd d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);

    private static string PrettyPlaylist(string? playlist)
    {
        if (string.IsNullOrEmpty(playlist)) return "-";
        var name = playlist.Replace("Playlist_", "", StringComparison.OrdinalIgnoreCase).Replace('_', ' ');
        return Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").Trim();
    }
}
