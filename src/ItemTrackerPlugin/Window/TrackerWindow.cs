using System.Drawing;
using System.Windows.Forms;

namespace ItemTrackerPlugin.Window;

/// <summary>
/// The plugin's own window and tray icon, on a UI thread of their own: the SDK host loop never waits
/// on them and they never wait on it. The tray icon (tooltip "Item Tracker") opens the window on a
/// click or through its "Open" item; it has no "Quit", because the engine owns the plugin's lifetime.
/// Closing the window hides it, with a balloon the first time (<see cref="CloseNotice"/>). What the page's
/// Settings tab asks for comes out as <see cref="CommandReceived"/>, except the folder picker, which the
/// window shows itself. <see cref="Dispose"/>, called when the host returns, removes both and ends the thread.
/// </summary>
internal sealed class TrackerWindow : IDisposable
{
    internal const string IconResource = "ItemTrackerPlugin.Window.ItemTracker.ico";

    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    private readonly string _viewDir;
    private readonly string _userDataDir;
    private readonly Action<string> _log;
    private readonly CloseNotice _notice = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private Control? _ui;
    private ViewForm? _form;
    private NotifyIcon? _tray;
    private Icon? _windowIcon;
    private readonly Dictionary<string, string> _latest = [];
    private WindowTheme _theme;
    private bool _browsing;

    private const string DataKind = "data";
    private const string SettingsKind = "settings";

    private TrackerWindow(string viewDir, string userDataDir, Action<string> log)
    {
        _viewDir = viewDir;
        _userDataDir = userDataDir;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "Item Tracker window" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>
    /// Starts the UI thread and puts the tray icon up; the window itself is built on the first
    /// <see cref="Show"/>. Returns once the icon is up, or the thread failed.
    /// </summary>
    public static TrackerWindow Start(string viewDir, string userDataDir, Action<string> log)
    {
        var window = new TrackerWindow(viewDir, userDataDir, log);
        window._thread.Start();
        window._ready.Task.Wait();
        return window;
    }

    /// <summary>Shows the window and brings it to the front. Safe from any thread.</summary>
    public void Show() => OnUi(OpenForm);

    /// <summary>Sets the window's colours, now if it is built, else when it is. Safe from any thread.</summary>
    public void SetTheme(WindowTheme theme) => OnUi(() =>
    {
        _theme = theme;
        _form?.SetTheme(theme);
    });

    /// <summary>Gives the page its next view document, kept for a window not built yet. Safe from any thread.</summary>
    public void Post(string message) => PostKind(DataKind, message);

    /// <summary>Gives the Settings tab what is in effect, kept like <see cref="Post"/>. Safe from any thread.</summary>
    public void PostSettings(string message) => PostKind(SettingsKind, message);

    /// <summary>
    /// Raised on the window's thread for each request of the Settings tab; a handler hands the work off,
    /// since the window does not answer while it runs.
    /// </summary>
    public event Action<ViewCommand>? CommandReceived;

    private void PostKind(string kind, string message) => OnUi(() =>
    {
        _latest[kind] = message;
        _form?.Post(kind, message);
    });

    private void OnPageMessage(string json)
    {
        if (!ViewCommand.TryParse(json, out var command) || command is null)
        {
            _log("ItemTrackerPlugin: ignoring a message from the window's page that is not a known request.");
            return;
        }

        if (command.Kind == ViewCommandKind.BrowseLogDir)
        {
            // After the WebView2 event returns: a modal loop inside its handler would run re-entrant.
            OnUi(() => BrowseLogDir(command.LogDir));
            return;
        }

        try
        {
            CommandReceived?.Invoke(command);
        }
        catch (Exception ex)
        {
            _log($"ItemTrackerPlugin: a request from the window failed: {ex.Message}");
        }
    }

    /// <summary>One picker at a time: a second click while one is open is dropped, not queued.</summary>
    private void BrowseLogDir(string? from)
    {
        if (_browsing || _form is null || _form.IsDisposed || !_form.Visible) return;
        _browsing = true;
        try
        {
            ShowFolderPicker(_form, from);
        }
        finally
        {
            _browsing = false;
        }
    }

    private static void ShowFolderPicker(ViewForm form, string? from)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "The Star Citizen folder that holds Game.log, such as LIVE",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (!string.IsNullOrWhiteSpace(from) && Directory.Exists(from)) dialog.InitialDirectory = from;
        // The run may have ended while the picker was open, closing the form under it.
        if (dialog.ShowDialog(form) == DialogResult.OK && !form.IsDisposed) form.Send(SettingsMessage.FolderPicked(dialog.SelectedPath));
    }

    private void Run()
    {
        Control ui;
        Icon trayIcon;
        Icon windowIcon;
        NotifyIcon tray;
        try
        {
            // A fault on this thread is logged, never the WinForms dialog: nobody watches a plugin's
            // background window, and a modal box would freeze the tray icon until dismissed.
            // Thread scope: the application-wide form throws once any window exists, and the SDK
            // overlay may already have made one.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException, threadScope: true);
            Application.ThreadException += (_, e) => _log($"ItemTrackerPlugin: the window failed: {e.Exception.Message}");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // An invisible control whose handle marshals calls onto this thread, window built or not.
            // Reading Handle is what creates it; a parentless control never shown would not otherwise.
            ui = new Control();
            _ = ui.Handle;

            // The tray gets the small size, the window every size: Windows picks the title bar's and
            // the taskbar's from it. Handing the window the 16 px tray icon had both blown up and blurry.
            trayIcon = LoadIcon(SystemInformation.SmallIconSize);
            windowIcon = LoadIcon(size: null);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open", null, (_, _) => OpenForm());
            tray = new NotifyIcon { Icon = trayIcon, Text = "Item Tracker", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) OpenForm();
            };
            tray.BalloonTipClicked += (_, _) => OpenForm();
        }
        catch (Exception ex)
        {
            // No icon and no window, but the tracker and the in-game line carry on without them.
            _log($"ItemTrackerPlugin: the window could not start: {ex.Message}");
            _ready.TrySetResult();
            return;
        }

        (_ui, _windowIcon, _tray) = (ui, windowIcon, tray);
        _ready.TrySetResult();
        Application.Run();

        _form?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        trayIcon.Dispose();
        windowIcon.Dispose();
        ui.Dispose();
    }

    private void OpenForm()
    {
        if (_form is null || _form.IsDisposed)
        {
            _form = new ViewForm(_viewDir, _userDataDir, _windowIcon!, _theme, _log);
            _form.HiddenByUser += OnHidden;
            _form.MessageReceived += OnPageMessage;
            foreach (var (kind, message) in _latest) _form.Post(kind, message);
        }

        _form.Open();
    }

    private void OnHidden()
    {
        if (_notice.TakeFirst()) _tray?.ShowBalloonTip(10_000, CloseNotice.Title, CloseNotice.Text, ToolTipIcon.Info);
    }

    /// <summary>Runs on the UI thread; dropped when the thread is gone or never started.</summary>
    private void OnUi(Action action)
    {
        var ui = _ui;
        if (ui is null || !ui.IsHandleCreated) return;

        try
        {
            ui.BeginInvoke(action);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The thread ended between the check and the call; a window going away has nothing left to show.
            _log($"ItemTrackerPlugin: the window is closed, a call to it was dropped: {ex.Message}");
        }
    }

    /// <summary>The icon at one size, or with every size it ships when <paramref name="size"/> is null.</summary>
    internal static Icon LoadIcon(Size? size)
    {
        using var stream = typeof(TrackerWindow).Assembly.GetManifestResourceStream(IconResource)
            ?? throw new InvalidOperationException($"The icon resource {IconResource} is missing.");
        return size is { } s ? new Icon(stream, s) : new Icon(stream);
    }

    public void Dispose()
    {
        OnUi(() =>
        {
            _form?.CloseForGood();
            Application.ExitThread();
        });

        if (_thread.IsAlive && !_thread.Join(StopWait))
            _log("ItemTrackerPlugin: the window thread did not stop in time.");
    }
}
