using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>
/// Win+Shift+D brings every box over the windows ("in front"), until it's pressed again, Esc, or another program's window is used.
/// Typing while a box has the keyboard searches every box at once (each shows only what matches).
/// </summary>
internal sealed partial class Desk
{
    private const int HotkeyId = 0x7D01;
    private bool _hotkey;

    public bool Front { get; private set; }

    /// <summary>What's being searched for in every box ("" = nothing).</summary>
    public string Filter { get; private set; } = "";

    /// <summary>Win+Shift+D on or off; false when Windows wouldn't give it (another program has it).</summary>
    public bool Hotkey(bool on)
    {
        var window = _messages?.Handle ?? IntPtr.Zero;
        if (window == IntPtr.Zero) return false;
        if (_hotkey)
        {
            Native.UnregisterHotKey(window, HotkeyId);
            _hotkey = false;
        }
        if (!on) return true;
        // MOD_SHIFT | MOD_WIN | MOD_NOREPEAT, D
        _hotkey = Native.RegisterHotKey(window, HotkeyId, 0x0004 | 0x0008 | 0x4000, 0x44);
        if (!_hotkey) Log.Write("Win+Shift+D is taken by another program");
        return _hotkey;
    }

    /// <summary>Boxes over every window (and the keyboard in the first one), or back on the wallpaper.</summary>
    public void SetFront(bool on)
    {
        if (Front == on) return;
        if (on && Hidden) SetHidden(false);
        Front = on;
        var shown = _windows.Values.Where(w => w.IsVisible).OrderBy(w => w.Box.Y).ThenBy(w => w.Box.X).ToList();
        foreach (var w in shown) w.SetFront(on);
        if (on) shown.FirstOrDefault()?.TakeKeyboard();
        else SetFilter("");
    }

    /// <summary>A box lost the keyboard: when another program's window got it, the boxes go back down.</summary>
    public void CheckFront()
    {
        if (!Front) return;
        var foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out var pid);
        if (pid != Environment.ProcessId) SetFront(false);
    }

    /// <summary>Searches every box (each shows only its matching items).</summary>
    public void SetFilter(string text)
    {
        if (Filter == text) return;
        Filter = text;
        // every box filters first, then the titles (a tab shows its box's count)
        foreach (var w in _windows.Values) w.ApplyFilter();
        foreach (var w in _windows.Values) w.ApplyLook();
    }

    /// <summary>The items matching the search in every box (Enter opens the one when there's only one).</summary>
    public List<(BoxWindow Window, string Item)> Matches() =>
        [.. _windows.Values.Where(w => w.IsVisible).SelectMany(w => w.Shown.Select(i => (w, i)))];
}
