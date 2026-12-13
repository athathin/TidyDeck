using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck;

internal sealed partial class MainWindow
{
    // ---------- Boxes ----------

    private UIElement BoxesPage()
    {
        var desk = Host.Desk;
        Action(Ui.Button(G.Sort, "Sort my desktop", () => Host.SortDesktop(this)));
        Action(Ui.Button(G.Sort, "Arrange icons by kind", () => desk.ArrangeByKind()));
        Action(Ui.Button(G.Portal, "New folder portal", () => Host.NewPortal()));
        Action(Ui.Button(G.Add, "New box", () => desk.NewBox("New box"), "AccentButton"));

        var panel = new StackPanel();
        void Fill()
        {
            panel.Children.Clear();
            var boxes = desk.Boxes;
            var loose = desk.Loose().Count;
            _subtitle.Text = boxes.Count == 0 ? "" : $"{boxes.Count} box{(boxes.Count == 1 ? "" : "es")} · {loose} icon{(loose == 1 ? "" : "s")} on the desktop";
            if (boxes.Count == 0)
            {
                var welcome = new StackPanel();
                welcome.Children.Add(Ui.Heading("Boxes keep your desktop tidy", 17));
                welcome.Children.Add(Ui.Muted(
                    "A box sits on the wallpaper and holds files and folders from the desktop: drag them in and out, roll it up to just its title, " +
                    "move it by its title and resize it from its edges. Each box is a folder of its own (in " + Paths.Storage + "): what you put in a " +
                    "box moves there and leaves the desktop. A folder portal is a box that shows any folder, like Downloads.", margin: new Thickness(0, 6, 0, 14)));
                var buttons = new WrapPanel();
                var sort = Ui.Button(G.Sort, "Sort my desktop into boxes…", () => Host.SortDesktop(this), "AccentButton");
                sort.Margin = new Thickness(0, 0, 8, 0);
                buttons.Children.Add(sort);
                buttons.Children.Add(Ui.Button(G.Add, "Start with an empty box", () => desk.NewBox("New box")));
                welcome.Children.Add(buttons);
                panel.Children.Add(Card(welcome));
            }
            foreach (var box in boxes.ToList())
            {
                var count = box.IsPortal ? 0 : TidyDeck.Boxes.Desk.Contents(box.Folder).Count;
                var detail = box.IsPortal
                    ? "Shows " + box.Portal
                    : (count == 0 ? "Empty" : $"{count} item{(count == 1 ? "" : "s")}") + " · " + box.Folder;
                if (box.RolledUp) detail += " · rolled up";
                if (box.Locked) detail += " · locked";
                var b = box;
                panel.Children.Add(Row(box.IsPortal ? G.Portal : G.Box, box.Title, detail,
                    Ui.IconButton(G.Rename, "Rename " + box.Title, () =>
                    {
                        if (Dialog.Ask(this, "Rename the box", b.Managed ? "Its folder gets the new name too." : "", b.Title, "Rename") is not { } name) return;
                        desk.RenameBox(b, name);
                    }),
                    Ui.IconButton(box.RolledUp ? G.Down : G.Up, (box.RolledUp ? "Unroll " : "Roll up ") + box.Title, () => desk.WindowOf(b)?.ToggleRoll()),
                    Ui.IconButton(G.Delete, "Remove " + box.Title, () =>
                    {
                        var text = b.IsPortal ? "The folder and its files stay where they are; only the box goes." : "Its files and folders go back onto the desktop where the box was. Nothing is deleted.";
                        if (Dialog.Confirm(this, $"Remove \"{b.Title}\"?", text, "Remove")) desk.RemoveBox(b);
                    })));
            }
            var tips = new StackPanel();
            tips.Children.Add(Ui.Heading("Good to know", 15));
            foreach (var tip in new[]
                     {
                         "Drag files from the desktop onto a box to move them in; drag them back out onto the desktop to take them out.",
                         "Double-click a box's title to roll it up; with the mouse over a rolled-up box it opens for a look.",
                         Store.Current.DoubleClickHide ? "Double-click an empty part of the desktop to hide every box and icon; double-click again to bring them back." : "Hiding with a double-click is off (Settings).",
                         "Right-click a box (its title or an empty part) for its color, icon size, sort order, lock and more. Right-click an icon for Windows' own menu.",
                         "In a folder portal, double-click a folder to look inside it without leaving the box (Ctrl + double-click opens it in Explorer)."
                     })
                tips.Children.Add(new TextBlock { Text = "•  " + tip, FontSize = 13, Foreground = Ui.R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) });
            var card = Card(tips);
            card.Margin = new Thickness(0, 12, 0, 12);
            panel.Children.Add(card);
        }
        Fill();
        var pending = false;
        void Changed()
        {
            if (pending) return;
            pending = true;
            Dispatcher.BeginInvoke(() => { pending = false; if (_page == "boxes") Fill(); }, System.Windows.Threading.DispatcherPriority.Background);
        }
        desk.Changed += Changed;
        _leavePage = () => desk.Changed -= Changed;
        return Scroll(panel);
    }

    // ---------- Layouts ----------

    private UIElement LayoutsPage()
    {
        var desk = Host.Desk;
        Action(Ui.Button(G.Save, "Save this layout", () =>
        {
            if (Dialog.Ask(this, "Save this layout", "Where every box is and how it looks, and where the desktop's icons are, under a name.", "Layout " + DateTime.Now.ToString("d MMM"), "Save") is not { } name) return;
            Layouts.Save(desk.Capture(name));
            Go("layouts");
        }, "AccentButton"));

        var panel = new StackPanel();
        string Detail(Layout l)
        {
            var boxes = l.Boxes.Count;
            var icons = l.Icons.Count;
            var when = l.Time.Date == DateTime.Today ? "Today " + l.Time.ToString("HH:mm") : l.Time.ToString("ddd d MMM, HH:mm");
            var screens = l.Screens == desk.ScreenSetup ? "" : " · made on " + Screens.Describe(l.Screens);
            return $"{when} · {boxes} box{(boxes == 1 ? "" : "es")}, {icons} icon{(icons == 1 ? "" : "s")}{screens}";
        }
        void Restore(Layout l)
        {
            if (!Dialog.Offer(this, $"Put \"{(l.Name.Length > 0 ? l.Name : "this snapshot")}\" back?",
                    "The boxes and the desktop's icons go back to where they were then. No file moves and no box goes. A snapshot of how it is now is taken first.", "Put it back", "Cancel")) return;
            desk.Apply(l);
            Go("layouts");
        }

        panel.Children.Add(Section("Saved layouts"));
        var saved = Layouts.Saved;
        if (saved.Count == 0) panel.Children.Add(Ui.Muted("None yet. \"Save this layout\" keeps the arrangement under a name, to come back to.", margin: new Thickness(2, 0, 0, 8)));
        foreach (var l in saved)
        {
            var layout = l;
            panel.Children.Add(Row(G.Layouts, l.Name, Detail(l),
                Ui.Button(G.Restore, "Put back", () => Restore(layout)),
                Ui.IconButton(G.Rename, "Rename " + l.Name, () =>
                {
                    if (Dialog.Ask(this, "Rename the layout", "", layout.Name, "Rename") is not { } name) return;
                    Layouts.Rename(layout.Id, name);
                    Go("layouts");
                }),
                Ui.IconButton(G.Delete, "Delete " + l.Name, () =>
                {
                    if (!Dialog.Confirm(this, $"Delete \"{layout.Name}\"?", "Only the saved layout goes; the desktop stays as it is.", "Delete")) return;
                    Layouts.Delete(layout.Id);
                    Go("layouts");
                })));
        }

        panel.Children.Add(Section("Snapshots"));
        panel.Children.Add(Ui.Muted($"TidyDeck takes one a day, and one before anything big (sorting the desktop, putting a layout back, removing every box). The newest {Layouts.KeepSnapshots} are kept.", margin: new Thickness(2, 0, 0, 10)));
        foreach (var l in Layouts.Snapshots)
        {
            var layout = l;
            panel.Children.Add(Row(G.Camera, l.Name, Detail(l), Ui.Button(G.Restore, "Put back", () => Restore(layout))));
        }

        panel.Children.Add(Section("Screen setups"));
        var setups = new StackPanel();
        setups.Children.Add(Ui.Muted(
            "TidyDeck remembers the arrangement for every screen setup it has seen. When the resolution changes or a screen is plugged in or out, " +
            "the boxes and loose icons go back to how they were the last time with that setup; with a new setup, boxes that would be off-screen move back onto one.",
            margin: new Thickness(0, 0, 0, 10)));
        setups.Children.Add(new TextBlock { Text = "Now: " + Screens.Describe(desk.ScreenSetup), FontSize = 13 });
        var known = Layouts.DisplaySetups;
        setups.Children.Add(new TextBlock { Text = $"Remembered: {known.Count} setup{(known.Count == 1 ? "" : "s")}" + (known.Count > 0 ? " (" + string.Join("; ", known.Select(Screens.Describe)) + ")" : ""), FontSize = 13, Foreground = Ui.R("Muted"), Margin = new Thickness(0, 4, 0, 10), TextWrapping = TextWrapping.Wrap });
        var forget = Ui.Button(G.Delete, "Forget them", () =>
        {
            Layouts.ForgetDisplays();
            Go("layouts");
        });
        forget.HorizontalAlignment = HorizontalAlignment.Left;
        forget.IsEnabled = known.Count > 0;
        setups.Children.Add(forget);
        panel.Children.Add(Card(setups));
        return Scroll(panel);
    }

    // ---------- Clean up ----------

    private List<JunkItem>? _junk;
    private readonly HashSet<string> _unticked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ticked = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanning;

    private UIElement CleanPage()
    {
        var scan = Ui.Button(G.Refresh, "Look again", () => _ = Scan(), "AccentButton");
        scan.IsEnabled = !_scanning;
        Action(scan);
        var panel = new StackPanel();
        var s = Store.Current;
        panel.Children.Add(Ui.Muted(
            "Leftovers on the desktop, in your boxes" + (s.ScanDownloads ? " and in Downloads" : "") + ": Office's lock files and temporary copies, unfinished downloads, " +
            "shortcuts to things that are gone, empty folders" + (s.ScanDownloads ? $", installers older than {s.OldInstallerDays} days and copies of the same file" : "") +
            ". What's ticked goes to the Recycle Bin when you say so, so it can still be brought back.",
            margin: new Thickness(2, 0, 0, 14)));

        if (_scanning)
        {
            panel.Children.Add(Card(Ui.IconText(G.Refresh, "Looking…")));
            return Scroll(panel);
        }
        if (_junk is null)
        {
            _ = Scan();
            panel.Children.Add(Card(Ui.IconText(G.Refresh, "Looking…")));
            return Scroll(panel);
        }
        if (_junk.Count == 0)
        {
            panel.Children.Add(Card(Ui.IconText(G.Check, "Nothing left over. The desktop" + (s.ScanDownloads ? " and Downloads are" : " is") + " clean.", Ui.R("Good"))));
            return Scroll(panel);
        }

        bool IsTicked(JunkItem j) => _ticked.Contains(j.Path) || (j.Ticked && !_unticked.Contains(j.Path));
        var total = new TextBlock { FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        var bin = Ui.Button(G.Delete, "Move to the Recycle Bin", () => BinTicked(IsTicked), "DangerFillButton");
        void Count()
        {
            var t = _junk!.Where(IsTicked).ToList();
            total.Text = t.Count == 0 ? "Nothing ticked" : $"{t.Count} ticked · {Junk.Size(t.Sum(j => j.Size))}";
            bin.IsEnabled = t.Count > 0;
        }

        foreach (var kind in Junk.Kinds)
        {
            var items = _junk.Where(j => j.Kind == kind).ToList();
            if (items.Count == 0) continue;
            panel.Children.Add(Section($"{kind}  ·  {items.Count}  ·  {Junk.Size(items.Sum(i => i.Size))}"));
            var list = new StackPanel();
            foreach (var j in items)
            {
                var item = j;
                var dock = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                buttons.Children.Add(Ui.IconButton(G.Folder, "Show " + Path.GetFileName(j.Path) + " in its folder", () => ShellItems.ShowInFolder(item.Path), 14, "Show in its folder"));
                buttons.Children.Add(Ui.IconButton(G.Hide, "Not junk: " + Path.GetFileName(j.Path), () =>
                {
                    Store.Update(x => x.NotJunk.Add(item.Path));
                    _junk.Remove(item);
                    Go("clean");
                }, 14, "Not junk: never list it again"));
                DockPanel.SetDock(buttons, Dock.Right);
                dock.Children.Add(buttons);
                var check = new CheckBox { IsChecked = IsTicked(j), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                Ui.AutomationName(check, "Bin " + Path.GetFileName(j.Path));
                check.Checked += (_, _) => { _unticked.Remove(item.Path); _ticked.Add(item.Path); Count(); };
                check.Unchecked += (_, _) => { _ticked.Remove(item.Path); _unticked.Add(item.Path); Count(); };
                DockPanel.SetDock(check, Dock.Left);
                dock.Children.Add(check);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = Path.GetFileName(j.Path) + (j.IsFolder ? "\\" : ""), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
                var where = Path.GetDirectoryName(j.Path) ?? "";
                text.Children.Add(new TextBlock
                {
                    Text = $"{j.Why} · {(j.IsFolder ? "" : Junk.Size(j.Size) + " · ")}{Short(where)}",
                    FontSize = 12,
                    Foreground = Ui.R("Muted"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                dock.Children.Add(text);
                list.Children.Add(dock);
            }
            panel.Children.Add(Card(list));
        }

        var bar = new DockPanel { Margin = new Thickness(26, 10, 22, 16) };
        DockPanel.SetDock(bin, Dock.Right);
        bar.Children.Add(bin);
        bar.Children.Add(total);
        Count();
        var page = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        page.Children.Add(bar);
        page.Children.Add(Scroll(panel));
        return page;
    }

    private string Short(string folder)
    {
        if (Paths.Same(folder, Paths.UserDesktop)) return "Desktop";
        if (Paths.Same(folder, Paths.Downloads)) return "Downloads";
        if (Host.Desk.Boxes.FirstOrDefault(b => b.Managed && Paths.Same(folder, b.Folder)) is { } box) return "\"" + box.Title + "\" box";
        return folder;
    }

    private async Task Scan()
    {
        if (_scanning) return;
        _scanning = true;
        if (_page == "clean") Go("clean");
        try
        {
            var settings = Store.Current;
            var folders = Host.Desk.BoxFolders;
            _junk = await Task.Run(() => Junk.Scan(settings, folders));
            _ticked.Clear();
            _unticked.Clear();
            Store.Update(x => x.LastJunkCheck = DateTime.Now);
        }
        catch (Exception e)
        {
            Log.Write(e, "Clean-up scan");
            _junk = [];
        }
        finally
        {
            _scanning = false;
        }
        if (_page == "clean" && IsVisible) Go("clean");
    }

    private void BinTicked(Func<JunkItem, bool> ticked)
    {
        var items = _junk?.Where(ticked).ToList() ?? [];
        if (items.Count == 0) return;
        if (!Dialog.Confirm(this, $"Move {items.Count} item{(items.Count == 1 ? "" : "s")} to the Recycle Bin?",
                $"{Junk.Size(items.Sum(i => i.Size))} in all. They can be put back from the Recycle Bin.", "Move to the Recycle Bin")) return;
        var n = ShellItems.Bin(items.Select(i => i.Path));
        _junk = null;
        Dialog.Tell(this, "Cleaned up", n == items.Count ? $"{n} item{(n == 1 ? "" : "s")} went to the Recycle Bin." : $"{n} of {items.Count} went to the Recycle Bin; the rest couldn't be moved (in use, or gone already).");
        Go("clean");
    }

    // ---------- Settings ----------

    private static readonly (string Name, string Hex)[] BoxColors =
        [("Charcoal", "#101218"), ("Slate", "#334155"), ("Blue", "#1E3A8A"), ("Teal", "#0F766E"), ("Purple", "#5B21B6"), ("White", "#F1F5F9")];

    private static readonly (string Name, double Value)[] Opacities = [("Clear", 0.2), ("Light", 0.35), ("Medium", 0.45), ("Dark", 0.65), ("Solid", 0.9)];

    private static readonly int[] IconSizes = [32, 48, 64, 96];

    private static readonly int[] InstallerDays = [30, 90, 180, 365];

    private UIElement SettingsPage()
    {
        var s = Store.Current;
        var desk = Host.Desk;
        var panel = new StackPanel();

        var start = Ui.Switch("Start with Windows", Services.Startup.On, on => Services.Startup.Set(on));
        panel.Children.Add(Ui.Card("Starting", "The boxes are only there while TidyDeck runs, so it starts with Windows (in the tray).", start));

        var hiding = new StackPanel();
        hiding.Children.Add(Ui.Switch("Double-click the desktop to hide everything", s.DoubleClickHide, on => Store.Update(x => x.DoubleClickHide = on)));
        var loose = Ui.Switch("Also hide the icons that aren't in a box", s.HideLooseToo, on => Store.Update(x => x.HideLooseToo = on));
        loose.Margin = new Thickness(0, 12, 0, 0);
        hiding.Children.Add(loose);
        panel.Children.Add(Ui.Card("Hiding", "Double-click an empty part of the desktop to hide the boxes (and the other icons); double-click again to bring them back. The tray menu has \"Hide the desktop\" too.", hiding));

        var front = Ui.Switch("Win+Shift+D brings the boxes over every window", s.FrontHotkey, on =>
        {
            Store.Update(x => x.FrontHotkey = on);
            if (!desk.Hotkey(on) && on) Dialog.Tell(this, "Win+Shift+D is taken", "Another program already uses Win+Shift+D, so Windows won't give it to TidyDeck. The tray menu's \"Bring the boxes forward\" does the same.");
        });
        panel.Children.Add(Ui.Card("Boxes over the windows",
            "Press it to use your boxes without minimizing anything: type to search every box at once (Enter opens the only match), Esc or the key again puts them back. " +
            "Clicking another program's window does too.", front));

        panel.Children.Add(AutoSortCard());

        var look = new StackPanel();
        void Redraw()
        {
            desk.Redraw();
        }
        look.Children.Add(Ui.Label("Color", 0));
        look.Children.Add(Ui.Choices("color", [.. BoxColors.Select(c => c.Name)], Array.FindIndex(BoxColors, c => string.Equals(c.Hex, s.BoxColor, StringComparison.OrdinalIgnoreCase)),
            i => { Store.Update(x => x.BoxColor = BoxColors[i].Hex); Redraw(); }, "Color"));
        look.Children.Add(Ui.Label("See-through", 8));
        var opacity = Array.FindIndex(Opacities, o => Math.Abs(o.Value - s.BoxOpacity) < 0.01);
        look.Children.Add(Ui.Choices("opacity", [.. Opacities.Select(o => o.Name)], opacity, i => { Store.Update(x => x.BoxOpacity = Opacities[i].Value); Redraw(); }, "See-through"));
        look.Children.Add(Ui.Label("Icon size", 8));
        look.Children.Add(Ui.Choices("icons", ["Small", "Medium", "Large", "Extra large"], Array.IndexOf(IconSizes, s.IconSize), i => { Store.Update(x => x.IconSize = IconSizes[i]); Redraw(); }, "Icon size"));
        var snap = Ui.Switch("Snap to screen edges and other boxes", s.Snap, on => Store.Update(x => x.Snap = on));
        snap.Margin = new Thickness(0, 12, 0, 0);
        look.Children.Add(snap);
        var peek = Ui.Switch("Open a rolled-up box while the mouse is over it", s.PeekRolled, on => Store.Update(x => x.PeekRolled = on));
        peek.Margin = new Thickness(0, 12, 0, 0);
        look.Children.Add(peek);
        panel.Children.Add(Ui.Card("Boxes", "How every box looks (a box's own color and icon size, from its right-click menu, come first).", look));

        var clean = new StackPanel();
        clean.Children.Add(Ui.Switch("Look once a week and say when something's found", s.JunkReminder, on => Store.Update(x => x.JunkReminder = on)));
        var downloads = Ui.Switch("Look in Downloads too", s.ScanDownloads, on => { Store.Update(x => x.ScanDownloads = on); _junk = null; });
        downloads.Margin = new Thickness(0, 12, 0, 0);
        clean.Children.Add(downloads);
        clean.Children.Add(Ui.Label("Installers count as old after", 14));
        clean.Children.Add(Ui.Choices("installers", [.. InstallerDays.Select(d => d < 365 ? $"{d} days" : "A year")], Array.IndexOf(InstallerDays, s.OldInstallerDays),
            i => { Store.Update(x => x.OldInstallerDays = InstallerDays[i]); _junk = null; }, "Installers count as old after"));
        if (s.NotJunk.Count > 0)
        {
            var forget = Ui.Button(G.Restore, $"List the {s.NotJunk.Count} \"not junk\" file{(s.NotJunk.Count == 1 ? "" : "s")} again", () =>
            {
                Store.Update(x => x.NotJunk.Clear());
                _junk = null;
                Go("settings");
            });
            forget.HorizontalAlignment = HorizontalAlignment.Left;
            forget.Margin = new Thickness(0, 8, 0, 0);
            clean.Children.Add(forget);
        }
        panel.Children.Add(Ui.Card("Clean up", "Nothing is ever binned without asking: the weekly look only says what it found.", clean));

        var reset = new StackPanel();
        var removeAll = Ui.Button(G.Delete, "Remove every box", () =>
        {
            if (!Dialog.Confirm(this, "Remove every box?", "Their files and folders go back onto the desktop; folder portals just go. Nothing is deleted, and a snapshot of the layout is taken first.", "Remove every box")) return;
            desk.RemoveAll();
            Go("settings");
        });
        removeAll.HorizontalAlignment = HorizontalAlignment.Left;
        removeAll.IsEnabled = desk.Boxes.Count > 0;
        reset.Children.Add(removeAll);
        panel.Children.Add(Ui.Card("Start over", "Each box keeps its files in its own folder in " + Paths.Storage + " (they stay there when TidyDeck isn't running). Removing every box puts them all back onto the desktop.", reset));

        var about = new StackPanel();
        about.Children.Add(new TextBlock { Text = "TidyDeck " + App.VersionText, FontSize = 13.5 });
        about.Children.Add(Ui.Muted("Everything stays on this PC. Settings and layouts are in " + Paths.Data + ".", margin: new Thickness(0, 4, 0, 10)));
        var open = Ui.Button(G.Folder, "Open that folder", () =>
        {
            try { Process.Start(new ProcessStartInfo(Paths.Data) { UseShellExecute = true }); }
            catch (Exception e) { Log.Write(e, "Open data folder"); }
        });
        open.HorizontalAlignment = HorizontalAlignment.Left;
        about.Children.Add(open);
        panel.Children.Add(Ui.Card("Updates", "New versions of TidyDeck, from its GitHub page.", DeckUpdates.UpdatesPanel.Create(this)));
        panel.Children.Add(Ui.Card("About", "", about));
        return Scroll(panel);
    }

    /// <summary>Settings › Auto-sort: on/off, how long a new file waits, and the user's own rules.</summary>
    private UIElement AutoSortCard()
    {
        var s = Store.Current;
        var desk = Host.Desk;
        var panel = new StackPanel();
        panel.Children.Add(Ui.Switch("Put new desktop files in a box by themselves", s.AutoSort, on => { Store.Update(x => x.AutoSort = on); Go("settings"); }));
        panel.Children.Add(Ui.Label("After it's been on the desktop for", 14));
        int[] delays = [5, 10, 30, 60, 300];
        panel.Children.Add(Ui.Choices("autodelay", ["5 seconds", "10 seconds", "30 seconds", "A minute", "5 minutes"], Array.IndexOf(delays, s.AutoSortDelay),
            i => Store.Update(x => x.AutoSortDelay = delays[i]), "Wait before sorting"));

        panel.Children.Add(Ui.Label("Your rules (checked first, top to bottom)", 16));
        var boxes = desk.Boxes.Where(b => b.Managed).ToList();
        if (s.AutoRules.Count == 0) panel.Children.Add(Ui.Muted("None yet. Without a rule, a file goes to the box named after its kind (Folders, Apps, Documents, Media, Archives), else to \"Files\", if you have one.", 12.5, new Thickness(0, 2, 0, 6)));
        for (var i = 0; i < s.AutoRules.Count; i++)
        {
            var index = i;
            var rule = s.AutoRules[i];
            var target = boxes.FirstOrDefault(b => b.Id == rule.Box)?.Title ?? "(a box that's gone)";
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var remove = Ui.IconButton(G.Delete, "Remove the rule for " + rule.Pattern, () => { Store.Update(x => x.AutoRules.RemoveAt(index)); Go("settings"); }, 13);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{rule.Pattern}   →   {target}", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(row);
        }
        if (boxes.Count > 0)
        {
            var add = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var pattern = new TextBox { Width = 220 };
            Ui.AutomationName(pattern, "Names to match");
            var pick = new ComboBox { Width = 170, Margin = new Thickness(8, 0, 8, 0), ItemsSource = boxes.Select(b => b.Title).ToList(), SelectedIndex = 0 };
            Ui.AutomationName(pick, "Box");
            var button = Ui.Button(G.Add, "Add rule", () =>
            {
                var text = pattern.Text.Trim();
                if (text.Length == 0 || pick.SelectedIndex < 0) return;
                var id = boxes[pick.SelectedIndex].Id;
                Store.Update(x => x.AutoRules.Add(new AutoRule { Pattern = text, Box = id }));
                Go("settings");
            });
            add.Children.Add(Ui.HintBox(pattern, "*.png; Screenshot*; invoice"));
            add.Children.Add(pick);
            add.Children.Add(button);
            add.LastChildFill = false;
            panel.Children.Add(add);
            panel.Children.Add(Ui.Muted("* matches anything, ? one letter; \".pdf\" = that kind of file; a plain word = names containing it. Separate several with ;", 12, new Thickness(0, 6, 0, 0)));
        }
        else panel.Children.Add(Ui.Muted("Make a desktop box first, then rules can send files to it.", 12.5, new Thickness(0, 4, 0, 0)));
        return Ui.Card("Auto-sort",
            "New files and folders on the desktop go into a box once they stop changing. It never touches files still downloading or open, hidden files, " +
            "things TidyDeck or you just put on the desktop, or folders that break when moved. Ctrl+Z in a box (or the tray menu) puts the last one back.", panel);
    }
}
