using TidyDeck.Services;

namespace TidyDeck.Boxes;

/// <summary>
/// Tabs: boxes stacked in one place share a <see cref="Box.Stack"/> id; one of them shows (its title strip has a tab per box), the rest
/// wait behind it with the same place and size.
/// </summary>
internal sealed partial class Desk
{
    /// <summary>The boxes in a box's stack, in their order (just the box when it isn't stacked).</summary>
    public List<Box> StackOf(Box box) => box.Stack is null ? [box] : [.. Boxes.Where(b => b.Stack == box.Stack)];

    /// <summary>Puts <paramref name="box"/> on <paramref name="onto"/>'s stack as a tab (it shows, in that place).</summary>
    public void StackWith(Box box, Box onto)
    {
        if (box == onto || (box.Stack is not null && box.Stack == onto.Stack)) return;
        Unstack(box, place: false);
        var showing = StackOf(onto).FirstOrDefault(b => b.TabActive) ?? onto;
        onto.Stack ??= Guid.NewGuid().ToString("N")[..10];
        foreach (var b in StackOf(onto)) b.TabActive = false;
        box.Stack = onto.Stack;
        Take(box, showing);
        box.TabActive = true;
        ShowStack(box);
        Save();
    }

    /// <summary>Shows another tab of a stack (it takes the place and size of the one showing).</summary>
    public void SwitchTab(Box to)
    {
        if (to.Stack is null || to.TabActive) return;
        var current = StackOf(to).FirstOrDefault(b => b.TabActive);
        if (current is not null)
        {
            Take(to, current);
            current.TabActive = false;
        }
        to.TabActive = true;
        ShowStack(to);
        Save();
    }

    /// <summary>
    /// Takes a box off its stack: it gets a place of its own next to the stack (<paramref name="place"/>); a stack left with one box
    /// isn't a stack any more.
    /// </summary>
    public void Unstack(Box box, bool place = true)
    {
        if (box.Stack is null) return;
        var others = StackOf(box).Where(b => b != box).ToList();
        var wasShowing = box.TabActive;
        box.Stack = null;
        box.TabActive = false;
        if (others.Count > 0 && (wasShowing || others.All(b => !b.TabActive)))
        {
            Take(others[0], box);
            others[0].TabActive = true;
        }
        if (others.Count == 1)
        {
            others[0].Stack = null;
            others[0].TabActive = false;
        }
        if (place)
        {
            var screen = Screens.At(box.X, box.Y);
            var spot = Placement.FreePlace(box.W, box.H, screen.Work, [.. _windows.Values.Where(w => w.IsVisible && w.Box != box).Select(w => w.ShownRect)], LooseCells());
            (box.X, box.Y) = (spot.X, spot.Y);
        }
        foreach (var b in others.Append(box)) ShowStack(b);
        Save();
    }

    /// <summary>A stacked box was moved, resized or rolled up: the others in its stack follow.</summary>
    public void FollowStack(Box box)
    {
        if (box.Stack is null) return;
        foreach (var b in StackOf(box).Where(b => b != box)) Take(b, box);
    }

    private static void Take(Box box, Box from) =>
        (box.X, box.Y, box.W, box.H, box.RolledUp) = (from.X, from.Y, from.W, from.H, from.RolledUp);

    /// <summary>Each window of a box's stack shown or hidden as its tab says, in place, with fresh tabs.</summary>
    private void ShowStack(Box box)
    {
        foreach (var b in StackOf(box))
        {
            if (WindowOf(b) is not { } w) continue;
            if (b.Showing && !Hidden)
            {
                w.Show();
                w.SetFront(Front);
            }
            else w.Hide();
            w.ApplyLook();
            w.Place();
        }
    }
}
