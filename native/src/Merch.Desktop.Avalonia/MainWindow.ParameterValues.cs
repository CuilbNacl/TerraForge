using System.Globalization;
using Avalonia.Controls;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    // One mapping for template loads, factory reset and cross-template field compatibility.
    // Source bytes, non-destructive edits, studio drafts and camera state never enter this map.
    private Dictionary<Control, object?> _factory = [];
    private Control[] _extraControls = [];
    private Dictionary<Control, object?> ParameterValues(DocumentSnapshot defaults)
    {
        string id = defaults.TemplateId.Value;
        var brandTr = id == "hangtag" ? StageElementPlacement.LogoPlacement(defaults) : defaults.SkinpassFrontBrand;
        return new()
        {
            [_name] = defaults.EnglishName,
            [_chineseName] = id == "ram" && string.IsNullOrEmpty(defaults.ChineseName) ? defaults.CharacterName : defaults.ChineseName,
            [_alter] = defaults.AlterSubName,
            [_number] = defaults.BadgeDataNo,
            [_classSelect] = defaults.ClassText,
            [_faction] = defaults.FactionText,
            [_code] = defaults.CodeText,
            [_signature] = defaults.CardSignature,
            [_signatureColor] = defaults.CardSignatureColor ?? "",
            [_color] = defaults.ColorTop,
            [_colorBottom] = defaults.ColorBottom,
            [_solidColor] = defaults.SolidColorMode,
            [_textScale] = defaults.TextScale,
            [_barcodeSync] = defaults.BarcodeSyncEnglish,
            [_barcodeCustom] = defaults.BarcodeSyncEnglish ? defaults.EnglishName : defaults.BarcodeText,
            [_barcodeRatio] = defaults.PassBarcodeRatio,
            [_barcodeStartStop] = defaults.PassBarcodeStartStop,
            [_stripTop] = defaults.StripColorTop,
            [_stripMid] = defaults.StripColorMid,
            [_stripBot] = defaults.StripColorBottom,
            [_eliteTopStrip] = defaults.EliteTopStripColor,
            [_gradBot] = defaults.GradColorBottom,
            [_gradOpacity] = defaults.GradOpacity,
            [_pass1BarcodeSyncTheme] = defaults.Pass1BarcodeSyncTheme,
            [_pass1BarcodeColor] = defaults.Pass1BarcodeColor ?? "#5b9028",
            [_as25Left] = defaults.As25BottomColorLeft ?? "#dce16a",
            [_as25Right] = defaults.As25BottomColorRight ?? "#5b9028",
            [_backTextScale] = defaults.BackTextScale,
            [_backTextX] = defaults.BackTextX.ToString("R", CultureInfo.InvariantCulture),
            [_backTextY] = defaults.BackTextY.ToString("R", CultureInfo.InvariantCulture),
            [_backSilSync] = defaults.BackSilhouetteSync,
            [_backSilScale] = defaults.BackSilhouetteScale,
            [_backSilX] = defaults.BackSilhouetteX.ToString("R", CultureInfo.InvariantCulture),
            [_backSilY] = defaults.BackSilhouetteY.ToString("R", CultureInfo.InvariantCulture),
            [_ramCharName] = defaults.CharacterName,
            [_ramTop1] = defaults.TopLabel1,
            [_ramTop2] = defaults.TopLabel2,
            [_ramSideBold] = defaults.SideLabelBold,
            [_ramSideLight] = defaults.SideLabelLight,
            [_ramCopyright] = defaults.CopyrightText,
            [_logoMode] = (int)defaults.LogoMode,
            [_logoText] = defaults.LogoText,
            [_logoTint] = defaults.LogoTintImage,
            [_logoScale] = defaults.LogoScale,
            [_logoX] = defaults.LogoX.ToString("R", CultureInfo.InvariantCulture),
            [_logoY] = defaults.LogoY.ToString("R", CultureInfo.InvariantCulture),
            [_logoRot] = defaults.LogoRotation.ToString("R", CultureInfo.InvariantCulture),
            [_wmText] = defaults.WatermarkText,
            [_wmColor] = defaults.WatermarkColor,
            [_wmScale] = defaults.WatermarkScale,
            [_wmOpacity] = defaults.WatermarkOpacity,
            [_wmHatched] = defaults.WatermarkHatched,
            [_wmOutline] = defaults.WatermarkOutline,
            [_wmMirrored] = defaults.WatermarkMirrored,
            [_cardTag] = defaults.CardTag,
            [_cardSubClass] = defaults.CardSubClass,
            [_zhScale] = defaults.ChineseNameScale,
            [_endfieldBgBlend] = defaults.EndfieldBackgroundBlend,
            [_endfieldLogoBlend] = defaults.EndfieldLogoBlend,
            [_badgeTheme] = defaults.BadgeThemeColor ?? defaults.ColorTop,
            [_badgeInk] = defaults.BadgeInkColor,
            [_badgeNewOp] = defaults.BadgeNewOpColor,
            [_badgeLogo] = defaults.BadgeLogoColor,
            [_nameplateBg] = Math.Clamp(defaults.NameplateBackground, 1, 3),
            [_npPrimary] = defaults.NameplatePrimaryColor,
            [_npSecondary] = defaults.NameplateSecondaryColor,
            [_npBackBlock] = defaults.NameplateBackBlockColor,
            [_npLine1] = defaults.NameplateLine1?.Text ?? "",
            [_npLine2] = defaults.NameplateLine2.Text,
            [_npLine1Color] = defaults.NameplateLine1?.Color ?? "",
            [_npLine2Color] = defaults.NameplateLine2.Color ?? "",
            [_npHoleBox] = defaults.NameplateHasHole,
            [_floppyShutter] = defaults.FloppyShutterColor,
            [_floppyFrontSigScale] = defaults.FloppyFrontSignature.Scale,
            [_floppyFrontSigX] = defaults.FloppyFrontSignature.X.ToString("R", CultureInfo.InvariantCulture),
            [_floppyFrontSigY] = defaults.FloppyFrontSignature.Y.ToString("R", CultureInfo.InvariantCulture),
            [_floppyBackSigScale] = defaults.FloppyBackSignature.Scale,
            [_floppyBackSigX] = defaults.FloppyBackSignature.X.ToString("R", CultureInfo.InvariantCulture),
            [_floppyBackSigY] = defaults.FloppyBackSignature.Y.ToString("R", CultureInfo.InvariantCulture),
            [_hangtagSkinName] = defaults.HangtagSkinName,
            [_hangtagBrand] = defaults.HangtagBrand,
            [_hangtagTheme] = defaults.HangtagTheme,
            [_hangtagKeywords] = defaults.HangtagKeywords,
            [_hangtagBrandTop] = defaults.HangtagBrandTop,
            [_hangtagBackInk] = defaults.HangtagBackInkColor,
            [_hangtagBackGrad] = defaults.HangtagBackGradientBottom,
            [_skinpassBackOp] = defaults.SkinpassBackPortraitOpacity,
            [_brandScale] = brandTr.Scale <= 0 ? 1 : brandTr.Scale,
            [_brandX] = brandTr.X.ToString("R", CultureInfo.InvariantCulture),
            [_brandY] = brandTr.Y.ToString("R", CultureInfo.InvariantCulture),
            [_portraitScale] = defaults.PortraitScale,
            [_portraitX] = defaults.PortraitX.ToString("R", CultureInfo.InvariantCulture),
            [_portraitY] = defaults.PortraitY.ToString("R", CultureInfo.InvariantCulture),
            [_portraitRotSlider] = Math.Clamp(defaults.PortraitRotationDeg, -180, 180),
            [_alphaLevels] = defaults.PortraitAlphaLevelsEnabled,
            [_alphaBlack] = defaults.PortraitAlphaBlack,
            [_alphaWhite] = defaults.PortraitAlphaWhite,
            [_alphaGamma] = defaults.PortraitAlphaGamma,
            [_backImgScale] = defaults.BackImageScale,
            [_backImgX] = defaults.BackImageX.ToString("R", CultureInfo.InvariantCulture),
            [_backImgY] = defaults.BackImageY.ToString("R", CultureInfo.InvariantCulture),
            [_backImgOpacity] = defaults.BackImageOpacity,
            [_brandSelect] = defaults.OutfitBrand,
            [_factionSelect] = defaults.CardFactionLogo,
            [_binaryPills[0].PillWrap] = defaults.BarTopTextColor,
            [_binaryPills[1].PillWrap] = defaults.BarBottomTextColor,
            [_binaryPills[2].PillWrap] = defaults.LogoColor,
            [_binaryPills[3].PillWrap] = defaults.BarcodeColor,
            [_flipHBtn] = (defaults.PortraitFlipH, defaults.PortraitScaleX <= 0 ? 1f : defaults.PortraitScaleX),
            [_flipVBtn] = (defaults.PortraitFlipV, defaults.PortraitScaleY <= 0 ? 1f : defaults.PortraitScaleY)
        };
    }

    private object? ReadParameter(Control target)
    {
        if (target == _flipHBtn) return (_portraitFlipH, _portraitScaleX);
        if (target == _flipVBtn) return (_portraitFlipV, _portraitScaleY);
        if (target == _logoMode) return _logoMode.SelectedIndex;
        return target switch
        {
            TextBox box => ParameterText(box),
            Slider slider => slider.Value,
            CheckBox check => check.IsChecked == true,
            ComboBox { SelectedItem: ChoiceOption choice } => choice.Value,
            ComboBox combo => combo.SelectedItem,
            Border b => _binaryPills.Single(p => p.PillWrap == b).GetHex(),
            _ => throw new InvalidOperationException("Unsupported property control")
        };
    }

    private void WriteParameter(Control target, object? value)
    {
        switch (target)
        {
            case TextBox box: box.Text = (string?)value ?? ""; break;
            case CheckBox check: check.IsChecked = (bool)value!; break;
            case Slider slider: slider.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
            case ComboBox combo when combo == _logoMode: combo.SelectedIndex = (int)value!; break;
            case ComboBox combo when combo.ItemsSource is IEnumerable<ChoiceOption>:
                if (value is string id) SelectChoice(combo, id);
                break;
            case ComboBox combo: combo.SelectedItem = value; break;
            case Button b when b == _flipHBtn: (_portraitFlipH, _portraitScaleX) = ((bool, float))value!; break;
            case Button b when b == _flipVBtn: (_portraitFlipV, _portraitScaleY) = ((bool, float))value!; break;
            case Border b when b == _binaryPills[0].PillWrap: _ramBarTopInk = (string)value!; break;
            case Border b when b == _binaryPills[1].PillWrap: _ramBarBotInk = (string)value!; break;
            case Border b when b == _binaryPills[2].PillWrap: _ramLogoColor = (string)value!; break;
            case Border b when b == _binaryPills[3].PillWrap: _ramBarcodeColor = (string)value!; break;
            default: throw new InvalidOperationException("Unsupported property control");
        }
    }

    private void LoadParameters(DocumentSnapshot defaults, DocumentSnapshot factory)
    {
        _factory = ParameterValues(factory);
        if (_extraControls.Length == 0)
        {
            // Composition already owns these values, including linked media choices.
            HashSet<Control> tracked = [_portraitScale, _portraitX, _portraitY, _portraitRotSlider, _flipHBtn, _flipVBtn,
                _alphaLevels, _alphaBlack, _alphaWhite, _alphaGamma, _backImgScale, _backImgX, _backImgY,
                _backImgOpacity, _skinpassBackOp, _logoScale, _logoX, _logoY, _logoRot, _brandScale, _brandX, _brandY,
                _logoMode, _brandSelect, _factionSelect];
            _extraControls = _factory.Keys.Where(c => !tracked.Contains(c)).ToArray();
        }
        foreach (var (control, value) in ParameterValues(defaults)) WriteParameter(control, value);
        _nameplateHasHole = defaults.NameplateHasHole;
        _promoSettings.SetNameplateHole(_nameplateHasHole, out _);
        _alphaParamsBox.IsVisible = defaults.PortraitAlphaLevelsEnabled;
        UpdateFlipButtonsStyle();
    }

    private sealed class SidebarState(object?[] values) : IEquatable<SidebarState>
    {
        public object?[] Values { get; } = values;
        public bool Equals(SidebarState? other) => other != null && Values.AsSpan().SequenceEqual(other.Values);
        public override bool Equals(object? obj) => obj is SidebarState state && Equals(state);
        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var value in Values) hash.Add(value);
            return hash.ToHashCode();
        }
    }

    private SidebarState CaptureSidebar() => new(_extraControls.Select(ReadParameter).ToArray());
    private void RestoreSidebar(SidebarState state)
    {
        for (int i = 0; i < _extraControls.Length; i++)
            if (!Equals(state.Values[i], ReadParameter(_extraControls[i])))
                WriteParameter(_extraControls[i], state.Values[i]);
        UpdateBinaryPillsStyle();
    }
}
