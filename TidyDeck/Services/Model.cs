using System.Text.Json.Serialization;

namespace TidyDeck.Services;

/// <summary>A rectangle in screen pixels (physical, like Windows' own window positions).</summary>
internal record struct Rect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
    public bool Overlaps(Rect o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
    public (int X, int Y) Center => (X + W / 2, Y + H / 2);
}

/// <summary>
/// One box on the desktop. Every box shows a folder: a desktop box its own folder (in TidyDeck's storage folder, like
/// "%USERPROFILE%\TidyDeck\Apps"), so putting something in the box moves the file there and it leaves Explorer's desktop; a folder
/// portal shows any folder.
/// </summary>
internal sealed class Box
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "New box";

    /// <summary>Where it is, in screen pixels (the opened size; a rolled-up box shows only its title strip).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 340;
    public int H { get; set; } = 260;

    /// <summary>The folder the box shows (a desktop box's own folder, or a portal's).</summary>
    public string? Portal { get; set; }

    /// <summary>A desktop box: its folder is TidyDeck's (named after the box; renaming the box renames it).</summary>
    public bool Managed { get; set; }

    /// <summary>The order icons were put in / dragged to (full paths; "manual" sorting), for a desktop box.</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>
    /// Windows' own desktop icons kept in this desktop box (Recycle Bin, This PC, … by "::{guid}"): they can't move like files, so
    /// Windows' "desktop icon settings" hide them from the desktop while they're here.
    /// </summary>
    public List<string> Pins { get; set; } = [];

    /// <summary>"icons" or "list" (a line per item, with its date and size).</summary>
    public string View { get; set; } = "icons";

    /// <summary>Boxes stacked in one place share this id and show as tabs; <see cref="TabActive"/> marks the one showing.</summary>
    public string? Stack { get; set; }
    public bool TabActive { get; set; }

    public bool RolledUp { get; set; }
    /// <summary>"manual" (the order icons were put in / dragged to), "name", "type", "date", "size".</summary>
    public string Sort { get; set; } = "manual";
    /// <summary>The icon size in this box (0 = the setting for every box).</summary>
    public int IconSize { get; set; }
    /// <summary>A color of its own ("#RRGGBB"; null = the setting for every box).</summary>
    public string? Color { get; set; }
    /// <summary>Can't be moved or resized by accident.</summary>
    public bool Locked { get; set; }

    /// <summary>Shows a folder of the user's own choosing (not a desktop box).</summary>
    [JsonIgnore] public bool IsPortal => !Managed;
    [JsonIgnore] public string Folder => Portal ?? "";
    [JsonIgnore] public Rect Bounds => new(X, Y, W, H);
    /// <summary>Has a window on the screen (not a tab behind another one).</summary>
    [JsonIgnore] public bool Showing => Stack is null || TabActive;
    [JsonIgnore] public bool IsList => View == "list";
}

internal sealed class BoxSet
{
    public List<Box> Boxes { get; set; } = [];

    /// <summary>2 = desktop boxes are folders (version 1 boxes listed desktop icons).</summary>
    public int Version { get; set; }
}

/// <summary>Auto-sort: a new desktop file whose name matches <see cref="Pattern"/> ("*.png; Screenshot*") goes to the box <see cref="Box"/> (its id).</summary>
internal sealed class AutoRule
{
    public string Pattern { get; set; } = "";
    public string Box { get; set; } = "";
}

/// <summary>An icon's place on the desktop, in screen pixels.</summary>
internal sealed record IconSpot(int X, int Y);

/// <summary>A saved arrangement: every box (with its icons) and where the loose icons were.</summary>
internal sealed class Layout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>The screens it was made on (<see cref="Screens.Signature()"/>).</summary>
    public string Screens { get; set; } = "";
    public List<Box> Boxes { get; set; } = [];
    public Dictionary<string, IconSpot> Icons { get; set; } = [];
}

internal sealed class LayoutSet
{
    /// <summary>Named by the user.</summary>
    public List<Layout> Saved { get; set; } = [];
    /// <summary>Made by TidyDeck: one a day, and one before anything big (sorting, restoring, removing every box).</summary>
    public List<Layout> Snapshots { get; set; } = [];
    /// <summary>The last arrangement per screen setup (by signature), put back when that setup returns.</summary>
    public Dictionary<string, Layout> Displays { get; set; } = [];
}
