using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// The folder picker behind the Settings tab's "Browse" button. The page cannot open one: it runs in a
/// sandboxed frame of the OCRX window, which allows no file dialog. So the plugin shows the Windows
/// picker itself, on a short-lived STA thread of its own, and hands the page the chosen path.
/// <para>
/// The plugin's process is not the foreground one, so a picker with no owner could open behind the
/// OCRX window the user just clicked in. It is owned by a tiny transparent topmost form of this process,
/// centred on that window: an owned window stays above its owner, and nothing is ever attached to the
/// OCRX window itself, so a plugin that dies with the picker open leaves OCRX untouched.
/// </para>
/// </summary>
internal static class FolderPicker
{
    internal const string Description = "The Star Citizen folder that holds Game.log, such as LIVE";

    /// <summary>
    /// How long the picker waits to learn whether the typed folder exists before opening without it: a
    /// folder on a network share that is gone can block that check for the share's whole timeout.
    /// </summary>
    private static readonly TimeSpan ExistsWait = TimeSpan.FromMilliseconds(500);

    private static readonly Lazy<bool> DpiAware = new(() =>
    {
        // Once per process, before the first window of this process; a later call cannot change it.
        try
        {
            return Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    });

    /// <summary>The folder picked, or null when the picker was cancelled or could not open.</summary>
    public static Task<string?> PickAsync(string? from, CancellationToken ct)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.TrySetResult(ct.IsCancellationRequested ? null : Show(from));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Item Tracker folder picker",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static string? Show(string? from)
    {
        _ = DpiAware.Value;
        var centre = ForegroundCentre();
        using var owner = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            TopMost = true,
            Opacity = 0,
            StartPosition = FormStartPosition.Manual,
            Size = new Size(1, 1),
            Location = centre ?? Point.Empty,
        };
        if (centre is null) owner.StartPosition = FormStartPosition.CenterScreen;
        owner.Show();
        owner.Activate();

        using var dialog = new FolderBrowserDialog
        {
            Description = Description,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (!string.IsNullOrWhiteSpace(from) && ExistsSoon(from)) dialog.InitialDirectory = from;
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private static bool ExistsSoon(string path)
    {
        var check = Task.Run(() => Directory.Exists(path));
        return check.Wait(ExistsWait) && check.Result;
    }

    /// <summary>The centre of the window in front, which is the OCRX window when the click came from its page.</summary>
    private static Point? ForegroundCentre()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return null;
        return new Point(rect.Left + (rect.Right - rect.Left) / 2, rect.Top + (rect.Bottom - rect.Top) / 2);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
}
