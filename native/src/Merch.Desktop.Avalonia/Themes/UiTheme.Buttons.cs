using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using static Merch.Desktop.Avalonia.UiTypography;

namespace Merch.Desktop.Avalonia;

// Role-specific styling only. Each view retains its own commands, enabled state,
// selection model, order and visibility. All sizes are original Classic DIPs.
internal sealed partial class UiTheme
{
    public void StyleHeader(Button b) => StyleButton(b, PanelAlt, Text, Border, Compact, padding: new(8, 4));
    public void StyleExportAll(Button b) => StyleButton(b, Signal, AccentInk, Signal, Compact, FontWeight.Bold, new(10, 4));
    public void StyleExportOptions(Button b) => StyleButton(b, AccentTint, Accent, AccentTintBorder, Compact, FontWeight.Bold, new(7, 4));
    public void StyleToolbar(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(7, 4));
    public void StyleZoom(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(6, 2));
    private IBrush TabFill { get; }

    // The overlay owns the yellow band only while it travels between tabs.
    internal void StyleMovingTab(Button button)
    {
        button.Classes.Remove("tf-selected");
        button.Classes.Add("tf-moving-tab");
        button.Background = button.BorderBrush = TabFill;
    }

    public void StyleWorkspaceTab(Button b, bool active) => StyleButton(b, active ? (IsIndustrial ? SelectedSurface : PanelAlt) : Brushes.Transparent,
        active ? (IsIndustrial ? SelectedInk : Text) : Muted, active ? (IsIndustrial ? SelectedSurface : Border) : Brushes.Transparent, Body, FontWeight.SemiBold, new(8, 4));
    public void StyleTemplate(Button b, bool active) => StyleButton(b, active ? (IsIndustrial ? Signal : SelectedSurface) : Brushes.Transparent,
        active ? (IsIndustrial ? AccentInk : SelectedInk) : Muted, active ? (IsIndustrial ? Signal : SelectedSurface) : Brushes.Transparent, Small,
        active ? FontWeight.SemiBold : FontWeight.Medium, new(8, 3), 5);
    public void StyleTemplateAction(Button b) => StyleButton(b, Brushes.Transparent, Accent, AccentTintBorder, Small, FontWeight.SemiBold, new(8, 3), 5);
    public void StyleTemplateArrow(Button b) => StyleButton(b, PanelAlt, Text, Border, Title, padding: new(7, 0));
    public void StyleBrowserFilter(Button b, bool active) => StyleButton(b, active ? SelectedSurface : InputBg,
        active ? SelectedInk : Text, active ? Accent : Border, Compact, padding: new(9, 5));

    public void StyleGroup(Button b) => StyleButton(b, Brushes.Transparent, Text, Brushes.Transparent, padding: new(0, 2));
    public void StyleGroupAction(Button b) => StyleButton(b, Brushes.Transparent, Muted, Brushes.Transparent, Title, padding: new(0));
    public void StyleFind(Button b) => StyleButton(b, InputBg, Muted, Border);
    public void StyleSwatchAction(Button b) => StyleButton(b, Brushes.Transparent, Muted, Brushes.Transparent, Emphasis, padding: new(0));
    public void StyleMedia(Button b, bool danger = false) => StyleButton(b, InputBg, danger ? DangerText : Text, Border, Compact, padding: new(8, 5));
    public void StyleFlip(Button b, bool active)
    {
        b.Classes.Set("tf-flipped", IsIndustrial && active);
        StyleButton(b, active ? AccentTint : InputBg, active ? Accent : Text,
            active ? AccentTintBorder : Border, Compact, padding: new(8, 5));
    }
    public void StyleCutoutEntry(Button b, bool skinPass = false) => StyleButton(b, AccentTint, Accent, AccentTintBorder,
        Compact, FontWeight.SemiBold, new(8, skinPass ? 6 : 5));

    public void StyleMode(Button b, bool active) => StyleSegment(b, active, 8, 4);
    public void StyleBinary(Button b, bool active) => StyleSegment(b, active, 10, 4);
    public void StyleViewportMode(Button b, bool active) => StyleSegment(b, active, 8, 5);
    private void StyleSegment(Button b, bool active, double horizontal, double radius) => StyleButton(b,
        active ? SelectedSurface : Brushes.Transparent, active ? SelectedInk : Muted, active ? SelectedSurface : Brushes.Transparent,
        Small, active ? FontWeight.Bold : FontWeight.SemiBold, new(horizontal, 3), radius);
    public void StyleClearGuides(Button b) => StyleButton(b, Brushes.Transparent, DangerText, Brushes.Transparent, Small, FontWeight.SemiBold, new(8, 3), 4);
    public void StyleQuickAction(Button b) => StyleButton(b, Panel, Text, Brushes.Transparent, Small, padding: new(7, 3));
    public void StyleViewMenu(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(8, 4));
    public void StyleSmallAction(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(8, 3));
    public void StyleSmallDanger(Button b) => StyleButton(b, InputBg, DangerText, Border, Small, padding: new(8, 3));
    public void StyleRetry(Button b) => StyleButton(b, Signal, AccentInk, Signal, Small, FontWeight.SemiBold, new(8, 3));

    public void StyleStudioTool(Button b, bool primary, bool active) => StyleButton(b, primary ? Signal : active ? SelectedSurface : InputBg,
        primary ? AccentInk : active ? SelectedInk : Text, active ? AccentTintBorder : Border, Small, padding: new(7, 4), radius: 12);
    public void StyleStudioPath(Button b) => StyleButton(b, Brushes.Transparent, Text, Brushes.Transparent, padding: new(0));
    public void StyleStudioCancel(Button b) => StyleButton(b, InputBg, Text, Border);
    public void StyleStudioConfirm(Button b) => StyleButton(b, Signal, AccentInk, AccentTintBorder);
    public void StyleLayerTool(Button b) => StyleButton(b, PanelAlt, Text, Border, Body, padding: new(9, 4));
    public void StyleLayerSave(Button b) => StyleButton(b, PanelAlt, Text, Border, Caption, padding: new(5, 4));
    public void StyleLayerRow(Button b, bool selected)
    {
        b.Classes.Set("tf-layer-selected", IsIndustrial && selected);
        StyleButton(b, selected ? AccentTint : InputBg, Text, selected ? Accent : Border, padding: new(4));
    }
    public void StylePromoTool(Button b) => StyleButton(b, PanelAlt, Text, Border, Compact, padding: new(10, 4));
    public void StylePromoExport(Button b) => StyleButton(b, Signal, AccentInk, Signal, Compact, FontWeight.Bold, new(12, 4));
    public void StyleCamera(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(6, 3));
    public void StyleViewportTool(Button b) => StyleButton(b, PanelAlt, Text, Border, Small, padding: new(9, 4));
    public void StyleViewportExport(Button b) => StyleButton(b, Signal, AccentInk, Signal, Small, FontWeight.Bold, new(11, 4));
    public void StyleViewportToggle(Button b, bool active) => StyleButton(b, active ? SelectedSurface : PanelAlt,
        active ? SelectedInk : Text, active ? Accent : Border, Small, active ? FontWeight.Bold : FontWeight.SemiBold, new(9, 4));

    public void StylePrimary(Button b) => StyleButton(b, Signal, AccentInk, Signal, Body, FontWeight.Bold, new(10, 6));
    public void StylePickerCancel(Button b) => StyleButton(b, PanelAlt, Text, Border, padding: new(10, 6));
    public void StyleAddSwatch(Button b) => StyleButton(b, AccentTint, Accent, AccentTintBorder, Body, FontWeight.SemiBold, new(10, 6));
    public void StyleDialogPrimary(Button b) => StyleButton(b, Signal, AccentInk, Signal, Body, FontWeight.SemiBold, new(12, 6));
    public void StyleDialogSecondary(Button b) => StyleButton(b, PanelAlt, Text, Border, Body, padding: new(12, 6));
    public void StyleDialogCancel(Button b) => StyleButton(b, InputBg, Muted, Border, Body, padding: new(12, 6));
}
