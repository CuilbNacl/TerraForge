using System.Runtime.InteropServices;
using Avalonia.Animation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Styling;

namespace Merch.Desktop.Avalonia;

internal sealed partial class UiTheme
{
    public bool IsIndustrial { get; }
    // Accent is readable text on the panel. Signal is only a fill with dark ink.
    public IBrush Signal { get; }
    public IBrush SelectedSurface { get; }
    public IBrush SelectedInk { get; }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);

    internal static bool AllowMotion()
    {
        const uint getClientAreaAnimation = 0x1042;
        return !(AppContext.TryGetSwitch("TerraForge.DisableAnimations", out bool disabled) && disabled) &&
            OperatingSystem.IsWindows() &&
            SystemParametersInfoW(getClientAreaAnimation, 0, out int enabled, 0) && enabled != 0;
    }

    internal const double SelectionBandFraction = .09;
    private IBrush SelectionBand(IBrush background)
    {
        var fill = ((ISolidColorBrush)background).Color;
        var line = ((ISolidColorBrush)Signal).Color;
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = [new(fill, 0), new(fill, 1 - SelectionBandFraction), new(line, 1 - SelectionBandFraction), new(line, 1)]
        };
    }

    // Keep the installed Fluent templates and input logic. Only the owning window
    // receives these resources; removing the collection restores the Fluent defaults.
    public Styles InstallControlStyles(Window window)
    {
        var styles = new Styles();
        InstallFlyoutStyles(styles);
        if (IsIndustrial) AddIndustrialStyles(window, styles);
        window.Styles.Add(styles);
        return styles;
    }

    private void AddIndustrialStyles(Window window, Styles styles)
    {
        // Template parts outlive a removed Styles collection. Deactivate via the
        // window class first so the original Fluent setters are restored too.
        window.Classes.Add("tf-industrial");
        static Selector InWindow(Selector? s) => s.Is<Window>().Class("tf-industrial").Descendant();
        var r = styles.Resources;
        IBrush Pick(string light, string dark) => Brush.Parse(IsLight ? light : dark);
        var hover = Pick("#e0e0e0", "#35363a");
        var pressed = Pick("#cecece", "#44464b");
        var focus = IsLight ? Text : Signal;
        var track = Pick("#828282", "#787b81");
        var value = Pick("#272727", "#d9dadd");
        var strong = Pick("#999999", "#65676a");
        var corner = new CornerRadius(2);
        r["ControlCornerRadius"] = corner;
        InstallPopupResources(styles, hover, pressed, focus);
        r["ButtonBackground"] = PanelAlt;
        r["ButtonBorderBrush"] = Border;
        r["ButtonForeground"] = Text;
        r["ButtonBackgroundPointerOver"] = hover;
        r["ButtonBackgroundPressed"] = pressed;
        r["ButtonForegroundPointerOver"] = r["ButtonForegroundPressed"] = Text;
        r["ButtonBorderBrushPointerOver"] = r["ButtonBorderBrushPressed"] = strong;
        r["ButtonBackgroundDisabled"] = Bg;
        r["ButtonForegroundDisabled"] = Pick("#767676", "#828282");
        r["ButtonBorderBrushDisabled"] = Border;
        r["TextControlBackground"] = r["TextControlBackgroundFocused"] = InputBg;
        r["TextControlBackgroundPointerOver"] = PanelAlt;
        r["TextControlBorderBrush"] = strong;
        r["TextControlBorderBrushPointerOver"] = Muted;
        r["TextControlBorderBrushFocused"] = focus;
        r["TextControlForeground"] = r["TextControlForegroundFocused"] = Text;
        r["TextControlPlaceholderForeground"] = Muted;
        r["ComboBoxBackground"] = InputBg;
        r["ComboBoxBorderBrush"] = strong;
        r["ComboBoxForeground"] = Text;
        r["ComboBoxBackgroundPointerOver"] = hover;
        r["ComboBoxBorderBrushPointerOver"] = Muted;
        foreach (string suffix in new[] { "", "PointerOver", "Pressed" })
        {
            var fill = suffix switch
            {
                "PointerOver" => IsLight ? Muted : AccentHover,
                "Pressed" => Pick("#363636", "#d4c500"),
                _ => focus
            };
            r["CheckBoxCheckBackgroundFillChecked" + suffix] = fill;
            r["CheckBoxCheckBackgroundStrokeChecked" + suffix] = fill;
            r["CheckBoxCheckGlyphForegroundChecked" + suffix] = IsLight ? PanelAlt : AccentInk;
            r["CheckBoxCheckBackgroundFillUnchecked" + suffix] = suffix == "" ? InputBg : suffix == "Pressed" ? pressed : hover;
            r["CheckBoxCheckBackgroundStrokeUnchecked" + suffix] = suffix == "" ? track : focus;
            r["SliderTrackFill" + suffix] = track;
            r["SliderTrackValueFill" + suffix] = suffix == "" ? value : focus;
        }
        r["SliderTrackThemeHeight"] = 3d;
        r["SliderThumbBackground"] = IsLight ? PanelAlt : Text;
        r["SliderThumbBackgroundPointerOver"] = Signal;
        r["SliderThumbBackgroundPressed"] = Brush.Parse("#d4c500");
        r["SliderThumbBackgroundDisabled"] = strong;
        r["ScrollBarThumbFill"] = strong;
        r["ScrollBarThumbFillPointerOver"] = Muted;

        // Extend Fluent's two rails to the centre of its 20 DIP thumb. Their join
        // stays behind the handle, including on hover, disable and fractional DPI.
        const double halfThumb = 10;
        void ExtendRail(string name, Thickness margin)
        {
            styles.Add(new Style(s => InWindow(s).OfType<Slider>().Class(":horizontal")
                .Template().OfType<RepeatButton>().Name(name))
            {
                Setters = { new Setter(Control.MarginProperty, margin) }
            });
        }
        ExtendRail("PART_DecreaseButton", new Thickness(0, 0, -halfThumb, 0));
        ExtendRail("PART_IncreaseButton", new Thickness(-halfThumb, 0, 0, 0));

        // The transparent surface keeps the entire native thumb draggable.
        var thumbTemplate = new FuncControlTemplate<Thumb>((thumb, _) =>
        {
            var handle = new Border { Width = 10, Height = 14, CornerRadius = new(1),
                BorderThickness = new(1), BorderBrush = IsLight ? Text : AccentInk };
            handle.Bind(global::Avalonia.Controls.Border.BackgroundProperty, thumb.GetObservable(TemplatedControl.BackgroundProperty));
            return new Border { Background = Brushes.Transparent, Child = handle };
        });
        styles.Add(new Style(s => InWindow(s).OfType<Slider>().Template().OfType<Thumb>())
        {
            Setters = { new Setter(TemplatedControl.TemplateProperty, thumbTemplate) }
        });
        styles.Add(new Style(s => InWindow(s).OfType<Slider>().Class(":focus-visible").Template().OfType<Thumb>())
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Signal) }
        });
        styles.Add(new Style(s => InWindow(s).OfType<CheckBox>().Template().OfType<Border>().Name("NormalRectangle"))
        {
            Setters = { new Setter(global::Avalonia.Controls.Border.CornerRadiusProperty, corner) }
        });
        styles.Add(new Style(s => InWindow(s).OfType<TextBox>()) { Setters = { new Setter(TemplatedControl.CornerRadiusProperty, corner) } });
        styles.Add(new Style(s => InWindow(s).OfType<ComboBox>()) { Setters = { new Setter(TemplatedControl.CornerRadiusProperty, corner) } });
        styles.Add(new Style(s => InWindow(s).OfType<Button>()) { Setters = { new Setter(TemplatedControl.CornerRadiusProperty, corner) } });
        styles.Add(new Style(s => InWindow(s).OfType<TextBox>().Class(":focus").Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters = { new Setter(global::Avalonia.Controls.Border.BorderBrushProperty, focus) }
        });
        styles.Add(new Style(s => InWindow(s).OfType<ComboBox>().Class(":focus-visible").Template().OfType<Border>().Name("Background"))
        {
            Setters = { new Setter(global::Avalonia.Controls.Border.BorderBrushProperty, focus) }
        });
        static Selector Presenter(Selector button) =>
            button.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");
        static Selector EnabledButton(Selector? s) =>
            InWindow(s).OfType<Button>().Not(x => x.Class(":disabled"));

        // Only animate entering hover. Leaving the selector cancels the animation, so
        // pressing, disabling or switching back to Classic never waits for the fade.
        bool animate = AllowMotion();
        void ButtonState(string role, string state, IBrush background, IBrush foreground, IBrush stroke, IBrush? from = null)
        {
            var style = new Style(s =>
            {
                var button = EnabledButton(s).Class(role).Class(state);
                return Presenter(state == ":pointerover" ? button.Not(x => x.Class(":pressed")) : button);
            });
            style.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, background));
            style.Setters.Add(new Setter(ContentPresenter.ForegroundProperty, foreground));
            style.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, stroke));
            if (animate && from != null)
            {
                style.Animations.Add(new Animation
                {
                    Duration = TimeSpan.FromMilliseconds(90),
                    Easing = new global::Avalonia.Animation.Easings.CubicEaseOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ContentPresenter.BackgroundProperty, from) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ContentPresenter.BackgroundProperty, background) } }
                    }
                });
            }
            styles.Add(style);
        }
        ButtonState("tf-command", ":pointerover", Brush.Parse("#414346"), Brushes.White, Brush.Parse("#76787c"), Brush.Parse("#292a2d"));
        ButtonState("tf-command", ":pressed", AccentInk, Signal, Signal);
        ButtonState("tf-primary", ":pointerover", AccentHover, AccentInk, AccentHover, Signal);
        ButtonState("tf-primary", ":pressed", Brush.Parse("#d4c500"), AccentInk, AccentInk);
        ButtonState("tf-selected", ":pointerover", SelectionBand(Brush.Parse("#414346")), SelectedInk, strong);
        ButtonState("tf-selected", ":pressed", SelectionBand(AccentInk), SelectedInk, Signal);
        ButtonState("tf-moving-tab", ":pointerover", Brush.Parse("#414346"), SelectedInk, strong);
        ButtonState("tf-moving-tab", ":pressed", AccentInk, SelectedInk, Signal);
        ButtonState("tf-danger", ":pointerover", Pick("#fdf1f1", "#2d1b1d"), DangerText, DangerText);
        ButtonState("tf-danger", ":pressed", Pick("#ffd7d9", "#502329"), DangerText, DangerText);
        var tintedHover = Pick("#fff2a0", "#504c20");
        var tintedPress = Pick("#ffe969", "#625918");
        ButtonState("tf-flipped", ":pointerover", tintedHover, Accent, AccentTintBorder);
        ButtonState("tf-flipped", ":pressed", tintedPress, Accent, AccentTintBorder);
        ButtonState("tf-layer-selected", ":pointerover", tintedHover, Text, Signal);
        ButtonState("tf-layer-selected", ":pressed", tintedPress, Text, Signal);

        // Draw inside the existing bounds. Focus may coexist with hover and keyboard activation.
        void FocusRing(string? role, IBrush ink)
        {
            var ring = new BoxShadows(new BoxShadow { IsInset = true, Spread = 2, Color = ((ISolidColorBrush)ink).Color });
            styles.Add(new Style(s =>
            {
                var button = EnabledButton(s).Class(":focus-visible");
                return Presenter(role == null ? button : button.Class(role));
            })
            {
                Setters = { new Setter(ContentPresenter.BorderBrushProperty, ink),
                    new Setter(ContentPresenter.BoxShadowProperty, ring) }
            });
        }
        FocusRing(null, focus);
        FocusRing("tf-command", Signal);
        FocusRing("tf-selected", Signal);
        FocusRing("tf-primary", AccentInk);
    }
}
