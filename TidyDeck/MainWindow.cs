using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TidyDeck.Services;

namespace TidyDeck;

/// <summary>
/// TidyDeck's window: pages on the left (Boxes, Layouts, Clean up, then Settings), the chosen page on the right. The boxes themselves live
/// on the desktop; this is where they're listed, layouts are saved and put back, and leftover files are cleaned up.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly StackPanel _nav = new();
    private readonly TextBlock _title = new() { FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _subtitle = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 5, 0, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly List<Button> _navButtons = [];
    private string _page = "boxes";
    private Action? _leavePage;

    private static readonly (string Page, string Glyph, string Label)[] Pages =
    [
        ("boxes", G.Boxes, "Boxes"),
        ("layouts", G.Layouts, "Layouts"),
        ("clean", G.Broom, "Clean up")
    ];

    private App Host => App.Current;

    public MainWindow()
    {
        var s = Store.Current;
        Title = "TidyDeck";
        Width = s.Width;
        Height = s.Height;
        MinWidth = 820;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        Background = Ui.R("Bg");
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(212) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(BuildNav());
        var body = BuildBody();
        Grid.SetColumn(body, 1);
        root.Children.Add(body);
        Content = root;

        InputBindings.Add(new KeyBinding(new Command(() => Go(_page)), Key.F5, ModifierKeys.None));
        Closing += (_, _) => SaveSize();
        Closed += (_, _) =>
        {
            _leavePage?.Invoke();
            _leavePage = null;
        };
        Loaded += (_, _) => Go(Pages.Any(p => p.Page == s.Page) ? s.Page : "boxes");
    }

    private void SaveSize() => Store.Update(x =>
    {
        x.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { x.Width = Width; x.Height = Height; }
    });

    private UIElement BuildNav()
    {
        var dock = new DockPanel { Background = Ui.R("Panel") };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 12, 18) };
        head.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 30, Height = 30 });
        head.Children.Add(new TextBlock { Text = "TidyDeck", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var bottom = new StackPanel { Margin = new Thickness(10, 0, 10, 14) };
        bottom.Children.Add(NavButton(G.Settings, "Settings", "settings"));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        _nav.Margin = new Thickness(10, 0, 10, 0);
        foreach (var (page, glyph, label) in Pages) _nav.Children.Add(NavButton(glyph, label, page));
        dock.Children.Add(_nav);
        return new Border { BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = dock };
    }

    private Button NavButton(string glyph, string label, string page)
    {
        var b = new Button
        {
            Content = Ui.IconText(glyph, label, null, 14),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 3),
            Background = Brushes.Transparent,
            Tag = page
        };
        Ui.AutomationName(b, label);
        b.Click += (_, _) => Go(page);
        _navButtons.Add(b);
        return b;
    }

    private UIElement BuildBody()
    {
        var dock = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(26, 18, 22, 12) };
        DockPanel.SetDock(_actions, Dock.Right);
        header.Children.Add(_actions);
        _subtitle.Foreground = Ui.R("Muted");
        var titles = new StackPanel { Orientation = Orientation.Horizontal };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        header.Children.Add(titles);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_body);
        return dock;
    }

    /// <summary>Opens a page.</summary>
    public void Go(string page)
    {
        if (page == "settings")
        {
            // (the settings are a window of their own, the same in every Deck app)
            ShowSettings();
            return;
        }
        _page = page;
        if (Store.Current.Page != page) Store.Update(x => x.Page = page);
        foreach (var b in _navButtons)
        {
            var on = (string)b.Tag == page;
            b.Background = on ? Ui.R("Card") : Brushes.Transparent;
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _leavePage?.Invoke();
        _leavePage = null;
        _actions.Children.Clear();
        _subtitle.Text = "";
        UIElement content = page switch
        {
            "layouts" => LayoutsPage(),
            "clean" => CleanPage(),
            _ => BoxesPage()
        };
        _title.Text = Pages.FirstOrDefault(p => p.Page == page).Label ?? "Boxes";
        _body.Content = content;
    }

    /// <summary>A page in a scroll viewer with the usual margins.</summary>
    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(26, 0, 22, 20),
        Focusable = false
    };

    private void Action(Button b)
    {
        b.Margin = new Thickness(8, 0, 0, 0);
        _actions.Children.Add(b);
    }

    /// <summary>A card around some content, with the space under it the pages use.</summary>
    private static Border Card(UIElement child)
    {
        var card = Ui.CardBorder(child, new Thickness(18, 14, 18, 16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    /// <summary>A small grey title over a group of cards.</summary>
    private static TextBlock Section(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Muted"), Margin = new Thickness(2, 10, 0, 10) };

    /// <summary>A row: an icon, a title over a line of detail, then buttons on the right.</summary>
    private static Border Row(string glyph, string title, string detail, params UIElement[] buttons)
    {
        var dock = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons)
        {
            if (b is FrameworkElement fe) fe.Margin = new Thickness(6, 0, 0, 0);
            right.Children.Add(b);
        }
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        var icon = Ui.Glyph(glyph, 18, Ui.R("Accent"));
        icon.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail.Length > 0) text.Children.Add(new TextBlock { Text = detail, FontSize = 12.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        dock.Children.Add(text);
        var card = Ui.CardBorder(dock, new Thickness(16, 11, 12, 11));
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }
}
