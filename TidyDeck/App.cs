using System.Windows.Controls;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TidyDeck.Boxes;
using TidyDeck.Services;
using Forms = System.Windows.Forms;

using DeckUpdates;

namespace TidyDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        Updater.Init("TidyDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("TIDYDECK_DATA") is not { Length: > 0 });

        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) { QuitRunning(); return 0; }
        if (args.Contains("--restore", StringComparer.OrdinalIgnoreCase))
        {
            // Windows' desktop icons back on if TidyDeck turned them off (TidyDeck isn't running, or is asked to quit first)
            QuitRunning();
            Desk.RestoreIcons();
            return 0;
        }

        // one TidyDeck per Windows user and data folder: a second start only brings the first one's window up
        var key = Environment.GetEnvironmentVariable("TIDYDECK_DATA") is { Length: > 0 } data
            ? "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : "";
        using var mutex = new Mutex(false, @"Local\TidyDeck-Running" + key);
        bool first;
        try { first = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        // "TidyDeck.exe --toggle": hides or shows what is on the desktop, like a double-click on it (nothing to do without a running one)
        var toggle = Asked.Is(args);
        if (toggle && first)
        {
            mutex.ReleaseMutex();
            return 1;
        }
        if (!first)
        {
            if (toggle)
            {
                Asked.Leave(args);
                return 0;
            }
            try { File.WriteAllText(Paths.ShowRequest, DateTime.UtcNow.ToString("O")); }
            catch (Exception e) { Log.Write(e, "Show request"); }
            return 0;
        }
        // the boxes are always on screen, so WPF's GPU renderer would stay loaded the whole time (~30 MB, ~25 threads for
        // its Direct3D device and the graphics driver); boxes are flat and still, so drawing them on the CPU costs nothing noticeable
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        try
        {
            new App(startHidden: args.Contains("--tray", StringComparer.OrdinalIgnoreCase)).Run();
        }
        finally { mutex.ReleaseMutex(); }
        return 0;
    }

    /// <summary>"TidyDeck.exe --quit": asks the running TidyDeck (same data folder) to exit and waits up to 15 s for it to be gone.</summary>
    private static void QuitRunning()
    {
        var me = Environment.ProcessId;
        bool Running() => Process.GetProcessesByName("TidyDeck").Any(p => p.Id != me);
        if (!Running()) return;
        File.WriteAllText(Paths.QuitRequest, DateTime.UtcNow.ToString("O"));
        var until = DateTime.UtcNow.AddSeconds(15);
        while (Running() && DateTime.UtcNow < until) Thread.Sleep(200);
        try { File.Delete(Paths.QuitRequest); } catch { }
    }
}

/// <summary>
/// TidyDeck: boxes on the desktop that hold its icons (or show a folder), roll up, hide with a double-click, keep their arrangement per
/// screen setup, and a clean-up for leftover files. Runs in the tray; the window is for settings, layouts and the clean-up.
/// </summary>
internal sealed class App(bool startHidden) : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public new static App Current => (App)Application.Current;

    public Desk Desk { get; } = new();

    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _hideItem;
    private MainWindow? _window;
    private FileSystemWatcher? _requests;
    private DispatcherTimer? _daily;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/TidyDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: startHidden, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };
        // logging off or shutting down: boxed items stay hidden (TidyDeck starts with Windows and shows them in their boxes again)

        Desk.HiddenChanged += () => { if (_hideItem is not null) _hideItem.Checked = Desk.Hidden; };
        Desk.Start();
        CreateTray();
        WatchRequests();
        Asked.Watch(Dispatcher, _ => Desk.SetHidden(!Desk.Hidden));

        if (!Store.Current.Welcomed)
        {
            Store.Update(x => x.Welcomed = true);
            Services.Startup.Set(true);
            ShowPage("boxes");
        }
        else if (!startHidden) ShowWindow();
        Updater.AfterStart(() => _window, quit: Quit);

        // once a day: a snapshot of the arrangement, and the weekly look for leftover files
        _daily = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _daily.Tick += (_, _) => Daily();
        _daily.Start();
        Dispatcher.BeginInvoke(Daily, DispatcherPriority.ApplicationIdle);
    }

    private void Daily()
    {
        var s = Store.Current;
        if (s.LastDailySnapshot.Date < DateTime.Today && Desk.Boxes.Count > 0)
        {
            Layouts.Snapshot(Desk.Capture(""), "Daily snapshot");
            Store.Update(x => x.LastDailySnapshot = DateTime.Now);
        }
        if (s.JunkReminder && DateTime.Now - s.LastJunkCheck > TimeSpan.FromDays(7)) _ = WeeklyJunk();
    }

    private bool _junkBusy;

    private async Task WeeklyJunk()
    {
        if (_junkBusy) return;
        _junkBusy = true;
        try
        {
            var settings = Store.Current;
            var folders = Desk.BoxFolders;
            var found = await Task.Run(() => Junk.Scan(settings, folders));
            Store.Update(x => x.LastJunkCheck = DateTime.Now);
            var ticked = found.Where(f => f.Ticked).ToList();
            if (ticked.Count == 0) return;
            _tray?.ShowBalloonTip(8000, "TidyDeck found leftover files",
                $"{ticked.Count} file{(ticked.Count == 1 ? "" : "s")} ({Junk.Size(ticked.Sum(f => f.Size))}) on the desktop or in Downloads look left over. Click to look at them; nothing is binned without asking.",
                Forms.ToolTipIcon.None);
            _balloonPage = "clean";
        }
        catch (Exception e) { Log.Write(e, "Weekly clean-up"); }
        finally { _junkBusy = false; }
    }

    private string _balloonPage = "boxes";

    // ---------- the window ----------

    public void ShowWindow()
    {
        if (_exiting) return;
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closing += (_, _) =>
            {
                if (_exiting || Store.Current.ToldAboutTray) return;
                Store.Update(x => x.ToldAboutTray = true);
                _tray?.ShowBalloonTip(4000, "TidyDeck is still running",
                    "It keeps the boxes on your desktop. Right-click its icon in the tray to exit.", Forms.ToolTipIcon.None);
            };
            _window.Closed += (_, _) => _window = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Opens the window on a page ("boxes", "layouts", "clean", "settings").</summary>
    public void ShowPage(string page)
    {
        ShowWindow();
        _window?.Go(page);
    }

    // ---------- things the tray, boxes and window share ----------

    /// <summary>A new folder portal: pick a folder, a box shows it.</summary>
    public void NewPortal()
    {
        var dialog = new OpenFolderDialog { Title = "The folder the new box shows" };
        if (dialog.ShowDialog() != true) return;
        var name = Path.GetFileName(dialog.FolderName.TrimEnd('\\'));
        Desk.NewBox(name.Length > 0 ? name : dialog.FolderName, portal: dialog.FolderName);
    }

    /// <summary>"Sort my desktop": which files and folders move into which box, ticked by the user first.</summary>
    public async void SortDesktop(Window? owner)
    {
        var plan = Desk.SortPlan();
        if (plan.Count == 0)
        {
            Dialog.Tell(owner, "Nothing to sort", "There are no files or folders on the desktop to put in boxes (This PC, the Recycle Bin and the like stay on the desktop).");
            return;
        }
        // which ones would break if moved: reads folders, so not on the UI thread
        var names = plan.Select(p => p.Info.Name).ToList();
        var risks = await Task.Run(() =>
        {
            var running = MoveRisk.RunningPrograms();
            return names.ToDictionary(n => n, n => MoveRisk.Of(n, running), StringComparer.OrdinalIgnoreCase);
        });
        var list = new StackPanel();
        var boxes = new List<(CheckBox Tick, (Shell.ItemInfo Info, string Box) Item)>();
        foreach (var group in plan.GroupBy(p => p.Box))
        {
            list.Children.Add(Ui.Muted(group.Key, margin: new Thickness(0, list.Children.Count == 0 ? 0 : 10, 0, 4)));
            foreach (var item in group)
            {
                var risk = risks.GetValueOrDefault(item.Info.Name);
                var label = new StackPanel();
                label.Children.Add(new TextBlock { Text = item.Info.Display, TextTrimming = TextTrimming.CharacterEllipsis });
                if (risk is not null)
                    label.Children.Add(new TextBlock { Text = "Better left on the desktop: " + risk, FontSize = 12, Foreground = Ui.R("Warn"), TextWrapping = TextWrapping.Wrap });
                var tick = new CheckBox { Content = label, IsChecked = risk is null, Margin = new Thickness(0, 3, 0, 3) };
                boxes.Add((tick, item));
                list.Children.Add(tick);
            }
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (!Dialog.Offer(owner, "Sort the desktop into boxes?",
                "The ticked files and folders move into a box's folder (in " + Paths.Storage + "), so they leave Explorer's desktop and show in " +
                "their box. Shortcuts and programs that use their old place won't find them there. Removing a box puts its files back on the desktop.",
                "Sort", "Cancel", scroll)) return;
        var chosen = boxes.Where(b => b.Tick.IsChecked == true).Select(b => b.Item).ToList();
        Desk.SortDesktop(chosen);
    }

    // ---------- the tray ----------

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        TrayMenu.Style(menu);
        menu.Items.Add(TrayMenu.Item("Open TidyDeck", G.Boxes, (_, _) => ShowWindow()));
        menu.Items.Add(TrayMenu.Item("New box", G.Add, (_, _) => Desk.NewBox("New box")));
        menu.Items.Add(TrayMenu.Item("New folder portal…", G.Portal, (_, _) => NewPortal()));
        menu.Items.Add(TrayMenu.Item("Sort my desktop…", G.Sort, (_, _) => SortDesktop(null)));
        menu.Items.Add(TrayMenu.Item("Arrange icons by kind", G.Sort, (_, _) => Desk.ArrangeByKind()));
        var undo = TrayMenu.Item("Undo", G.Restore, (_, _) => Desk.Undo());
        menu.Items.Add(undo);
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Bring the boxes forward (search)", G.Boxes, (_, _) => Desk.SetFront(true)));
        _hideItem = TrayMenu.Item("Hide the desktop", G.Hide, (_, _) => Desk.SetHidden(!Desk.Hidden), Desk.Hidden);
        menu.Items.Add(_hideItem);
        menu.Items.Add(TrayMenu.Item("Clean up…", G.Broom, (_, _) => ShowPage("clean")));
        menu.Items.Add(TrayMenu.Item("Layouts…", G.Layouts, (_, _) => ShowPage("layouts")));
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Exit", TrayMenu.ExitGlyph, (_, _) => Quit()));
        // the undo line says what it would undo (greyed out when there's nothing)
        void UndoLine()
        {
            undo.Text = Desk.UndoText ?? "Undo";
            undo.Enabled = Desk.UndoText is not null;
            TrayMenu.Fit(menu); // the menu's width follows the undo line's text
        }
        UndoLine();
        Desk.UndoChanged += UndoLine;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))!.Stream, Forms.SystemInformation.SmallIconSize),
            Text = "TidyDeck",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) ShowWindow();
        };
        _tray.BalloonTipClicked += (_, _) =>
        {
            ShowPage(_balloonPage);
            _balloonPage = "boxes";
        };
    }

    /// <summary>A second start leaves show.request, "--quit" leaves quit.request.</summary>
    private void WatchRequests()
    {
        try
        {
            try { File.Delete(Paths.QuitRequest); } catch { }
            try { File.Delete(Paths.ShowRequest); } catch { }
            _requests = new FileSystemWatcher(Paths.Data, "*.request") { EnableRaisingEvents = true };
            void Seen(object _, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
            {
                if (_exiting) return;
                if (string.Equals(e.FullPath, Paths.QuitRequest, StringComparison.OrdinalIgnoreCase)) Quit();
                else if (string.Equals(e.FullPath, Paths.ShowRequest, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(Paths.ShowRequest); } catch { }
                    ShowWindow();
                }
            });
            _requests.Created += Seen;
            _requests.Changed += Seen;
        }
        catch (Exception e) { Log.Write(e, "Request watcher"); }
    }

    public void Quit()
    {
        if (_exiting) return;
        _exiting = true;
        _daily?.Stop();
        _requests?.Dispose();
        _window?.Close();
        Desk.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Shutdown();
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Shell.Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(window).Handle);
}
