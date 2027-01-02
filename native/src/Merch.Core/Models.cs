namespace Merch.Core;

public enum LayerRole { WhiteInkBack, Back, Character, TextColor, TextWhite, Preview, TextOverlay }

public enum LogoMode { Default, Image, Text }

public sealed record ImagePlacement(float X = 0, float Y = 0, float Scale = 1);

public sealed record NameplateLine(string Text, float X = 0, float Y = 0, float Scale = 1, string? Color = null);

// Bounds are fractions of the full, unrotated source, independent of preview resolution.
public sealed record PortraitCrop(double Left, double Top, double Right, double Bottom)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Left >= 0 && Top >= 0 && Right <= 1 && Bottom <= 1 && Left < Right && Top < Bottom;

    public static PortraitCrop? FromPixels(int left, int top, int right, int bottom, int width, int height)
    {
        if (width <= 0 || height <= 0 || left < 0 || top < 0 || right > width || bottom > height || left >= right || top >= bottom)
            throw new ArgumentOutOfRangeException(nameof(left), "Invalid source crop bounds.");
        if (left == 0 && top == 0 && right == width && bottom == height) return null;
        return new((double)left / width, (double)top / height, (double)right / width, (double)bottom / height);
    }
}

public sealed record DocumentSnapshot(TemplateId TemplateId)
{
    public string EnglishName { get; init; } = TemplateId.Value switch
    {
        "ram" or "elite" or "badge" or "nameplate" or "floppy" => "MON3TR",
        "card" => "MAKOTO YUKI",
        "endfield" => "SI",
        "skinpass" => "Kal'tsit",
        "hangtag" => "MAKOTO YUKI",
        "pass1" or "pass2" => "KESTREL",
        _ => "AMIYA"
    };
    public string AlterSubName { get; init; } = "";
    public string CodeText { get; init; } = TemplateId.Value switch
    {
        "pass1" or "pass2" => "ARKNIGHTS - SG12",
        "ram" or "elite" => "ARKNIGHTS - R003",
        "as25" => "ARKNIGHTS - R001",
        _ => "R001"
    };
    public string BadgeDataNo { get; init; } = TemplateId.Value switch { "elite" or "ram" or "badge" or "nameplate" or "floppy" => "R003", "skinpass" => "B003", _ => "R001" };
    public string ClassText { get; init; } = TemplateId.Value switch
    {
        "ram" or "elite" or "badge" or "nameplate" or "floppy" => "MEDIC",
        "card" => "SPECIALIST",
        "pass1" or "pass2" => "GUARD",
        _ => "CASTER"
    };
    public string FactionText { get; init; } = "RHODES ISLAND";
    public string ColorTop { get; init; } = TemplateId.Value switch { "hangtag" => "#0eb1f4", "badge" => "#6e9d41", _ => "#dce16a" };
    public string ColorBottom { get; init; } = TemplateId.Value switch { "hangtag" => "#5066a0", "floppy" => "#537a4a", "badge" => "#6e9d41", _ => "#5b9028" };
    public bool SolidColorMode { get; init; }
    public float TextScale { get; init; } = 1;
    public string StripColorTop { get; init; } = "#6e9d41";
    public string StripColorMid { get; init; } = "#dce16a";
    public string StripColorBottom { get; init; } = "#ffff37";
    public string EliteTopStripColor { get; init; } = "#82bf25";
    public string GradColorBottom { get; init; } = "#6e9d41";
    public float GradOpacity { get; init; } = 0.7f;
    public string BarcodeText { get; init; } = "";
    public bool BarcodeSyncEnglish { get; init; } = true;
    public float PassBarcodeRatio { get; init; } = 3;
    public bool PassBarcodeStartStop { get; init; }
    public float PassBarcodeEdgeStroke { get; init; } = -0.25f;
    public string CardTag { get; init; } = TemplateId.Value == "card" ? "UNK" : "RHODES ISLAND";
    public string CardSubClass { get; init; } = TemplateId.Value == "card" ? "DOLLKEEPER" : "CHAIN MEDIC";
    public string CardSignature { get; init; } = "";
    public string? CardSignatureColor { get; init; }
    public string ChineseName { get; init; } = TemplateId.Value switch
    {
        "endfield" => "祀", "skinpass" => "凯尔希", "hangtag" => "结城理", _ => ""
    };
    public float ChineseNameScale { get; init; } = 1;
    public string EndfieldBackgroundBlend { get; init; } = "linear-burn";
    public string EndfieldLogoBlend { get; init; } = "overlay";
    public string? BadgeThemeColor { get; init; }
    public string BadgeInkColor { get; init; } = "#000000";
    public string BadgeNewOpColor { get; init; } = "#ffffff";
    public string BadgeLogoColor { get; init; } = "#000000";
    public int NameplateBackground { get; init; } = 1;
    public string NameplatePrimaryColor { get; init; } = "#5b9028";
    public string NameplateSecondaryColor { get; init; } = "#a1e01a";
    public string NameplateBackBlockColor { get; init; } = "#5b9028";
    public NameplateLine? NameplateLine1 { get; init; }
    public NameplateLine NameplateLine2 { get; init; } = new("");
    public string FloppyShutterColor { get; init; } = "#a1e01a";
    public ImagePlacement FloppyFrontSignature { get; init; } = new();
    public ImagePlacement FloppyBackSignature { get; init; } = new();
    public string OutfitBrand { get; init; } = TemplateId.Value == "skinpass" ? "brand-11" : "brand-14";
    public ImagePlacement SkinpassFrontBrand { get; init; } = new();
    public float SkinpassBackPortraitOpacity { get; init; } = 0.3f;
    public string HangtagSkinName { get; init; } = "见证荣光";
    public string HangtagBrand { get; init; } = "CROSSOVER";
    public string HangtagTheme { get; init; } = "女神异闻录3\nRELOAD";
    public string HangtagKeywords { get; init; } = "FRIENDSHIP";
    public bool HangtagBrandTop { get; init; }
    public ImagePlacement HangtagBrandTransform { get; init; } = new();
    public string HangtagBackInkColor { get; init; } = "#000000";
    public string HangtagBackGradientBottom { get; init; } = "#ffffff";
    public bool NameplateHasHole { get; init; } = true;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public PromoLayout PromoLayout { get; init; }
    public string PromoBgColor { get; init; } = "#282828";
    public float Pass2BgOpacity { get; init; } = 0.7f;
    public string CardFactionLogo { get; init; } = "rhodes-default";
    public bool Pass1BarcodeSyncTheme { get; init; }
    public string? Pass1BarcodeColor { get; init; } = "#5b9028";
    public float PortraitScale { get; init; } = 1;
    public float PortraitScaleX { get; init; } = 1;
    public float PortraitScaleY { get; init; } = 1;
    public float PortraitX { get; init; }
    public float PortraitY { get; init; }
    public float PortraitRotationDeg { get; init; }
    public bool PortraitFlipH { get; init; }
    public bool PortraitFlipV { get; init; }
    public PortraitMask? PortraitMask { get; init; }
    public PortraitCrop? PortraitCrop { get; init; }
    public bool PortraitAlphaLevelsEnabled { get; init; } = TemplateId.Value is "ram" or "pass1" or "floppy" or "nameplate";
    public int PortraitAlphaBlack { get; init; } = 175;
    public int PortraitAlphaWhite { get; init; } = 241;
    public float PortraitAlphaGamma { get; init; } = 1;
    public float LogoScale { get; init; } = 1;
    public float LogoX { get; init; }
    public float LogoY { get; init; }
    public float BackTextScale { get; init; } = 1;
    public float BackTextX { get; init; }
    public float BackTextY { get; init; }
    public string? As25BottomColorLeft { get; init; } = "#dce16a";
    public string? As25BottomColorRight { get; init; } = "#5b9028";
    public string CharacterName { get; init; } = "Mon3tr";
    public string TopLabel1 { get; init; } = "SECRET";
    public string TopLabel2 { get; init; } = "OPERATION";
    public string SideLabelBold { get; init; } = "RHODES";
    public string SideLabelLight { get; init; } = "ISLAND INC.";
    public string CopyrightText { get; init; } = "© HYPERGRYPH";
    public string BarTopTextColor { get; init; } = "#000000";
    public string BarBottomTextColor { get; init; } = "#000000";
    public string LogoColor { get; init; } = "#000000";
    public string BarcodeColor { get; init; } = "#000000";
    public string WatermarkText { get; init; } = "RHODES ISLAND";
    public float WatermarkX { get; init; }
    public float WatermarkY { get; init; }
    public float WatermarkScale { get; init; } = 1;
    public float WatermarkOpacity { get; init; } = 0.6f;
    public float WatermarkLetterSpacing { get; init; } = 6;
    public float WatermarkStripeSpacing { get; init; } = 10;
    public float WatermarkStripeWidth { get; init; } = 3.5f;
    public bool WatermarkMirrored { get; init; } = true;
    public bool WatermarkHatched { get; init; } = true;
    public bool WatermarkOutline { get; init; }
    public string WatermarkColor { get; init; } = "#ffffff";
    public LogoMode LogoMode { get; init; }
    public string LogoText { get; init; } = "明日方舟";
    public bool LogoTintImage { get; init; } = true;
    public float LogoRotation { get; init; }
    private readonly ImmutableMediaBytes _customLogoAsset = ImmutableMediaBytes.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableMediaBytes CustomLogoAsset
    {
        get => _customLogoAsset;
        init => _customLogoAsset = value ?? ImmutableMediaBytes.Empty;
    }
    public ReadOnlyMemory<byte> CustomLogoBytes
    {
        get => _customLogoAsset.ToMemoryCopy();
        init => _customLogoAsset = ImmutableMediaBytes.FromCopy(value.Span);
    }
    public float BackImageScale { get; init; } = 1;
    public float BackImageX { get; init; }
    public float BackImageY { get; init; }
    public float BackImageOpacity { get; init; } = 0.3f;
    public bool BackSilhouetteSync { get; init; } = true;
    public float BackSilhouetteScale { get; init; } = 1;
    public float BackSilhouetteX { get; init; }
    public float BackSilhouetteY { get; init; }
    public float BackSilhouetteOpacity { get; init; } = 1;
    private readonly ImmutableMediaBytes _portraitAsset = ImmutableMediaBytes.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableMediaBytes PortraitAsset
    {
        get => _portraitAsset;
        init => _portraitAsset = value ?? ImmutableMediaBytes.Empty;
    }
    public ReadOnlyMemory<byte> PortraitBytes
    {
        get => _portraitAsset.ToMemoryCopy();
        init => _portraitAsset = ImmutableMediaBytes.FromCopy(value.Span);
    }
    /// <summary>Optional direct disk path for streaming large portraits (e.g. 20000×20000 PNG) without buffering the whole file.</summary>
    public string? PortraitFilePath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedPortraitToken { get; init; }
    /// <summary>Monotonic revision ID used as an O(1) decode cache key instead of re-hashing giant byte buffers.</summary>
    public long PortraitRevision { get; init; }
    public bool PortraitCanvasAligned { get; init; }
    /// <summary>Maximum long-edge decode size (0 = export cap 8192; interactive preview typically 2560).</summary>
    public int PortraitMaxDecodeEdge { get; init; }
    /// <summary>True when either in-memory bytes or a disk path is attached for the main portrait.</summary>
    public bool HasPortrait => !_portraitAsset.IsEmpty || !string.IsNullOrWhiteSpace(PortraitFilePath);
    private readonly ImmutableMediaBytes _backImageAsset = ImmutableMediaBytes.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableMediaBytes BackImageAsset
    {
        get => _backImageAsset;
        init => _backImageAsset = value ?? ImmutableMediaBytes.Empty;
    }
    public ReadOnlyMemory<byte> BackImageBytes
    {
        get => _backImageAsset.ToMemoryCopy();
        init => _backImageAsset = ImmutableMediaBytes.FromCopy(value.Span);
    }
    private readonly ImmutableMediaBytes _backgroundAsset = ImmutableMediaBytes.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableMediaBytes BackgroundAsset
    {
        get => _backgroundAsset;
        init => _backgroundAsset = value ?? ImmutableMediaBytes.Empty;
    }
    public ReadOnlyMemory<byte> BackgroundBytes
    {
        get => _backgroundAsset.ToMemoryCopy();
        init => _backgroundAsset = ImmutableMediaBytes.FromCopy(value.Span);
    }
}

// Row-major straight-alpha RGBA, with no row padding.
public sealed record RgbaBuffer(int Width, int Height, byte[] Pixels);

public sealed record RenderedLayer(LayerRole Role, string Name, RgbaBuffer Buffer, int OffsetX = 0, int OffsetY = 0)
{
    public int Width => Buffer.Width;
    public int Height => Buffer.Height;
}

public enum RenderDiagnostic { NotImplemented }

public sealed record RenderResult(TemplateDefinition Template, IReadOnlyList<RenderedLayer> Layers,
    RgbaBuffer Preview, RenderDiagnostic? Diagnostic = null)
{
    public RgbaBuffer? BackPreview { get; init; }
    public IReadOnlyList<StageLogoGeometry> StageLogos { get; init; } = [];
    public string? PortraitSourceStamp { get; init; }
}
