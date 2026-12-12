using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TidyDeck.Services;
using TidyDeck.Shell;
using Rect = TidyDeck.Services.Rect;

namespace TidyDeck.Boxes;

/// <summary>
/// One box on the desktop: a see-through window that sits on the wallpaper (owned by Windows' desktop window, kept at the bottom, so it
/// stays when "Show desktop" hides everything else), a title strip to move it by (double-click rolls it up), its icons below. Resized from
/// its edges; snaps to screen edges and other boxes.
/// </summary>
internal sealed partial class BoxWindow : Window
{
    public Box Box { get; }
    private readonly Desk _desk;
    public IntPtr Handle { get; private set; }

    private readonly Border _frame = new();
    private readonly Grid _titleBar = new();
    private readonly TextBlock _titleText = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _back;
    private readonly Button _more;
    private readonly Grid _body = new();
    private readonly ScrollViewer _scroll = new();
    private readonly WrapPanel _panel = new();
    private readonly StackPanel _list = new();
    private readonly TextBlock _empty = new();
    private readonly DispatcherTimer _peekOpen = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _peekClose = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _peeking;
    private bool _menuOpen;

    public static readonly DropShadowEffect TextShadow = Frozen(new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.95, Color = System.Windows.Media.Colors.Black, Direction = 270 });

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    public BoxWindow(Box box, Desk desk)
    {
        Box = box;
        _desk = desk;
        _folder = box.Portal;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        // a sizing border Windows knows about (drawn by nobody: the box draws its own edge); the edges are found in WndProc
        ResizeMode = ResizeMode.CanResize;
        Title = box.Title;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Brushes.White;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        var scale = Screens.At(box.X, box.Y).Scale;
        Left = box.X / scale;
        Top = box.Y / scale;
        Width = box.W / scale;
        Height = (box.RolledUp ? Look.Title * scale : box.H) / scale;
        AllowDrop = true;

        _back = SmallButton(G.Back, "Back", GoBack);
        _more = SmallButton("", "Box menu", () => ShowBoxMenu(_more));
        BuildFrame();
        Rebuild();

        SourceInitialized += (_, _) => OnSourceInitialized();
        _peekOpen.Tick += (_, _) => { _peekOpen.Stop(); Peek(true); };
        _peekClose.Tick += (_, _) =>
        {
            _peekClose.Stop();
            if (!IsMouseOver && !_menuOpen && _renaming is null && Dragging is null) Peek(false);
        };
        MouseEnter += (_, _) =>
        {
            _more.Opacity = 1;
            _peekClose.Stop();
            if (Box.RolledUp && !_peeking && Store.Current.PeekRolled) _peekOpen.Start();
        };
        MouseLeave += (_, _) =>
        {
            _more.Opacity = 0;
            _peekOpen.Stop();
            if (_peeking) _peekClose.Start();
        };
        PreviewKeyDown += OnKey;
        PreviewTextInput += OnTyped;
        Deactivated += (_, _) => Dispatcher.BeginInvoke(_desk.CheckFront, DispatcherPriority.Background);
        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        };
        Closed += (_, _) =>
        {
            _watch?.Dispose();
            _watch = null;
        };
    }

    private static Button SmallButton(string glyph, string name, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 12, Foreground = Brushes.White, Effect = TextShadow },
            Width = 26,
            Height = 22,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Focusable = false,
            ToolTip = name,
            VerticalAlignment = VerticalAlignment.Center
        };
        Ui.AutomationName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    private void BuildFrame()
    {
        _titleBar.Height = Look.Title;
        _titleBar.Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0));
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition());
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        _titleText.FontSize = 12.5;
        _titleText.FontWeight = FontWeights.SemiBold;
        _titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        _titleText.HorizontalAlignment = HorizontalAlignment.Center;
        _titleText.VerticalAlignment = VerticalAlignment.Center;
        _titleText.Effect = TextShadow;
        Grid.SetColumn(_titleText, 1);
        _titleBar.Children.Add(_titleText);
        Grid.SetColumn(_tabs, 1);
        _tabs.ClipToBounds = true;
        _titleBar.Children.Add(_tabs);
        _back.Margin = new Thickness(4, 0, 0, 0);
        _titleBar.Children.Add(_back);
        Grid.SetColumn(_more, 2);
        _more.Opacity = 0;
        _more.Margin = new Thickness(0, 0, 4, 0);
        _titleBar.Children.Add(_more);
        _titleBar.MouseLeftButtonDown += OnTitleDown;
        _titleBar.MouseMove += OnTitleMove;
        _titleBar.MouseLeftButtonUp += (_, _) => EndMove();
        _titleBar.LostMouseCapture += (_, _) => EndMove();
        _titleBar.MouseRightButtonUp += (_, e) => { ShowBoxMenu(null); e.Handled = true; };
        DockPanel.SetDock(_titleBar, Dock.Top);

        _panel.Margin = new Thickness(Look.Pad, Look.Pad, Look.Pad, Look.Pad);
        _panel.Background = Brushes.Transparent;
        _list.Margin = new Thickness(Look.Pad);
        _list.Background = Brushes.Transparent;
        _scroll.Content = _panel;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Focusable = false;
        _scroll.Background = Brushes.Transparent;
        _empty.Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF));
        _empty.FontSize = 12.5;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.Margin = new Thickness(16);
        _empty.Effect = TextShadow;
        _empty.IsHitTestVisible = false;
        _body.Children.Add(_scroll);
        _body.Children.Add(_empty);
        _body.Background = Brushes.Transparent;
        _body.MouseLeftButtonDown += OnBodyDown;
        _body.MouseRightButtonUp += OnBodyRightUp;
        _body.PreviewMouseMove += OnBodyMove;
        _body.PreviewMouseLeftButtonUp += OnBodyUp;

        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(_titleBar);
        dock.Children.Add(_body);
        _frame.Child = dock;
        _frame.CornerRadius = new CornerRadius(8);
        _frame.BorderThickness = new Thickness(1);
        Content = _frame;
        ApplyLook();
    }

    /// <summary>The box's color, see-through-ness and title (after a change).</summary>
    public void ApplyLook()
    {
        var s = Store.Current;
        var color = ParseColor(Box.Color ?? s.BoxColor);
        var alpha = (byte)Math.Round(Math.Clamp(s.BoxOpacity, 0.05, 1) * 255);
        _frame.Background = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        _frame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        _titleBar.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, 0x28 + alpha / 4), 0, 0, 0));
        var title = Box.Title;
        if (Box.IsPortal && _folder is not null && Box.Portal is not null && !Paths.Same(_folder, Box.Portal))
            title += "  ›  " + Path.GetFileName(_folder.TrimEnd('\\'));
        _titleText.Text = (Box.IsPortal ? "↗ " : "") + title;
        if (Box.Locked) _titleText.Text += "  \U0001F512";
        if (_desk.Filter.Length > 0) _titleText.Text += $"  ·  {_shown.Count} match{(_shown.Count == 1 ? "" : "es")}";
        BuildTabs();
        _back.Visibility = Box.IsPortal && _folder is not null && Box.Portal is not null && !Paths.Same(_folder, Box.Portal) ? Visibility.Visible : Visibility.Collapsed;
        Title = Box.Title;
        _body.Visibility = Box.RolledUp && !_peeking ? Visibility.Collapsed : Visibility.Visible;
        _titleBar.ToolTip = Box.RolledUp ? Box.Title + " (rolled up: double-click to open)" : null;
    }

    /// <summary>A stacked box's title strip: a tab per box in the stack (the one showing stands out).</summary>
    private void BuildTabs()
    {
        _tabs.Children.Clear();
        var stack = Box.Stack is null ? null : _desk.StackOf(Box);
        _titleText.Visibility = stack is { Count: > 1 } ? Visibility.Collapsed : Visibility.Visible;
        _tabs.Visibility = stack is { Count: > 1 } ? Visibility.Visible : Visibility.Collapsed;
        if (stack is not { Count: > 1 }) return;
        foreach (var b in stack)
        {
            var mine = b == Box;
            var text = b.Title;
            if (_desk.Filter.Length > 0 && _desk.WindowOf(b) is { } w) text += $" ({w.Shown.Count})";
            _tabs.Children.Add(new Border
            {
                Tag = b,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(2, 3, 2, 3),
                CornerRadius = new CornerRadius(5),
                Background = mine ? new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                ToolTip = mine ? null : "Show " + b.Title,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 12,
                    FontWeight = mine ? FontWeights.SemiBold : FontWeights.Normal,
                    Opacity = mine ? 1 : 0.75,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 140,
                    Effect = TextShadow
                }
            });
        }
    }

    /// <summary>The box of the tab under an element (null = not on a tab).</summary>
    private Box? TabAt(object? source) => source is DependencyObject d && FindParent<Border>(d) is { Tag: Box b } ? b : null;

    // ---------- in front of the windows ----------

    private bool _front;

    /// <summary>Over every window (Win+Shift+D), or back on the wallpaper.</summary>
    public void SetFront(bool on)
    {
        if (_front == on || Handle == IntPtr.Zero) return;
        _front = on;
        if (on)
        {
            // not owned by the desktop window while in front (an owned window stays in its owner's layer)
            Native.SetWindowLongPtrW(Handle, Native.GWLP_HWNDPARENT, IntPtr.Zero);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        else
        {
            Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            AttachToDesktop();
        }
    }

    /// <summary>The keyboard goes to this box (for searching and the arrow keys).</summary>
    public void TakeKeyboard()
    {
        Native.SetForegroundWindow(Handle);
        Activate();
        Focus();
    }

    public static Color ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Color.FromRgb(0x10, 0x12, 0x18); }
    }

    // ---------- where it sits ----------

    private double Scale => Handle != IntPtr.Zero ? Native.GetDpiForWindow(Handle) / 96.0 : Screens.At(Box.X, Box.Y).Scale;

    private int TitlePixels => (int)Math.Round(Look.Title * Scale);

    /// <summary>What it covers on the screen now (just the title strip while rolled up).</summary>
    public Rect ShownRect => new(Box.X, Box.Y, Box.W, Box.RolledUp && !_peeking ? TitlePixels : Box.H);

    private void OnSourceInitialized()
    {
        Handle = new WindowInteropHelper(this).Handle;
        var ex = Native.GetWindowLongPtrW(Handle, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtrW(Handle, Native.GWL_EXSTYLE, new IntPtr((ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW));
        // no maximize / minimize: Windows won't make a box fill the screen (dragging an edge to the top, Win+Up, double-clicks)
        var style = Native.GetWindowLongPtrW(Handle, -16 /* GWL_STYLE */).ToInt64();
        Native.SetWindowLongPtrW(Handle, -16, new IntPtr(style & ~0x10000L & ~0x20000L));
        AttachToDesktop();
        HwndSource.FromHwnd(Handle)?.AddHook(WndProc);
        Place();
    }

    /// <summary>
    /// Makes Windows' desktop window its owner: it then stays over the wallpaper and its icons, comes along when "Show desktop" (Win+D)
    /// brings the desktop forward, and isn't in Alt+Tab or the taskbar.
    /// </summary>
    public void AttachToDesktop()
    {
        if (Handle == IntPtr.Zero || _front) return;
        var host = _desk.View.Host != IntPtr.Zero ? _desk.View.Host : Native.FindWindowW("Progman", null);
        Native.SetWindowLongPtrW(Handle, Native.GWLP_HWNDPARENT, host);
        Place();
    }

    /// <summary>Puts the window where the box is (at the bottom of the window stack).</summary>
    public void Place()
    {
        if (Handle == IntPtr.Zero) return;
        var r = ShownRect;
        Native.SetWindowPos(Handle, _front ? Native.HWND_TOPMOST : Native.HWND_BOTTOM, r.X, r.Y, r.W, r.H, Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    private const int WM_WINDOWPOSCHANGING = 0x0046, WM_NCHITTEST = 0x0084, WM_SIZING = 0x0214, WM_MOVING = 0x0216,
        WM_EXITSIZEMOVE = 0x0232, WM_DPICHANGED = 0x02E0, WM_MOUSEACTIVATE = 0x0021;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (ShellItems.MenuMessage(msg, w, l, out var menuResult))
        {
            handled = true;
            return menuResult;
        }
        switch (msg)
        {
            case WM_WINDOWPOSCHANGING:
            {
                // never above other windows: whenever Windows changes its place in the stack, it goes back to the bottom
                var pos = Marshal.PtrToStructure<Native.WINDOWPOS>(l);
                if (!_front && (pos.flags & Native.SWP_NOZORDER) == 0)
                {
                    pos.hwndInsertAfter = Native.HWND_BOTTOM;
                    Marshal.StructureToPtr(pos, l, false);
                }
                break;
            }
            case WM_NCHITTEST:
            {
                if (Box.Locked || (Box.RolledUp && !_peeking)) break;
                var x = (short)(l.ToInt64() & 0xFFFF);
                var y = (short)((l.ToInt64() >> 16) & 0xFFFF);
                Native.GetWindowRect(Handle, out var r);
                var edge = (int)Math.Round(6 * Scale);
                bool left = x < r.Left + edge, right = x >= r.Right - edge, top = y < r.Top + edge, bottom = y >= r.Bottom - edge;
                var code = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 0;
                if (code != 0)
                {
                    handled = true;
                    return new IntPtr(code);
                }
                break;
            }
            case WM_MOVING when Store.Current.Snap:
            {
                var rc = Marshal.PtrToStructure<RECT>(l);
                var r = new Rect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                var (sx, sy) = Placement.SnapMove(r, _desk.Areas, _desk.OtherRects(Box));
                rc = new RECT { Left = sx, Top = sy, Right = sx + r.W, Bottom = sy + r.H };
                Marshal.StructureToPtr(rc, l, false);
                handled = true;
                return new IntPtr(1);
            }
            case WM_SIZING:
            {
                var rc = Marshal.PtrToStructure<RECT>(l);
                var side = w.ToInt32();   // 1 left, 2 right, 3 top, 4 top-left, 5 top-right, 6 bottom, 7 bottom-left, 8 bottom-right
                bool left = side is 1 or 4 or 7, right = side is 2 or 5 or 8, top = side is 3 or 4 or 5, bottom = side is 6 or 7 or 8;
                var r = new Rect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                if (Store.Current.Snap) r = Placement.SnapSize(r, left, top, right, bottom, _desk.Areas, _desk.OtherRects(Box));
                // not smaller than a title and one row of icons
                var minW = (int)Math.Round(140 * Scale);
                var minH = (int)Math.Round((Look.Title + 70) * Scale);
                if (r.W < minW) r = left ? r with { X = r.Right - minW, W = minW } : r with { W = minW };
                if (r.H < minH) r = top ? r with { Y = r.Bottom - minH, H = minH } : r with { H = minH };
                rc = new RECT { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom };
                Marshal.StructureToPtr(rc, l, false);
                handled = true;
                return new IntPtr(1);
            }
            case 0x0231: // WM_ENTERSIZEMOVE (resizing from an edge)
                _desk.Busy = true;
                break;
            case WM_EXITSIZEMOVE:
                _desk.Busy = false;
                Dispatcher.BeginInvoke(SaveRect);
                break;
            case 0x0112 when (w.ToInt64() & 0xFFF0) is 0xF030 or 0xF020: // WM_SYSCOMMAND SC_MAXIMIZE / SC_MINIMIZE
                handled = true;
                return IntPtr.Zero;
            case WM_DPICHANGED:
                Dispatcher.BeginInvoke(SaveRect, DispatcherPriority.Background);
                break;
            case WM_MOUSEACTIVATE:
                // clicking a box makes it active (for the keyboard) but never brings it over other windows (WINDOWPOSCHANGING keeps it down)
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>The window was moved or resized: the box keeps its new place.</summary>
    private void SaveRect()
    {
        if (Handle == IntPtr.Zero) return;
        Native.GetWindowRect(Handle, out var r);
        var changed = r.Left != Box.X || r.Top != Box.Y;
        Box.X = r.Left;
        Box.Y = r.Top;
        if (!(Box.RolledUp && !_peeking))
        {
            changed |= r.Right - r.Left != Box.W || r.Bottom - r.Top != Box.H;
            Box.W = r.Right - r.Left;
            Box.H = r.Bottom - r.Top;
        }
        if (!changed) return;
        _desk.FollowStack(Box);
        _desk.Save();
    }

    private void OnTitleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) is not null) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            ToggleRoll();
            return;
        }
        _downTab = TabAt(e.OriginalSource);
        if (Box.Locked)
        {
            if (_downTab is { } tab && tab != Box) _desk.SwitchTab(tab);
            return;
        }
        // TidyDeck moves the box itself (not Windows' window dragging): no pauses, and Windows never snaps it to half the screen or
        // makes it fill the screen when it touches an edge
        Native.GetCursorPos(out _moveFrom);
        Native.GetWindowRect(Handle, out var r);
        _moveStart = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        _moveAreas = [.. _desk.Areas];
        _moveOthers = _desk.OtherRects(Box);
        _moving = true;
        _desk.Busy = true;
        _titleBar.CaptureMouse();
    }

    private bool _moving;
    private Box? _downTab;
    private POINT _moveFrom;
    private Rect _moveStart;
    private List<Rect> _moveAreas = [];
    private List<Rect> _moveOthers = [];

    private void OnTitleMove(object sender, MouseEventArgs e)
    {
        if (!_moving) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndMove();
            return;
        }
        Native.GetCursorPos(out var p);
        var r = _moveStart with { X = _moveStart.X + p.X - _moveFrom.X, Y = _moveStart.Y + p.Y - _moveFrom.Y };
        var (x, y) = Store.Current.Snap ? Placement.SnapMove(r, _moveAreas, _moveOthers) : (r.X, r.Y);
        Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    private void EndMove()
    {
        if (!_moving) return;
        _moving = false;
        _desk.Busy = false;
        if (_titleBar.IsMouseCaptured) _titleBar.ReleaseMouseCapture();
        SaveRect();
        // a click (not a drag) on another tab shows it
        Native.GetCursorPos(out var p);
        var clicked = Math.Abs(p.X - _moveFrom.X) < 4 && Math.Abs(p.Y - _moveFrom.Y) < 4;
        if (clicked && _downTab is { } tab && tab != Box) _desk.SwitchTab(tab);
        _downTab = null;
    }

    public void ToggleRoll()
    {
        Box.RolledUp = !Box.RolledUp;
        _peeking = false;
        _peekOpen.Stop();
        ApplyLook();
        Place();
        _desk.FollowStack(Box);
        _desk.Save();
    }

    /// <summary>A rolled-up box opens for a look while the mouse (or a drag) is over it.</summary>
    private void Peek(bool open)
    {
        if (!Box.RolledUp || _peeking == open) return;
        _peeking = open;
        ApplyLook();
        Place();
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
