using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LaLaLand.Modules;

public enum ModulePresence
{
    /// <summary>Nothing to show.</summary>
    None,
    /// <summary>May fill the pill when there is no music and nothing ongoing.</summary>
    Ambient,
    /// <summary>Something is going on: takes the pill while music is not playing, a small ring otherwise.</summary>
    Ongoing,
}

/// <summary>
/// A small tool the island can host next to music. Modules live as long as the app and know nothing about windows;
/// the island decides what is visible (see IslandWindow.Modules.cs). Music itself always has priority.
/// </summary>
public interface IIslandModule
{
    string Title { get; }
    string Glyph { get; }
    bool Enabled { get; }
    ModulePresence Presence { get; }
    string PillText { get; }
    /// <summary>Wants the small ring at the end of the pill while music owns it.</summary>
    bool ShowRing { get; }
    /// <summary>Share left (1 → 0) for the ring.</summary>
    double? Progress { get; }
    /// <summary>When <see cref="PillText"/> changes by itself; null if it only changes with <see cref="Changed"/>.</summary>
    TimeSpan? NextRefresh { get; }
    /// <summary>Raised on the UI thread.</summary>
    event Action? Changed;
    /// <summary>The page in the expanded island, created once per window; null if the module only has a pill.</summary>
    ModuleCard? CreateCard();
    /// <summary>The user opened the page.</summary>
    void OnOpened() { }
}

/// <summary>Page of a module: the size of the now-playing card, with room for the page switcher at the top right.</summary>
public abstract class ModuleCard : Grid
{
    /// <summary>Filled by the island with the buttons that switch pages.</summary>
    public StackPanel Tabs { get; } = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
    };

    public abstract void Refresh();
    public abstract void SetTheme(bool light, Brush accent);
    /// <summary>A short message to show for a moment; null ends it.</summary>
    public abstract void SetNotice(string? text);
}
