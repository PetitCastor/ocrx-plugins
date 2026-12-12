using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Ingest;

namespace ItemTrackerPlugin.Window;

/// <summary>
/// The window's Settings tab, on the plugin's side: carries out what the tab asks (<see cref="ViewCommand"/>)
/// and sends it what is in effect (<see cref="SettingsMessage"/>). It edits the same settings.json as the
/// engine's Settings panel, through the same <see cref="TrackerOptions"/> calls, so an edit from either
/// side is the same edit; <see cref="WindowSettingsBackend.SettingsChanged"/> tells the panel.
/// <para>
/// Each request runs off the window's thread and never throws: an action that fails says so in the tab
/// and in the plugin's log, and the values shown fall back to those in effect. A long action asked for
/// again while it runs is ignored rather than queued.
/// </para>
/// </summary>
internal sealed class WindowSettings : IAsyncDisposable
{
    private readonly TrackerOptions _options;
    private readonly string _settingsPath;
    private readonly WindowSettingsBackend _backend;
    private readonly Action<string> _post;
    private readonly Action<string> _log;
    private readonly Func<string> _defaultLogDir;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly Lock _publishGate = new();
    private readonly HashSet<Task> _running = [];
    private readonly SemaphoreSlim _findGate = new(1, 1);
    private SettingsActivity _activity = SettingsActivity.Idle;
    private int _findsPending;
    private string? _lastResetDir;

    public WindowSettings(
        TrackerOptions options, string settingsPath, WindowSettingsBackend backend, Action<string> post,
        Action<string> log, Func<string>? defaultLogDir = null)
    {
        _options = options;
        _settingsPath = settingsPath;
        _backend = backend;
        _post = post;
        _log = log;
        _defaultLogDir = defaultLogDir ?? (() => LogFileLocator.DefaultLogDir);
    }

    internal SettingsActivity Activity
    {
        get { lock (_gate) return _activity; }
    }

    /// <summary>
    /// Sends the tab what is in effect now. Under a lock, so two publishes from different threads reach
    /// the page in the order their states were read. Never throws.
    /// </summary>
    public void Publish()
    {
        lock (_publishGate)
        {
            try
            {
                var (items, places) = _backend.WikiTimes();
                _post(SettingsMessage.From(_options, _defaultLogDir(), items, places, Activity));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log($"ItemTrackerPlugin: could not update the window's settings: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Starts <paramref name="command"/> on the pool and returns its task, which never faults; dispose
    /// waits for every one still running.
    /// </summary>
    public Task Accept(ViewCommand command) => Run(ct => HandleAsync(command, ct));

    /// <summary>
    /// Looks for the newest patch reset in the log folder in effect and sends the tab what it found,
    /// for its "Set to last patch reset" button. Called once the window is up and again whenever the
    /// folder or the logs may have changed. The task never faults.
    /// <para>
    /// The tab hears at once that a search is under way. Searches run one at a time and each reads the
    /// folder only once its turn comes, so one asked for while another already waits adds nothing and
    /// is dropped. A reset found for a folder no longer in effect is not shown.
    /// </para>
    /// </summary>
    public Task FindLastReset()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return Task.CompletedTask;

            // One running and one waiting: the waiting one will read the newest folder anyway.
            if (_findsPending >= 2) return Task.CompletedTask;

            _findsPending++;
            var folderMoved = !string.Equals(_lastResetDir, SearchedLogDir(), StringComparison.OrdinalIgnoreCase);
            _activity = _activity with
            {
                FindingReset = true,
                LastReset = folderMoved ? null : _activity.LastReset,
                ResetSearchFailed = folderMoved ? false : _activity.ResetSearchFailed,
            };
        }
        Publish();

        if (TryRun(FindLastResetAsync, out var task)) return task;

        // The plugin stopped before the search could start: settled here, as nothing else will.
        lock (_gate) _findsPending--;
        return task;
    }

    private string SearchedLogDir() =>
        string.IsNullOrWhiteSpace(_options.LogDir) ? _defaultLogDir() : _options.LogDir;

    private Task Run(Func<CancellationToken, Task> action)
    {
        TryRun(action, out var task);
        return task;
    }

    /// <summary>Starts <paramref name="action"/> on the pool; false, with a completed task, once the plugin is stopping.</summary>
    private bool TryRun(Func<CancellationToken, Task> action, out Task task)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                task = Task.CompletedTask;
                return false;
            }

            var token = _stop.Token;
            task = Task.Run(() => action(token));
            _running.Add(task);
            _ = task.ContinueWith(done =>
            {
                lock (_gate) _running.Remove(done);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return true;
        }
    }

    private async Task HandleAsync(ViewCommand command, CancellationToken ct)
    {
        try
        {
            switch (command.Kind)
            {
                case ViewCommandKind.SaveLogSource:
                    await SaveLogSourceAsync(command.LogDir ?? "", command.InceptionDate ?? "", command.Request, ct);
                    break;
                case ViewCommandKind.SetOpenAtStartup:
                    SetOpenAtStartup(command.Open);
                    break;
                case ViewCommandKind.SetTheme:
                    SetTheme(command.Theme);
                    break;
                case ViewCommandKind.RefreshWiki:
                    await RefreshWikiAsync(ct);
                    break;
                case ViewCommandKind.RescanLogs:
                    await RescanAsync(ct);
                    break;
                case ViewCommandKind.BrowseLogDir:
                    // The window answers this one itself: the picker needs its thread and its form.
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The plugin is stopping: there is no page left to answer, only the log.
            _log($"ItemTrackerPlugin: a settings action from the window ({command.Kind}) stopped with the plugin.");
        }
        catch (Exception ex)
        {
            _log($"ItemTrackerPlugin: a settings action from the window failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Every way out of a save, including one refused at once, ends with <c>SavedRequest</c> set to the
    /// page's request, so the page knows when to let go of what it sent (see view/main.js).
    /// </summary>
    private async Task SaveLogSourceAsync(string logDirText, string dateText, int? request, CancellationToken ct)
    {
        if (!ItemTracker.TryParseWipeDate(dateText, out var date))
        {
            Update(a => a with { LogsNote = ($"\"{dateText}\" is not a date. Pick one, or clear it to read the whole history.", true), SavedRequest = request });
            Publish();
            return;
        }

        if (!TryStart(a => a.Rebuilding, a => a with { Rebuilding = true, LogsNote = null }))
        {
            Update(a => a with { LogsNote = ("A rebuild is already running; save again once it ends.", true), SavedRequest = request });
            Publish();
            return;
        }
        Publish();

        var logDir = string.IsNullOrWhiteSpace(logDirText) ? _defaultLogDir() : logDirText.Trim();
        (string Text, bool Error) note = ("The save was stopped.", true);
        try
        {
            await _backend.ApplyLogSource(logDir, date, ct);
            note = ("Saved. The ledger was rebuilt from the logs.", false);
        }
        catch (DirectoryNotFoundException ex)
        {
            note = ($"Nothing was saved: {ex.Message}", true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log($"ItemTrackerPlugin: could not save the log source: {ex.Message}");
            note = ($"Could not save: {ex.Message}", true);
        }
        finally
        {
            // Whether or not it got as far as the rebuild, what the plugin reads from may have moved.
            _backend.LogSourceChanged();
            _backend.SettingsChanged();
            Update(a => a with { Rebuilding = false, LogsNote = note, SavedRequest = request });
            Publish();
            _ = FindLastReset();
        }
    }

    // Whatever stops a save, the page hears back what is in effect, so its checkbox and theme list never
    // show a value that was not kept.
    private void SetOpenAtStartup(bool open)
    {
        try
        {
            _options.SaveOpenAtStartup(open, _settingsPath);
            _backend.SettingsChanged();
        }
        catch (Exception ex)
        {
            _log($"ItemTrackerPlugin: could not save open at startup: {ex.Message}");
        }
        finally
        {
            Publish();
        }
    }

    private void SetTheme(string? value)
    {
        if (!WindowThemes.TryParse(value, out var theme))
        {
            _log($"ItemTrackerPlugin: ignoring window theme '{value}'; expected system, light or dark.");
            Publish();
            return;
        }

        try
        {
            try
            {
                _options.SaveTheme(theme, _settingsPath);
            }
            catch (Exception ex)
            {
                // Not saved, but the window still takes it for this run.
                _options.Theme = theme;
                _log($"ItemTrackerPlugin: could not save the window theme: {ex.Message}");
            }

            _backend.ApplyTheme(theme);
            _backend.SettingsChanged();
        }
        finally
        {
            Publish();
        }
    }

    private async Task RefreshWikiAsync(CancellationToken ct)
    {
        if (!TryStart(a => a.Refreshing, a => a with { Refreshing = true, NamesNote = null })) return;
        Publish();

        (string Text, bool Error) note = ("The download was stopped.", true);
        try
        {
            var failures = await _backend.RefreshWiki(ct);
            if (failures.Count == 0)
            {
                note = ("Names downloaded from the wiki.", false);
            }
            else
            {
                var details = string.Join("; ", failures.Select(f => $"{f.Source}: {f.Exception.Message}"));
                _log($"ItemTrackerPlugin: could not refresh names from the wiki: {details}");
                note = ($"Could not download {details}. The tracker keeps working; items show their raw class names until the wiki answers.", true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log($"ItemTrackerPlugin: could not refresh names from the wiki: {ex.Message}");
            note = ($"Could not refresh names from the wiki: {ex.Message}", true);
        }
        finally
        {
            // Whatever ended it, the button must come back.
            Update(a => a with { Refreshing = false, NamesNote = note });
            Publish();
        }
    }

    private async Task RescanAsync(CancellationToken ct)
    {
        // A rescan during a rebuild would only queue behind it on the ingest lock.
        if (!TryStart(a => a.Rescanning || a.Rebuilding, a => a with { Rescanning = true, LogsNote = null })) return;
        Publish();

        (string Text, bool Error) note = ("The read was stopped.", true);
        try
        {
            await _backend.Rescan(ct);
            note = ("The logs were read again.", false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log($"ItemTrackerPlugin: could not rescan the logs: {ex.Message}");
            note = ($"Could not read the logs: {ex.Message}", true);
        }
        finally
        {
            Update(a => a with { Rescanning = false, LogsNote = note });
            Publish();
            _ = FindLastReset();
        }
    }

    private async Task FindLastResetAsync(CancellationToken ct)
    {
        var entered = false;
        var logDir = "";
        try
        {
            await _findGate.WaitAsync(ct);
            entered = true;

            logDir = SearchedLogDir();
            var found = _backend.FindLastReset(logDir, ct);
            Settle(logDir, a => a with { LastReset = found, ResetSearchFailed = false });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The plugin is stopping: there is no page left to answer.
            _log("ItemTrackerPlugin: the search for the last character reset stopped with the plugin.");
        }
        catch (Exception ex)
        {
            // The button keeps whatever was found before in this folder; nothing else depends on it.
            _log($"ItemTrackerPlugin: could not look for the last character reset: {ex.Message}");
            Settle(logDir, a => a with { ResetSearchFailed = true });
        }
        finally
        {
            if (entered) _findGate.Release();
            lock (_gate)
            {
                if (--_findsPending == 0) _activity = _activity with { FindingReset = false };
            }
            Publish();
        }
    }

    /// <summary>Takes a search's answer, unless the folder it read is no longer the one in effect.</summary>
    private void Settle(string logDir, Func<SettingsActivity, SettingsActivity> change)
    {
        lock (_gate)
        {
            if (!string.Equals(logDir, SearchedLogDir(), StringComparison.OrdinalIgnoreCase)) return;
            _lastResetDir = logDir;
            _activity = change(_activity);
        }
    }

    /// <summary>Marks an action busy unless it already is; false means it is running and this ask is dropped.</summary>
    private bool TryStart(Func<SettingsActivity, bool> busy, Func<SettingsActivity, SettingsActivity> start)
    {
        lock (_gate)
        {
            if (busy(_activity)) return false;
            _activity = start(_activity);
            return true;
        }
    }

    private void Update(Func<SettingsActivity, SettingsActivity> change)
    {
        lock (_gate) _activity = change(_activity);
    }

    /// <summary>Cancels what is running and waits for it: a rebuild ends with the store it writes to.</summary>
    public async ValueTask DisposeAsync()
    {
        Task[] running;
        lock (_gate)
        {
            _stop.Cancel();
            running = [.. _running];
        }

        await Task.WhenAll(running);
        _stop.Dispose();
        _findGate.Dispose();
    }
}
