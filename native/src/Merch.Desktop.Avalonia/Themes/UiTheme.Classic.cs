using Avalonia.Media;
using Avalonia.Styling;

namespace Merch.Desktop.Avalonia;

// Window-local Classic resources. Keep document inks, preview backgrounds and template
// presets out of this palette: changing the UI must never recolor the artwork.
internal sealed partial class UiTheme
{
    public bool IsLight { get; }

    public IBrush Bg { get; }
    public IBrush Panel { get; }
    public IBrush PanelAlt { get; }
    public IBrush Border { get; }
    public IBrush Text { get; }
    public IBrush Muted { get; }
    public IBrush Accent { get; }
    public IBrush AccentHover { get; }
    public IBrush AccentInk { get; }
    public IBrush AccentTint { get; }
    public IBrush AccentTintBorder { get; }
    public IBrush InputBg { get; }
    public IBrush StageBg { get; }
    public IBrush TabsBg { get; }
    public IBrush DropzoneBg { get; }
    public IBrush DropzoneBorder { get; }
    public IBrush CheckerA { get; }
    public IBrush CheckerB { get; }
    public IBrush DangerText { get; }
    public Color ShadowColor { get; }
    public IBrush Checkerboard { get; }

    public ThemeVariant Variant => IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
    public EditorPalette Editor { get; }

    public BoxShadows PreviewShadow { get; }
    public BoxShadows StudioShadow { get; }

    public UiTheme(bool isLight) : this(isLight, false) { }

    public UiTheme(bool isLight, bool industrial)
    {
        IsLight = isLight;
        IsIndustrial = industrial;
        IBrush Pick(string light, string dark) => Brush.Parse(isLight ? light : dark);

        if (industrial)
        {
            Bg = Pick("#ececec", "#121212");
            Panel = Pick("#f5f5f5", "#1a1a1a");
            PanelAlt = Pick("#ffffff", "#232426");
            Border = Pick("#d2d2d2", "#393a3e");
            Text = Pick("#171717", "#f1f1f1");
            Muted = Pick("#535353", "#a8aaad");
            Accent = Pick("#6b5500", "#fffa00");
            AccentHover = Pick("#faed38", "#fffa45");
            AccentInk = Brush.Parse("#151515");
            AccentTint = Pick("#fff9cb", "#383724");
            AccentTintBorder = Pick("#978316", "#827935");
            InputBg = Pick("#ffffff", "#141416");
            StageBg = Pick("#e3e3e3", "#151517");
            TabsBg = Pick("#ececec", "#1e1f21");
            DropzoneBg = Pick("#f1f1ef", "#1a1b1c");
            DropzoneBorder = Pick("#878787", "#76787c");
            CheckerA = Pick("#e2e2e2", "#1e1f22");
            CheckerB = Pick("#f4f4f4", "#292a2e");
            DangerText = Pick("#b5242c", "#ff8084");
            ShadowColor = Color.FromArgb(isLight ? (byte)24 : (byte)88, 0, 0, 0);
        }
        else
        {
            Bg = Pick("#eef2f7", "#111318");
            Panel = Pick("#ffffff", "#191c24");
            PanelAlt = Pick("#f5f7fb", "#212632");
            Border = Pick("#d7e0ec", "#2c3344");
            Text = Pick("#161d29", "#eef1f7");
            Muted = Pick("#5b667c", "#8b95ad");
            Accent = Pick("#0369a1", "#0eb1f4");
            AccentHover = Pick("#075985", "#35c2ff");
            AccentInk = Pick("#ffffff", "#06141f");
            AccentTint = Pick("#1a0369a1", "#240eb1f4");
            AccentTintBorder = Pick("#550369a1", "#590eb1f4");
            InputBg = Pick("#ffffff", "#13161d");
            StageBg = Pick("#e3e8f0", "#0d0f13");
            TabsBg = Pick("#f8fafd", "#151820");
            DropzoneBg = Pick("#0a0284c7", "#2e000000");
            DropzoneBorder = Pick("#9eb0c7", "#4a5572");
            CheckerA = Pick("#edf1f7", "#20242c");
            CheckerB = Pick("#dce3ee", "#2a2f3a");
            DangerText = Pick("#be123c", "#fb7185");
            ShadowColor = isLight ? Color.FromArgb(42, 15, 23, 42) : Color.FromArgb(120, 0, 0, 0);
        }
        Signal = industrial ? Brush.Parse("#f2e200") : Accent;
        SelectedInk = industrial ? Pick("#ffffff", "#fffa00") : AccentInk;
        TabFill = industrial ? Pick("#191919", "#313235") : Accent;
        SelectedSurface = industrial ? SelectionBand(TabFill) : Accent;
        PreviewShadow = MakeShadow(ShadowColor);
        StudioShadow = MakeShadow(ShadowColor, blur: 18, offsetY: 5);
        Checkerboard = BuildCheckerboard(CheckerA, CheckerB);
        Editor = new EditorPalette(isLight, industrial);
    }
}
