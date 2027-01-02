namespace Merch.Core;

// Layout is local UI state. Keep it out of both the project and its undo history.
internal sealed record WorkspacePreferences(
    double Width = WorkspacePreferences.DefaultWidth,
    bool Sidebar = true,
    bool? StudioSidebar = null,
    bool Media = true,
    bool Colors = true,
    bool Text = true,
    bool Advanced = false)
{
    public const int DefaultWidth = 368;
    public const int MinWidth = 320;
    public const int MaxWidth = 520;

    public bool Visible(double windowWidth, bool studio, bool focus) =>
        !focus && (studio ? StudioSidebar ?? windowWidth >= 1200 : Sidebar);

    // A temporarily narrow window must not overwrite the user's preferred width.
    public double WidthFor(double windowWidth) =>
        Math.Clamp(double.IsFinite(Width) ? Width : DefaultWidth, MinWidth,
            Math.Clamp(windowWidth - 600, MinWidth, MaxWidth));

    public WorkspacePreferences WithVisibility(bool studio, bool visible) =>
        studio ? this with { StudioSidebar = visible } : this with { Sidebar = visible };
}
