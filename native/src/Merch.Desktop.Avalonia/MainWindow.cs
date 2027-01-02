using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using Merch.Rendering.Templates.Akmt;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow : Window
{
    private enum PreviewTab { Cards, Promo, Acrylic3D, Layers, Cutout }

    private sealed record ChoiceOption(string Value, string Label) { public override string ToString() => Label; }
    private sealed record UiPrefs(
        bool English = false,
        string? LastTemplateId = null,
        string PromoBgColor = "#282828",
        bool NameplateHasHole = true,
        float Pass2BgOpacity = 0.7f,
        bool LightTheme = false,
        Dictionary<string, ImagePlacement>? LogoPlacements = null, CanvasSnapSettings? Snapping = null,
        string[]? RecentProjects = null, WorkspacePreferences? Workspace = null, CanvasPreferences? Canvas = null,
        string[]? RecentColors = null, string[]? FavoriteColors = null, string[]? FavoriteTemplates = null,
        string[]? RecentTemplates = null, RecentAsset[]? RecentAssets = null, OutputOptions? Output = null,
        PromoLayout PromoLayout = PromoLayout.Template, CameraBookmark? Camera = null, bool IndustrialTheme = false);

    private readonly Dictionary<string, ImagePlacement> _logoPlacements;

    private static readonly (string Code, string Zh, string En)[] OperatorClasses =
    [
        ("VANGUARD", "先锋", "Vanguard"),
        ("GUARD", "近卫", "Guard"),
        ("DEFENDER", "重装", "Defender"),
        ("SNIPER", "狙击", "Sniper"),
        ("CASTER", "术师", "Caster"),
        ("MEDIC", "医疗", "Medic"),
        ("SUPPORTER", "辅助", "Supporter"),
        ("SPECIALIST", "特种", "Specialist")
    ];

    private static readonly string[] EndfieldBlendModes =
    [
        "normal", "darken", "multiply", "color-burn", "linear-burn", "darker-color",
        "lighten", "screen", "color-dodge", "linear-dodge", "lighter-color",
        "overlay", "soft-light", "hard-light", "vivid-light", "linear-light", "pin-light", "hard-mix",
        "difference", "exclusion", "subtract", "divide",
        "hue", "saturation", "color", "luminosity"
    ];

    private readonly string _assets;
    private readonly PortablePaths _paths;
    private readonly TemplateCatalog _catalog;
    private readonly AkmtStore _akmtStore = new();
    private readonly CustomLibraryStore _library = new();
    private readonly SwatchStore _swatches = new();
    private readonly GradientSwatchStore _gradientSwatches = new();
    private readonly WrapPanel _gradientSwatchesPanel = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly List<Button> _gradientSwatchButtons = [];
    private readonly RenderService _renderer = new();
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _sandwichDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _backSandwichDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _prefsDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly CutoutSessionGuard _cutoutGuard = new();
    private readonly ExportStateGuard _exportGuard = new();
    private readonly SlotImportCoordinator _importCoordinator = new();
    private readonly PromoSettingsState _promoSettings;
    private bool _confirmedClose;
    private bool _lastPreviewErrorIsPortraitSource;

    // Preview failure / stale banner (Items 03 & 22)
    private readonly Border _previewErrorBanner = new()
    {
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(16, 12, 16, 0),
        CornerRadius = UiMetrics.Card,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(12, 8)
    };
    private readonly TextBlock _previewErrorText = new() { FontSize = UiTypography.Compact, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previewRetryBtn = new() { Focusable = false };
    private readonly Button _previewRelocateBtn = new() { Focusable = false, IsVisible = false };
    private readonly Button _previewRemovePortraitBtn = new() { Focusable = false, IsVisible = false };

    private UiTheme _theme;
    private PreviewTab _activeTab = PreviewTab.Cards;
    private bool _english;
    private bool _suppressSchedule;
    private bool _spacePressed;
    private bool _timerArmed;
    private Func<bool, string>? _statusFormatter;
    private string _promoBgColor = "#282828";
    private float _pass2BgOpacity = 0.7f;
    private bool _nameplateHasHole = true;

    private readonly List<TemplateDefinition> _templateItems = [];
    private TemplateDefinition? _selectedTemplate;

    // Inline preview views (zero popup windows!)
    private readonly Grid _cardsHost = new();
    private readonly PromoView _promoView;
    private readonly Acrylic3DView _acrylic3DView;
    private readonly LayersView _layersView;
    private readonly Grid _cutoutHost = new() { IsVisible = false };
    private CutoutStudioView? _activeCutoutView;

    // Structural chrome
    private Border _topbar = null!;
    private Border _templateBar = null!;
    private Border _templateSwitchBox = null!;
    private Border _brandBadge = null!;
    private Border _sidebarPanel = null!;
    private readonly Button _toggleSidebar = new() { Focusable = false };
    private Border _tabsBar = null!;
    private Border _previewArea = null!;
    private Border _stageOuter = null!;
    private Border _portraitDropHost = null!;
    private Border _frontCardBorder = null!;
    private Border _backCardBorder = null!;
    private Border _statusBar = null!;
    private Border _statusDot = null!;
    private Button _zoomPill = null!;
    private readonly List<Border> _sectionCards = [];
    private readonly List<Border> _dividers = [];
    private readonly List<TextBox> _sliderBoxes = [];
    private readonly List<(Button SwatchBtn, TextBox Box, TextBlock Hash)> _colorControls = [];
    private readonly List<(TextBlock Label, Func<bool, string> Text)> _labels = [];
    private readonly List<(TextBlock Title, Func<bool, string> Text)> _sectionTitles = [];
    private readonly List<(Button Btn, TemplateDefinition Def)> _templatePills = [];
    private readonly List<(Border PillWrap, Button WhiteBtn, Button BlackBtn, Func<string> GetHex)> _binaryPills = [];

    // Header
    private readonly TextBlock _brandTitle = new() { FontSize = UiTypography.Title, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _brandBadgeText = new() { FontSize = UiTypography.Small, FontWeight = FontWeight.SemiBold };
    private readonly StackPanel _templatePillsPanel = new() { Orientation = Orientation.Horizontal };
    private readonly Button _langBtn = new();
    private readonly Button _themeBtn = new();
    private readonly Button _exportCfgBtn = new();
    private readonly Button _importCfgBtn = new();
    private readonly Button _libraryBtn = new();
    private readonly Button _png = new() { IsEnabled = false };
    private readonly Button _psd = new() { IsEnabled = false };
    private readonly Button _exportBoth = new() { IsEnabled = false };
    private readonly Button _importAkmtPillBtn = new() { Focusable = false };

    // Preview Tabs Bar (non-focusable so Spacebar always pans the canvas like PS!)
    private readonly Button _tabCardsBtn = new() { Focusable = false };
    private readonly Button _tabPromoBtn = new() { Focusable = false };
    private readonly Button _tab3dBtn = new() { Focusable = false };
    private readonly Button _tabLayersBtn = new() { Focusable = false };
    private readonly Button _tabCutoutBtn = new() { Focusable = false };
    private readonly TextBlock _stageHint = new() { FontSize = UiTypography.Small, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _zoomReadout = new() { FontSize = UiTypography.Small, FontWeight = FontWeight.SemiBold, Text = "100%" };
    private readonly Button _resetViewBtn = new() { Focusable = false };
    private readonly TextBlock _frontCardLabel = new() { FontSize = UiTypography.Body };
    private readonly TextBlock _frontCardTag = new() { FontSize = UiTypography.Small, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _backCardLabel = new() { FontSize = UiTypography.Body };

    // Media dropzone buttons
    private readonly Button _importPortraitBtn = new();
    private readonly Button _importBgBtn = new();
    private readonly Button _clearBgBtn = new() { IsVisible = false };
    private readonly Button _importBackImgBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent,
        BorderThickness = new Thickness(0), Padding = new Thickness(8, 12), FontSize = UiTypography.Compact };
    private readonly Button _importCustomLogoBtn = new();
    private readonly Button _clearPortraitBtn = new();
    private readonly Button _removeAkmtBtn = new() { IsVisible = false };
    private readonly Button _resetPortraitBtn = new();
    private readonly Button _cutoutSideBtn = new();

    // v1.6-aligned Identity & Text controls
    private readonly TextBox _name = new() { Text = "AMIYA", MaxLength = 100 };
    private readonly TextBox _chineseName = new() { MaxLength = 100 };
    private readonly TextBox _alter = new() { MaxLength = 100 };
    private readonly TextBox _number = new() { Text = "R001", MaxLength = 60 };
    private readonly ComboBox _classSelect = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _faction = new() { Text = "RHODES ISLAND", MaxLength = 100 };
    private readonly TextBox _code = new() { MaxLength = 100 };
    private readonly TextBox _signature = new() { MaxLength = 100 };
    private readonly TextBox _signatureColor = new() { MaxLength = 7, PlaceholderText = "留空随主题" };
    private readonly TextBox _color = new() { Text = "#dce16a", MaxLength = 7 };
    private readonly TextBox _colorBottom = new() { Text = "#5b9028", MaxLength = 7 };
    private readonly CheckBox _solidColor = new() { FontSize = UiTypography.Compact };
    private readonly Slider _textScale = new() { Minimum = 0.4, Maximum = 2.0, Value = 1.0 };
    private readonly Slider _zhScale = new() { Minimum = 0.4, Maximum = 2.0, Value = 1.0 };

    // Barcode & pass controls
    private readonly CheckBox _barcodeSync = new() { IsChecked = true, FontSize = UiTypography.Compact };
    private readonly TextBox _barcodeCustom = new() { MaxLength = 60 };
    private readonly Slider _barcodeRatio = new() { Minimum = 1.5, Maximum = 4.5, Value = 3.0 };
    private readonly CheckBox _barcodeStartStop = new();
    private readonly TextBox _stripTop = new() { MaxLength = 7 };
    private readonly TextBox _stripMid = new() { MaxLength = 7 };
    private readonly TextBox _stripBot = new() { MaxLength = 7 };
    private readonly TextBox _eliteTopStrip = new() { Text = "#82bf25", MaxLength = 7 };
    private readonly TextBox _gradBot = new() { MaxLength = 7 };
    private readonly Slider _gradOpacity = new() { Minimum = 0, Maximum = 1, Value = 0.7 };
    private readonly CheckBox _pass1BarcodeSyncTheme = new();
    private readonly TextBox _pass1BarcodeColor = new() { Text = "#5b9028", MaxLength = 7 };
    private readonly TextBox _as25Left = new() { Text = "#dce16a", MaxLength = 7 };
    private readonly TextBox _as25Right = new() { Text = "#5b9028", MaxLength = 7 };
    private readonly Slider _backTextScale = new() { Minimum = 0.4, Maximum = 2.0, Value = 1.0 };
    private readonly TextBox _backTextX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _backTextY = new() { Text = "0", MaxLength = 10 };
    private readonly CheckBox _backSilSync = new() { IsChecked = true, FontSize = UiTypography.Compact };
    private readonly Slider _backSilScale = new() { Minimum = 0.2, Maximum = 3.0, Value = 1.0 };
    private readonly TextBox _backSilX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _backSilY = new() { Text = "0", MaxLength = 10 };

    // RAM controls
    private readonly TextBox _ramCharName = new() { Text = "Mon3tr", MaxLength = 80 };
    private readonly TextBox _ramTop1 = new() { Text = "SECRET", MaxLength = 40 };
    private readonly TextBox _ramTop2 = new() { Text = "OPERATION", MaxLength = 40 };
    private readonly TextBox _ramSideBold = new() { Text = "RHODES", MaxLength = 40 };
    private readonly TextBox _ramSideLight = new() { Text = "ISLAND INC.", MaxLength = 60 };
    private readonly TextBox _ramCopyright = new() { Text = "© HYPERGRYPH", MaxLength = 60 };
    private string _ramBarTopInk = "#000000";
    private string _ramBarBotInk = "#000000";
    private string _ramLogoColor = "#000000";
    private string _ramBarcodeColor = "#000000";
    private readonly ComboBox _logoMode = new() { SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _logoText = new() { Text = "明日方舟", MaxLength = 40 };
    private readonly CheckBox _logoTint = new() { IsChecked = true };
    private readonly Slider _logoScale = new() { Minimum = 0.2, Maximum = 3.0, Value = 1.0 };
    private readonly TextBox _logoX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _logoY = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _logoRot = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _wmText = new() { Text = "RHODES ISLAND", MaxLength = 60 };
    private readonly TextBox _wmColor = new() { Text = "#ffffff", MaxLength = 7 };
    private readonly Slider _wmScale = new() { Minimum = 0.3, Maximum = 2.5, Value = 1.0 };
    private readonly Slider _wmOpacity = new() { Minimum = 0, Maximum = 1, Value = 0.6 };
    private readonly CheckBox _wmHatched = new() { IsChecked = true };
    private readonly CheckBox _wmOutline = new();
    private readonly CheckBox _wmMirrored = new() { IsChecked = true };

    // Skinpass & Hangtag controls
    private readonly ComboBox _brandSelect = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _hangtagSkinName = new() { Text = "见证荣光", MaxLength = 60 };
    private readonly TextBox _hangtagBrand = new() { Text = "CROSSOVER", MaxLength = 60 };
    private readonly TextBox _hangtagTheme = new() { Text = "女神异闻录3\nRELOAD", AcceptsReturn = true, Height = 54 };
    private readonly TextBox _hangtagKeywords = new() { Text = "FRIENDSHIP", MaxLength = 60 };
    private readonly CheckBox _hangtagBrandTop = new();
    private readonly TextBox _hangtagBackInk = new() { Text = "#000000", MaxLength = 7 };
    private readonly TextBox _hangtagBackGrad = new() { Text = "#ffffff", MaxLength = 7 };
    private readonly Slider _brandScale = new() { Minimum = 0.2, Maximum = 2.5, Value = 1.0 };
    private readonly TextBox _brandX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _brandY = new() { Text = "0", MaxLength = 10 };
    private readonly Slider _skinpassBackOp = new() { Minimum = 0, Maximum = 1, Value = 0.3 };

    // Card / Endfield / Badge / Nameplate / Floppy controls
    private readonly ComboBox _factionSelect = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _cardTag = new() { MaxLength = 40 };
    private readonly TextBox _cardSubClass = new() { MaxLength = 40 };
    private readonly ComboBox _endfieldBgBlend = new() { ItemsSource = EndfieldBlendModes, SelectedItem = "linear-burn", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _endfieldLogoBlend = new() { ItemsSource = EndfieldBlendModes, SelectedItem = "overlay", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _badgeTheme = new() { Text = "#6e9d41", MaxLength = 7 };
    private readonly TextBox _badgeInk = new() { Text = "#000000", MaxLength = 7 };
    private readonly TextBox _badgeNewOp = new() { Text = "#ffffff", MaxLength = 7 };
    private readonly TextBox _badgeLogo = new() { Text = "#000000", MaxLength = 7 };
    private readonly ComboBox _nameplateBg = new() { ItemsSource = new[] { 1, 2, 3 }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _npPrimary = new() { Text = "#5b9028", MaxLength = 7 };
    private readonly TextBox _npSecondary = new() { Text = "#a1e01a", MaxLength = 7 };
    private readonly TextBox _npBackBlock = new() { Text = "#5b9028", MaxLength = 7 };
    private readonly TextBox _npLine1 = new() { MaxLength = 40 };
    private readonly TextBox _npLine2 = new() { MaxLength = 40 };
    private readonly TextBox _npLine1Color = new() { MaxLength = 7, PlaceholderText = "留空随主色" };
    private readonly TextBox _npLine2Color = new() { MaxLength = 7, PlaceholderText = "留空随主色" };
    private readonly CheckBox _npHoleBox = new() { IsChecked = true };
    private readonly TextBox _floppyShutter = new() { Text = "#a1e01a", MaxLength = 7 };
    private readonly Slider _floppyFrontSigScale = new() { Minimum = 0.3, Maximum = 2.5, Value = 1.0 };
    private readonly Slider _floppyBackSigScale = new() { Minimum = 0.3, Maximum = 2.5, Value = 1.0 };
    private readonly TextBox _floppyFrontSigX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _floppyFrontSigY = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _floppyBackSigX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _floppyBackSigY = new() { Text = "0", MaxLength = 10 };

    // Portrait & back image controls
    private readonly Slider _portraitScale = new() { Minimum = CutoutTransform.MinScale, Maximum = CutoutTransform.MaxScale, Value = 1.0 };
    private readonly TextBox _portraitX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _portraitY = new() { Text = "0", MaxLength = 10 };
    private readonly Slider _portraitRotSlider = new() { Minimum = -180, Maximum = 180, Value = 0 };
    private readonly Button _flipHBtn = new();
    private readonly Button _flipVBtn = new();
    private float _portraitScaleX = 1f;
    private float _portraitScaleY = 1f;
    private bool _portraitFlipH;
    private bool _portraitFlipV;
    private long? _canvasAlignedPortraitRevision;
    private int _portraitNatW;
    private int _portraitNatH;
    private string? _portraitFilePath;
    private long _portraitAssetRev;
    private WriteableBitmap? _portraitProxyBmp;
    private readonly LivePortraitStageControl _frontStage = new();
    private readonly LivePortraitStageControl _backStage = new();
    private WriteableBitmap? _dragUnderlayBmp, _dragOverlayBmp, _dragMaskBmp;
    private PreviewPortraitPlacement? _dragPlacement;
    private (float Scale, float X, float Y)? _dragBackgroundPlacement;
    private Bitmap? _dragLinkedBackgroundBmp;
    private Bitmap? _dragLinkedBackgroundMaskBmp;
    private (long Revision, bool Levels, int Black, int White, float Gamma)? _dragProxyKey;
    private IBrush? _dragMaskBrush;
    private bool _dragLayersCurrent;
    private int _sandwichRevision;
    private bool _sandwichBusy;
    // Back portrait 60 FPS GPU drag sandwich state (Item 05)
    private WriteableBitmap? _backProxyBmp, _backUnderlayBmp, _backOverlayBmp, _backMaskBmp;
    private IBrush? _backMaskBrush;
    private long _backProxyAssetId;
    private string? _backDragTemplateId;
    private bool _backDragLayersCurrent;
    private int _backSandwichRevision;
    private bool _backSandwichBusy;
    private double _backSandwichOpacity = 1.0;
    private (Rect Front, Rect Back, bool HasBack, bool ShowBox, bool ShowRulers, double Px, double Py, double Pw, double Ph, double Rot, double Zoom, bool OnBack, bool Rotation) _lastOverlayState;
    private bool IsPortraitGesture => IsTransformGesture && _stageSelection == StageSelection.FrontPortrait;
    private bool IsBackPortraitGesture => IsTransformGesture && _stageSelection == StageSelection.BackPortrait;
    private bool IsTransformGesture => _activeHandle is not (TransformHandle.None or TransformHandle.GuideH or TransformHandle.GuideV);
    private StackPanel _frontLabelRow = null!;
    private bool HasActivePortrait => !_portraitMedia.IsEmpty || !string.IsNullOrWhiteSpace(_portraitFilePath);
    private readonly CheckBox _alphaLevels = new() { IsChecked = false };
    private readonly Slider _alphaBlack = new() { IsSnapToTickEnabled = true, TickFrequency = 1, Minimum = 0, Maximum = 254, Value = 175 };
    private readonly Slider _alphaWhite = new() { IsSnapToTickEnabled = true, TickFrequency = 1, Minimum = 1, Maximum = 255, Value = 241 };
    private readonly Slider _alphaGamma = new() { Minimum = 0.1, Maximum = 3.0, Value = 1.0 };
    private readonly Button _alphaResetBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private StackPanel _alphaParamsBox = null!;
    private string? _bgFileName;
    private string? _backImgFileName;
    private sealed record TemplateSlotNames(string? BgName, string? BackName);
    private readonly Dictionary<string, TemplateSlotNames> _slotNamesByTemplate = new(StringComparer.OrdinalIgnoreCase);
    private Border _skinpassFrontDropHost = null!;
    private Border _skinpassBgDropHost = null!;
    private Border _skinpassBackDropHost = null!;
    private readonly Button _skinpassFrontDropBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 12), FontSize = UiTypography.Compact };
    private readonly Button _skinpassBgDropBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 12), FontSize = UiTypography.Compact };
    private readonly Button _skinpassClearBgBtn = new() { IsVisible = false };
    private readonly Button _skinpassClearFrontBtn = new() { IsVisible = false };
    private readonly Button _skinpassImportBackBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 12), FontSize = UiTypography.Compact };
    private readonly Button _clearBackImgBtn = new() { IsVisible = false };
    private readonly Button _skinpassClearBackBtn = new() { IsVisible = false };
    private readonly Button _skinpassImportLogoBtn = new();
    private readonly Button _skinpassResetBtn = new();
    private readonly Button _skinpassCutoutBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _skinpassHelpText = new() { FontSize = UiTypography.Small, TextWrapping = TextWrapping.Wrap, LineHeight = 16 };
    private readonly TextBlock _skinpassFrontTitle = new() { FontSize = UiTypography.Compact, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _skinpassBgTitle = new() { FontSize = UiTypography.Compact, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _skinpassBackTitle = new() { FontSize = UiTypography.Compact, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _backImgScale = new() { Minimum = 0.2, Maximum = 3.0, Value = 1.0 };
    private readonly TextBox _backImgX = new() { Text = "0", MaxLength = 10 };
    private readonly TextBox _backImgY = new() { Text = "0", MaxLength = 10 };
    private readonly Slider _backImgOpacity = new() { Minimum = 0, Maximum = 1, Value = 0.3 };

    // Conditional template panels
    private readonly Control _ramBinaryColorsBox;
    private readonly Control _chineseNameField;
    private readonly Control _englishNameField;
    private readonly Control _zhScaleField;
    private readonly Control _textScaleField;
    private readonly Control _signatureField;
    private readonly Control _signatureColorField;
    private readonly Control _signatureRow;
    private readonly TextBlock _signatureLabel = new() { FontSize = UiTypography.Small };
    private readonly Control _logoTransformSection;
    private readonly Control _ramSection;
    private readonly Control _passColorsSection;
    private readonly Control _pass2BackTextSection;
    private readonly Control _barcodeField;
    private readonly Control _barcodePass39Controls;
    private readonly TextBlock _barcodeLabel = new() { FontSize = UiTypography.Small, VerticalAlignment = VerticalAlignment.Center };
    private readonly Control _eliteStripField;
    private readonly Control _as25ColorsField;
    private readonly Control _pass1BarcodeField;
    private readonly Control _brandSection;
    private readonly Control _hangtagTextFields;
    private readonly Control _hangtagBackColors;
    private readonly Control _skinpassFields;
    private readonly Control _factionSection;
    private readonly Control _factionTextField;
    private readonly Control _cardFields;
    private readonly Control _endfieldSection;
    private readonly Control _badgeSection;
    private readonly Control _nameplateColorSection;
    private readonly Control _nameplateTextFields;
    private readonly Control _floppyShutterField;
    private readonly Control _floppySigTransforms;
    private readonly Control _backImgOpacityField;
    private readonly Control _backImgTransformSection;
    private readonly Control _backSilSection;
    private readonly Control _skinpassUploadBox;
    private Control _genericMediaControls = null!;
    private Control _genericActionButtons = null!;
    private readonly Expander _advancedExpander;
    private Border _advancedCard = null!;

    // Status & Preview surface
    private readonly TextBlock _status = new() { FontSize = UiTypography.Small, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dirText = new() { FontSize = UiTypography.Small, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _faces = new() { Orientation = Orientation.Horizontal, Spacing = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly WheelMotion _stageWheel = new();
    private readonly TranslateTransform _stagePanTransform = new();
    private readonly ScaleTransform _stageZoomTransform = new(1, 1);
    private readonly CanvasOverlay _overlay = new();
    private readonly Grid _frontFrame = new() { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _backFrame = new() { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };

    // Mode pill bar & zoom stepper (v1.6 parity; non-focusable so Spacebar always pans the canvas!)
    private readonly Button _modeCanvasBtn = new() { Focusable = false };
    private readonly Button _modeFrontBtn = new() { Focusable = false };
    private readonly Button _modeSnapBtn = new() { Focusable = false };
    private readonly CanvasSnapSettings _snapping = new();
    private ImmutableList<CanvasGuide> _guideSnapshot = [];
    private Vector _dragHalfExtent;
    private readonly Button _modeRulerBtn = new() { Focusable = false };
    private readonly Button _modeClearGuidesBtn = new() { IsVisible = false, Focusable = false };
    private readonly Button _zoomOutBtn = new() { Content = "−", Focusable = false };
    private readonly Button _zoomInBtn = new() { Content = "+", Focusable = false };
    private readonly Border _modePillsBox = new() { CornerRadius = UiMetrics.Toolbar, BorderThickness = new Thickness(1), Padding = new Thickness(2) };
    private readonly Button _modeBackBtn = new() { Focusable = false, IsVisible = false };
    private readonly Button _modeLogoBtn = new() { Focusable = false, IsVisible = false };
    private StageSelection _stageSelection;
    private bool _logoOnBack;
    private bool _guideOnBack;
    private IReadOnlyList<StageLogoGeometry> _stageLogos = [];
    private StageTransformBounds? _stageBounds;
    private long _backDimensionsAssetId;
    private int _backWidth, _backHeight;
    private Point _dragStartDocCenter;
    private Point _dragPivotDoc;
    private Point _dragHandleDoc;
    private double _dragStartLocalAbsX, _dragStartLocalAbsY;
    private double _dragOffsetScaleX, _dragOffsetScaleY;
    private bool _pendingSelectDrag;
    private Border _genericBackDropHost = null!;
    private StackPanel _genericBackUpload = null!;
    private readonly TextBlock _genericBackTitle = new() { VerticalAlignment = VerticalAlignment.Center };

    // Unified fixed-space viewport gesture state
    private bool _panningStage;
    private Point _panStartUi;
    private double _panStartX, _panStartY;
    private TransformHandle _activeHandle = TransformHandle.None;
    private GuideLine? _activeGuide;
    private Point _dragStartUi;
    private double _dragStartX, _dragStartY, _dragStartW, _dragStartH, _dragStartRot;
    private double _dragStartScale = 1, _dragStartScaleX = 1, _dragStartScaleY = 1;
    private double _dragCenterViewX, _dragCenterViewY;
    private double _dragStartAngleRad;
    private double _dragStartDist;
    private bool _dragMoved;
    private int _dragStartRevision;
    private IPointer? _stagePointer;
    private DateTime _lastGuideClickUtc;
    private GuideLine? _lastGuideClickTarget;
    private string? _activeTemplateId;
    // The front belongs to the session. Its revision still gates per-template masks and crops.
    private static DocumentSnapshot WithoutFront(DocumentSnapshot doc) => doc with
    {
        PortraitAsset = ImmutableMediaBytes.Empty, PortraitFilePath = null, ExpectedPortraitToken = null
    };

    private readonly Dictionary<string, DocumentSnapshot> _savedByTemplate = new(StringComparer.OrdinalIgnoreCase);

    // State buffers (immutable zero-copy media assets - Item 07)
    private ImmutableMediaBytes _portraitMedia = ImmutableMediaBytes.Empty;
    private ImmutableMediaBytes _bgMedia = ImmutableMediaBytes.Empty;
    private ImmutableMediaBytes _backImgMedia = ImmutableMediaBytes.Empty;
    private ImmutableMediaBytes _customLogoMedia = ImmutableMediaBytes.Empty;
    private PortraitMask? _portraitMask;
    private PortraitCrop? _portraitCrop;
    private WriteableBitmap? _bitmap;
    private WriteableBitmap? _backBitmap;
    private RenderResult? _result;
    private DocumentSnapshot? _templateDefaults;
    private int _revision;
    private int _renderedRevision = -1;
    private int _fullQualityRevision = -1;
    private bool _busy;
    private bool _exporting;
    private volatile bool _closed;

    private string PrefsPath => Path.Combine(_paths.UserData, "ui-prefs.json");

    public MainWindow(string assets, PortablePaths paths)
    {
        _assets = assets;
        _paths = paths;
        _catalog = TemplateCatalog.Load(assets);
        _akmtStore.LoadAll(paths);
        _library.Load(paths.UserData);
        _swatches.Load(paths.UserData);
        _gradientSwatches.Load(paths.UserData);

        var prefs = LoadPrefs();
        _browse = new(prefs.FavoriteTemplates, prefs.RecentTemplates, prefs.RecentAssets);
        _outputOptions = (prefs.Output ?? new()).Normalize();
        _layout = prefs.Workspace ?? new();
        _canvasPrefs = prefs.Canvas ?? new();
        _recentColors.AddRange((prefs.RecentColors ?? []).Select(SwatchStore.Normalize).OfType<string>().Distinct().Take(12));
        _favoriteColors.AddRange((prefs.FavoriteColors ?? []).Select(SwatchStore.Normalize).OfType<string>().Distinct().Take(24));
        _recentProjects = (prefs.RecentProjects ?? []).Where(path => !string.IsNullOrWhiteSpace(path) &&
            Path.IsPathFullyQualified(path) && path.EndsWith(".tfproj", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        _snapping = prefs.Snapping ?? new();
        _logoPlacements = prefs.LogoPlacements ?? new();
        _english = prefs.English;
        _theme = WindowTheme(prefs.LightTheme, prefs.IndustrialTheme);
        _promoBgColor = SwatchStore.Normalize(prefs.PromoBgColor) ?? "#282828";
        _nameplateHasHole = prefs.NameplateHasHole;
        _pass2BgOpacity = Math.Clamp(prefs.Pass2BgOpacity, 0.1f, 1f);
        _promoSettings = new PromoSettingsState(_promoBgColor, _pass2BgOpacity, _nameplateHasHole);

        _promoSettings.SetLayout(prefs.PromoLayout);

        // Initialize inline preview views
        _promoView = new PromoView(_renderer, _assets, _swatches, _promoSettings, _theme, _english);
        _acrylic3DView = new Acrylic3DView(_theme, _english);
        _layersView = new LayersView(_theme, _english);
        _acrylic3DView.Bookmark = prefs.Camera is { } camera && camera.IsValid() ? camera : null;
        _acrylic3DView.BookmarkChanged += SavePrefs;
        _acrylic3DView.ProofRequested += ToggleProductPreview;
        _promoView.ProofRequested += ToggleProductPreview;
        bool CanCommitSubTabExport(string tplId, int mainRev) => !_closed && _exportGuard.IsMainStateCurrentForSubTab(tplId, mainRev);
        _promoView.CanCommitExport = CanCommitSubTabExport;
        _acrylic3DView.CanCommitExport = CanCommitSubTabExport;
        _layersView.CanCommitExport = CanCommitSubTabExport;
        _promoView.IsVisible = false;
        _acrylic3DView.IsVisible = false;
        _layersView.IsVisible = false;
        _promoView.SettingsChanged += () =>
        {
            MarkEdited();
            var snap = _promoSettings.Snapshot;
            _promoBgColor = snap.BgColor;
            _pass2BgOpacity = snap.Pass2BgOpacity;
            _nameplateHasHole = snap.NameplateHasHole;
            if (_npHoleBox.IsChecked != _nameplateHasHole)
            {
                bool prev = _suppressSchedule;
                _suppressSchedule = true;
                try { _npHoleBox.IsChecked = _nameplateHasHole; }
                finally { _suppressSchedule = prev; }
                if (string.Equals(_selectedTemplate?.Id, "nameplate", StringComparison.OrdinalIgnoreCase))
                    Schedule();
            }
            SavePrefs();
        };

        Width = 1400;
        Height = 920;
        MinWidth = 980;
        MinHeight = 660;
        string iconPath = Path.Combine(assets, "shared", "app-icon.ico");
        if (File.Exists(iconPath))
            Icon = new WindowIcon(iconPath);
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = _theme.Variant;

        var stageGroup = new TransformGroup();
        stageGroup.Children.Add(_stageZoomTransform);
        stageGroup.Children.Add(_stagePanTransform);
        _faces.RenderTransform = stageGroup;
        _faces.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);

        // Build conditional & v1.6-aligned sidebar sections
        _ramBinaryColorsBox = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 0),
            Children =
            {
                BinaryColorRow(en => I18n.T(en, "色条上部文字", "Bar Top Text"), () => _ramBarTopInk, hex => { _ramBarTopInk = hex; Schedule(); }),
                BinaryColorRow(en => I18n.T(en, "色条下部文字", "Bar Bottom Text"), () => _ramBarBotInk, hex => { _ramBarBotInk = hex; Schedule(); }),
                BinaryColorRow(en => I18n.T(en, "明日方舟 Logo", "Arknights Logo"), () => _ramLogoColor, hex => { _ramLogoColor = hex; Schedule(); }),
                BinaryColorRow(en => I18n.T(en, "条形码", "Barcode"), () => _ramBarcodeColor, hex => { _ramBarcodeColor = hex; Schedule(); })
            }
        };

        _chineseNameField = Field(I18n.ChineseName, _chineseName);
        _englishNameField = Field(I18n.EnglishName, _name);
        _zhScaleField = SliderField(en => I18n.T(en, "中文名字号缩放", "Chinese Text Scale"), _zhScale, v => $"{Math.Round(v * 100)}%");
        _textScaleField = SliderField(en => I18n.T(en, "英文名字号缩放", "English Text Scale"), _textScale, v => $"{Math.Round(v * 100)}%");
        _signatureField = new StackPanel { Spacing = 3, Children = { _signatureLabel, _signature } };
        _signatureColorField = ColorField(en => I18n.T(en, "签名色", "Sig Color"), _signatureColor);
        _signatureRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Children = { _signatureField, _signatureColorField } };
        Grid.SetColumn(_signatureColorField, 1);
        _logoTransformSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                SliderField(en => I18n.T(en, "Logo 缩放", "Logo Scale"), _logoScale, v => $"{Math.Round(v * 100)}%"),
                TwoCol(NumberInput(en => I18n.T(en, "Logo X", "Logo X"), _logoX), NumberInput(en => I18n.T(en, "Logo Y", "Logo Y"), _logoY))
            }
        };
        _eliteStripField = ColorField(en => I18n.T(en, "左上竖条底色（正反同步）", "Elite Top Strip"), _eliteTopStrip);
        _as25ColorsField = TwoCol(ColorField(en => I18n.T(en, "25音律底左", "AS25 Bottom L"), _as25Left), ColorField(en => I18n.T(en, "25音律底右", "AS25 Bottom R"), _as25Right));
        _pass1BarcodeField = new StackPanel { Spacing = 6, Children = { _pass1BarcodeSyncTheme, ColorField(en => I18n.T(en, "条码与编号颜色", "Pass1 Barcode Color"), _pass1BarcodeColor) } };
        _hangtagTextFields = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                _hangtagBrandTop,
                Field(en => I18n.T(en, "时装名", "Outfit Title"), _hangtagSkinName),
                Field(en => I18n.T(en, "品牌 (BRAND)", "BRAND"), _hangtagBrand),
                Field(en => I18n.T(en, "主题 (THEME 多行)", "THEME (multiline)"), _hangtagTheme),
                Field(en => I18n.T(en, "关键词 (KEYWORDS)", "KEYWORDS"), _hangtagKeywords)
            }
        };
        _hangtagBackColors = TwoCol(ColorField(en => I18n.T(en, "背面字色", "Back Ink"), _hangtagBackInk), ColorField(en => I18n.T(en, "背面渐变底", "Back Grad Bot"), _hangtagBackGrad));
        _skinpassFields = SliderField(en => I18n.T(en, "背面立绘叠层不透明度", "Back Portrait Opacity"), _skinpassBackOp, v => $"{Math.Round(v * 100)}%");

        var barcodeHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 2) };
        barcodeHead.Children.Add(_barcodeLabel);
        Grid.SetColumn(_barcodeSync, 1);
        barcodeHead.Children.Add(_barcodeSync);
        _barcodePass39Controls = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 0),
            Children =
            {
                SliderField(en => I18n.T(en, "条码宽窄比 (ratio)", "Barcode Ratio"), _barcodeRatio, v => v.ToString("0.0", CultureInfo.InvariantCulture)),
                _barcodeStartStop
            }
        };
        _barcodeField = new StackPanel { Spacing = 3, Children = { barcodeHead, _barcodeCustom, _barcodePass39Controls } };

        _ramSection = BuildRamSection();
        _passColorsSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                TwoCol(ColorField(en => I18n.T(en, "杂色条上", "Strip Top"), _stripTop), ColorField(en => I18n.T(en, "杂色条中", "Strip Mid"), _stripMid)),
                ColorField(en => I18n.T(en, "杂色条下", "Strip Bot"), _stripBot),
                TwoCol(ColorField(en => I18n.T(en, "渐变底色", "Grad Bottom"), _gradBot), SliderField(en => I18n.T(en, "叠加不透明度", "Grad Opacity"), _gradOpacity, v => $"{Math.Round(v * 100)}%"))
            }
        };
        _pass2BackTextSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                SliderField(en => I18n.T(en, "背面文字/徽标缩放", "Back Text/Badge Scale"), _backTextScale, v => $"{Math.Round(v * 100)}%"),
                TwoCol(NumberInput(en => I18n.T(en, "背面 X 偏移", "Back Text X"), _backTextX), NumberInput(en => I18n.T(en, "背面 Y 偏移", "Back Text Y"), _backTextY))
            }
        };
        _brandSection = BuildBrandSection();
        _factionSection = BuildFactionSection();
        _factionTextField = Field(en => I18n.T(en, "阵营文字", "Faction Text"), _faction);
        _cardFields = BuildCardSection();
        _endfieldSection = BuildEndfieldSection();
        _badgeSection = BuildBadgeSection();
        _nameplateColorSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Field(en => I18n.T(en, "铭牌背景样式", "Background Style"), _nameplateBg),
                TwoCol(ColorField(en => I18n.T(en, "主色", "Primary"), _npPrimary), ColorField(en => I18n.T(en, "副色", "Secondary"), _npSecondary)),
                ColorField(en => I18n.T(en, "背面色块", "Back Block"), _npBackBlock),
                _npHoleBox
            }
        };
        _nameplateTextFields = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                TwoCol(Field(en => I18n.T(en, "左竖排第 1 行", "Vertical Line 1"), _npLine1), ColorField(en => I18n.T(en, "第 1 行颜色", "Line 1 Color"), _npLine1Color)),
                TwoCol(Field(en => I18n.T(en, "左竖排第 2 行", "Vertical Line 2"), _npLine2), ColorField(en => I18n.T(en, "第 2 行颜色", "Line 2 Color"), _npLine2Color))
            }
        };
        _floppyShutterField = ColorField(en => I18n.T(en, "滑盖亮色", "Shutter Color"), _floppyShutter);
        _floppySigTransforms = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                TwoCol(
                    SliderField(en => I18n.T(en, "正签名缩放", "Front Sig Scale"), _floppyFrontSigScale, v => $"{Math.Round(v * 100)}%"),
                    SliderField(en => I18n.T(en, "背签名缩放", "Back Sig Scale"), _floppyBackSigScale, v => $"{Math.Round(v * 100)}%")),
                TwoCol(NumberInput(en => I18n.T(en, "正签名 X", "Front Sig X"), _floppyFrontSigX), NumberInput(en => I18n.T(en, "正签名 Y", "Front Sig Y"), _floppyFrontSigY)),
                TwoCol(NumberInput(en => I18n.T(en, "背签名 X", "Back Sig X"), _floppyBackSigX), NumberInput(en => I18n.T(en, "背签名 Y", "Back Sig Y"), _floppyBackSigY))
            }
        };
        _backImgOpacityField = SliderField(en => I18n.T(en, "背面立绘不透明度", "Back Portrait Opacity"), _backImgOpacity, v => $"{Math.Round(v * 100)}%");
        _backImgTransformSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                SliderField(en => I18n.T(en, "背面图缩放", "Back Img Scale"), _backImgScale, v => $"{Math.Round(v * 100)}%"),
                TwoCol(NumberInput(en => I18n.T(en, "背面图 X", "Back Img X"), _backImgX), NumberInput(en => I18n.T(en, "背面图 Y", "Back Img Y"), _backImgY))
            }
        };
        _backSilSection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                InlineToggleRow(en => I18n.T(en, "背面剪影位置同步正面立绘", "Sync back silhouette with front"), _backSilSync),
                SliderField(en => I18n.T(en, "背面剪影缩放", "Back Sil Scale"), _backSilScale, v => $"{Math.Round(v * 100)}%"),
                TwoCol(NumberInput(en => I18n.T(en, "剪影 X", "Back Sil X"), _backSilX), NumberInput(en => I18n.T(en, "剪影 Y", "Back Sil Y"), _backSilY))
            }
        };

        _alphaParamsBox = new StackPanel
        {
            Spacing = 6,
            IsVisible = _alphaLevels.IsChecked == true,
            Children =
            {
                SliderField(en => I18n.T(en, "黑场（切除半透阴影）", "Black Point"), _alphaBlack, v => $"{Math.Round(v)}"),
                SliderField(en => I18n.T(en, "灰场（Gamma）", "Gamma"), _alphaGamma, v => v.ToString("0.00", CultureInfo.InvariantCulture)),
                SliderField(en => I18n.T(en, "白场（实心阈值）", "White Point"), _alphaWhite, v => $"{Math.Round(v)}"),
                _alphaResetBtn
            }
        };

        _skinpassFrontDropHost = _theme.MakeDropzoneButtonHost(_skinpassFrontDropBtn);
        _skinpassBgDropHost = _theme.MakeDropzoneButtonHost(_skinpassBgDropBtn);
        _skinpassBackDropHost = _theme.MakeDropzoneButtonHost(_skinpassImportBackBtn);
        var spFrontHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 4) };
        spFrontHeader.Children.Add(_skinpassFrontTitle);
        Grid.SetColumn(_skinpassResetBtn, 1);
        spFrontHeader.Children.Add(_skinpassResetBtn);
        var spBgHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4) };
        spBgHeader.Children.Add(_skinpassBgTitle);
        Grid.SetColumn(_skinpassClearBgBtn, 1);
        spBgHeader.Children.Add(_skinpassClearBgBtn);
        var spBackHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4) };
        spBackHeader.Children.Add(_skinpassBackTitle);
        Grid.SetColumn(_skinpassClearBackBtn, 1);
        spBackHeader.Children.Add(_skinpassClearBackBtn);
        _skinpassUploadBox = new StackPanel
        {
            Spacing = 6,
            IsVisible = false,
            Children =
            {
                spFrontHeader,
                _skinpassFrontDropHost,
                _skinpassClearFrontBtn,
                spBgHeader,
                _skinpassBgDropHost,
                spBackHeader,
                _skinpassBackDropHost,
                _skinpassHelpText,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6,
                    Children = { _skinpassImportLogoBtn } },
                _skinpassCutoutBtn
            }
        };

        _advancedExpander = new Expander
        {
            Header = I18n.T(_english, "进阶自定义（全部文字 / Logo / 水印 / 字体）", "Advanced (Labels / Logo / Watermark / Font)"),
            IsExpanded = _layout.Advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    _ramSection,
                    _factionTextField
                }
            }
        };

        var shell = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        shell.Children.Add(BuildTopBar());
        var workspace = BuildWorkspace();
        Grid.SetRow(workspace, 1);
        shell.Children.Add(workspace);
        var statusBar = BuildStatusBar();
        Grid.SetRow(statusBar, 2);
        shell.Children.Add(statusBar);
        ConfigureProof(shell);
        Content = shell;

        LoadBrandsAndFactions();
        ReloadClassChoices();
        ReloadTemplateList(prefs.LastTemplateId);
        ApplyTheme();
        ApplyLanguage();
        WireChangeEvents();
        WireCanvasInteractions();
        WireCompositionHistory();
        WireFileDragDrop(_stageOuter);
        WireFileDragDrop(_portraitDropHost);
        WireFileDragDrop(_skinpassFrontDropHost);
        WireImageDragDrop(_skinpassBgDropHost, path => HandleDroppedBgOrPsdAsync(path));
        WireImageDragDrop(_skinpassBackDropHost, path => HandleDroppedBackImageAsync(path));
        WireImageDragDrop(_genericBackDropHost, path => HandleDroppedBackImageAsync(path));

        // Tunnel Space/Esc smartly: never steal Space from buttons/inputs/other tabs, never steal Esc from TextBox edits!
        AddHandler(KeyDownEvent, (_, e) =>
        {
            var focused = FocusManager?.GetFocusedElement();
            if (ParameterKey(e, focused) || HandleWorkspaceKey(e, focused)) { e.Handled = true; return; }
            if (focused == _splitter && e.Key is Key.Left or Key.Right or Key.Escape) return;
            if ((e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) && e.Key == Key.S)
            {
                _ = SaveProjectAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O)
            {
                _ = OpenProjectAsync();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F1) { ShowKeys(_focusMode ? _workspaceMenu : _helpButton); e.Handled = true; return; }
            var delta = CanvasInput.Nudge(e);
            if (delta != default && (IsCutoutInputFocused(focused) || focused is Slider or ListBox ||
                focused is Control child && child.GetVisualAncestors().Any(a => a is Slider or ListBox))) return;
            if (_activeTab == PreviewTab.Cards && delta != default && NudgeStage(delta))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && _activeGuide is not null)
            {
                _stagePointer?.Capture(null);
                e.Handled = true;
                return;
            }
            if (_activeTab == PreviewTab.Cutout)
            {
                if (!IsCutoutInputFocused(focused)) e.Handled = _activeCutoutView?.HandleKeyDown(e) == true;
                return;
            }
            if (_activeTab == PreviewTab.Cards && !IsCutoutInputFocused(focused) &&
                e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
            {
                StepComposition(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && _activeTab == PreviewTab.Cards && IsTransformGesture &&
                _compositionHistory.Current is { } previous)
            {
                _activeHandle = TransformHandle.None;
                _stagePointer?.Capture(null);
                RestoreComposition(previous);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && !IsCutoutInputFocused(focused) && _activeTab == PreviewTab.Cards && _stageSelection != StageSelection.None)
            {
                _stagePointer?.Capture(null);
                SelectStage(StageSelection.None);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space && _activeTab == PreviewTab.Cards &&
                focused is not (TextBox or Button or CheckBox or ComboBox or ListBox or Slider))
            {
                _spacePressed = true;
                _stageOuter.Cursor = new Cursor(StandardCursorType.Hand);
                e.Handled = true;
            }
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (_activeTab == PreviewTab.Cutout)
            {
                bool handled = _activeCutoutView?.HandleKeyUp(e) == true;
                if (!IsCutoutInputFocused(FocusManager?.GetFocusedElement())) e.Handled = handled;
                return;
            }
            if (e.Key == Key.Space)
            {
                _spacePressed = false;
                if (!_panningStage) _stageOuter.Cursor = Cursor.Default;
            }
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) =>
        {
            FinishSliderEdit();
            _activeCutoutView?.Deactivate();
            _spacePressed = false;
            _stagePointer?.Capture(null);
            _stageOuter.Cursor = Cursor.Default;
        };

        _modeCanvasBtn.Click += (_, _) => SelectStage(StageSelection.None);
        _modeFrontBtn.Click += (_, _) => SelectStage(StageSelection.FrontPortrait);
        _modeBackBtn.Click += (_, _) => SelectStage(StageSelection.BackPortrait);
        _modeLogoBtn.Click += (_, _) =>
        {
            if (!FaceVisible(_logoOnBack) || GetLogoGeometry(_logoOnBack) == null)
                _logoOnBack = _stageLogos.FirstOrDefault(g => FaceVisible(g.Bounds.OnBackCard)).Bounds.OnBackCard;
            SelectStage(StageSelection.Logo);
        };
        _modeSnapBtn.Click += (_, _) => CanvasInput.ShowSnapOptions(_modeSnapBtn, _snapping, _english, () => { UpdateModePillsStyle(); SavePrefs(); });
        _guideManager.Click += (_, _) => ManageGuides();
        _historyButton.Click += (_, _) => ShowHistory();
        _helpButton.Click += (_, _) => ShowKeys(_helpButton);
        _modeRulerBtn.Click += (_, _) =>
        {
            MarkEdited();
            _overlay.ShowRulers = !_overlay.ShowRulers;
            UpdateRulerLabelMargin();
            UpdateModePillsStyle();
            UpdateCardFitSize();
            SyncOverlay();
        };
        _modeClearGuidesBtn.Click += (_, _) =>
        {
            if (_activeGuide is not null || _overlay.GuideOptions.Locked) return;
            _overlay.Guides.Clear();
            CommitGuides();
            SyncOverlay();
        };
        _zoomOutBtn.Click += (_, _) => ZoomViewportBy(1.0 / 1.15);
        _zoomInBtn.Click += (_, _) => ZoomViewportBy(1.15);
        _flipHBtn.Click += (_, _) => { _portraitFlipH = !_portraitFlipH; UpdateFlipButtonsStyle(); SchedulePortraitTransform(); };
        _flipVBtn.Click += (_, _) => { _portraitFlipV = !_portraitFlipV; UpdateFlipButtonsStyle(); SchedulePortraitTransform(); };
        _portraitRotSlider.ValueChanged += (_, _) =>
        {
            if (_suppressSchedule) return;
            SchedulePortraitTransform();
        };

        _delay.Tick += async (_, _) =>
        {
            _timerArmed = false;
            _delay.Stop();
            await RefreshAsync();
        };
        _prefsDelay.Tick += (_, _) => SavePrefs();

        _langBtn.Click += (_, _) => { _english = !_english; ApplyLanguage(); SavePrefs(); };
        _themeBtn.Click += (_, _) => SetAppearance(_theme.IsIndustrial, !_theme.IsLight);
        _themeBtn.ContextRequested += (_, e) => { e.Handled = true; ShowAppearanceMenu(_themeBtn); };
        _importPortraitBtn.Click += async (_, _) => await PickPortraitOrPsdAsync();
        _skinpassFrontDropBtn.Click += async (_, _) => await PickPortraitOrPsdAsync();
        _skinpassBgDropBtn.Click += async (_, _) => await PickBgOrPsdAsync();
        foreach (var button in new[] { _clearBgBtn, _skinpassClearBgBtn })
            button.Click += (_, _) => { _importCoordinator.InvalidateSlot(ImportSlotKind.Background); _bgMedia = ImmutableMediaBytes.Empty; _bgFileName = null; ClearDragLayers(); UpdatePortraitLabels(); Schedule(); };
        _skinpassResetBtn.Click += (_, _) => _resetPortraitBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        _skinpassCutoutBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Cutout);
        _alphaResetBtn.Click += (_, _) =>
        {
            _suppressSchedule = true;
            _alphaBlack.Value = 175;
            _alphaGamma.Value = 1.0;
            _alphaWhite.Value = 241;
            _suppressSchedule = false;
            Schedule();
        };
        _importBgBtn.Click += async (_, _) => await PickImageAsync(ImportSlotKind.Background, (media, fn) => { _bgMedia = media; _bgFileName = fn; ClearDragLayers(); }, en => I18n.T(en, "选择背景图", "Pick Background"), (en, fn) => I18n.T(en, $"已加载背景：{fn}", $"Loaded background: {fn}"));
        foreach (var button in new[] { _importBackImgBtn, _skinpassImportBackBtn })
            button.Click += async (_, _) =>
            {
                var template = _selectedTemplate;
                var ticket = _importCoordinator.BeginRequest(ImportSlotKind.BackImage);
                try
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = I18n.T(_english, "选择背面立绘", "Pick Back Portrait"),
                        AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("Image") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.psd"] }]
                    });
                    if (!_closed && _importCoordinator.IsRequestCurrent(ticket) && template == _selectedTemplate
                        && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
                    {
                        await HandleDroppedBackImageAsync(path, ticket);
                    }
                }
                catch (Exception ex)
                {
                    if (!_closed && _importCoordinator.IsRequestCurrent(ticket) && template == _selectedTemplate)
                    {
                        string msg = ex.GetBaseException().Message;
                        SetStatus(en => I18n.T(en, $"背面图选择失败：{msg}", $"Back image picker failed: {msg}"));
                    }
                }
            };
        foreach (var button in new[] { _clearBackImgBtn, _skinpassClearBackBtn })
            button.Click += (_, _) => { _importCoordinator.InvalidateSlot(ImportSlotKind.BackImage); _backImgMedia = ImmutableMediaBytes.Empty; _backImgFileName = null; ClearBackProxy(); ClearBackDragLayers(); UpdatePortraitLabels(); Schedule(); };
        foreach (var button in new[] { _importCustomLogoBtn, _skinpassImportLogoBtn })
            button.Click += async (_, _) => await PickImageAsync(ImportSlotKind.CustomLogo, AssignCustomLogo, en => I18n.T(en, "选择自定义 Logo", "Pick Custom Logo"),
                (en, fn) => I18n.T(en, $"已加载 Logo：{fn}", $"Loaded logo: {fn}"), allowSvg: true);
        _clearPortraitBtn.Click += async (_, _) => await ClearFrontPortraitAsync();
        _skinpassClearFrontBtn.Click += async (_, _) => await ClearFrontPortraitAsync();
        _importAkmtPillBtn.Click += async (_, _) => await ImportAkmtAsync();
        _allTemplates.Click += (_, _) => ShowTemplates();
        WireAssetBrowser();
        _removeAkmtBtn.Click += async (_, _) => await RemoveSelectedAkmtAsync();
        _libraryBtn.Click += async (_, _) => await OpenLibraryAsync();

        // Inline preview tabs (ZERO popup windows!)
        _tabCardsBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Cards);
        _tabPromoBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Promo);
        _tab3dBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Acrylic3D);
        _tabLayersBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Layers);
        _tabCutoutBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Cutout);
        _cutoutSideBtn.Click += async (_, _) => await SwitchTabAsync(PreviewTab.Cutout);
        _previewRetryBtn.Click += (_, _) => ScheduleImmediate();
        _previewRelocateBtn.Click += async (_, _) => await RelocatePortraitSourceAsync();
        _previewRemovePortraitBtn.Click += async (_, _) => await ClearFrontPortraitAsync();

        _png.Click += async (_, _) => await SaveAsync(false);
        _psd.Click += async (_, _) => await SaveAsync(true);
        _exportBoth.Click += async (_, _) => await SaveBothAsync();
        _exportCfgBtn.Click += async (_, _) => await ExportConfigAsync();
        _importCfgBtn.Click += async (_, _) => await ImportConfigAsync();
        _resetPortraitBtn.Click += (_, _) =>
        {
            _suppressSchedule = true;
            _portraitScale.Value = 1.0;
            _portraitScaleX = _portraitScaleY = 1f;
            _portraitX.Text = "0";
            _portraitY.Text = "0";
            _portraitRotSlider.Value = 0;
            _portraitFlipH = _portraitFlipV = false;
            _suppressSchedule = false;
            UpdateFlipButtonsStyle();
            UpdatePortraitLabels();
            SyncOverlay();
            Schedule();
        };
        _resetViewBtn.Click += (_, _) => ResetStageCamera();

        Opened += (_, _) => { ApplyTemplateDefaults(); StartProjects(); };
        _sandwichDelay.Tick += (_, _) =>
        {
            _sandwichDelay.Stop();
            if (!_closed && HasActivePortrait && _selectedTemplate is { } tpl && !IsPortraitGesture)
                _ = PrepareDragPreviewAsync(BuildSnapshot(tpl), _revision);
        };
        _backSandwichDelay.Tick += (_, _) =>
        {
            _backSandwichDelay.Stop();
            if (!_closed && HasBackImage && _selectedTemplate is { } tpl && !IsBackPortraitGesture)
                _ = PrepareBackDragPreviewAsync(BuildSnapshot(tpl), _revision);
        };
        Closing += async (_, e) =>
        {
            if (_confirmedClose) return;
            if (_saving || _loadingProject || _activeCutoutView is { IsBusy: true }) { e.Cancel = true; return; }
            if (!_dirtyProject) return;
            e.Cancel = true;
            if (_closingPrompt) return;
            _closingPrompt = true;
            try
            {
                if (await CanLeaveProjectAsync())
                {
                    _confirmedClose = true;
                    Dispatcher.UIThread.Post(Close);
                }
            }
            finally { _closingPrompt = false; }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            StopTabMotion();
            (_appMark.Source as IDisposable)?.Dispose();
            foreach (var asset in _assetsShown) asset.Release();
            _autoTimer.Stop();
            _noticeTimer.Stop();
            _delay.Stop();
            _sandwichDelay.Stop();
            _backSandwichDelay.Stop();
            SavePrefs();
            ClearPreview();
            _activeCutoutView?.DisposePortrait();
            _cutoutGuard.Reset();
            if (!_busy) _renderer.Dispose();
        };
    }

    private static bool IsCutoutInputFocused(IInputElement? focused) =>
        focused is Control control && (control is TextBox or ComboBox
            || control.GetVisualAncestors().Any(ancestor => ancestor is TextBox or ComboBox));

    private bool SupportsBackgroundLayer(string id) =>
        id is "pass2" or "endfield" or "as25" or "skinpass"
        || (id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) && _akmtStore.TryGet(id)?.Manifest.SupportsBackground == true);

    private sealed record Composition(
        double Scale, float ScaleX, float ScaleY, string? X, string? Y, double Angle, bool FlipH, bool FlipV,
        bool Levels, double Black, double White, double Gamma, PortraitMask? Mask, PortraitCrop? Crop,
        double BackScale, string? BackX, string? BackY, double BackOpacity, double SkinBackOpacity,
        double LogoScale, string? LogoX, string? LogoY, string? LogoAngle,
        double BrandScale, string? BrandX, string? BrandY, ImmutableList<CanvasGuide> Guides, MediaState Media, SidebarState Sidebar);

    private readonly CompositionHistory<Composition> _compositionHistory = new();
    private string? _historyTemplate;
    private object? _textEdit;
    private Slider? _draggingSlider;
    private readonly Button _undoCanvas = new() { Focusable = false, IsEnabled = false };
    private readonly Button _redoCanvas = new() { Focusable = false, IsEnabled = false };
    private WrapPanel _canvasTools = null!;
    private StackPanel _portraitEditor = null!;
    private readonly TextBlock _cutoutEditingHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Body, IsVisible = false };

    private Composition CaptureComposition() => new(
        _portraitScale.Value, _portraitScaleX, _portraitScaleY, ParameterText(_portraitX), ParameterText(_portraitY),
        _portraitRotSlider.Value, _portraitFlipH, _portraitFlipV, _alphaLevels.IsChecked == true,
        _alphaBlack.Value, _alphaWhite.Value, _alphaGamma.Value, _portraitMask, _portraitCrop,
        _backImgScale.Value, ParameterText(_backImgX), ParameterText(_backImgY), _backImgOpacity.Value, _skinpassBackOp.Value,
        _logoScale.Value, ParameterText(_logoX), ParameterText(_logoY), ParameterText(_logoRot), _brandScale.Value, ParameterText(_brandX), ParameterText(_brandY), _guideSnapshot, CaptureMedia(), CaptureSidebar());

    private void RecordComposition(bool reset = false)
    {
        if (_suppressSchedule || _closed || _activeTemplateId is null) return;
        if (reset || _activeTemplateId != _historyTemplate)
        {
            _historyTemplate = _activeTemplateId;
            _compositionHistory.Reset(CaptureComposition());
        }
        else if (!IsTransformGesture && _draggingSlider is null && _scrubbing == null)
        {
            var next = CaptureComposition();
            bool changed = _compositionHistory.Current?.Media != next.Media;
            if (_compositionHistory.Current != next) MarkEdited();
            _compositionHistory.Record(next, changed ? null : _textEdit);
            if (changed) _compositionHistory.TrimMedia(c => c.Media.Assets());
        }
        _undoCanvas.IsEnabled = _compositionHistory.CanUndo;
        _redoCanvas.IsEnabled = _compositionHistory.CanRedo;
    }

    private void WireCompositionHistory()
    {
        _undoCanvas.Click += (_, _) => StepComposition(false);
        _redoCanvas.Click += (_, _) => StepComposition(true);
        foreach (var field in ParameterTextBoxes())
        {
            field.GotFocus += (_, _) => { _textEdit = new object(); _stepBox = null; };
            field.LostFocus += (_, _) => { RecordComposition(); _textEdit = null; };
        }
        foreach (var slider in _numbers.Values.Select(f => f.Slider).OfType<Slider>())
        {
            slider.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) _draggingSlider = slider;
            }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            slider.PointerCaptureLost += (_, _) => FinishSliderEdit();
        }
        // A thumb can release capture outside its original slider.
        AddHandler(PointerReleasedEvent, (_, _) => FinishSliderEdit(),
            global::Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void FinishSliderEdit()
    {
        if (_draggingSlider is null) return;
        _draggingSlider = null;
        RecordComposition();
    }

    private void StepComposition(bool redo)
    {
        if (_activeTab != PreviewTab.Cards || _activeHandle != TransformHandle.None || _draggingSlider is not null) return;
        RecordComposition();
        if (_compositionHistory.Step(redo) is { } state) RestoreComposition(state);
    }

    private void RestoreComposition(Composition state)
    {
        _suppressSchedule = true;
        try
        {
            RestoreMedia(state.Media);
            _portraitScale.Value = state.Scale;
            _portraitScaleX = state.ScaleX;
            _portraitScaleY = state.ScaleY;
            _portraitX.Text = state.X;
            _portraitY.Text = state.Y;
            _portraitRotSlider.Value = state.Angle;
            _portraitFlipH = state.FlipH;
            _portraitFlipV = state.FlipV;
            _alphaLevels.IsChecked = state.Levels;
            _alphaBlack.Value = state.Black;
            _alphaWhite.Value = state.White;
            _alphaGamma.Value = state.Gamma;
            _portraitMask = state.Mask;
            _portraitCrop = state.Crop;
            _backImgScale.Value = state.BackScale;
            _backImgX.Text = state.BackX;
            _backImgY.Text = state.BackY;
            _backImgOpacity.Value = state.BackOpacity;
            _skinpassBackOp.Value = state.SkinBackOpacity;
            _logoScale.Value = state.LogoScale;
            _logoX.Text = state.LogoX;
            _logoY.Text = state.LogoY;
            _logoRot.Text = state.LogoAngle;
            _brandScale.Value = state.BrandScale;
            _brandX.Text = state.BrandX;
            _brandY.Text = state.BrandY;
            RestoreSidebar(state.Sidebar);
            RestoreGuides(state.Guides);
        }
        finally { _suppressSchedule = false; }
        ClearDragLayers();
        ClearBackDragLayers();
        UpdateFlipButtonsStyle();
        UpdatePortraitLabels();
        QueuePreferences();
        SyncOverlay();
        Schedule();
    }

    private void UpdateCutoutTransform(float? scale, float? x, float? y, bool resetExtra = false)
    {
        bool previous = _suppressSchedule;
        _suppressSchedule = true;
        try
        {
            if (scale.HasValue) _portraitScale.Value = scale.Value;
            if (x.HasValue) _portraitX.Text = x.Value.ToString("R", CultureInfo.InvariantCulture);
            if (y.HasValue) _portraitY.Text = y.Value.ToString("R", CultureInfo.InvariantCulture);
            if (resetExtra)
            {
                _portraitScaleX = _portraitScaleY = 1;
                _portraitRotSlider.Value = 0;
                _portraitFlipH = _portraitFlipV = false;
                _alphaLevels.IsChecked = false;
                UpdateFlipButtonsStyle();
            }
        }
        finally { _suppressSchedule = previous; }
    }

    private int _cutoutRevision;
    private bool _leavingCutoutPromptActive;

    private CutoutSessionBinding CurrentCutoutBinding(TemplateDefinition? tpl = null)
    {
        var t = tpl ?? _selectedTemplate;
        // Bind to committed front portrait version (NOT async request sequence) so canceling a file
        // picker or failing a decode never invalidates an active Cutout Studio session (Item 01 / 19).
        return new CutoutSessionBinding(t?.Id ?? "", _portraitAssetRev, _importCoordinator.CommittedFrontVersion, _portraitFilePath, _portraitMedia.Length);
    }

    private async Task<bool> ConfirmLeaveCutoutAsync()
    {
        if (_activeTab != PreviewTab.Cutout)
            return true;
        if (_activeCutoutView is { IsBusy: true }) return false;
        if (_activeCutoutView is not { HasUnsavedChanges: true } view)
            return true;
        if (_leavingCutoutPromptActive)
            return false;

        _leavingCutoutPromptActive = true;
        try
        {
            var choice = await ShowChoiceDialogAsync(
                I18n.T(_english, "抠图工作台有未应用的草稿", "Unapplied Cutout Draft"),
                view.HasOriginalDraft
                    ? I18n.T(_english, "应用新图后将释放原草稿。也可以恢复原草稿并留在工作台。",
                        "Applying the new portrait releases the original draft. Restore it to stay in the editor.")
                    : I18n.T(_english, "离开时如何处理未应用的路径和构图？背景将保持不变。",
                        "What should happen to the paths and placement? The background will be preserved."),
                I18n.T(_english, "应用并继续", "Apply & Continue"),
                view.HasOriginalDraft ? I18n.T(_english, "恢复原草稿", "Restore Original")
                    : I18n.T(_english, "放弃更改", "Discard Draft"),
                I18n.T(_english, "取消", "Cancel"), defaultCancel: true);
            if (choice == 0)
            {
                return await view.ApplyForLeaveAsync();
            }
            if (choice == 1 && view.HasOriginalDraft)
            {
                await view.RestoreOriginalAsync();
                return false;
            }
            if (choice == 1) MarkEdited();
            return choice == 1;
        }
        finally
        {
            _leavingCutoutPromptActive = false;
        }
    }

    private async Task SwitchTabAsync(PreviewTab tab)
    {
        if (tab == PreviewTab.Cutout && !SupportsPenCutout(_selectedTemplate)) return;
        if (tab != _activeTab) _stagePointer?.Capture(null);

        // Item 01: Re-entering Cutout Studio for the same session keeps draft, undo stack, and viewport intact!
        if (tab == PreviewTab.Cutout && _activeTab == PreviewTab.Cutout)
        {
            if (_cutoutGuard.ShouldReuseExisting(CurrentCutoutBinding()))
            {
                _activeCutoutView?.Focus();
                return;
            }
            // Binding genuinely changed while Cutout Studio has an unsaved draft: NEVER silently wipe it!
            if (_activeCutoutView is { HasUnsavedChanges: true })
            {
                int choice = await ShowChoiceDialogAsync(
                    I18n.T(_english, "主画布素材已变更", "Main Portrait Source Changed"),
                    I18n.T(_english,
                        "主画布素材已变更，当前抠图工作台仍有未应用的草稿。重新加载将放弃当前草稿；选择保留可继续编辑或导出 PNG/PSD。",
                        "The main portrait changed while an unapplied cutout draft is open. Reloading will discard the draft; keep it to continue or export PNG/PSD."),
                    I18n.T(_english, "放弃草稿并重新加载", "Discard & Reload"),
                    I18n.T(_english, "保留当前草稿", "Keep Draft"),
                    I18n.T(_english, "取消", "Cancel"));
                if (choice != 0)
                {
                    _activeCutoutView?.Focus();
                    return;
                }
            }
        }

        if (_activeTab == PreviewTab.Cutout && tab != PreviewTab.Cutout)
        {
            if (!await ConfirmLeaveCutoutAsync())
                return;
        }

        if (!_closed) ActivateTab(tab, userInitiated: true);
    }

    private void SwitchTabCore(PreviewTab tab) => ActivateTab(tab, userInitiated: false);

    private void ActivateTab(PreviewTab tab, bool userInitiated)
    {
        if (tab == PreviewTab.Cutout && !SupportsPenCutout(_selectedTemplate)) return;
        if (tab == PreviewTab.Cutout && _activeTab == PreviewTab.Cutout && _cutoutGuard.ShouldReuseExisting(CurrentCutoutBinding()))
        {
            _activeCutoutView?.Focus();
            return;
        }

        bool animate = userInitiated && tab != _activeTab && UiTheme.AllowMotion();
        var from = animate && _theme.IsIndustrial
            ? (_movingLine.Width > 0 ? _movingLine : TabBand(TabButton(_activeTab))) : default;
        StopTabMotion();
        if (_activeTab == PreviewTab.Promo && tab != PreviewTab.Promo)
            _promoSettings.ClearInvalidDraft();

        int cutoutRevision = ++_cutoutRevision;
        if (tab != PreviewTab.Cutout)
        {
            if (_activeCutoutView is { } oldCutout)
            {
                _studioViews[oldCutout.SessionBinding.TemplateId] = oldCutout.EnvironmentState();
                _activeCutoutView = null;
                _cutoutHost.Children.Clear();
                oldCutout.DisposePortrait();
            }
            _cutoutGuard.Reset();
        }
        if (_proof.IsVisible) ToggleProof();
        if (_productPreview) ToggleProductPreview();
        if (_focusMode && tab != _activeTab) SetFocusMode(false);
        _position.Text = "";
        StopSampling();
        if (_activeTab != tab)
        {
            _stageWheel.Stop();
            _sidebarScroll.Scroll.Stop();
            _templateScroll.Scroll.Stop();
        }
        _activeTab = tab;
        RefreshAssetActions();
        foreach (var entry in _paletteButtons.Values) entry.Dropper.IsEnabled = tab == PreviewTab.Cards;
        bool editing = tab == PreviewTab.Cutout;
        UpdateSidebar();
        _portraitEditor.IsVisible = !editing;
        _portraitEditor.IsEnabled = _skinpassResetBtn.IsEnabled = !editing;
        _clearPortraitBtn.IsEnabled = _skinpassClearFrontBtn.IsEnabled = !editing;
        _previewRelocateBtn.IsEnabled = _previewRemovePortraitBtn.IsEnabled = !editing;
        _historyButton.IsVisible = tab == PreviewTab.Cards;
        _cutoutEditingHint.IsVisible = editing;
        _canvasTools.IsVisible = tab == PreviewTab.Cards;
        _viewButton.IsVisible = tab == PreviewTab.Cards;
        foreach (var (reset, _) in _groupActions) reset.IsEnabled = tab == PreviewTab.Cards;
        _undoCanvas.IsVisible = _redoCanvas.IsVisible = tab == PreviewTab.Cards;
        _cardsHost.IsVisible = tab == PreviewTab.Cards;
        _promoView.IsVisible = tab == PreviewTab.Promo;
        _acrylic3DView.IsVisible = tab == PreviewTab.Acrylic3D;
        _layersView.IsVisible = tab == PreviewTab.Layers;
        _cutoutHost.IsVisible = tab == PreviewTab.Cutout;

        if (tab == PreviewTab.Promo && _selectedTemplate is { } pt)
        {
            if (_exportGuard.State == PreviewSessionState.Failed || _result is null || _fullQualityRevision != _revision || _result.Layers.Count == 0 || !string.Equals(_result.Template.Id, pt.Id, StringComparison.OrdinalIgnoreCase))
            {
                _promoView.InvalidateResult(I18n.T(_english, "正在生成完整质量图层…", "Rendering full-resolution layers…"));
                ScheduleImmediate();
            }
            else
            {
                var extPkg = pt.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? _akmtStore.TryGet(pt.Id) : null;
                _promoView.SetSource(BuildSnapshot(pt), _result, extPkg, _promoBgColor, _pass2BgOpacity, _npHoleBox.IsChecked == true, _renderedRevision);
            }
        }
        else if (tab == PreviewTab.Acrylic3D && _selectedTemplate is { } dt)
        {
            if (_exportGuard.State == PreviewSessionState.Failed || _result is null || _fullQualityRevision != _revision || _result.Layers.Count == 0 || !string.Equals(_result.Template.Id, dt.Id, StringComparison.OrdinalIgnoreCase))
            {
                _acrylic3DView.InvalidateResult(I18n.T(_english, "正在生成完整质量图层…", "Rendering full-resolution layers…"));
                ScheduleImmediate();
            }
            else
                _acrylic3DView.SetSource(_result, _assets, GetActive3DThemeColor(), _npHoleBox.IsChecked == true, resetCamera: false, mainRevision: _renderedRevision);
        }
        else if (tab == PreviewTab.Layers && _selectedTemplate is { } lt)
        {
            if (_exportGuard.State == PreviewSessionState.Failed || _result is null || _fullQualityRevision != _revision || _result.Layers.Count == 0 || !string.Equals(_result.Template.Id, lt.Id, StringComparison.OrdinalIgnoreCase))
            {
                _layersView.InvalidateResult(I18n.T(_english, "正在生成完整质量图层…", "Rendering full-resolution layers…"));
                ScheduleImmediate();
            }
            else
                _layersView.SetResult(_result, _renderedRevision);
        }
        else if (tab == PreviewTab.Cutout && _selectedTemplate is { } ct)
        {
            if (animate) _studioEntrance = cutoutRevision;
            _studioOpen = OpenCutoutAsync(ct, BuildSnapshot(ct), CurrentCutoutBinding(ct), cutoutRevision);
        }

        UpdateModePillsStyle();
        UpdateTabButtonsStyle();
        if (animate) EnterTab(from, tab);
        if (tab == PreviewTab.Cards) _stageOuter.Focus();
        else if (tab == PreviewTab.Acrylic3D) _acrylic3DView.Focus();
    }

    private async Task OpenCutoutAsync(TemplateDefinition template, DocumentSnapshot snapshot, CutoutSessionBinding binding, int revision)
    {
        _activeCutoutView?.DisposePortrait();
        _activeCutoutView = null;
        _cutoutHost.Children.Clear();
        _cutoutGuard.BeginLoad(binding);
        try
        {
            var external = template.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase)
                ? _akmtStore.TryGet(template.Id) : null;
            int referenceRevision = _revision;
            var reference = await Task.Run(() =>
            {
                using var renderer = new RenderService();
                return renderer.RenderCutoutReference(snapshot, _assets, _library, external);
            });
            if (_closed || revision != _cutoutRevision || template.Id != _selectedTemplate?.Id || CurrentCutoutBinding(template) != binding)
                return;
            var view = new CutoutStudioView(template.Id, template.Width, template.Height, snapshot, _english,
                reference, _theme, SupportsBackgroundLayer(template.Id),
                en => en ? template.EnglishName : template.ChineseName, StorageProvider, SetStatus, _renderer, binding, _snapping);
            view.MaskApplied += (mask, scale, x, y, replacement, crop) =>
            {
                if (!_cutoutGuard.TryBeginApply(CurrentCutoutBinding(), replacement is not null, out var mismatch))
                {
                    SetStatus(en => I18n.T(en, $"未应用旧蒙版：主画布素材已变化（{mismatch}）", $"Skipped stale mask: {mismatch}"));
                    return false;
                }
                if (replacement is not null)
                {
                    _importCoordinator.CommitFrontChange();
                    ForgetLink();
                    _portraitMedia = replacement.Bytes;
                    _portraitFilePath = null;
                    _portraitNatW = replacement.Width;
                    _portraitNatH = replacement.Height;
                    _canvasAlignedPortraitRevision = NextPortraitRevision();
                    if (_face == CanvasFace.Back) { _face = CanvasFace.Front; ApplyFaces(); }
                    _stageSelection = StageSelection.FrontPortrait;
                    ClearPortraitProxy();
                }
                _portraitMask = mask;
                _portraitCrop = crop;
                UpdateCutoutTransform(scale, x, y, resetExtra: replacement is not null);
                ClearDragLayers();
                ClearBackDragLayers();
                _cutoutGuard.CompleteApply(true);
                SwitchTabCore(PreviewTab.Cards);
                if (replacement is not null) UpdatePortraitLabels();
                Schedule();
                return true;
            };
            view.CutoutBakedApplied += (character, background, name, includeBackground) =>
            {
                if (!_cutoutGuard.TryBeginApply(CurrentCutoutBinding(), sourceReplacedInCutout: view.IsSourceReplaced, out var mismatch))
                {
                    SetStatus(en => I18n.T(en, $"未应用旧抠图：主画布状态已变化（{mismatch}）", $"Skipped stale cutout: {mismatch}"));
                    return false;
                }
                _importCoordinator.CommitFrontChange();
                ForgetLink();
                _portraitMedia = ImmutableMediaBytes.FromCopy(character);
                _portraitFilePath = null;
                _portraitMask = null;
                _portraitCrop = null;
                _portraitNatW = template.Width;
                _portraitNatH = template.Height;
                _canvasAlignedPortraitRevision = NextPortraitRevision();
                if (_face == CanvasFace.Back) { _face = CanvasFace.Front; ApplyFaces(); }
                _stageSelection = StageSelection.FrontPortrait;
                if (includeBackground && background is not null)
                {
                    _importCoordinator.InvalidateSlot(ImportSlotKind.Background);
                    _bgMedia = ImmutableMediaBytes.FromCopy(background);
                    _bgFileName = name;
                }
                UpdateCutoutTransform(1f, 0f, 0f, resetExtra: true);
                ClearPortraitProxy();
                ClearDragLayers();
                ClearBackDragLayers();
                _cutoutGuard.CompleteApply(true);
                SwitchTabCore(PreviewTab.Cards);
                UpdatePortraitLabels();
                SetStatus(en => I18n.T(en, $"已应用抠图：{name}", $"Applied cutout: {name}"));
                Schedule();
                return true;
            };
            if (!_cutoutGuard.CompleteLoad(binding))
            {
                view.DisposePortrait();
                return;
            }
            if (_studioViews.TryGetValue(template.Id, out var environment)) view.UseEnvironment(environment);
            _activeCutoutView = view;
            view.Edited += MarkEdited;
            view.SetInspectorVisible(!_focusMode);
            _cutoutHost.Children.Add(view);
            if (_studioEntrance == revision && UiTheme.AllowMotion()) _toolMotion.Enter(view.Toolbar, view);
            _studioEntrance = null;
            if (referenceRevision != _revision) _ = RefreshReferenceAsync(view, BuildSnapshot(template), _revision);
        }
        catch (Exception ex)
        {
            if (_closed || revision != _cutoutRevision) return;
            _cutoutGuard.Reset();
            SwitchTabCore(PreviewTab.Cards);
            string msg = ex.GetBaseException().Message;
            SetStatus(en => I18n.T(en, $"无法打开钢笔蒙版：{msg}", $"Unable to open pen mask: {msg}"));
        }
    }

    private void UpdateTabButtonsStyle()
    {
        foreach (var tab in Enum.GetValues<PreviewTab>())
            _theme.StyleWorkspaceTab(TabButton(tab), tab == _activeTab);
    }

    private Control BuildTopBar()
    {
        _brandTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _brandBadge = new Border { CornerRadius = UiMetrics.Field, Padding = new Thickness(7, 2), VerticalAlignment = VerticalAlignment.Center, Child = _brandBadgeText };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { _appMark,
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _editionLine, _brandTitle } }, _brandBadge } };
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemSpacing = 5,
            LineSpacing = 5,
            Children = { _projectButton, _helpButton, _langBtn, _themeBtn, MakeDivider(), _libraryBtn, _exportCfgBtn, _importCfgBtn, MakeDivider(), _png, _psd, _exportBoth, _advancedExport }
        };
        var mainRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, Margin = new Thickness(12, 5) };
        mainRow.Children.Add(brand);
        Grid.SetColumn(actions, 1);
        mainRow.Children.Add(actions);

        _templateSwitchBox = new Border { CornerRadius = UiMetrics.Selector, Padding = new Thickness(2), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Child = BuildTemplateStrip() };
        _templateBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 3, 10, 4), Child = _templateSwitchBox };
        _topbar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = new StackPanel { Children = { mainRow, _registration, _templateBar } } };
        return _topbar;
    }

    private Control BuildWorkspace()
    {
        foreach (var b in new[] { _importBgBtn, _importBackImgBtn, _importCustomLogoBtn, _clearPortraitBtn, _resetPortraitBtn, _cutoutSideBtn })
            b.HorizontalAlignment = HorizontalAlignment.Stretch;

        // Card 1: Media Import (v1.6-aligned: dual skinpass dropzones + scale + Alpha levels + back image/silhouette)
        _portraitDropHost = _theme.MakeDropzoneButtonHost(_importPortraitBtn);
        _genericMediaControls = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                _portraitDropHost,
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6,
                    Children = { _importBgBtn, _clearBgBtn, _importCustomLogoBtn, _clearPortraitBtn } }
            }
        };
        _genericBackDropHost = _theme.MakeDropzoneButtonHost(_importBackImgBtn);
        var backHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4) };
        backHeader.Children.Add(_genericBackTitle);
        Grid.SetColumn(_clearBackImgBtn, 1);
        backHeader.Children.Add(_clearBackImgBtn);
        _genericBackUpload = new StackPanel { Spacing = 6, Children = { backHeader, _genericBackDropHost } };
        _genericActionButtons = TwoCol(_resetPortraitBtn, _cutoutSideBtn);
        _portraitEditor = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                SliderField(I18n.ScaleLabel, _portraitScale, v => $"{Math.Round(v * 100)}%"),
                TwoCol(NumberInput(I18n.OffsetX, _portraitX), NumberInput(I18n.OffsetY, _portraitY)),
                SliderField(en => I18n.T(en, "旋转 (°)", "Rotate (°)"), _portraitRotSlider, v => $"{Math.Round(v)}°"),
                TwoCol(_flipHBtn, _flipVBtn),
                _genericActionButtons,
                _alphaLevels,
                _alphaParamsBox,
            }
        };
        var mediaBody = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                _skinpassUploadBox,
                _genericMediaControls,
                _assetActions,
                _thumbnails,
                _cutoutEditingHint,
                _portraitEditor,
                _genericBackUpload,
                _backImgOpacityField,
                _backImgTransformSection,
                _backSilSection
            }
        };

        // Card 2: Theme Colors (1:1 v1.6 layout: header + inline Solid checkbox + template-specific colors/bars/gradients!)
        var solidWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _solidColor } };
        RebuildGradientSwatches();
        var themeBody = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                TwoCol(ColorField(en => I18n.T(en, "顶部色", "Top Color"), _color), ColorField(en => I18n.T(en, "底部色", "Bottom Color"), _colorBottom)),
                _gradientSwatchesPanel,
                _ramBinaryColorsBox,
                _pass1BarcodeField,
                _eliteStripField,
                _passColorsSection,
                _as25ColorsField,
                _skinpassFields,
                _hangtagBackColors,
                _floppyShutterField,
                _badgeSection,
                _nameplateColorSection,
                _endfieldSection
            }
        };

        // Card 3: Text Content (1:1 v1.6 layout: identity, barcode, template text, brand/faction logos!)
        var textBody = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                TwoCol(_chineseNameField, _englishNameField),
                TwoCol(Field(en => I18n.T(en, "异格副名（可选）", "Alter Sub-name"), _alter), Field(I18n.BadgeNo, _number)),
                TwoCol(Field(I18n.ClassLabel, _classSelect), Field(I18n.CodeText, _code)),
                _barcodeField,
                _zhScaleField,
                _textScaleField,
                _signatureRow,
                _floppySigTransforms,
                _cardFields,
                _hangtagTextFields,
                _nameplateTextFields,
                _pass2BackTextSection,
                _brandSection,
                _factionSection,
                _logoTransformSection
            }
        };

        var advancedActions = SectionActions(Group.Advanced);
        advancedActions.HorizontalAlignment = HorizontalAlignment.Right;
        advancedActions.VerticalAlignment = VerticalAlignment.Top;
        advancedActions.Margin = new Thickness(0, 13, 44, 0);
        var advancedRow = new Grid { Children = { _advancedExpander, advancedActions } };
        _advancedCard = new Border { BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Card, Padding = new Thickness(11, 8), Child = advancedRow };
        _sectionCards.Add(_advancedCard);

        var sidebarStack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(14, 14, 10, 14),
            Children =
            {
                SectionCard(Group.Media, en => I18n.T(en, "素材导入", "Media Assets"), mediaBody),
                SectionCard(Group.Colors, en => I18n.T(en, "🎨 主题配色", "🎨 Theme Colors"), themeBody, solidWrap),
                SectionCard(Group.Text, en => I18n.T(en, "T 文字内容", "T Text Content"), textBody),
                _advancedCard
            }
        };

        _sidebarScroll.Scroll.IsNumericField = _numbers.ContainsKey;
        _sidebarScroll.Content = sidebarStack;
        _sidebarPanel = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = SidebarContent()
        };

        // Preview Tabs Bar (v1.6 parity: tabs left + mode pills + hint + [- % +] [Fit] right)
        var tabButtons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            ItemSpacing = 5,
            LineSpacing = 4,
            Children = { _toggleSidebar, _tabCardsBtn, _tabPromoBtn, _tab3dBtn, _tabLayersBtn, _tabCutoutBtn }
        };
        _modePillsBox.Child = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 2,
            Children = { _modeCanvasBtn, _modeFrontBtn, _modeBackBtn, _modeLogoBtn, _modeSnapBtn, _modeRulerBtn, _guideManager, _modeClearGuidesBtn }
        };
        _zoomPill = new Button { Focusable = false, Padding = new Thickness(7, 3), VerticalAlignment = VerticalAlignment.Center, Content = _zoomReadout };
        _zoomPill.Click += (_, _) => EditorMenus.Zoom(_zoomPill, _english, _stageZoomTransform.ScaleX, 15, 400,
            scale => { ZoomViewportBy(scale / _stageZoomTransform.ScaleX); _stageOuter.Focus(); });
        var zoomControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _zoomOutBtn, _zoomPill, _zoomInBtn, _resetViewBtn }
        };
        _canvasTools = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemSpacing = 8,
            LineSpacing = 4,
            Children = { _modePillsBox,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _undoCanvas, _redoCanvas, _historyButton } },
                _stageHint, zoomControls }
        };
        var tabsGrid = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 6 };
        tabsGrid.Children.Add(tabButtons);
        tabsGrid.Children.Add(_tabLine);
        var viewActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _viewButton, _workspaceMenu } };
        Grid.SetColumn(viewActions, 1);
        tabsGrid.Children.Add(viewActions);
        Grid.SetRow(_canvasTools, 1);
        Grid.SetColumnSpan(_canvasTools, 2);
        tabsGrid.Children.Add(_canvasTools);
        tabsGrid.SizeChanged += (_, _) => UpdateCanvasHints();
        _tabsBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 4), Child = tabsGrid };

        // Cards inline tab — COMPACT centered side-by-side cards (28px gap, matching v1.6 Image 3!)
        _frontCardBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Toolbar, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = _frontStage };
        _backCardBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Toolbar, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = _backStage };
        _frontLabelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 22), Children = { _frontCardLabel, _frontCardTag } };
        _frontFrame.Children.Add(_frontLabelRow);
        Grid.SetRow(_frontCardBorder, 1);
        _frontFrame.Children.Add(_frontCardBorder);
        _backCardLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _backCardLabel.Margin = new Thickness(0, 0, 0, 22);
        _backFrame.Children.Add(_backCardLabel);
        Grid.SetRow(_backCardBorder, 1);
        _backFrame.Children.Add(_backCardBorder);
        _faces.Children.Add(_frontFrame);
        _faces.Children.Add(_backFrame);

        _previewErrorBanner.Child = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _previewErrorText, _previewRetryBtn, _previewRelocateBtn, _previewRemovePortraitBtn }
        };

        _stageOuter = new Border { Padding = new Thickness(32), Background = Brushes.Transparent, ClipToBounds = true, Focusable = true, FocusAdorner = null, Child = _faces };
        _cardsHost.Children.Add(_stageOuter);
        _cardsHost.Children.Add(_overlay);
        ConfigureCanvasView();
        _cardsHost.Children.Add(_previewErrorBanner);
        ConfigureSampler();

        // Unified inline stage container (swaps views with ZERO popup windows!)
        var stageStack = new Grid();
        stageStack.Children.Add(_cardsHost);
        stageStack.Children.Add(_promoView);
        stageStack.Children.Add(_acrylic3DView);
        stageStack.Children.Add(_layersView);
        stageStack.Children.Add(_cutoutHost);

        var previewGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        previewGrid.Children.Add(_tabsBar);
        Grid.SetRow(stageStack, 1);
        previewGrid.Children.Add(stageStack);
        _previewArea = new Border { Child = previewGrid };

        var ws = new Grid { ColumnDefinitions = new ColumnDefinitions("368,*") };
        ws.Children.Add(_sidebarPanel);
        Grid.SetColumn(_previewArea, 1);
        ws.Children.Add(_previewArea);
        ConfigureSidebar(ws);
        return ws;
    }

    private Control BuildStatusBar()
    {
        _statusDot = new Border { Width = 6, Height = 6, CornerRadius = UiMetrics.Circle, VerticalAlignment = VerticalAlignment.Center };
        var left = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_status, 1);
        left.Children.Add(_statusDot);
        left.Children.Add(_status);
        _dirText.HorizontalAlignment = HorizontalAlignment.Right;
        ToolTip.SetTip(_dirText, _paths.FallbackReason ?? _paths.UserData);
        var strip = ProjectStrip();
        var g = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 16, Margin = new Thickness(14, 0) };
        g.Children.Add(ActivityArea(left));
        Grid.SetColumn(_position, 1);
        g.Children.Add(_position);
        Grid.SetColumn(strip, 2);
        g.Children.Add(strip);
        Grid.SetColumn(_dirText, 3);
        g.Children.Add(_dirText);
        g.SizeChanged += (_, _) =>
        {
            _dirText.MaxWidth = g.Bounds.Width >= 1120 ? 320 : 105;
            _projectLabel.MaxWidth = g.Bounds.Width < 1000 ? 90 : 172;
        };
        _statusBar = new Border { Height = 26, BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
        return _statusBar;
    }

    private Border MakeDivider()
    {
        var d = new Border { Width = 1, Height = 18, Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        _dividers.Add(d);
        return d;
    }

    private Border SectionCard(Group group, Func<bool, string> titleText, Control body, Control? headerRight = null)
    {
        var title = new TextBlock { Text = titleText(_english), FontSize = UiTypography.Section, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        _sectionTitles.Add((title, titleText));
        var toggle = GroupButton(group, title, body);
        var header = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 3, Children = { toggle } };
        if (headerRight != null)
        {
            Grid.SetColumn(headerRight, 1);
            header.Children.Add(headerRight);
        }
        var actions = SectionActions(group);
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);
        var band = new Border { Child = header };
        _sectionHeaders.Add(band);
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = UiMetrics.Card,
            Padding = UiMetrics.SectionPadding,
            Child = new StackPanel { Spacing = 8, Children = { band, body } }
        };
        _sectionCards.Add(card);
        return card;
    }

    private Grid InlineToggleRow(Func<bool, string> labelText, CheckBox box)
    {
        var lbl = new TextBlock { Text = labelText(_english), FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center };
        _labels.Add((lbl, labelText));
        RegisterField(lbl, box);
        box.Content = null;
        box.VerticalAlignment = VerticalAlignment.Center;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        g.Children.Add(lbl);
        Grid.SetColumn(box, 1);
        g.Children.Add(box);
        return g;
    }

    private Grid BinaryColorRow(Func<bool, string> labelText, Func<string> getHex, Action<string> setHex)
    {
        var lbl = new TextBlock { Text = labelText(_english), FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center };
        _labels.Add((lbl, labelText));
        var whiteBtn = new Button { Content = I18n.T(_english, "白色", "White") };
        var blackBtn = new Button { Content = I18n.T(_english, "黑色", "Black") };
        var pillWrap = new Border
        {
            CornerRadius = UiMetrics.Toolbar,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { whiteBtn, blackBtn } }
        };
        _binaryPills.Add((pillWrap, whiteBtn, blackBtn, getHex));
        RegisterField(lbl, pillWrap);
        whiteBtn.Click += (_, _) => { setHex("#ffffff"); UpdateBinaryPillsStyle(); };
        blackBtn.Click += (_, _) => { setHex("#000000"); UpdateBinaryPillsStyle(); };

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        g.Children.Add(lbl);
        Grid.SetColumn(pillWrap, 1);
        g.Children.Add(pillWrap);
        return g;
    }

    private void UpdateBinaryPillsStyle()
    {
        foreach (var (wrap, whiteBtn, blackBtn, getHex) in _binaryPills)
        {
            bool isWhite = string.Equals(getHex(), "#ffffff", StringComparison.OrdinalIgnoreCase);
            wrap.Background = _theme.InputBg;
            wrap.BorderBrush = _theme.Border;
            whiteBtn.Content = I18n.T(_english, "白色", "White");
            blackBtn.Content = I18n.T(_english, "黑色", "Black");
            _theme.StyleBinary(whiteBtn, isWhite);
            _theme.StyleBinary(blackBtn, !isWhite);
        }
    }

    private void WireImageDragDrop(Border target, Func<string, Task> import)
    {
        string? ImagePath(DragEventArgs e)
        {
            if (target.Child is not Button { IsEffectivelyEnabled: true }) return null;
            var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
            return Path.GetExtension(path)?.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".psd" ? path : null;
        }

        DragDrop.SetAllowDrop(target, true);
        target.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            bool valid = ImagePath(e) != null;
            e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            _theme.StyleDropzone(target, valid);
            e.Handled = true;
        });
        target.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _theme.StyleDropzone(target));
        target.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            _theme.StyleDropzone(target);
            if (ImagePath(e) is { } path) await import(path);
        });
    }

    private async Task HandleDroppedBackImageAsync(string path, SlotImportTicket? preReservedTicket = null)
    {
        var template = _selectedTemplate;
        if (template is null || !SupportsBackImage(template.Id)) return;
        string templateId = template.Id;
        var ticket = preReservedTicket ?? _importCoordinator.BeginRequest(ImportSlotKind.BackImage);
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".psd")) return;
            var (media, natW, natH) = await Task.Run(() =>
            {
                if (ext == ".psd")
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536);
                    var flat = PsdReader.ReadFlattened(fs);
                    using var ms = new MemoryStream();
                    PngExport.Write(ms, flat, 300);
                    ms.Position = 0;
                    return (ImmutableMediaBytes.FromStream(ms), flat.Width, flat.Height);
                }
                var loaded = ImmutableMediaBytes.FromFile(path);
                var size = ProjectMediaValidator.ValidateRaster(loaded);
                return (loaded, size.Width, size.Height);
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                return;
            ProtectPath(path);
            _backImgMedia = media;
            _backDimensionsAssetId = media.AssetId;
            _backWidth = natW;
            _backHeight = natH;
            string fn = Path.GetFileName(path);
            _backImgFileName = fn;
            RememberAsset(path, ImportSlotKind.BackImage, media);
            ClearBackProxy();
            ClearBackDragLayers();
            UpdatePortraitLabels();
            SetStatus(en => I18n.T(en, $"已加载背面图：{fn}", $"Loaded back image: {fn}"));
            Schedule();
        }
        catch (Exception ex)
        {
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                return;
            string msg = ex.GetBaseException().Message;
            SetStatus(en => I18n.T(en, $"背面图加载失败：{msg}", $"Failed to load back image: {msg}"));
        }
    }

    private void WireFileDragDrop(Border target)
    {
        // Canvas drops highlight the active template's front slot. Direct drops
        // always highlight the actual host, including the separate skinpass host.
        Border FrontHost() => target != _stageOuter ? target :
            _skinpassUploadBox.IsVisible ? _skinpassFrontDropHost : _portraitDropHost;
        bool Enabled() => target == _stageOuter || target.Child is Button { IsEffectivelyEnabled: true };

        DragDrop.SetAllowDrop(target, true);
        target.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var first = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
            string? local = first?.TryGetLocalPath();
            string ext = string.IsNullOrWhiteSpace(local) ? "" : Path.GetExtension(local).ToLowerInvariant();
            bool valid = Enabled() && (ext is ".akmt" or ".zip" or ".tfproj" || first is IStorageFile file && CutoutStudioView.IsSupported(file.Name)
                && (_activeTab == PreviewTab.Cutout ? _activeCutoutView is { IsBusy: false } : local is not null));
            e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            _theme.StyleDropzone(FrontHost(), valid);
            e.Handled = true;
        });
        target.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _theme.StyleDropzone(FrontHost()));
        target.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            _theme.StyleDropzone(FrontHost());
            if (!Enabled()) return;
            var first = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
            if (_activeTab == PreviewTab.Cutout && first is IStorageFile file && CutoutStudioView.IsSupported(file.Name))
            {
                if (_activeCutoutView is { } view) await view.LoadAsync(file);
                return;
            }
            if (first?.TryGetLocalPath() is { } local) await HandleDroppedFileAsync(local);
        });
    }

    private void WireCanvasInteractions()
    {
        // Recompute overlay card rectangles whenever layout changes (keeps rulers & 8-handle box locked pixel-accurately)
        _stageOuter.PointerExited += (_, _) => _position.Text = "";
        _stageOuter.SizeChanged += (_, _) => UpdateCardFitSize();
        _stageOuter.LayoutUpdated += (_, _) => SyncOverlay(force: false);

        // Unified PS-grade pointer & wheel handler in FIXED _stageOuter space (ZERO self-feedback jitter!)
        _stageOuter.PointerPressed += (_, e) =>
        {
            // Always pull keyboard focus off toolbar/sidebar buttons/inputs onto the canvas so Space pans immediately!
            _stageOuter.Focus();
            var props = e.GetCurrentPoint(_stageOuter).Properties;
            var vp = e.GetPosition(_stageOuter);

            // Space+Left (Hand tool) or Middle-mouse ALWAYS pans the canvas independently of portrait selection!
            if (_spacePressed || props.IsMiddleButtonPressed)
            {
                _panningStage = true;
                _panStartUi = vp;
                _panStartX = _stagePanTransform.X;
                _panStartY = _stagePanTransform.Y;
                _stageOuter.Cursor = new Cursor(StandardCursorType.SizeAll);
                CaptureStagePointer(e.Pointer);
                e.Handled = true;
                return;
            }

            if (props.IsRightButtonPressed && !_spacePressed && !LayoutBusy)
            {
                SyncOverlay();
                bool back = _overlay.HasBackCard && _overlay.BackCardRect.Contains(vp);
                bool front = _frontFrame.IsVisible && _overlay.FrontCardRect.Contains(vp);
                if ((front || back) && HitsLogo(vp, back))
                {
                    _logoOnBack = back;
                    SelectStage(StageSelection.Logo);
                }
                else if (front && HasActivePortrait) SelectStage(StageSelection.FrontPortrait);
                else if (back && HasBackImage) SelectStage(StageSelection.BackPortrait);
                else SelectStage(StageSelection.None);
                e.Handled = true;
                ShowSelectionMenu(_stageOuter);
                return;
            }
            if (!props.IsLeftButtonPressed) return;
            SyncOverlay();

            _overlay.IgnoreGuideHits = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            var (handle, guide) = _overlay.HitTest(vp);
            if (handle == TransformHandle.RulerTop || handle == TransformHandle.RulerLeft)
            {
                bool horiz = handle == TransformHandle.RulerTop;
                _guideOnBack = _overlay.IsOnBack(vp);
                var docPt = _overlay.ViewToDoc(vp, _guideOnBack);
                var ng = new GuideLine(horiz, horiz ? docPt.Y : docPt.X);
                _overlay.Guides.Add(ng);
                _modeClearGuidesBtn.IsVisible = true;
                _activeHandle = horiz ? TransformHandle.GuideH : TransformHandle.GuideV;
                _activeGuide = ng;
                CaptureStagePointer(e.Pointer);
                e.Handled = true;
                SyncOverlay();
                return;
            }
            if ((handle == TransformHandle.GuideH || handle == TransformHandle.GuideV) && guide is not null)
            {
                var now = DateTime.UtcNow;
                if (guide == _lastGuideClickTarget && (now - _lastGuideClickUtc).TotalMilliseconds < 350)
                {
                    _overlay.Guides.Remove(guide);
                    CommitGuides();
                    SyncOverlay();
                    e.Handled = true;
                    return;
                }
                _lastGuideClickTarget = guide;
                _lastGuideClickUtc = now;
                _activeHandle = handle;
                _activeGuide = guide;
                _guideOnBack = _overlay.IsOnBack(vp);
                CaptureStagePointer(e.Pointer);
                e.Handled = true;
                return;
            }

            bool onBack = _overlay.HasBackCard && _overlay.BackCardRect.Contains(vp);
            bool onFront = _frontFrame.IsVisible && _overlay.FrontCardRect.Contains(vp);
            if (e.ClickCount == 2 && CanPair && (onBack || onFront) && handle is TransformHandle.None or TransformHandle.Body)
            {
                SetFace(_face != CanvasFace.Both ? CanvasFace.Both : onBack ? CanvasFace.Back : CanvasFace.Front);
                e.Handled = true;
                return;
            }
            var hitLogo = (onBack || onFront) && HitsLogo(vp, onBack);
            bool onOtherCard = (onBack || onFront) && _stageBounds is { } current && current.OnBackCard != onBack;
            if (handle == TransformHandle.Body && (onOtherCard || hitLogo && _stageSelection != StageSelection.Logo))
                handle = TransformHandle.None;

            _pendingSelectDrag = false;
            if (handle == TransformHandle.None)
            {
                if (hitLogo) _logoOnBack = onBack;
                var nextSel = hitLogo ? StageSelection.Logo :
                    onBack && HasBackImage ? StageSelection.BackPortrait :
                    onFront && HasActivePortrait ? StageSelection.FrontPortrait : StageSelection.None;
                SelectStage(nextSel);
                if (nextSel == StageSelection.None || _stageBounds is null)
                {
                    e.Handled = onFront || onBack;
                    return;
                }
                // Item 12: First press on an unselected element selects it AND arms a thresholded immediate drag!
                handle = TransformHandle.Body;
                _pendingSelectDrag = true;
            }

            if (_stageBounds is not { } bounds || _selectedTemplate is null) return;
            RecordComposition();
            _activeHandle = handle;
            _dragStartUi = vp;
            _dragMoved = false;
            _dragStartRevision = _revision;
            var (x, y, scale) = StageFields();
            _dragStartX = StageOffset(x);
            _dragStartY = StageOffset(y);
            _dragStartScale = scale.Value;
            _dragStartScaleX = _portraitScaleX;
            _dragStartScaleY = _portraitScaleY;
            _dragStartRot = _overlay.PortraitRotationDeg;
            _dragStartW = bounds.Width;
            _dragStartH = bounds.Height;
            _dragOffsetScaleX = bounds.OffsetScaleX;
            _dragOffsetScaleY = bounds.OffsetScaleY;
            var (corners, _, center, _, sx, sy) = _overlay.GetBoxPoints();
            _dragHalfExtent = new(corners.Max(c => Math.Abs(c.X - center.X)) / sx,
                corners.Max(c => Math.Abs(c.Y - center.Y)) / sy);
            _dragStartDocCenter = _overlay.ViewToDoc(center, bounds.OnBackCard);
            _dragPivotDoc = _dragStartDocCenter;
            if (_stageSelection == StageSelection.Logo && GetLogoGeometry(_logoOnBack) is { } logo)
                _dragPivotDoc = new Point(logo.PivotX + _dragStartX * bounds.OffsetScaleX,
                    logo.PivotY + _dragStartY * bounds.OffsetScaleY);
            if (IsPortraitGesture && handle != TransformHandle.Rotate)
            {
                var placement = GetFrontPlacement(_selectedTemplate);
                bool bottom = placement.Bottom || placement.PortraitBox is null &&
                    (placement.TemplateId == "elite" || placement.TemplateId.StartsWith("ext:", StringComparison.Ordinal));
                if (bottom)
                    _dragPivotDoc = _dragPivotDoc.WithY(_dragPivotDoc.Y + bounds.Height / (2 * Math.Max(.05, _portraitScaleY)));
            }
            var pivotView = _overlay.DocToView(_dragPivotDoc.X, _dragPivotDoc.Y, bounds.OnBackCard);
            _dragCenterViewX = pivotView.X;
            _dragCenterViewY = pivotView.Y;
            _dragStartAngleRad = Math.Atan2(vp.Y - pivotView.Y, vp.X - pivotView.X);
            _dragStartDist = Math.Max(4, Math.Sqrt((vp.X - pivotView.X) * (vp.X - pivotView.X) + (vp.Y - pivotView.Y) * (vp.Y - pivotView.Y)));
            double startRad = -_dragStartRot * Math.PI / 180.0;
            double sdx = vp.X - center.X, sdy = vp.Y - center.Y;
            _dragStartLocalAbsX = Math.Max(4, Math.Abs(sdx * Math.Cos(startRad) - sdy * Math.Sin(startRad)));
            _dragStartLocalAbsY = Math.Max(4, Math.Abs(sdx * Math.Sin(startRad) + sdy * Math.Cos(startRad)));
            _dragHandleDoc = GetDragHandleDocumentPoint(bounds.OnBackCard);
            if (IsPortraitGesture && (_portraitProxyBmp is null || !_dragLayersCurrent))
                _ = PrepareDragPreviewAsync(BuildSnapshot(_selectedTemplate), _revision);
            else if (IsBackPortraitGesture && (_backProxyBmp is null || !_backDragLayersCurrent))
                _ = PrepareBackDragPreviewAsync(BuildSnapshot(_selectedTemplate), _revision);
            CaptureStagePointer(e.Pointer);
            e.Handled = true;
        };

        // A pointer can report several positions before the compositor draws. Keep only
        // the newest sample, without retaining routed events or interpolating past release.
        (Point Position, KeyModifiers Modifiers, TemplateDefinition? Template, StageSelection Selection)? pending = null;
        bool frameRequested = false;
        Point? lastMove = null;
        void OnStageFrame(TimeSpan _)
        {
            frameRequested = false;
            FlushStageMove();
        }

        void FlushStageMove()
        {
            if (pending is not { } move) return;
            pending = null;
            if (_closed || _activeTab != PreviewTab.Cards || !ReferenceEquals(move.Template, _selectedTemplate)
                || move.Selection != _stageSelection) return;
            var vp = move.Position;
            var modifiers = move.Modifiers;
            if (_panningStage)
            {
                _stagePanTransform.X = _panStartX + (vp.X - _panStartUi.X);
                _stagePanTransform.Y = _panStartY + (vp.Y - _panStartUi.Y);
                SyncOverlay(force: false);
                ReportPosition(vp);
                return;
            }

            if (!IsTransformGesture || _stageBounds is null || _overlay.TransformCardRect.Width <= 1) return;
            if (!_dragMoved)
                _revision++;
            _dragMoved = true;
            bool shift = modifiers.HasFlag(KeyModifiers.Shift);
            bool bypass = modifiers.HasFlag(KeyModifiers.Control);
            _overlay.ActiveSnapH = _overlay.ActiveSnapV = null;
            double pxPerDocX = _overlay.TransformCardRect.Width / Math.Max(1, _overlay.DocW);
            double pxPerDocY = _overlay.TransformCardRect.Height / Math.Max(1, _overlay.DocH);

            if (_activeHandle == TransformHandle.Body)
            {
                var (x, y, _) = StageFields();
                var delta = new Vector((vp.X - _dragStartUi.X) / pxPerDocX,
                    (vp.Y - _dragStartUi.Y) / pxPerDocY);
                var candidate = _dragStartDocCenter + delta;
                var snapped = ApplyMagneticSnap(candidate, pxPerDocX, pxPerDocY, bypass);
                _suppressSchedule = true;
                x.Text = StageNumber(_dragStartX + (snapped.X - _dragStartDocCenter.X) / _dragOffsetScaleX);
                y.Text = StageNumber(_dragStartY + (snapped.Y - _dragStartDocCenter.Y) / _dragOffsetScaleY);
                _suppressSchedule = false;
            }
            else if (_activeHandle == TransformHandle.Rotate)
            {
                double curAngle = Math.Atan2(vp.Y - _dragCenterViewY, vp.X - _dragCenterViewX);
                double deg = _dragStartRot + (curAngle - _dragStartAngleRad) * 180.0 / Math.PI;
                if (shift && IsPortraitGesture) deg = Math.Round(deg / 15.0) * 15.0;
                while (deg > 180) deg -= 360;
                while (deg < -180) deg += 360;
                _suppressSchedule = true;
                if (IsPortraitGesture) _portraitRotSlider.Value = deg;
                else _logoRot.Text = StageNumber(deg);
                _suppressSchedule = false;
            }
            else
            {
                // Corner / edge handle scaling: uniform proportional by default; Shift = free non-uniform stretch!
                double dx = vp.X - _dragCenterViewX;
                double dy = vp.Y - _dragCenterViewY;
                if (shift && IsPortraitGesture)
                {
                    var center = _overlay.DocToView(_dragStartDocCenter.X, _dragStartDocCenter.Y);
                    dx = vp.X - center.X;
                    dy = vp.Y - center.Y;
                    double rad = -_dragStartRot * Math.PI / 180.0;
                    double lx = dx * Math.Cos(rad) - dy * Math.Sin(rad);
                    double ly = dx * Math.Sin(rad) + dy * Math.Cos(rad);
                    if (_activeHandle is TransformHandle.Left or TransformHandle.Right or TransformHandle.TopLeft or TransformHandle.TopRight or TransformHandle.BottomLeft or TransformHandle.BottomRight)
                        _portraitScaleX = (float)Math.Clamp(_dragStartScaleX * (Math.Abs(lx) / _dragStartLocalAbsX), 0.1, 8.0);
                    if (_activeHandle is TransformHandle.Top or TransformHandle.Bottom or TransformHandle.TopLeft or TransformHandle.TopRight or TransformHandle.BottomLeft or TransformHandle.BottomRight)
                        _portraitScaleY = (float)Math.Clamp(_dragStartScaleY * (Math.Abs(ly) / _dragStartLocalAbsY), 0.1, 8.0);
                }
                else
                {
                    double curDist = Math.Max(4, Math.Sqrt(dx * dx + dy * dy));
                    double factor = curDist / _dragStartDist;
                    _suppressSchedule = true;
                    var (_, _, scale) = StageFields();
                    factor = SnapScale(factor, pxPerDocX, pxPerDocY, scale, bypass);
                    scale.Value = Math.Clamp(_dragStartScale * factor, scale.Minimum, scale.Maximum);
                    _suppressSchedule = false;
                    if (IsPortraitGesture) UpdatePortraitLabels();
                }
            }
            if ((IsPortraitGesture && _dragLayersCurrent) || (IsBackPortraitGesture && _backDragLayersCurrent))
                SyncStage(force: true, movingPortrait: true);
            else if (IsPortraitGesture)
                SchedulePortraitTransform();
            else if (IsBackPortraitGesture)
                ScheduleBackPortraitTransform();
            else
            {
                if (_stageSelection == StageSelection.Logo) QueuePreferences();
                Schedule();
            }
            UpdateTransformReadout(vp);
            ReportPosition(vp);
        }

        _stageOuter.PointerMoved += (_, e) =>
        {
            var vp = e.GetPosition(_stageOuter);
            if (_panningStage || IsTransformGesture)
            {
                if (e.Pointer != _stagePointer) return;
                e.Handled = true;
                if (!_panningStage && _pendingSelectDrag)
                {
                    var delta = vp - _dragStartUi;
                    if (delta.X * delta.X + delta.Y * delta.Y < 12.25) return;
                    _pendingSelectDrag = false;
                }
                // Free stretch and proportional scale update different fields.
                if (pending is { } old && old.Modifiers != e.KeyModifiers) FlushStageMove();
                lastMove = vp;
                pending = (vp, e.KeyModifiers, _selectedTemplate, _stageSelection);
                if (!frameRequested)
                {
                    frameRequested = true;
                    RequestAnimationFrame(OnStageFrame);
                }
                return;
            }

            ReportPosition(vp);
            if (_activeHandle is TransformHandle.GuideH or TransformHandle.GuideV && _activeGuide is not null)
            {
                var dp = _overlay.ViewToDoc(vp, _guideOnBack);
                _activeGuide.DocPos = _activeHandle == TransformHandle.GuideH ? dp.Y : dp.X;
                SyncOverlay();
                e.Handled = true;
                return;
            }

            if (!_spacePressed)
            {
                _overlay.IgnoreGuideHits = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                var (hoverHandle, _) = _overlay.HitTest(vp);
                _stageOuter.Cursor = _overlay.GetCursorFor(hoverHandle);
            }
        };

        _stageOuter.PointerReleased += (_, e) =>
        {
            if (_stagePointer != e.Pointer) return;
            if (lastMove is { } last && (_panningStage || IsTransformGesture))
            {
                var release = e.GetPosition(_stageOuter);
                if (release != last) pending = (release, e.KeyModifiers, _selectedTemplate, _stageSelection);
            }
            FlushStageMove();
            if (_panningStage)
            {
                _panningStage = false;
                _stageOuter.Cursor = _spacePressed ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
                e.Pointer.Capture(null);
                e.Handled = true;
                return;
            }
            if (_activeHandle is TransformHandle.GuideH or TransformHandle.GuideV && _activeGuide is not null)
            {
                // Dragged back onto/outside ruler strip deletes guide!
                if ((_activeHandle == TransformHandle.GuideH && _activeGuide.DocPos < 0) ||
                    (_activeHandle == TransformHandle.GuideV && _activeGuide.DocPos < 0))
                {
                    _overlay.Guides.Remove(_activeGuide);
                }
                _activeHandle = TransformHandle.None;
                _activeGuide = null;
                CommitGuides();
                e.Pointer.Capture(null);
                SyncOverlay();
                e.Handled = true;
                return;
            }
            if (_activeHandle != TransformHandle.None)
            {
                bool wasMoved = _dragMoved;
                _activeHandle = TransformHandle.None;
                _pendingSelectDrag = false;
                _overlay.ActiveSnapH = _overlay.ActiveSnapV = null;
                e.Pointer.Capture(null);
                SyncOverlay();
                if (wasMoved || _renderedRevision != _revision) ScheduleImmediate();
                e.Handled = true;
            }
        };
        _stageOuter.PointerCaptureLost += (_, _) =>
        {
            // Escape clears the handle before releasing capture, discarding the pending move.
            FlushStageMove();
            lastMove = null;
            _stagePointer = null;
            _transformInfo.IsVisible = false;
            UpdateQuickTools();
            bool finishTransform = IsTransformGesture;
            bool wasMoved = _dragMoved;
            _panningStage = false;
            _pendingSelectDrag = false;
            _activeHandle = TransformHandle.None;
            if (_activeGuide is not null) RestoreGuides(_guideSnapshot);
            _activeGuide = null;
            _overlay.ActiveSnapH = _overlay.ActiveSnapV = null;
            SyncOverlay();
            if (finishTransform && (wasMoved || _renderedRevision != _revision))
                ScheduleImmediate();
        };

        // PS-grade decoupled Wheel matrix (NEVER alters portrait scale!)
        _stageOuter.PointerWheelChanged += (_, e) =>
        {
            if (_activeTab != PreviewTab.Cards) return;
            if (_stagePointer != null || _navigator.Dragging) { e.Handled = true; return; }
            _position.Text = "";
            var mods = e.KeyModifiers;
            var delta = _canvasPrefs.ReverseWheel ? -e.Delta : e.Delta;
            bool horizontal = (mods & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
            if (!horizontal && (_canvasPrefs.WheelZoom ^ mods.HasFlag(KeyModifiers.Alt)) && delta.Y != 0)
            {
                var anchor = e.GetPosition(_stageOuter);
                SetViewportScale(_stageWheel.CanvasScale(_stageZoomTransform.ScaleX, delta.Y, .15, 4), anchor);
            }
            else
            {
                if (horizontal) delta = new Vector(delta.Y != 0 ? delta.Y : delta.X, 0);
                _stageWheel.Move(_stageOuter, new Vector(_stagePanTransform.X, _stagePanTransform.Y),
                    delta * 48, (position, _) =>
                    {
                        _stagePanTransform.X = position.X;
                        _stagePanTransform.Y = position.Y;
                        SyncOverlay(force: false);
                    }, WheelMotion.Direct(e));
            }
            e.Handled = true;
        };
    }

    private void CaptureStagePointer(IPointer pointer)
    {
        _stagePointer = pointer;
        UpdateQuickTools();
        pointer.Capture(_stageOuter);
    }

    private void CommitGuides()
    {
        _overlay.InvalidateVisual();
        _modeClearGuidesBtn.IsVisible = _overlay.Guides.Count > 0;
        var next = _overlay.Guides.Select(g => new CanvasGuide(!g.Horizontal, g.DocPos)).ToImmutableList();
        if (_guideSnapshot.SequenceEqual(next)) return;
        _guideSnapshot = next;
        _lastGuideClickTarget = null;
        RecordComposition();
    }

    private void RestoreGuides(ImmutableList<CanvasGuide> guides)
    {
        _overlay.InvalidateVisual();
        _guideSnapshot = guides;
        _overlay.Guides.Clear();
        _overlay.Guides.AddRange(guides.Select(g => new GuideLine(!g.Vertical, g.Position)));
        _lastGuideClickTarget = null;
        _modeClearGuidesBtn.IsVisible = guides.Count > 0;
    }

    private bool NudgeStage(Vector delta)
    {
        if (_stageSelection == StageSelection.None || _activeHandle != TransformHandle.None || _panningStage || !FaceVisible(SelectedBack) ||
            _draggingSlider is not null || _stageBounds is not { } bounds ||
            bounds.OffsetScaleX == 0 || bounds.OffsetScaleY == 0) return false;
        var (x, y, _) = StageFields();
        if (delta.X != 0) x.Text = StageNumber(StageOffset(x) + delta.X / bounds.OffsetScaleX);
        if (delta.Y != 0) y.Text = StageNumber(StageOffset(y) + delta.Y / bounds.OffsetScaleY);
        SyncOverlay();
        RecordComposition();
        return true;
    }

    private Point ApplyMagneticSnap(Point candidate, double pxPerDocX, double pxPerDocY, bool bypass)
    {
        var x = _snapping.Find(true, _overlay.DocW, pxPerDocX, _overlay.ShowRulers && !_overlay.GuideOptions.Hidden, _guideSnapshot, bypass,
            candidate.X, candidate.X - _dragHalfExtent.X, candidate.X + _dragHalfExtent.X);
        var y = _snapping.Find(false, _overlay.DocH, pxPerDocY, _overlay.ShowRulers && !_overlay.GuideOptions.Hidden, _guideSnapshot, bypass,
            candidate.Y, candidate.Y - _dragHalfExtent.Y, candidate.Y + _dragHalfExtent.Y);
        _overlay.ActiveSnapV = x.Target;
        _overlay.ActiveSnapH = y.Target;
        return new Point(candidate.X + x.Delta, candidate.Y + y.Delta);
    }

    private Point GetDragHandleDocumentPoint(bool onBack)
    {
        var (corners, mids, center, _, _, _) = _overlay.GetBoxPoints();
        Point view = _activeHandle switch
        {
            TransformHandle.TopLeft => corners[0], TransformHandle.TopRight => corners[1],
            TransformHandle.BottomRight => corners[2], TransformHandle.BottomLeft => corners[3],
            TransformHandle.Top => mids[0], TransformHandle.Right => mids[1],
            TransformHandle.Bottom => mids[2], TransformHandle.Left => mids[3],
            _ => center
        };
        return _overlay.ViewToDoc(view, onBack);
    }

    private double SnapScale(double factor, double pxPerDocX, double pxPerDocY, Slider scale, bool bypass)
    {
        var axis = _dragHandleDoc - _dragPivotDoc;
        var candidate = _dragPivotDoc + axis * factor;
        var x = _snapping.Find(true, _overlay.DocW, pxPerDocX, _overlay.ShowRulers && !_overlay.GuideOptions.Hidden, _guideSnapshot, bypass, candidate.X);
        var y = _snapping.Find(false, _overlay.DocH, pxPerDocY, _overlay.ShowRulers && !_overlay.GuideOptions.Hidden, _guideSnapshot, bypass, candidate.Y);
        var snap = CanvasSnapSettings.Scale(factor, scale.Minimum / _dragStartScale, scale.Maximum / _dragStartScale,
            axis.X, axis.Y, pxPerDocX, pxPerDocY, x, y);
        _overlay.ActiveSnapV = snap.Vertical;
        _overlay.ActiveSnapH = snap.Horizontal;
        return snap.Factor;
    }

    private void ZoomViewportBy(double factor, Point? anchorInStage = null)
    {
        _stageWheel.Stop();
        SetViewportScale(Math.Clamp(_stageZoomTransform.ScaleX * factor, .15, 4), anchorInStage);
    }

    private void SetViewportScale(double newScale, Point? anchorInStage)
    {
        double oldScale = _stageZoomTransform.ScaleX;
        if (newScale == oldScale) return;

        if (anchorInStage is { } a)
        {
            // The arranged stack can be half a device pixel off the viewport center.
            var pivot = _faces.Bounds.Center;
            double relX = a.X - pivot.X - _stagePanTransform.X;
            double relY = a.Y - pivot.Y - _stagePanTransform.Y;
            double ratio = newScale / oldScale;
            _stagePanTransform.X -= relX * (ratio - 1.0);
            _stagePanTransform.Y -= relY * (ratio - 1.0);
        }

        _stageZoomTransform.ScaleX = _stageZoomTransform.ScaleY = newScale;
        _zoomReadout.Text = $"{Math.Round(newScale * 100)}%";
        SyncOverlay();
    }

    private void UpdateCardFitSize()
    {
        if (_selectedTemplate is not { } tpl || _stageOuter.Bounds.Width < 100 || _stageOuter.Bounds.Height < 100) return;
        double availW = _stageOuter.Bounds.Width - 64;
        double availH = _stageOuter.Bounds.Height - 96; // Reserve room for card label row + breathing room
        int cols = _frontFrame.IsVisible && _backFrame.IsVisible ? 2 : 1;
        double perW = Math.Max(80, (availW - (cols == 2 ? 28 : 0)) / cols);
        double scale = Math.Min(perW / Math.Max(1, tpl.Width), availH / Math.Max(1, tpl.Height));
        double cw = Math.Max(60, tpl.Width * scale);
        double ch = Math.Max(60, tpl.Height * scale);
        _frontCardBorder.Width = cw;
        _frontCardBorder.Height = ch;
        _backCardBorder.Width = cw;
        _backCardBorder.Height = ch;
    }

    private bool HasBackImage => SupportsBackImage(_selectedTemplate?.Id) && !_backImgMedia.IsEmpty;

    private void SelectStage(StageSelection selection)
    {
        _stageSelection = selection;
        SyncOverlay();
        UpdateModePillsStyle();
        RevealProperties();
    }

    private (TextBox X, TextBox Y, Slider Scale) StageFields() => _stageSelection switch
    {
        StageSelection.BackPortrait => (_backImgX, _backImgY, _backImgScale),
        StageSelection.Logo when _selectedTemplate?.Id is "skinpass" or "hangtag" => (_brandX, _brandY, _brandScale),
        StageSelection.Logo => (_logoX, _logoY, _logoScale),
        _ => (_portraitX, _portraitY, _portraitScale)
    };

    private float StageOffset(TextBox box, float fallback = 0f)
    {
        if (float.TryParse(ParameterText(box), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
            float.TryParse(ParameterText(box), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return float.IsFinite(value) ? value : fallback;
        return fallback;
    }
    private static string StageNumber(double value) =>
        Math.Abs(value) < .0005 ? "0" : value.ToString("0.###", CultureInfo.InvariantCulture);

    private StageLogoGeometry? GetLogoGeometry(bool onBack)
    {
        foreach (var geometry in _stageLogos)
            if (geometry.Bounds.OnBackCard == onBack) return geometry;
        return null;
    }

    private (StageTransformBounds Bounds, double Rotation)? GetLogoBounds(bool onBack)
    {
        if (GetLogoGeometry(onBack) is not { } geometry) return null;
        var (x, y, scale) = _selectedTemplate?.Id is "skinpass" or "hangtag"
            ? (_brandX, _brandY, _brandScale) : (_logoX, _logoY, _logoScale);
        var placement = new ImagePlacement(StageOffset(x), StageOffset(y), (float)scale.Value);
        var bounds = StageElementPlacement.ComputeLogoRect(geometry, placement);
        if (!bounds.SupportsRotation) return (bounds, 0);

        float angle = StageOffset(_logoRot);
        float cx = geometry.PivotX + placement.X * bounds.OffsetScaleX;
        float cy = geometry.PivotY + placement.Y * bounds.OffsetScaleY;
        var rotation = Matrix.CreateRotation(angle * Math.PI / 180);
        var center = rotation.Transform(new Point(bounds.X + bounds.Width / 2 - cx, bounds.Y + bounds.Height / 2 - cy));
        return (bounds with { X = (float)(cx + center.X) - bounds.Width / 2,
            Y = (float)(cy + center.Y) - bounds.Height / 2 }, angle);
    }

    private bool HitsLogo(Point vp, bool onBack)
    {
        if (GetLogoBounds(onBack) is not { } logo) return false;
        var b = logo.Bounds;
        var point = _overlay.ViewToDoc(vp, onBack);
        var center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        var relative = Matrix.CreateRotation(-logo.Rotation * Math.PI / 180)
            .Transform(new Point(point.X - center.X, point.Y - center.Y));
        return Math.Abs(relative.X) <= b.Width / 2 && Math.Abs(relative.Y) <= b.Height / 2;
    }

    private (StageTransformBounds Bounds, double Rotation)? GetStageBounds(TemplateDefinition tpl)
    {
        switch (_stageSelection)
        {
            case StageSelection.FrontPortrait when HasActivePortrait && _portraitNatW > 0 && _portraitNatH > 0:
                return GetFrontBounds(tpl);
            case StageSelection.BackPortrait when HasBackImage:
                if (_backDimensionsAssetId != _backImgMedia.AssetId)
                {
                    _backDimensionsAssetId = _backImgMedia.AssetId;
                    using var stream = _backImgMedia.OpenReadStream();
                    using var codec = SkiaSharp.SKCodec.Create(stream);
                    _backWidth = codec?.Info.Width ?? 0;
                    _backHeight = codec?.Info.Height ?? 0;
                }
                return StageElementPlacement.ComputeBackPortraitRect(tpl, _backWidth, _backHeight,
                    (float)_backImgScale.Value, StageOffset(_backImgX), StageOffset(_backImgY)) is { } bounds ? (bounds, 0) : null;
            case StageSelection.Logo:
                return GetLogoBounds(_logoOnBack);
            default:
                return null;
        }
    }

    private PreviewPortraitPlacement GetFrontPlacement(TemplateDefinition template)
    {
        var placement = _dragPlacement?.TemplateId == template.Id
            ? _dragPlacement : StageElementPlacement.FrontPortrait(template);
        return _canvasAlignedPortraitRevision == _portraitAssetRev ? placement.CanvasAligned() : placement;
    }

    private (StageTransformBounds Bounds, double Rotation) GetFrontBounds(TemplateDefinition template)
    {
        var placement = GetFrontPlacement(template);
        double rotation = _portraitRotSlider.Value;
        var rect = placement.ComputeRect(_portraitNatW, _portraitNatH,
            (float)_portraitScale.Value, StageOffset(_portraitX), StageOffset(_portraitY), _portraitScaleX, _portraitScaleY,
            Math.Abs(rotation) > 0.01 || _portraitFlipH || _portraitFlipV);
        return (new(false, rect.X, rect.Y, rect.W, rect.H, placement.OffsetScaleX, placement.OffsetScaleY, true), rotation);
    }

    private void SyncOverlay(bool force = true) => SyncStage(force, movingPortrait: false);

    private void SyncStage(bool force, bool movingPortrait)
    {
        if (_selectedTemplate is not { } tpl || _activeTab != PreviewTab.Cards) return;
        _overlay.DocW = tpl.Width;
        _overlay.DocH = tpl.Height;
        var geometry = GetStageBounds(tpl);
        _stageBounds = geometry?.Bounds;
        bool onBack = _stageBounds?.OnBackCard == true;
        bool rotation = _stageBounds?.SupportsRotation == true;
        bool hasBack = _backFrame.IsVisible && _backCardBorder.Bounds.Width > 1;
        bool showBox = _stageBounds is { Width: > 0, Height: > 0 } && (onBack ? hasBack : _frontFrame.IsVisible);
        _overlay.ShowTransformBox = showBox;
        _overlay.TransformOnBackCard = onBack;
        _overlay.SupportsRotation = rotation;
        _overlay.HasBackCard = hasBack;

        var frontPt = _frontFrame.IsVisible ? _frontCardBorder.TranslatePoint(new Point(0, 0), _cardsHost) : null;
        Rect frontRect = frontPt is { } fp
            ? new Rect(fp.X, fp.Y, _frontCardBorder.Bounds.Width * _stageZoomTransform.ScaleX, _frontCardBorder.Bounds.Height * _stageZoomTransform.ScaleY)
            : default;
        Rect backRect = hasBack && _backCardBorder.TranslatePoint(new Point(0, 0), _cardsHost) is { } bp
            ? new Rect(bp.X, bp.Y, _backCardBorder.Bounds.Width * _stageZoomTransform.ScaleX, _backCardBorder.Bounds.Height * _stageZoomTransform.ScaleY)
            : default;

        double dx = _stageBounds?.X ?? 0, dy = _stageBounds?.Y ?? 0;
        double dw = _stageBounds?.Width ?? 0, dh = _stageBounds?.Height ?? 0;
        double rot = geometry?.Rotation ?? 0;
        var state = (frontRect, backRect, hasBack, showBox, _overlay.ShowRulers, dx, dy, dw, dh, rot,
            _stageZoomTransform.ScaleX, onBack, rotation);
        if (!force && state == _lastOverlayState) return;
        bool viewChanged = frontRect != _lastOverlayState.Front || backRect != _lastOverlayState.Back;
        _lastOverlayState = state;

        _overlay.FrontCardRect = frontRect;
        _overlay.BackCardRect = backRect;
        _overlay.PortraitDocX = dx;
        _overlay.PortraitDocY = dy;
        _overlay.PortraitDocW = dw;
        _overlay.PortraitDocH = dh;
        _overlay.PortraitRotationDeg = rot;
        _overlay.InvalidateVisual();
        if (_stagePointer is null) UpdateQuickTools();
        if (_navigatorHost.IsVisible && (!movingPortrait || viewChanged)) _navigator.InvalidateVisual();
        if (_frontStage.IsLiveDragActive || (movingPortrait && IsPortraitGesture))
            ShowLiveDragGhost(_stageSelection == StageSelection.FrontPortrait ? geometry : null);
        if (_backStage.IsLiveDragActive || (movingPortrait && IsBackPortraitGesture))
            ShowLiveBackDragGhost(_stageSelection == StageSelection.BackPortrait ? _stageBounds : null);
    }

    private void UpdateModePillsStyle()
    {
        _modePillsBox.Background = _theme.InputBg;
        _modePillsBox.BorderBrush = _theme.Border;
        _modeFrontBtn.IsEnabled = HasActivePortrait && _frontFrame.IsVisible;
        _modeBackBtn.IsVisible = _modeBackBtn.IsEnabled = HasBackImage && _backFrame.IsVisible;
        _modeLogoBtn.IsVisible = _stageLogos.Any(g => FaceVisible(g.Bounds.OnBackCard));
        StyleModePill(_modeCanvasBtn, _stageSelection == StageSelection.None);
        StyleModePill(_modeFrontBtn, _stageSelection == StageSelection.FrontPortrait);
        StyleModePill(_modeBackBtn, _stageSelection == StageSelection.BackPortrait);
        StyleModePill(_modeLogoBtn, _stageSelection == StageSelection.Logo);
        _modeSnapBtn.Content = CanvasInput.SnapLabel(_snapping, _english);
        StyleModePill(_modeSnapBtn, _snapping.Enabled);
        StyleModePill(_guideManager, _overlay.GuideOptions.Locked);
        _modeClearGuidesBtn.IsEnabled = !_overlay.GuideOptions.Locked;
        StyleModePill(_modeRulerBtn, _overlay.ShowRulers);
        _theme.StyleClearGuides(_modeClearGuidesBtn);
    }

    private void StyleModePill(Button b, bool active)
    {
        _theme.StyleMode(b, active);
    }

    private void UpdateFlipButtonsStyle()
    {
        _theme.StyleFlip(_flipHBtn, _portraitFlipH);
        _theme.StyleFlip(_flipVBtn, _portraitFlipV);
    }

    private void ResetStageCamera()
    {
        _stageWheel.Stop();
        _stagePanTransform.X = _stagePanTransform.Y = 0;
        _stageZoomTransform.ScaleX = _stageZoomTransform.ScaleY = 1;
        UpdatePortraitLabels();
        SyncOverlay();
    }

    private void ApplyTheme()
    {
        StopTabMotion();
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = _theme.Variant;

        if (_appearanceStyles != null)
        {
            Classes.Remove("tf-industrial");
            Styles.Remove(_appearanceStyles);
        }
        _appearanceStyles = _theme.InstallControlStyles(this);
        _activeCutoutView?.ApplyTheme(_theme);
        ApplyWorkspaceTheme();
        Background = _theme.Bg;
        _topbar.Background = _theme.Panel;
        _topbar.BorderBrush = _theme.Border;
        _templateBar.Background = _theme.TabsBg;
        _templateBar.BorderBrush = _theme.Border;
        _templateSwitchBox.Background = _theme.InputBg;
        _templateSwitchBox.BorderBrush = _theme.Border;
        _brandTitle.Foreground = _theme.Text;
        _brandBadge.Background = _theme.AccentTint;
        _brandBadge.BorderBrush = _theme.AccentTintBorder;
        _brandBadgeText.Foreground = _theme.Accent;

        _sidebarPanel.Background = _theme.Panel;
        _sidebarPanel.BorderBrush = _theme.Border;
        _tabsBar.Background = _theme.TabsBg;
        _tabsBar.BorderBrush = _theme.Border;
        _previewArea.Background = _theme.StageBg;
        _statusBar.Background = _theme.Panel;
        _statusBar.BorderBrush = _theme.Border;
        _statusDot.Background = _theme.Accent;
        _status.Foreground = _theme.Muted;
        _dirText.Foreground = _theme.Muted;
        _stageHint.Foreground = _theme.Muted;
        _cutoutEditingHint.Foreground = _theme.Accent;
        _zoomPill.Background = _theme.PanelAlt;
        _zoomPill.BorderBrush = _theme.Border;
        _zoomReadout.Foreground = _theme.Text;

        var shadow = _theme.PreviewShadow;
        _frontCardBorder.Background = _theme.Checkerboard;
        _frontCardBorder.BorderBrush = _theme.Border;
        _frontCardBorder.BoxShadow = shadow;
        _backCardBorder.Background = _theme.Checkerboard;
        _backCardBorder.BorderBrush = _theme.Border;
        _backCardBorder.BoxShadow = shadow;
        _frontCardLabel.Foreground = _theme.Muted;
        _frontCardTag.Foreground = _theme.Accent;
        _backCardLabel.Foreground = _theme.Muted;
        _previewErrorBanner.Background = _theme.Panel;
        _previewErrorBanner.BorderBrush = _theme.DangerText;
        _previewErrorText.Foreground = _theme.DangerText;
        _theme.StyleRetry(_previewRetryBtn);
        _theme.StyleSmallAction(_previewRelocateBtn);
        _theme.StyleSmallDanger(_previewRemovePortraitBtn);
        _overlay.SetTheme(_theme);

        foreach (var d in _dividers) d.Background = _theme.Border;
        foreach (var card in _sectionCards)
        {
            card.Background = _theme.PanelAlt;
            card.BorderBrush = _theme.Border;
            card.CornerRadius = _theme.IsIndustrial ? new CornerRadius(3) : UiMetrics.Card;
        }
        _brandBadge.CornerRadius = _theme.IsIndustrial ? new CornerRadius(2) : UiMetrics.Field;
        _templateSwitchBox.CornerRadius = _theme.IsIndustrial ? new CornerRadius(3) : UiMetrics.Selector;
        _modePillsBox.CornerRadius = _theme.IsIndustrial ? new CornerRadius(3) : UiMetrics.Toolbar;
        RefreshSectionTitles();
        foreach (var (title, _) in _sectionTitles) title.Foreground = _theme.Text;
        foreach (var (label, _) in _labels) label.Foreground = _theme.Muted;
        foreach (var (sw, _, hash) in _colorControls) { sw.BorderBrush = _theme.Border; hash.Foreground = _theme.Muted; }
        foreach (var gb in _gradientSwatchButtons) gb.BorderBrush = _theme.Border;
        foreach (var host in new[] { _portraitDropHost, _skinpassFrontDropHost, _skinpassBgDropHost, _genericBackDropHost, _skinpassBackDropHost })
            _theme.StyleDropzone(host);
        _genericBackTitle.Foreground = _theme.Text;
        _skinpassFrontTitle.Foreground = _theme.Text;
        _skinpassBgTitle.Foreground = _theme.Text;
        _skinpassBackTitle.Foreground = _theme.Text;
        _skinpassHelpText.Foreground = _theme.Muted;
        _skinpassFrontDropBtn.Foreground = _theme.Muted;
        _skinpassBgDropBtn.Foreground = _theme.Muted;
        _skinpassImportBackBtn.Foreground = _theme.Muted;
        _importBackImgBtn.Foreground = _theme.Muted;
        _barcodeLabel.Foreground = _theme.Muted;
        _signatureLabel.Foreground = _theme.Muted;

        foreach (var cb in new[] { _solidColor, _barcodeSync, _barcodeStartStop, _pass1BarcodeSyncTheme, _backSilSync, _logoTint, _wmHatched, _wmOutline, _wmMirrored, _hangtagBrandTop, _npHoleBox, _alphaLevels })
            cb.Foreground = _theme.Text;

        foreach (var b in new[] { _langBtn, _themeBtn, _libraryBtn, _exportCfgBtn, _importCfgBtn, _png, _psd })
            _theme.StyleHeader(b);
        _theme.StyleExportAll(_exportBoth);
        _theme.StyleExportOptions(_advancedExport);
        _theme.StyleSmallAction(_resetViewBtn);
        _theme.StyleZoom(_zoomOutBtn);
        _theme.StyleZoom(_zoomInBtn);
        foreach (var button in new[] { _undoCanvas, _redoCanvas, _historyButton, _helpButton, _projectButton, _toggleSidebar, _workspaceMenu, _zoomPill })
            _theme.StyleToolbar(button);
        UpdateModePillsStyle();
        UpdateFlipButtonsStyle();

        foreach (var b in new[] { _importBgBtn, _importCustomLogoBtn, _resetPortraitBtn, _alphaResetBtn,
            _skinpassResetBtn, _skinpassImportLogoBtn })
            _theme.StyleMedia(b);
        foreach (var b in new[] { _clearPortraitBtn, _clearBgBtn, _clearBackImgBtn, _skinpassClearFrontBtn })
            _theme.StyleMedia(b, danger: true);
        _theme.StyleSmallDanger(_skinpassClearBgBtn);
        _theme.StyleSmallDanger(_skinpassClearBackBtn);
        _theme.StyleMedia(_removeAkmtBtn, danger: true);
        _theme.StyleCutoutEntry(_cutoutSideBtn);
        _theme.StyleCutoutEntry(_skinpassCutoutBtn, skinPass: true);
        _importPortraitBtn.Foreground = _theme.Text;

        _theme.StyleTemplateAction(_importAkmtPillBtn);
        _theme.StyleTemplateAction(_allTemplates);

        UpdateTemplatePillsStyle();
        UpdateTabButtonsStyle();
        ApplyWorkbench();
        UpdateBinaryPillsStyle();
        foreach (var sb in _sliderBoxes)
            UiTheme.StyleSliderBox(sb, _theme);

        _promoView.ApplyThemeAndLanguage(_theme, _english);
        _acrylic3DView.ApplyThemeAndLanguage(_theme, _english);
        _layersView.ApplyThemeAndLanguage(_theme, _english);
    }

    private void RebuildTemplatePills()
    {
        _templatePillsPanel.Children.Clear();
        _templatePills.Clear();
        foreach (var tpl in _templateItems)
        {
            string label = PillLabel(tpl);
            var btn = new Button { Content = new TextBlock { Text = label, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis },
                Margin = new Thickness(1.5), Focusable = false };
            InstallStyleTip(btn, tpl);
            btn.Click += async (_, _) => await ChooseTemplateAsync(tpl);
            _templatePills.Add((btn, tpl));
            _templatePillsPanel.Children.Add(btn);
        }
        _importAkmtPillBtn.Margin = new Thickness(4, 1.5, 1.5, 1.5);
        _removeAkmtBtn.Margin = new Thickness(4, 1.5, 1.5, 1.5);
        UpdateTemplatePillsStyle();
    }

    private void UpdateTemplatePillsStyle()
    {
        RevealTemplate();
        int position = _templatePills.FindIndex(item => item.Def.Id == _selectedTemplate?.Id) + 1;
        _templateIndex.Text = $"{position:00} / {_templatePills.Count:00}";
        foreach (var (btn, def) in _templatePills)
        {
            bool active = _selectedTemplate is not null && string.Equals(def.Id, _selectedTemplate.Id, StringComparison.OrdinalIgnoreCase);
            _theme.StyleTemplate(btn, active);
        }
    }

    private Control BuildRamSection() => new StackPanel
    {
        Spacing = 6,
        Children =
        {
            Field(en => I18n.T(en, "角色名", "Char Name"), _ramCharName),
            TwoCol(Field(en => I18n.T(en, "顶标 1", "Top 1"), _ramTop1), Field(en => I18n.T(en, "顶标 2", "Top 2"), _ramTop2)),
            TwoCol(Field(en => I18n.T(en, "侧栏粗体", "Side Bold"), _ramSideBold), Field(en => I18n.T(en, "侧栏细体", "Side Light"), _ramSideLight)),
            Field(en => I18n.T(en, "版权文案", "Copyright"), _ramCopyright),
            Field(en => I18n.T(en, "Logo 模式", "Logo Mode"), _logoMode),
            Field(en => I18n.T(en, "Logo 文字", "Logo Text"), _logoText),
            _logoTint,
            NumberInput(en => I18n.T(en, "Logo 旋转", "Logo Rot"), _logoRot),
            TwoCol(Field(en => I18n.T(en, "水印文字", "Watermark"), _wmText), ColorField(en => I18n.T(en, "水印色", "WM Color"), _wmColor)),
            SliderField(en => I18n.T(en, "水印缩放", "WM Scale"), _wmScale, v => $"{Math.Round(v * 100)}%"),
            SliderField(en => I18n.T(en, "水印透明度", "WM Opacity"), _wmOpacity, v => $"{Math.Round(v * 100)}%"),
            new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { _wmHatched, _wmOutline, _wmMirrored } }
        }
    };

    private Control BuildBrandSection() => new StackPanel
    {
        Spacing = 6,
        Children =
        {
            Field(en => I18n.T(en, "服装品牌 Logo", "Outfit Brand"), _brandSelect),
            SliderField(en => I18n.T(en, "品牌缩放", "Brand Scale"), _brandScale, v => $"{Math.Round(v * 100)}%"),
            TwoCol(NumberInput(en => I18n.T(en, "品牌 X", "Brand X"), _brandX), NumberInput(en => I18n.T(en, "品牌 Y", "Brand Y"), _brandY))
        }
    };

    private Control BuildFactionSection() => new StackPanel { Spacing = 6, Children = { Field(en => I18n.T(en, "阵营徽章", "Faction Logo"), _factionSelect) } };
    private Control BuildCardSection() => new StackPanel { Spacing = 6, Children = { TwoCol(Field(en => I18n.T(en, "标签", "Tag"), _cardTag), Field(en => I18n.T(en, "子职业", "Sub-class"), _cardSubClass)) } };
    private Control BuildEndfieldSection() => new StackPanel
    {
        Spacing = 6,
        Children =
        {
            Field(en => I18n.T(en, "背面底图混合", "Back BG Blend"), _endfieldBgBlend),
            Field(en => I18n.T(en, "背面 Logo 混合", "Back Logo Blend"), _endfieldLogoBlend)
        }
    };
    private Control BuildBadgeSection() => new StackPanel
    {
        Spacing = 6,
        Children =
        {
            TwoCol(ColorField(en => I18n.T(en, "工牌底色（覆盖主题色）", "Badge Theme Override"), _badgeTheme), ColorField(en => I18n.T(en, "工牌字色（含图标）", "Badge Ink & Icon"), _badgeInk)),
            TwoCol(ColorField(en => I18n.T(en, "NEW OP 色", "NewOp Color"), _badgeNewOp), ColorField(en => I18n.T(en, "Logo 色", "Logo Color"), _badgeLogo))
        }
    };
    private static Control TwoCol(Control left, Control right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Children = { left, right } };
    }

    private StackPanel NumberInput(Func<bool, string> name, TextBox box)
    {
        var panel = Field(name, box);
        WireNumber(_fieldLabels[box], box);
        return panel;
    }

    private StackPanel Field(Func<bool, string> labelText, Control control)
    {
        var label = new TextBlock { Text = labelText(_english), Foreground = _theme.Muted, FontSize = UiTypography.Small };
        _labels.Add((label, labelText));
        RegisterField(label, control);

        return new StackPanel { Spacing = 3, Children = { label, control } };
    }

    private StackPanel ColorField(Func<bool, string> labelText, TextBox box)
    {
        var label = new TextBlock { Text = labelText(_english), Foreground = _theme.Muted, FontSize = UiTypography.Small };
        _labels.Add((label, labelText));
        RegisterField(label, box);
        var swatchFill = new Border { CornerRadius = UiMetrics.Field };
        var swatchBtn = new Button
        {
            Width = 28,
            Height = 26,
            Padding = new Thickness(2),
            CornerRadius = UiMetrics.Tile,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = swatchFill
        };
        ToolTip.SetTip(swatchBtn, I18n.T(_english, "点击打开 PS 拾色器（默认吸色管）", "Click for PS Color Picker (Eyedropper active)"));
        swatchBtn.Click += async (_, _) =>
        {
            var picker = new PsColorPickerWindow(box.Text ?? "#159ecf", _swatches, _theme, _english);
            if (await picker.ShowDialog<bool?>(this) == true && picker.SelectedHex is { } hex)
            {
                UseColor(box, hex);
            }
        };
        if (ReferenceEquals(box, _color) || ReferenceEquals(box, _colorBottom))
        {
            box.LostFocus += (_, _) => RecordActiveGradient();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) RecordActiveGradient(); };
        }

        var hash = new TextBlock { Text = "", IsVisible = false, FontSize = UiTypography.Body, FontWeight = FontWeight.SemiBold, Foreground = _theme.Muted, VerticalAlignment = VerticalAlignment.Center };
        _colorControls.Add((swatchBtn, box, hash));
        ArtworkSwatches.UpdateSwatch(swatchFill, box.Text);
        box.TextChanged += (_, _) => ArtworkSwatches.UpdateSwatch(swatchFill, box.Text);
        box.FontFamily = UiTypography.ColorValue;
        box.FontSize = UiTypography.Compact;

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        row.Children.Add(swatchBtn);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        return new StackPanel { Spacing = 3, Children = { PaletteHeader(label, box), row } };
    }

    private void RebuildGradientSwatches()
    {
        _gradientSwatchesPanel.Children.Clear();
        _gradientSwatchButtons.Clear();
        foreach (var g in _gradientSwatches.Items)
        {
            var item = g;
            var fill = new Border
            {
                CornerRadius = UiMetrics.Field,
                Background = ArtworkSwatches.MakeDiagonalGradient(item.Top, item.Bottom)
            };
            var btn = new Button
            {
                Width = 28,
                Height = 26,
                Padding = new Thickness(2),
                CornerRadius = UiMetrics.Tile,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = fill
            };
            ToolTip.SetTip(btn, I18n.T(_english,
                $"{item.Top} → {item.Bottom}（左键应用 · 右键删除）",
                $"{item.Top} → {item.Bottom} (Left-click apply · Right-click delete)"));
            btn.Click += (_, _) =>
            {
                _suppressSchedule = true;
                _color.Text = item.Top;
                _colorBottom.Text = item.Bottom;
                _solidColor.IsChecked = false;
                _suppressSchedule = false;
                Schedule();
            };
            btn.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Right)
                {
                    if (_gradientSwatches.Remove(item.Top, item.Bottom))
                        RebuildGradientSwatches();
                    e.Handled = true;
                }
            };
            _gradientSwatchButtons.Add(btn);
            _gradientSwatchesPanel.Children.Add(btn);
        }
    }

    private void RecordActiveGradient()
    {
        if (_suppressSchedule || _solidColor.IsChecked == true) return;
        var top = SwatchStore.Normalize(_color.Text);
        var bot = SwatchStore.Normalize(_colorBottom.Text);
        if (top is null || bot is null) return;
        if (_gradientSwatches.Add(top, bot))
            RebuildGradientSwatches();
    }

    private StackPanel SliderField(Func<bool, string> labelText, Slider slider, Func<double, string> format)
    {
        var label = new TextBlock { Text = labelText(_english), Foreground = _theme.Muted, FontSize = UiTypography.Small, VerticalAlignment = VerticalAlignment.Center };
        _labels.Add((label, labelText));
        bool isPct = format(1.0).Contains('%') && slider.Maximum <= 10.0;
        if (isPct) format = v => $"{v * 100:0.#}%";
        if (slider == _portraitRotSlider) format = v => $"{v:0.#}°";
        if (slider == _barcodeRatio || slider == _alphaGamma) format = v => v.ToString("0.0##", CultureInfo.InvariantCulture);
        var box = UiTheme.CreateEditableSliderBox(slider, format, displayScale: isPct ? 100.0 : 1.0, width: 59, fontSize: UiTypography.Small, arithmetic: true);
        RegisterField(label, slider);
        WireNumber(label, box, slider, isPct ? 100 : 1);
        UiTheme.StyleSliderBox(box, _theme);
        _sliderBoxes.Add(box);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 1) };
        head.Children.Add(label);
        Grid.SetColumn(box, 1);
        head.Children.Add(box);
        return new StackPanel { Spacing = 1, Children = { head, slider } };
    }

    private TextBox[] ParameterTextBoxes() => new[] { _name, _chineseName, _alter, _number, _faction, _code, _signature, _signatureColor, _color, _colorBottom, _barcodeCustom, _stripTop, _stripMid, _stripBot, _eliteTopStrip, _gradBot, _pass1BarcodeColor, _as25Left, _as25Right, _backTextX, _backTextY, _backSilX, _backSilY, _ramCharName, _ramTop1, _ramTop2, _ramSideBold, _ramSideLight, _ramCopyright, _logoText, _logoX, _logoY, _logoRot, _wmText, _wmColor, _hangtagSkinName, _hangtagBrand, _hangtagTheme, _hangtagKeywords, _hangtagBackInk, _hangtagBackGrad, _brandX, _brandY, _cardTag, _cardSubClass, _badgeTheme, _badgeInk, _badgeNewOp, _badgeLogo, _npPrimary, _npSecondary, _npBackBlock, _npLine1, _npLine2, _npLine1Color, _npLine2Color, _floppyShutter, _floppyFrontSigX, _floppyFrontSigY, _floppyBackSigX, _floppyBackSigY, _portraitX, _portraitY, _backImgX, _backImgY };

    private void WireChangeEvents()
    {
        foreach (var box in ParameterTextBoxes())
            // TextChanged runs after the suppression scope and can dirty a freshly opened project.
            box.TextChanging += (_, _) =>
            {
                if (!UpdateOffset(box)) return;
                if (!_suppressSchedule)
                {
                    if (ReferenceEquals(box, _name) && _barcodeSync.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _barcodeCustom.Text = _name.Text;
                        _suppressSchedule = false;
                    }
                    else if (ReferenceEquals(box, _barcodeCustom) && _barcodeSync.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _barcodeSync.IsChecked = false;
                        _suppressSchedule = false;
                    }
                    else if (ReferenceEquals(box, _color) && _pass1BarcodeSyncTheme.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _pass1BarcodeColor.Text = _color.Text;
                        _suppressSchedule = false;
                    }
                    else if (ReferenceEquals(box, _pass1BarcodeColor) && _pass1BarcodeSyncTheme.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _pass1BarcodeSyncTheme.IsChecked = false;
                        _suppressSchedule = false;
                    }
                }
                if (box == _portraitX || box == _portraitY)
                    SchedulePortraitTransform();
                else if (box == _backImgX || box == _backImgY)
                    ScheduleBackPortraitTransform();
                else
                    Schedule();
                if (box == _logoX || box == _logoY || box == _brandX || box == _brandY)
                    QueuePreferences();
            };
        foreach (var cb in new[] { _solidColor, _barcodeSync, _barcodeStartStop, _pass1BarcodeSyncTheme, _backSilSync, _logoTint, _wmHatched, _wmOutline, _wmMirrored, _hangtagBrandTop, _npHoleBox, _alphaLevels })
            cb.IsCheckedChanged += (_, _) =>
            {
                if (cb == _npHoleBox)
                {
                    _nameplateHasHole = _npHoleBox.IsChecked == true;
                    _promoSettings.SetNameplateHole(_nameplateHasHole, out _);
                }
                if (cb == _alphaLevels) _alphaParamsBox.IsVisible = _alphaLevels.IsChecked == true;
                if (!_suppressSchedule)
                {
                    if (cb == _barcodeSync && _barcodeSync.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _barcodeCustom.Text = _name.Text;
                        _suppressSchedule = false;
                    }
                    else if (cb == _pass1BarcodeSyncTheme && _pass1BarcodeSyncTheme.IsChecked == true)
                    {
                        _suppressSchedule = true;
                        _pass1BarcodeColor.Text = _color.Text;
                        _suppressSchedule = false;
                    }
                }
                Schedule();
            };
        foreach (var sl in new[] { _textScale, _barcodeRatio, _gradOpacity, _backTextScale, _backSilScale, _logoScale, _wmScale, _wmOpacity, _brandScale, _skinpassBackOp, _zhScale, _floppyFrontSigScale, _floppyBackSigScale, _portraitScale, _alphaBlack, _alphaWhite, _alphaGamma, _backImgScale, _backImgOpacity })
            sl.ValueChanged += (_, _) =>
            {
                if (sl == _portraitScale)
                {
                    UpdatePortraitLabels();
                    SchedulePortraitTransform();
                }
                else if (sl == _backImgScale || sl == _backImgOpacity || sl == _skinpassBackOp)
                {
                    ScheduleBackPortraitTransform();
                }
                else Schedule();
                if (sl == _logoScale || sl == _brandScale)
                    QueuePreferences();
            };
        foreach (var ddl in new[] { _classSelect, _logoMode, _brandSelect, _factionSelect, _endfieldBgBlend, _endfieldLogoBlend, _nameplateBg })
            ddl.SelectionChanged += (_, _) => Schedule();
    }

    private void ReloadClassChoices()
    {
        string? prev = (_classSelect.SelectedItem as ChoiceOption)?.Value ?? "MEDIC";
        var list = OperatorClasses.Select(c => new ChoiceOption(c.Code, _english ? $"{c.En} ({c.Code})" : $"{c.Zh} ({c.Code})")).ToList();
        _suppressSchedule = true;
        try
        {
            _classSelect.ItemsSource = list;
            _classSelect.SelectedItem = list.FirstOrDefault(x => string.Equals(x.Value, prev, StringComparison.OrdinalIgnoreCase)) ?? list[0];
        }
        finally { _suppressSchedule = false; }
    }

    private void LoadBrandsAndFactions()
    {
        string? prevBrand = (_brandSelect.SelectedItem as ChoiceOption)?.Value;
        string? prevFac = (_factionSelect.SelectedItem as ChoiceOption)?.Value;
        var brands = new List<ChoiceOption>();
        string brandPath = Path.Combine(_assets, "templates", "outfitBrands.json");
        if (File.Exists(brandPath))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(brandPath));
            foreach (var el in doc.RootElement.EnumerateArray())
                brands.Add(new ChoiceOption(el.GetProperty("id").GetString() ?? "", $"{el.GetProperty("label").GetString()} ({el.GetProperty("id").GetString()})"));
        }
        brands.Add(new ChoiceOption("custom", I18n.T(_english, "自定义上传", "Custom Upload")));
        _suppressSchedule = true;
        try
        {
            _brandSelect.ItemsSource = brands;
            _brandSelect.SelectedItem = brands.FirstOrDefault(b => string.Equals(b.Value, prevBrand, StringComparison.OrdinalIgnoreCase)) ?? brands.FirstOrDefault();

            var factions = new List<ChoiceOption> { new("rhodes-default", I18n.T(_english, "罗德岛 (默认)", "Rhodes Island (Default)")) };
            string facPath = Path.Combine(_assets, "templates", "factions.json");
            if (File.Exists(facPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(facPath));
                foreach (var el in doc.RootElement.EnumerateArray())
                    factions.Add(new ChoiceOption(el.GetProperty("id").GetString() ?? "", el.GetProperty("label").GetString() ?? ""));
            }
            foreach (var cf in _library.Data.Factions)
                factions.Add(new ChoiceOption(cf.Id, $"★ {cf.Label}"));
            factions.Add(new ChoiceOption("custom", I18n.T(_english, "自定义上传", "Custom Upload")));
            _factionSelect.ItemsSource = factions;
            _factionSelect.SelectedItem = factions.FirstOrDefault(f => string.Equals(f.Value, prevFac, StringComparison.OrdinalIgnoreCase)) ?? factions.FirstOrDefault();
        }
        finally { _suppressSchedule = false; }
    }

    private bool SupportsPenCutout(TemplateDefinition? template)
    {
        if (template is null) return false;
        if (template.Id is "pass1" or "pass2" or "elite" or "as25" or "skinpass"
            or "nameplate" or "card" or "badge" or "floppy" or "hangtag" or "endfield" or "ram") return true;
        if (template.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
        {
            var pkg = _akmtStore.TryGet(template.Id);
            return pkg?.Manifest.Layers?.Any(l => l is not null
                && string.Equals(l.Type, "portrait", StringComparison.OrdinalIgnoreCase)
                && string.Equals(l.Side, "front", StringComparison.OrdinalIgnoreCase)
                && l.Opacity > 0f) == true;
        }
        return false;
    }

    private void SetStatus(Func<bool, string> formatter)
    {
        _statusFormatter = formatter;
        _status.Text = formatter(_english);
        ToolTip.SetTip(_status, _status.Text);
    }

    private void UpdateDirText()
    {
        string fallback = _paths.IsFallback ? I18n.T(_english, "  ·  已回退", "  ·  fallback") : "";
        _dirText.Text = I18n.T(_english,
            $"外部模板 {_akmtStore.Packages.Count}  ·  自定义阵营 {_library.Data.Factions.Count}  ·  数据目录{fallback}",
            $"External {_akmtStore.Packages.Count}  ·  Custom factions {_library.Data.Factions.Count}  ·  Data folder{fallback}");
        ToolTip.SetTip(_dirText, _paths.UserData + (_paths.IsFallback ? Environment.NewLine + _paths.FallbackReason : ""));
    }

    private string GetActive3DThemeColor()
        => _selectedTemplate?.Id switch
        {
            "nameplate" => string.IsNullOrWhiteSpace(_npPrimary.Text) ? "#5c7296" : _npPrimary.Text,
            "badge" => string.IsNullOrWhiteSpace(_badgeTheme.Text) ? "#6e9d41" : _badgeTheme.Text,
            _ => string.IsNullOrWhiteSpace(_color.Text) ? "#dce16a" : _color.Text
        };

    private void UpdateRulerLabelMargin()
    {
        double bottom = _overlay.ShowRulers ? 36 : 22;
        _frontLabelRow.Margin = new Thickness(0, 0, 0, bottom);
        _backCardLabel.Margin = new Thickness(0, 0, 0, bottom);
    }

    private void ClearPortraitProxy()
    {
        HideLiveDragGhost();
        _frontStage.SetPortraitProxy(null);
        _portraitProxyBmp?.Dispose();
        _portraitProxyBmp = null;
        _dragProxyKey = null;
    }

    private void ClearDragLayers()
    {
        _sandwichRevision++;
        _sandwichBusy = false;
        HideLiveDragGhost();
        _frontStage.SetDragLayers(null, null, null);
        _dragMaskBrush = null;
        _dragUnderlayBmp?.Dispose();
        _dragOverlayBmp?.Dispose();
        _dragMaskBmp?.Dispose();
        _dragLinkedBackgroundBmp?.Dispose();
        _dragLinkedBackgroundMaskBmp?.Dispose();
        _dragLinkedBackgroundBmp = _dragLinkedBackgroundMaskBmp = null;
        _dragUnderlayBmp = _dragOverlayBmp = _dragMaskBmp = null;
        _dragPlacement = null;
        _dragBackgroundPlacement = null;
        _dragLayersCurrent = false;
    }

    private void ClearBackProxy()
    {
        HideLiveBackDragGhost();
        _backStage.SetPortraitProxy(null);
        _backProxyBmp?.Dispose();
        _backProxyBmp = null;
        _backProxyAssetId = 0;
    }

    private void ClearBackDragLayers()
    {
        _backSandwichRevision++;
        _backSandwichBusy = false;
        HideLiveBackDragGhost();
        _backStage.SetDragLayers(null, null, null);
        _backMaskBrush = null;
        _backUnderlayBmp?.Dispose();
        _backOverlayBmp?.Dispose();
        _backMaskBmp?.Dispose();
        _backUnderlayBmp = _backOverlayBmp = _backMaskBmp = null;
        _backDragTemplateId = null;
        _backDragLayersCurrent = false;
    }

    private void ShowLiveBackDragGhost(StageTransformBounds? geometry = null)
    {
        if (_backProxyBmp is null || _selectedTemplate is not { } tpl || !HasBackImage) return;
        if (_backDimensionsAssetId != _backImgMedia.AssetId)
        {
            _backDimensionsAssetId = _backImgMedia.AssetId;
            using var stream = _backImgMedia.OpenReadStream();
            using var codec = SkiaSharp.SKCodec.Create(stream);
            _backWidth = codec?.Info.Width ?? 0;
            _backHeight = codec?.Info.Height ?? 0;
        }
        if ((geometry ?? StageElementPlacement.ComputeBackPortraitRect(tpl, _backWidth, _backHeight,
            (float)_backImgScale.Value, StageOffset(_backImgX), StageOffset(_backImgY))) is not { } bounds)
            return;
        bool layered = _backDragLayersCurrent && string.Equals(_backDragTemplateId, tpl.Id, StringComparison.OrdinalIgnoreCase);
        double opacity = tpl.Id == "skinpass" ? _skinpassBackOp.Value
            : tpl.Id is "ram" or "floppy" ? _backImgOpacity.Value
            : _backSandwichOpacity;
        _backStage.ShowLiveDrag(tpl.Width, tpl.Height,
            bounds.X, bounds.Y, bounds.Width, bounds.Height,
            0, false, false, layered, portraitOpacity: opacity);
    }

    private void HideLiveBackDragGhost()
    {
        _backStage.HideLiveDrag();
    }

    private async Task PrepareBackDragPreviewAsync(DocumentSnapshot snapshot, int revision)
    {
        if (!SupportsBackImage(snapshot.TemplateId.Value) || snapshot.BackImageAsset.IsEmpty)
        {
            ClearBackDragLayers();
            ClearBackProxy();
            return;
        }

        int myRev = ++_backSandwichRevision;
        _backSandwichBusy = true;
        string templateId = snapshot.TemplateId.Value;
        long assetId = snapshot.BackImageAsset.AssetId;

        try
        {
            if (_backProxyBmp is null || assetId == 0 || _backProxyAssetId != assetId)
            {
                var rgba = await Task.Run(() => BitmapDecodeCache.BuildProxyRgba(null, snapshot.BackImageAsset, PreviewSandwich.MaxTextureEdge));
                if (_closed || myRev != _backSandwichRevision) return;
                var bmp = MakeBitmap(rgba);
                var old = _backProxyBmp;
                _backProxyBmp = bmp;
                _backStage.SetPortraitProxy(bmp);
                _backProxyAssetId = assetId;
                old?.Dispose();
                if (IsBackPortraitGesture) ShowLiveBackDragGhost();
            }

            if (!_backDragLayersCurrent || !string.Equals(_backDragTemplateId, templateId, StringComparison.OrdinalIgnoreCase))
            {
                var layers = await Task.Run(() => _renderer.RenderBackPreviewSandwich(snapshot, _assets, _library));
                if (_closed || myRev != _backSandwichRevision || layers is null) return;

                bool wasDragging = _backStage.IsLiveDragActive;
                var oldUnder = _backUnderlayBmp;
                var oldOver = _backOverlayBmp;
                var oldMask = _backMaskBmp;
                _backUnderlayBmp = MakeBitmap(layers.Underlay);
                _backOverlayBmp = MakeBitmap(layers.Overlay);
                if (layers.BackClipMask is { } mask)
                {
                    _backMaskBmp = MakeBitmap(mask);
                    _backMaskBrush = new ImageBrush(_backMaskBmp) { Stretch = Stretch.Fill };
                }
                else
                {
                    _backMaskBmp = null;
                    _backMaskBrush = null;
                }
                _backDragTemplateId = templateId;
                _backSandwichOpacity = layers.BackOpacity;
                _backDragLayersCurrent = true;
                _backStage.SetDragLayers(_backUnderlayBmp, _backOverlayBmp, _backMaskBrush);
                oldUnder?.Dispose();
                oldOver?.Dispose();
                oldMask?.Dispose();
                if (wasDragging || IsBackPortraitGesture)
                {
                    SyncOverlay(force: true);
                    ShowLiveBackDragGhost();
                }
                return;
            }
            _backDragLayersCurrent = true;
            if (IsBackPortraitGesture)
            {
                SyncOverlay(force: true);
                ShowLiveBackDragGhost();
            }
        }
        catch (Exception ex)
        {
            if (_closed || myRev != _backSandwichRevision) return;
            System.Diagnostics.Debug.WriteLine($"Could not prepare back drag preview: {ex}");
            if (!string.Equals(_backDragTemplateId, templateId, StringComparison.OrdinalIgnoreCase))
                ClearBackDragLayers();
        }
        finally
        {
            if (myRev == _backSandwichRevision)
                _backSandwichBusy = false;
        }
    }

    private void ShowLiveDragGhost((StageTransformBounds Bounds, double Rotation)? geometry = null)
    {
        if (_portraitProxyBmp is null || _selectedTemplate is not { } tpl) return;
        var (bounds, angle) = geometry ?? GetFrontBounds(tpl);
        bool layered = _dragLayersCurrent && _dragPlacement?.TemplateId == tpl.Id;
        Rect? background = null;
        if (layered && _dragLinkedBackgroundBmp is { } bmp)
        {
            var offsetX = StageOffset(_portraitX);
            var offsetY = StageOffset(_portraitY);
            var (x, y, w, h) = PortraitPlacement.ComputeRect(tpl.Id, tpl.Width, tpl.Height,
                bmp.PixelSize.Width, bmp.PixelSize.Height, (float)_portraitScale.Value, offsetX, offsetY);
            background = new Rect(x, y, w, h);
        }
        _frontStage.ShowLiveDrag(tpl.Width, tpl.Height,
            bounds.X, bounds.Y, bounds.Width, bounds.Height,
            angle, _portraitFlipH, _portraitFlipV, layered, background, crop: _portraitCrop);
    }

    private void HideLiveDragGhost()
    {
        _frontStage.HideLiveDrag();
    }

    private async Task PrepareDragPreviewAsync(DocumentSnapshot snapshot, int revision)
    {
        if (!snapshot.HasPortrait)
        {
            ClearDragLayers();
            ClearPortraitProxy();
            return;
        }

        int mySandwichRev = ++_sandwichRevision;
        _sandwichBusy = true;
        var key = (Revision: snapshot.PortraitRevision, Levels: snapshot.PortraitAlphaLevelsEnabled,
            Black: snapshot.PortraitAlphaBlack, White: snapshot.PortraitAlphaWhite, Gamma: snapshot.PortraitAlphaGamma);
        string templateId = snapshot.TemplateId.Value;
        var extPkg = templateId.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? _akmtStore.TryGet(templateId) : null;
        bool linkedBackground = !snapshot.BackgroundAsset.IsEmpty &&
            (templateId is "pass2" or "as25" or "endfield" || extPkg?.Manifest.SupportsBackground == true);
        (float Scale, float X, float Y)? backgroundPlacement = linkedBackground
            ? (snapshot.PortraitScale, snapshot.PortraitX, snapshot.PortraitY)
            : null;

        try
        {
            if (_dragProxyKey != key)
            {
                var rgba = await Task.Run(() => BitmapDecodeCache.BuildProxyRgba(snapshot.PortraitFilePath,
                    snapshot.PortraitAsset, PreviewSandwich.MaxTextureEdge, key.Levels, key.Black, key.White, key.Gamma));
                if (_closed || mySandwichRev != _sandwichRevision) return;
                var bmp = MakeBitmap(rgba);
                var old = _portraitProxyBmp;
                _portraitProxyBmp = bmp;
                _frontStage.SetPortraitProxy(bmp);
                _dragProxyKey = key;
                old?.Dispose();
                if (IsPortraitGesture) ShowLiveDragGhost();
            }

            if (templateId.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) && extPkg?.Manifest.SplitFrontLayers != true)
                return;
            if (!_dragLayersCurrent || _dragBackgroundPlacement != backgroundPlacement || _dragPlacement?.TemplateId != templateId)
            {
                var layers = await Task.Run(() => _renderer.RenderPreviewSandwich(snapshot, _assets, _library, extPkg));
                if (_closed || mySandwichRev != _sandwichRevision) return;

                bool wasDragging = _frontStage.IsLiveDragActive;
                var oldUnder = _dragUnderlayBmp;
                var oldOver = _dragOverlayBmp;
                var oldMask = _dragMaskBmp;
                var oldBackground = _dragLinkedBackgroundBmp;
                var oldBackgroundMask = _dragLinkedBackgroundMaskBmp;
                _dragUnderlayBmp = MakeBitmap(layers.Underlay);
                _dragOverlayBmp = MakeBitmap(layers.Overlay);
                if (layers.PortraitClipMask is { } mask)
                {
                    _dragMaskBmp = MakeBitmap(mask);
                    _dragMaskBrush = new ImageBrush(_dragMaskBmp) { Stretch = Stretch.Fill };
                }
                else
                {
                    _dragMaskBmp = null;
                    _dragMaskBrush = null;
                }
                _dragPlacement = layers.Placement;
                _dragBackgroundPlacement = backgroundPlacement;
                _dragLayersCurrent = true;
                _dragLinkedBackgroundBmp = layers.LinkedBackground is { } bg ? MakeBitmap(bg) : null;
                _dragLinkedBackgroundMaskBmp = layers.LinkedBackgroundClip is { } clip ? MakeBitmap(clip) : null;
                _frontStage.SetDragLayers(_dragUnderlayBmp, _dragOverlayBmp, _dragMaskBrush, _dragLinkedBackgroundBmp,
                    _dragLinkedBackgroundMaskBmp is { } maskBitmap ? new ImageBrush(maskBitmap) { Stretch = Stretch.Fill } : null);
                oldUnder?.Dispose();
                oldOver?.Dispose();
                oldMask?.Dispose();
                oldBackground?.Dispose();
                oldBackgroundMask?.Dispose();
                if (wasDragging || IsPortraitGesture)
                {
                    SyncOverlay(force: true);
                    ShowLiveDragGhost();
                }
                return;
            }
            _dragLayersCurrent = true;
            if (IsPortraitGesture)
            {
                SyncOverlay(force: true);
                ShowLiveDragGhost();
            }
        }
        catch (Exception ex)
        {
            if (_closed || mySandwichRev != _sandwichRevision) return;
            System.Diagnostics.Debug.WriteLine($"Could not prepare drag preview: {ex}");
            if (_dragPlacement?.TemplateId != templateId)
                ClearDragLayers();
        }
        finally
        {
            if (mySandwichRev == _sandwichRevision)
                _sandwichBusy = false;
        }
    }

    private static void SetDropzoneLabel(Button btn, string displayText, string? tooltip = null)
    {
        btn.Content = new TextBlock
        {
            Text = displayText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(btn, string.IsNullOrWhiteSpace(tooltip) ? displayText : tooltip);
    }

    private void UpdatePortraitLabels()
    {
        int pct = (int)Math.Round(_portraitScale.Value * 100);
        int camPct = (int)Math.Round(_stageZoomTransform.ScaleX * 100);
        _zoomReadout.Text = $"{camPct}%";
        _frontCardLabel.Text = HasActivePortrait
            ? I18n.T(_english, $"正面预览 · 立绘 {pct}%", $"Front · Portrait {pct}%")
            : I18n.T(_english, "正面预览", "Front Preview");
        _frontCardTag.Text = HasActivePortrait
            ? I18n.T(_english, "左键拖立绘 · 中键/空格拖画布", "Drag portrait · Space/Middle pan")
            : I18n.T(_english, "可直接拖入 PNG / PSD", "Drop PNG / PSD here");
        ToolTip.SetTip(_frontCardLabel, _frontCardTag.Text);
        _backCardLabel.Text = I18n.T(_english, "背面预览", "Back Preview");

        string frontName = !string.IsNullOrWhiteSpace(_portraitFilePath)
            ? Path.GetFileName(_portraitFilePath)
            : (!_portraitMedia.IsEmpty ? I18n.T(_english, "已加载立绘 1", "Portrait 1 loaded") : "");
        SetDropzoneLabel(_skinpassFrontDropBtn,
            string.IsNullOrEmpty(frontName) ? I18n.T(_english, "点击或拖入正面立绘 / PSD", "Click or drop front portrait / PSD") : frontName,
            string.IsNullOrEmpty(frontName) ? null : (_portraitFilePath ?? frontName));
        SetDropzoneLabel(_importPortraitBtn,
            string.IsNullOrEmpty(frontName) ? I18n.T(_english, "点击或拖入立绘 / PSD", "Click or drop Portrait / PSD") : frontName,
            string.IsNullOrEmpty(frontName) ? null : (_portraitFilePath ?? frontName));

        bool hasBg = !_bgMedia.IsEmpty;
        _clearBgBtn.IsVisible = _importBgBtn.IsVisible && hasBg;
        _clearPortraitBtn.IsVisible = _skinpassClearFrontBtn.IsVisible = HasActivePortrait;
        var templateId = _selectedTemplate?.Id;
        bool hasBackImage = !_backImgMedia.IsEmpty;
        _clearBackImgBtn.IsVisible = SupportsBackImage(templateId) && hasBackImage;
        _clearBackImgBtn.IsEnabled = hasBackImage;
        _skinpassClearBackBtn.IsVisible = hasBackImage;
        string backLabel = hasBackImage
            ? (_backImgFileName ?? I18n.T(_english, "已加载背面立绘", "Back portrait loaded"))
            : I18n.T(_english, "点击或拖入背面立绘 / PSD", "Click or drop back portrait / PSD");
        SetDropzoneLabel(_importBackImgBtn, backLabel, hasBackImage ? _backImgFileName : I18n.T(_english, "可选：点击或拖入背面立绘，自动裁切在背面区域内", "Optional: click or drop back portrait"));
        SetDropzoneLabel(_skinpassImportBackBtn, backLabel, hasBackImage ? _backImgFileName : I18n.T(_english, "可选：点击或拖入背面立绘，自动裁切在背面剪影内", "Optional: click or drop back portrait (clipped inside back silhouette)"));

        if ((_stageSelection == StageSelection.BackPortrait && !HasBackImage) ||
            (_stageSelection == StageSelection.FrontPortrait && !HasActivePortrait))
            _stageSelection = StageSelection.None;
        UpdateModePillsStyle();
        SyncOverlay();
        UpdateCutoutButtonState(_selectedTemplate);
        _skinpassClearBgBtn.IsVisible = hasBg;
        string bgLabel = hasBg
            ? (_bgFileName ?? I18n.T(_english, "已加载拱形窗背景", "Arch background loaded"))
            : I18n.T(_english, "点击或拖入背景图 / 分层 PSD", "Click or drop background / layered PSD");
        SetDropzoneLabel(_skinpassBgDropBtn, bgLabel, hasBg ? _bgFileName : I18n.T(_english, "可选：拖入完整立绘 / 背景图，或分层 PSD", "Optional: drop full art / background or layered PSD"));
        UpdateThumbnails();
        RefreshAssetActions();
    }

    private void UpdateCutoutButtonState(TemplateDefinition? template)
    {
        bool supported = SupportsPenCutout(template);
        _tabCutoutBtn.IsEnabled = supported;
        _cutoutSideBtn.IsEnabled = supported;
        _skinpassCutoutBtn.IsEnabled = supported;
        string tip = supported
            ? I18n.OpenCutout(_english)
            : I18n.T(_english, "当前模板不使用钢笔蒙版", "This template does not use pen masks");
        ToolTip.SetTip(_tabCutoutBtn, tip);
        ToolTip.SetTip(_cutoutSideBtn, tip);
        ToolTip.SetTip(_skinpassCutoutBtn, tip);
        if (!supported && _activeTab == PreviewTab.Cutout) SwitchTabCore(PreviewTab.Cards);
    }

    private static bool SupportsBackImage(string? id) => StageElementPlacement.SupportsBackImage(id);

    private static bool SupportsCustomLogo(string? id) => id is "ram" or "pass1" or "elite" or "card"
        or "nameplate" or "floppy" or "skinpass" or "hangtag";

    private async Task<bool> ClearFrontPortraitAsync(bool confirmed = false)
    {
        if (_activeTab == PreviewTab.Cutout || !HasActivePortrait) return false;
        var revision = _portraitAssetRev;
        if (!confirmed && await ShowChoiceDialogAsync(
                I18n.T(_english, "清除正面立绘？", "Clear Front Portrait?"),
                I18n.T(_english, "将同时清除蒙版和裁切。可在当前画布中撤销。",
                    "Also clears the mask and crop. Undo is available on this canvas."),
                I18n.ClearPortrait(_english), null, I18n.T(_english, "取消", "Cancel"), defaultCancel: true) != 0)
            return false;
        if (_closed || revision != _portraitAssetRev || _activeTab == PreviewTab.Cutout) return false;
        _importCoordinator.InvalidateSlot(ImportSlotKind.FrontPortrait);
        ForgetLink();
        _portraitMedia = ImmutableMediaBytes.Empty;
        _portraitFilePath = null;
        NextPortraitRevision();
        _portraitNatW = _portraitNatH = 0;
        _portraitMask = null;
        _portraitCrop = null;
        _stageSelection = StageSelection.None;
        ClearPortraitProxy();
        ClearDragLayers();
        ClearBackDragLayers();
        UpdateModePillsStyle();
        UpdatePortraitLabels();
        SyncOverlay();
        Schedule();
        return true;
    }

    private void ApplyLanguage()
    {
        StopTabMotion();
        UpdateSidebar();
        UpdateCanvasHints();
        RefreshGroups();
        ToolTip.SetTip(_previousTemplates, PT("向前浏览模板", "Previous templates"));
        ToolTip.SetTip(_nextTemplates, PT("向后浏览模板", "Next templates"));
        ToolTip.SetTip(_workspaceMenu, PT("外观、专注、成品预览和布局还原", "Appearance, focus, clean preview and reset layout"));
        _activeCutoutView?.ApplyLanguage(_english);
        _cutoutEditingHint.Text = I18n.T(_english, "换图会在工作台试用，应用后才替换正面。请返回主画布后清除立绘。", "Try replacements in Studio. Apply to replace the front, or return to the canvas to clear it.");
        _undoCanvas.Content = I18n.T(_english, "撤销", "Undo");
        _redoCanvas.Content = I18n.T(_english, "重做", "Redo");
        ToolTip.SetTip(_undoCanvas, I18n.T(_english, "撤销构图和参数更改 (Ctrl+Z)", "Undo placement and parameters (Ctrl+Z)"));
        ToolTip.SetTip(_redoCanvas, I18n.T(_english, "重做构图和参数更改 (Ctrl+Y / Ctrl+Shift+Z)", "Redo placement and parameters (Ctrl+Y / Ctrl+Shift+Z)"));
        UpdateProjectTitle();
        RefreshActivity();
        _brandTitle.Text = _selectedTemplate is null
            ? I18n.T(_english, "明日方舟周边生成器", "Arknights Merch Studio")
            : (_english ? _selectedTemplate.EnglishName : _selectedTemplate.ChineseName);
        ToolTip.SetTip(_brandTitle, _brandTitle.Text);
        _brandBadgeText.Text = _catalog.Edition == Edition.Lite
            ? I18n.T(_english, "600 DPI · 内置精简版", "600 DPI · Lite")
            : I18n.T(_english, "600 DPI · 8-bit PSD", "600 DPI · 8-bit PSD");

        _langBtn.Content = _english ? "中文" : "EN";
        RefreshAppearanceButton();
        _libraryBtn.Content = I18n.T(_english, "自定义图库", "Library");
        _exportCfgBtn.Content = I18n.T(_english, "保存参数", "Save JSON");
        ToolTip.SetTip(_exportCfgBtn, I18n.T(_english, "仅保存模板排版与配色参数，不包含立绘素材或本地路径", "Saves layout & color parameters only (no images or local paths)"));
        _importCfgBtn.Content = I18n.T(_english, "读取参数", "Load JSON");
        ToolTip.SetTip(_importCfgBtn, I18n.T(_english, "恢复配置 JSON 中的参数设置，保留当前已加载素材", "Applies saved parameters while keeping currently loaded media"));
        _png.Content = I18n.T(_english, "导出 PNG", "Promo PNG");
        _psd.Content = I18n.T(_english, "导出 PSD", "Print PSD");
        WorkbenchLabels();
        _importAkmtPillBtn.Content = I18n.T(_english, "+ 导入模板", "+ Import .akmt");
        _allTemplates.Content = DropdownLabel(PT("全部模板", "Templates"), _theme.Accent);
        global::Avalonia.Automation.AutomationProperties.SetName(_allTemplates, PT("全部模板", "Templates"));
        _previewRetryBtn.Content = I18n.T(_english, "重试预览", "Retry");
        _previewRelocateBtn.Content = I18n.T(_english, "重新定位原图", "Relocate Source");
        _previewRemovePortraitBtn.Content = I18n.T(_english, "移除立绘", "Remove Portrait");

        _importPortraitBtn.Content = I18n.T(_english, "点击或拖入立绘 / PSD", "Click or drop Portrait / PSD");
        _importBgBtn.Content = I18n.ImportBg(_english);
        UpdateBackImageLabels();
        _importCustomLogoBtn.Content = I18n.T(_english, "自定义 Logo", "Custom Logo");
        _clearPortraitBtn.Content = I18n.ClearPortrait(_english);
        _removeAkmtBtn.Content = I18n.T(_english, "移除当前模板…", "Remove Template…");
        _resetPortraitBtn.Content = I18n.T(_english, "重置立绘", "Reset Portrait");
        _cutoutSideBtn.Content = I18n.T(_english, "钢笔抠图", "Pen Cutout");

        ApplyCanvasView();
        ToolTip.SetTip(_stageHint, I18n.T(_english, "Ctrl/Shift+滚轮左右移 · 拖标尺拉参考线", "Ctrl/Shift+Scroll to pan horizontally · Drag guides from rulers"));
        _resetViewBtn.Content = I18n.T(_english, "适应", "Fit");
        _modeCanvasBtn.Content = I18n.T(_english, "缩放模板", "Canvas");
        _modeFrontBtn.Content = I18n.T(_english, "选中正面立绘", "Select Portrait");
        _modeBackBtn.Content = I18n.T(_english, "选中背面立绘", "Back Portrait");
        _modeLogoBtn.Content = I18n.T(_english, "选中 Logo", "Select Logo");
        _guideManager.Content = I18n.T(_english, "管理线 ▾", "Guides ▾");
        _historyButton.Content = I18n.T(_english, "历史 ▾", "History ▾");
        ToolTip.SetTip(_guideManager, I18n.T(_english, "基准线坐标、方向、锁定与隐藏", "Guide position, direction, lock and visibility"));
        ToolTip.SetTip(_helpButton, I18n.T(_english, "快捷键帮助 (F1)", "Shortcuts (F1)"));
        _modeSnapBtn.Content = CanvasInput.SnapLabel(_snapping, _english);
        _modeRulerBtn.Content = I18n.T(_english, "标尺/基准线", "Rulers/Guides");
        _modeClearGuidesBtn.Content = I18n.T(_english, "清除基准线", "Clear Guides");
        _flipHBtn.Content = I18n.T(_english, "水平翻转", "Flip H");
        _flipVBtn.Content = I18n.T(_english, "垂直翻转", "Flip V");

        _solidColor.Content = I18n.T(_english, "单色", "Solid");
        _barcodeSync.Content = I18n.T(_english, "同步英文名", "Sync EN");
        _barcodeStartStop.Content = I18n.T(_english, "带首尾 * 符（可扫码）", "Start/Stop (*)");
        _pass1BarcodeSyncTheme.Content = I18n.T(_english, "跟随主题色", "Sync Theme Color");
        _alphaResetBtn.Content = I18n.T(_english, "恢复默认色阶 (175 / 1.00 / 241)", "Reset Levels (175 / 1.00 / 241)");
        _skinpassFrontTitle.Text = I18n.T(_english, "正面立绘（立绘 1）", "Front Portrait (Layer 1)");
        _skinpassBgTitle.Text = I18n.T(_english, "拱形窗背景（自动裁切在拱形内 · 可选）", "Arch Window Background (Optional)");
        _skinpassBackTitle.Text = I18n.T(_english, "背面立绘（裁切在背面剪影内 · 可选）", "Back Portrait (Inside Silhouette · Optional)");
        _skinpassResetBtn.Content = I18n.T(_english, "↻ 重置位置", "↻ Reset");
        _skinpassClearBgBtn.Content = _clearBgBtn.Content = I18n.T(_english, "清除背景", "Clear Background");
        _skinpassClearFrontBtn.Content = I18n.T(_english, "清除立绘", "Clear Front Portrait");
        _skinpassClearBackBtn.Content = _clearBackImgBtn.Content = I18n.T(_english, "清除背面图", "Clear Back Image");
        _skinpassImportLogoBtn.Content = I18n.T(_english, "自定义品牌 Logo", "Custom Brand Logo");
        _skinpassCutoutBtn.Content = I18n.T(_english, "✎ 钢笔蒙版", "✎ Pen Mask");
        _skinpassHelpText.Text = I18n.T(_english,
            "正面支持单图或分层 PSD；拱形窗背景支持单图或分层 PSD（已有正面图时可选择仅换背景或双层分离）；背面立绘单独上传并自动裁切在剪影内。",
            "Front accepts PNG/JPG/PSD. Arch background accepts image or layered PSD (prompts when front exists). Back portrait uploads independently and clips to silhouette.");
        _logoTint.Content = I18n.T(_english, "Logo 着色", "Tint Logo");
        _wmHatched.Content = I18n.T(_english, "斜线水印", "Hatched");
        _wmOutline.Content = I18n.T(_english, "描边", "Outline");
        _wmMirrored.Content = I18n.T(_english, "镜像", "Mirror");
        _hangtagBrandTop.Content = I18n.T(_english, "品牌上置布局", "Brand Top Layout");
        _npHoleBox.Content = I18n.T(_english, "顶部挂孔", "Top Lanyard Hole");
        _alphaLevels.Content = I18n.AlphaLevels(_english);
        _signatureColor.PlaceholderText = I18n.T(_english, "留空随主题", "Follow theme");
        _npLine1Color.PlaceholderText = I18n.T(_english, "留空随主色", "Follow primary");
        _npLine2Color.PlaceholderText = I18n.T(_english, "留空随主色", "Follow primary");
        _advancedExpander.Header = PT("进阶自定义", "Advanced");
        ToolTip.SetTip(_advancedExpander, PT("全部文字 / Logo / 水印 / 字体", "Labels / Logo / Watermark / Font"));

        int prevLogoMode = _logoMode.SelectedIndex;
        _suppressSchedule = true;
        try
        {
            _logoMode.ItemsSource = new[] { I18n.T(_english, "默认", "Default"), I18n.T(_english, "自定义图片", "Image"), I18n.T(_english, "文字", "Text") };
            _logoMode.SelectedIndex = Math.Max(0, prevLogoMode);
            LoadBrandsAndFactions();
            ReloadClassChoices();
        }
        finally { _suppressSchedule = false; }

        RefreshSectionTitles();
        foreach (var (label, text) in _labels) label.Text = text(_english);
        UpdateTemplateDynamicLabels();
        StyleParameters();
        StylePalette();
        RebuildTemplatePills();
        UpdateBinaryPillsStyle();
        UpdateDirText();
        UpdatePortraitLabels();
        UpdateCutoutButtonState(_selectedTemplate);
        _promoView.ApplyThemeAndLanguage(_theme, _english);
        _acrylic3DView.ApplyThemeAndLanguage(_theme, _english);
        _layersView.ApplyThemeAndLanguage(_theme, _english);
        _status.Text = _statusFormatter is not null ? _statusFormatter(_english) : I18n.DropHint(_english);
        ToolTip.SetTip(_status, _status.Text);
    }

    private void UpdateTemplateDynamicLabels()
    {
        string id = _selectedTemplate?.Id ?? "";
        bool isCode39 = id is "pass1" or "pass2" or "elite";
        _barcodeLabel.Text = isCode39
            ? I18n.T(_english, "条形码 (Code 39)", "Barcode (Code 39)")
            : I18n.T(_english, "条形码 (Code 128)", "Barcode (Code 128)");
        _signatureLabel.Text = id switch
        {
            "skinpass" => I18n.T(_english, "英文名（保留大小写 · 同步条码）", "English Name (Case-sensitive · Barcode)"),
            "floppy" => I18n.T(_english, "手写签名（正背同步）", "Signature (Front/Back)"),
            _ => I18n.SignatureLabel(_english)
        };
    }

    private void ReloadTemplateList(string? selectId)
    {
        _templateItems.Clear();
        _styleCache.Clear();
        _templateItems.AddRange(_catalog.Templates);
        foreach (var pkg in _akmtStore.Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
            _templateItems.Add(pkg.ToDefinition());
        _selectedTemplate = selectId is null
            ? _templateItems.FirstOrDefault()
            : _templateItems.FirstOrDefault(t => string.Equals(t.Id, selectId, StringComparison.OrdinalIgnoreCase)) ?? _templateItems.FirstOrDefault();
        RebuildTemplatePills();
        UpdateDirText();
    }

    private void ApplyTemplateDefaults() => ApplyTemplate(keepEdits: false);

    private void ApplyTemplate(bool keepEdits)
    {
        _stageWheel.Stop();
        _sidebarScroll.Scroll.Stop();
        _templateScroll.Scroll.Stop();
        StopSampling();
        if (FocusManager?.GetFocusedElement() is TextBox focused && _numbers.ContainsKey(focused))
            FocusManager.Focus(null);
        if (_selectedTemplate is not { } template) return;
        if (_proof.IsVisible) ToggleProof();
        bool templateChanged = !string.Equals(_activeTemplateId, template.Id, StringComparison.OrdinalIgnoreCase);
        if (templateChanged)
        {
            _face = CanvasFace.Both;
            _frontFrame.IsVisible = true;
            UpdateCanvasLabel();
            UpdatePrintGuides();
            _stageSelection = StageSelection.None;
            _stageLogos = [];
            _logoOnBack = false;
        }
        if (_activeTemplateId is not null && templateChanged)
        {
            _cardGuides[_activeTemplateId] = new(_guideSnapshot, _overlay.GuideOptions, _overlay.ShowRulers);
            var prevDef = _templateItems.FirstOrDefault(t => string.Equals(t.Id, _activeTemplateId, StringComparison.OrdinalIgnoreCase));
            if (prevDef is not null) _savedByTemplate[_activeTemplateId] = WithoutFront(BuildSnapshot(prevDef));
            _slotNamesByTemplate[_activeTemplateId] = new TemplateSlotNames(_bgFileName, _backImgFileName);
        }
        if (_activeTab == PreviewTab.Cutout) SwitchTabCore(PreviewTab.Cards);
        _activeTemplateId = template.Id;
        _browse.Visit(template.Id);
        if (templateChanged)
        {
            var settings = _cardGuides.GetValueOrDefault(template.Id) ?? new([], new(), false);
            _overlay.ShowRulers = settings.Visible;
            _overlay.GuideOptions = settings.Options;
            RestoreGuides(settings.Lines);
            UpdateRulerLabelMargin();
        }
        if (templateChanged || keepEdits)
        {
            _revision++;
            _exportGuard.OnTemplateChanged(template.Id, _revision);
            _result = null;
            _renderedRevision = -1;
            _png.IsEnabled = _psd.IsEnabled = _exportBoth.IsEnabled = false;
            _promoView.InvalidateResult(I18n.T(_english, "正在切换模板…", "Switching template…"));
            _acrylic3DView.InvalidateResult(I18n.T(_english, "正在切换模板…", "Switching template…"));
            _layersView.InvalidateResult(I18n.T(_english, "正在切换模板…", "Switching template…"));
            HidePreviewErrorBanner();
        }
        _fullQualityRevision = -1;
        _sandwichDelay.Stop();
        _backSandwichDelay.Stop();
        ClearDragLayers();
        ClearBackDragLayers();
        ClearBackProxy();
        string id = template.Id;
        bool isExt = id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase);
        var extPkg = isExt ? _akmtStore.TryGet(id) : null;
        var extManifest = extPkg?.Manifest;
        _brandTitle.Text = _english ? template.EnglishName : template.ChineseName;
        ToolTip.SetTip(_brandTitle, _brandTitle.Text);
        _removeAkmtBtn.IsVisible = isExt && extPkg?.IsInstalled == true;
        UpdateCutoutButtonState(template);
        UpdateTemplatePillsStyle();

        _ramBinaryColorsBox.IsVisible = id == "ram";
        bool isSkinpass = id == "skinpass";
        _skinpassUploadBox.IsVisible = isSkinpass;
        _genericMediaControls.IsVisible = !isSkinpass;
        _genericActionButtons.IsVisible = !isSkinpass;
        _backImgOpacityField.IsVisible = id is "ram" or "floppy";
        _backImgTransformSection.IsVisible = SupportsBackImage(id);
        _importBgBtn.IsVisible = id is "pass2" or "as25" or "endfield" || extManifest?.SupportsBackground == true;
        _genericBackUpload.IsVisible = !isSkinpass && SupportsBackImage(id);
        UpdateBackImageLabels();
        _importCustomLogoBtn.IsVisible = SupportsCustomLogo(id);
        _backSilSection.IsVisible = id is "ram" or "elite";

        bool extUsesChinese = extManifest is not null
            && (!extManifest.SplitFrontLayers || extManifest.Layers.Any(l => string.Equals(l?.Bind, "chineseName", StringComparison.OrdinalIgnoreCase)));
        bool showZh = extUsesChinese || id is "endfield" or "skinpass" or "hangtag" or "ram";
        bool showEn = !isSkinpass;
        _chineseNameField.IsVisible = showZh;
        _englishNameField.IsVisible = showEn;
        // Reflow "T 文字内容" top row cleanly: single visible field spans both columns (zero empty gap!).
        Grid.SetColumn(_englishNameField, showZh ? 1 : 0);
        Grid.SetColumnSpan(_englishNameField, showZh ? 1 : 2);
        Grid.SetColumnSpan(_chineseNameField, showEn ? 1 : 2);
        _zhScaleField.IsVisible = id is "endfield" or "ram";
        _textScaleField.IsVisible = id is not ("skinpass" or "nameplate" or "floppy" or "hangtag");

        bool showBarcode = id is "ram" or "pass1" or "pass2" or "elite" or "card";
        bool isCode39 = id is "pass1" or "pass2" or "elite";
        _barcodeField.IsVisible = showBarcode;
        _barcodePass39Controls.IsVisible = isCode39;

        _pass1BarcodeField.IsVisible = id == "pass1";
        _passColorsSection.IsVisible = id is "pass1" or "pass2" or "elite";
        _pass2BackTextSection.IsVisible = id is "pass2" or "as25" || extManifest?.SupportsBackBadgeTransform == true;
        _eliteStripField.IsVisible = id == "elite";
        _as25ColorsField.IsVisible = id == "as25" || extManifest?.SupportsDualBottomColors == true;
        _brandSection.IsVisible = id is "skinpass" or "hangtag";
        _hangtagTextFields.IsVisible = id == "hangtag";
        _hangtagBackColors.IsVisible = id == "hangtag";
        _skinpassFields.IsVisible = id == "skinpass";
        _factionSection.IsVisible = id is "elite" or "pass1" or "card" or "nameplate" or "floppy";
        _cardFields.IsVisible = id is "card" or "nameplate";
        _endfieldSection.IsVisible = id == "endfield";
        _badgeSection.IsVisible = id == "badge";
        _nameplateColorSection.IsVisible = id == "nameplate";
        _nameplateTextFields.IsVisible = id == "nameplate";
        _floppyShutterField.IsVisible = id == "floppy";
        _floppySigTransforms.IsVisible = id == "floppy";

        bool showSig = id is "card" or "floppy" or "skinpass";
        bool showSigColor = id == "card";
        _signatureRow.IsVisible = showSig;
        _signatureColorField.IsVisible = showSigColor;
        Grid.SetColumnSpan(_signatureField, showSigColor ? 1 : 2);
        UpdateTemplateDynamicLabels();
        _logoTransformSection.IsVisible = (!isExt && id is not ("skinpass" or "hangtag"))
            || extManifest?.SupportsBackBadgeTransform == true;

        _ramSection.IsVisible = id == "ram";
        _factionTextField.IsVisible = id is "ram" or "pass1" or "pass2" or "as25" || extManifest?.SupportsFactionText == true;
        _advancedCard.IsVisible = _ramSection.IsVisible || _factionTextField.IsVisible;

        var factory = TemplateDefaults(template, extManifest);
        if (keepEdits)
        {
            // Same ID, new artwork. Refresh the reset targets and invalidate old output
            // without writing controls, changing the dirty flag or recording an undo step.
            _factory = ParameterValues(factory);
            _importCoordinator.OnTemplateSwitched(id);
            _stageLogos = [];
            UpdateCardFitSize();
            UpdatePortraitLabels();
            if (!_timerArmed) _ = RefreshAsync();
            return;
        }
        var defaults = _savedByTemplate.TryGetValue(id, out var cached) ? cached : factory;
        if (templateChanged)
        {
            _importCoordinator.OnTemplateSwitched(id);
            _promoSettings.ClearInvalidDraft();
            _bgMedia = defaults.BackgroundAsset;
            _backImgMedia = defaults.BackImageAsset;
            _customLogoMedia = defaults.CustomLogoAsset;
            // Preserve exact per-template slot display names (Item 10)!
            if (_slotNamesByTemplate.TryGetValue(id, out var slotNames))
            {
                _bgFileName = _bgMedia.IsEmpty ? null : slotNames.BgName;
                _backImgFileName = _backImgMedia.IsEmpty ? null : slotNames.BackName;
            }
            else
            {
                _bgFileName = null;
                _backImgFileName = null;
            }
            _backDimensionsAssetId = 0;
        }
        if (cached is null && _logoPlacements.TryGetValue(id, out var logo) && logo is not null)
        {
            defaults = defaults with
            {
                LogoScale = logo.Scale > 0 ? logo.Scale : 1,
                LogoX = logo.X,
                LogoY = logo.Y,
                SkinpassFrontBrand = logo,
                HangtagBrandTransform = logo
            };
        }

        _suppressSchedule = true;
        try
        {
            _templateDefaults = defaults;
            LoadParameters(defaults, factory);
            _portraitMask = defaults.PortraitRevision == _portraitAssetRev ? defaults.PortraitMask : null;
            _portraitCrop = defaults.PortraitRevision == _portraitAssetRev ? defaults.PortraitCrop : null;
        }
        finally { _suppressSchedule = false; }
        UpdateBinaryPillsStyle();
        UpdatePortraitLabels();
        RecordComposition(reset: true);
        Schedule();
    }

    private void UpdateBackImageLabels()
    {
        _genericBackTitle.Text = I18n.T(_english, "背面立绘", "Back Portrait");
        _clearBackImgBtn.Content = I18n.T(_english, "清除背面图", "Clear Back Image");
    }

    private static void SelectChoice(ComboBox box, string value)
    {
        if (box.ItemsSource is not IEnumerable<ChoiceOption> items) return;
        var match = items.FirstOrDefault(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
        if (match is not null) box.SelectedItem = match;
    }

    /// <summary>
    /// Text edits share a non-resetting timer. A live layered transform already updates
    /// the canvas synchronously, so only that path can defer the final raster pass.
    /// </summary>
    private void Schedule() => SchedulePreview(portraitTransform: false, backTransform: false);

    private void SchedulePortraitTransform() => SchedulePreview(portraitTransform: true, backTransform: false);

    private void ScheduleBackPortraitTransform() => SchedulePreview(portraitTransform: false, backTransform: true);

    private void SchedulePreview(bool portraitTransform, bool backTransform)
    {
        if (_closed || _suppressSchedule) return;
        if (_proof.IsVisible) ToggleProof();
        RecordComposition();
        if (portraitTransform)
        {
            SyncOverlay(force: true);
            if (_portraitProxyBmp is not null && !_frontStage.IsLiveDragActive) ShowLiveDragGhost();
            _backDragLayersCurrent = false;
            HideLiveBackDragGhost();
            if (HasBackImage)
            {
                _backSandwichDelay.Stop();
                _backSandwichDelay.Start();
            }
        }
        else if (backTransform)
        {
            SyncOverlay(force: true);
            if (_backProxyBmp is not null && HasBackImage && !_backStage.IsLiveDragActive) ShowLiveBackDragGhost();
        }
        else
        {
            SyncOverlay();
            _dragLayersCurrent = false;
            _backDragLayersCurrent = false;
            if (_dragPlacement?.TemplateId != _selectedTemplate?.Id)
                ClearDragLayers();
            if (!string.Equals(_backDragTemplateId, _selectedTemplate?.Id, StringComparison.OrdinalIgnoreCase))
                ClearBackDragLayers();
            if (_dragProxyKey is { } key && key != (_portraitAssetRev, _alphaLevels.IsChecked == true,
                (int)_alphaBlack.Value, Math.Max((int)_alphaBlack.Value + 1, (int)_alphaWhite.Value), (float)_alphaGamma.Value))
                ClearPortraitProxy();
            HideLiveDragGhost();
            HideLiveBackDragGhost();
            if (HasActivePortrait)
            {
                _sandwichDelay.Stop();
                _sandwichDelay.Start();
            }
            if (HasBackImage)
            {
                _backSandwichDelay.Stop();
                _backSandwichDelay.Start();
            }
        }
        _revision++;
        MarkEdited();
        _exportGuard.OnDocumentEdited(_revision);
        bool live = _activeTab == PreviewTab.Cards && !IsTransformGesture &&
            ((portraitTransform && _face != CanvasFace.Back && _dragLayersCurrent && _frontStage.IsLiveDragActive)
            || (backTransform && _face != CanvasFace.Front && _backDragLayersCurrent && _backStage.IsLiveDragActive));
        if (!live && (_timerArmed || _busy)) return;
        if (live) _delay.Stop();
        _delay.Interval = TimeSpan.FromMilliseconds(live ? 40 : 16);
        _timerArmed = true;
        _delay.Start();
    }

    private void ScheduleImmediate()
    {
        if (_closed || _suppressSchedule) return;
        if (_proof.IsVisible) ToggleProof();
        RecordComposition();
        _revision++;
        _exportGuard.OnDocumentEdited(_revision);
        _timerArmed = false;
        _delay.Stop();
        if (_busy) return;
        _ = RefreshAsync();
    }

    private DocumentSnapshot BuildSnapshot(TemplateDefinition template, bool forExport = false, PromoSettingsSnapshot? promoSettings = null)
    {
        float F(TextBox b, float fallback = 0f) => StageOffset(b, fallback);
        string brandVal = (_brandSelect.SelectedItem as ChoiceOption)?.Value ?? "brand-14";
        string facVal = (_factionSelect.SelectedItem as ChoiceOption)?.Value ?? "rhodes-default";
        string classVal = (_classSelect.SelectedItem as ChoiceOption)?.Value ?? "MEDIC";
        var logoMode = _logoMode.SelectedIndex switch { 1 => LogoMode.Image, 2 => LogoMode.Text, _ => LogoMode.Default };
        var promoSnap = promoSettings ?? _promoSettings.Snapshot;
        var d = _templateDefaults ?? new DocumentSnapshot(template.TemplateId);
        return d with
        {
            EnglishName = _name.Text ?? "",
            ChineseName = _chineseName.Text ?? "",
            AlterSubName = _alter.Text ?? "",
            BadgeDataNo = _number.Text ?? "",
            ClassText = classVal,
            FactionText = _faction.Text ?? "",
            CodeText = _code.Text ?? "",
            CardSignature = _signature.Text ?? "",
            CardSignatureColor = string.IsNullOrWhiteSpace(_signatureColor.Text) ? null : _signatureColor.Text,
            ColorTop = _color.Text ?? "",
            ColorBottom = _colorBottom.Text ?? "",
            SolidColorMode = _solidColor.IsChecked == true,
            TextScale = (float)_textScale.Value,
            BarcodeSyncEnglish = _barcodeSync.IsChecked == true,
            BarcodeText = _barcodeCustom.Text ?? "",
            PassBarcodeRatio = (float)_barcodeRatio.Value,
            PassBarcodeStartStop = _barcodeStartStop.IsChecked == true,
            StripColorTop = string.IsNullOrWhiteSpace(_stripTop.Text) ? d.StripColorTop : _stripTop.Text,
            StripColorMid = string.IsNullOrWhiteSpace(_stripMid.Text) ? d.StripColorMid : _stripMid.Text,
            StripColorBottom = string.IsNullOrWhiteSpace(_stripBot.Text) ? d.StripColorBottom : _stripBot.Text,
            EliteTopStripColor = string.IsNullOrWhiteSpace(_eliteTopStrip.Text) ? d.EliteTopStripColor : _eliteTopStrip.Text,
            GradColorBottom = string.IsNullOrWhiteSpace(_gradBot.Text) ? d.GradColorBottom : _gradBot.Text,
            GradOpacity = (float)_gradOpacity.Value,
            Pass1BarcodeSyncTheme = _pass1BarcodeSyncTheme.IsChecked == true,
            Pass1BarcodeColor = _pass1BarcodeColor.Text,
            As25BottomColorLeft = _as25Left.Text,
            As25BottomColorRight = _as25Right.Text,
            BackTextScale = (float)_backTextScale.Value,
            BackTextX = F(_backTextX),
            BackTextY = F(_backTextY),
            BackSilhouetteSync = _backSilSync.IsChecked == true,
            BackSilhouetteScale = (float)_backSilScale.Value,
            BackSilhouetteX = F(_backSilX),
            BackSilhouetteY = F(_backSilY),
            CharacterName = template.Id == "ram" && !string.IsNullOrWhiteSpace(_chineseName.Text) ? _chineseName.Text : (_ramCharName.Text ?? "Mon3tr"),
            TopLabel1 = _ramTop1.Text ?? "SECRET",
            TopLabel2 = _ramTop2.Text ?? "OPERATION",
            SideLabelBold = _ramSideBold.Text ?? "RHODES",
            SideLabelLight = _ramSideLight.Text ?? "ISLAND INC.",
            CopyrightText = _ramCopyright.Text ?? "© HYPERGRYPH",
            BarTopTextColor = _ramBarTopInk,
            BarBottomTextColor = _ramBarBotInk,
            BarcodeColor = _ramBarcodeColor,
            LogoMode = logoMode,
            LogoText = _logoText.Text ?? "明日方舟",
            LogoColor = _ramLogoColor,
            LogoTintImage = _logoTint.IsChecked == true,
            LogoScale = (float)(template.Id == "hangtag" ? _brandScale : _logoScale).Value,
            LogoX = F(template.Id == "hangtag" ? _brandX : _logoX),
            LogoY = F(template.Id == "hangtag" ? _brandY : _logoY),
            LogoRotation = F(_logoRot),
            WatermarkText = _wmText.Text ?? "RHODES ISLAND",
            WatermarkColor = string.IsNullOrWhiteSpace(_wmColor.Text) ? "#ffffff" : _wmColor.Text,
            WatermarkScale = (float)_wmScale.Value,
            WatermarkOpacity = (float)_wmOpacity.Value,
            WatermarkHatched = _wmHatched.IsChecked == true,
            WatermarkOutline = _wmOutline.IsChecked == true,
            WatermarkMirrored = _wmMirrored.IsChecked == true,
            OutfitBrand = brandVal,
            SkinpassFrontBrand = new ImagePlacement(F(_brandX), F(_brandY), (float)_brandScale.Value),
            SkinpassBackPortraitOpacity = (float)_skinpassBackOp.Value,
            HangtagSkinName = _hangtagSkinName.Text ?? "见证荣光",
            HangtagBrand = _hangtagBrand.Text ?? "CROSSOVER",
            HangtagTheme = _hangtagTheme.Text ?? "女神异闻录3\nRELOAD",
            HangtagKeywords = _hangtagKeywords.Text ?? "FRIENDSHIP",
            HangtagBrandTop = _hangtagBrandTop.IsChecked == true,
            HangtagBrandTransform = new ImagePlacement(F(_brandX), F(_brandY), (float)_brandScale.Value),
            HangtagBackInkColor = string.IsNullOrWhiteSpace(_hangtagBackInk.Text) ? "#000000" : _hangtagBackInk.Text,
            HangtagBackGradientBottom = string.IsNullOrWhiteSpace(_hangtagBackGrad.Text) ? "#ffffff" : _hangtagBackGrad.Text,
            CardFactionLogo = facVal,
            CardTag = _cardTag.Text ?? d.CardTag,
            CardSubClass = _cardSubClass.Text ?? d.CardSubClass,
            ChineseNameScale = (float)_zhScale.Value,
            EndfieldBackgroundBlend = _endfieldBgBlend.SelectedItem as string ?? "linear-burn",
            EndfieldLogoBlend = _endfieldLogoBlend.SelectedItem as string ?? "overlay",
            BadgeThemeColor = string.IsNullOrWhiteSpace(_badgeTheme.Text) ? null : _badgeTheme.Text,
            BadgeInkColor = string.IsNullOrWhiteSpace(_badgeInk.Text) ? "#000000" : _badgeInk.Text,
            BadgeNewOpColor = string.IsNullOrWhiteSpace(_badgeNewOp.Text) ? "#ffffff" : _badgeNewOp.Text,
            BadgeLogoColor = string.IsNullOrWhiteSpace(_badgeLogo.Text) ? "#000000" : _badgeLogo.Text,
            NameplateBackground = _nameplateBg.SelectedItem is int bgIdx ? bgIdx : 1,
            NameplatePrimaryColor = string.IsNullOrWhiteSpace(_npPrimary.Text) ? "#5b9028" : _npPrimary.Text,
            NameplateSecondaryColor = string.IsNullOrWhiteSpace(_npSecondary.Text) ? "#a1e01a" : _npSecondary.Text,
            NameplateBackBlockColor = string.IsNullOrWhiteSpace(_npBackBlock.Text) ? "#5b9028" : _npBackBlock.Text,
            NameplateLine1 = string.IsNullOrWhiteSpace(_npLine1.Text)
                ? null
                : new NameplateLine(_npLine1.Text, d.NameplateLine1?.X ?? 0, d.NameplateLine1?.Y ?? 0, d.NameplateLine1?.Scale ?? 1,
                    string.IsNullOrWhiteSpace(_npLine1Color.Text) ? null : _npLine1Color.Text),
            NameplateLine2 = new NameplateLine(_npLine2.Text ?? "", d.NameplateLine2.X, d.NameplateLine2.Y, d.NameplateLine2.Scale,
                string.IsNullOrWhiteSpace(_npLine2Color.Text) ? null : _npLine2Color.Text),
            NameplateHasHole = promoSnap.NameplateHasHole,
            FloppyShutterColor = string.IsNullOrWhiteSpace(_floppyShutter.Text) ? "#a1e01a" : _floppyShutter.Text,
            FloppyFrontSignature = new ImagePlacement(F(_floppyFrontSigX), F(_floppyFrontSigY), (float)_floppyFrontSigScale.Value),
            FloppyBackSignature = new ImagePlacement(F(_floppyBackSigX), F(_floppyBackSigY), (float)_floppyBackSigScale.Value),
            PortraitAsset = _portraitMedia,
            PortraitFilePath = _portraitFilePath,
            ExpectedPortraitToken = _portraitToken,
            PortraitRevision = _portraitAssetRev,
            PortraitCanvasAligned = _canvasAlignedPortraitRevision == _portraitAssetRev,
            PortraitMaxDecodeEdge = forExport ? 0 : 2560,
            BackgroundAsset = _bgMedia,
            BackImageAsset = _backImgMedia,
            CustomLogoAsset = _customLogoMedia,
            PortraitMask = _portraitMask,
            PortraitCrop = _portraitCrop,
            PortraitScale = (float)_portraitScale.Value,
            PortraitScaleX = _portraitScaleX,
            PortraitScaleY = _portraitScaleY,
            PortraitX = F(_portraitX),
            PortraitY = F(_portraitY),
            PortraitRotationDeg = (float)_portraitRotSlider.Value,
            PortraitFlipH = _portraitFlipH,
            PortraitFlipV = _portraitFlipV,
            PortraitAlphaLevelsEnabled = _alphaLevels.IsChecked == true,
            PortraitAlphaBlack = (int)_alphaBlack.Value,
            PortraitAlphaWhite = Math.Max((int)_alphaBlack.Value + 1, (int)_alphaWhite.Value),
            PortraitAlphaGamma = (float)_alphaGamma.Value,
            BackImageScale = (float)_backImgScale.Value,
            BackImageX = F(_backImgX),
            BackImageY = F(_backImgY),
            BackImageOpacity = (float)_backImgOpacity.Value,
            PromoLayout = promoSnap.Layout,
            PromoBgColor = promoSnap.BgColor,
            Pass2BgOpacity = promoSnap.Pass2BgOpacity
        };
    }

    private void ShowPreviewErrorBanner(string errorMessage, bool isPortraitSourceError)
    {
        _lastPreviewErrorIsPortraitSource = isPortraitSourceError;
        _previewErrorText.Text = I18n.T(_english,
            $"预览已过期（渲染失败）：{errorMessage}",
            $"Preview stale (render failed): {errorMessage}");
        _previewRelocateBtn.IsVisible = isPortraitSourceError;
        _previewRemovePortraitBtn.IsVisible = isPortraitSourceError && HasActivePortrait;
        _previewErrorBanner.IsVisible = true;
        _frontCardBorder.Opacity = 0.45;
        _backCardBorder.Opacity = 0.45;
    }

    private void HidePreviewErrorBanner()
    {
        _lastPreviewErrorIsPortraitSource = false;
        _previewErrorBanner.IsVisible = false;
        _frontCardBorder.Opacity = 1.0;
        _backCardBorder.Opacity = 1.0;
    }

    private async Task RefreshAsync()
    {
        if (_closed || _busy || (IsPortraitGesture && _dragLayersCurrent) || (IsBackPortraitGesture && _backDragLayersCurrent) || _selectedTemplate is not { } template) return;
        _busy = true;
        int revision = _revision;
        bool needFull = _activeTab is PreviewTab.Promo or PreviewTab.Acrylic3D or PreviewTab.Layers;
        var extPkg = template.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? _akmtStore.TryGet(template.Id) : null;
        var snapshot = BuildSnapshot(template, forExport: needFull);
        // Only intermediate fallback frames use the on-screen card resolution.
        // Release/capture loss advances the revision and requests the normal preview.
        int previewEdge = 1280;
        if (!needFull && IsTransformGesture && _dragMoved && _overlay.TransformCardRect is { Width: > 1, Height: > 1 } card)
            previewEdge = (int)Math.Clamp(Math.Ceiling(Math.Max(card.Width, card.Height) * RenderScaling), 768, 1280);
        try
        {
            var result = await Task.Run(() => needFull
                ? _renderer.Render(snapshot, _assets, extPkg, _library)
                : _renderer.RenderPreview(snapshot, _assets, extPkg, _library, maxPreviewEdge: previewEdge));
            if (_closed) return;
            // In-flight frames from the current drag keep the artwork moving while newer edits queue.
            bool currentDragFrame = IsTransformGesture && _dragMoved && revision > _dragStartRevision;
            if ((revision != _revision && !currentDragFrame) || !ReferenceEquals(template, _selectedTemplate))
                return;

            bool fullQuality = needFull || result.Layers.Count > 0;
            if (!_exportGuard.TryAcceptRenderSuccess(template.Id, revision, fullQuality, result.PortraitSourceStamp,
                    renderedForExport: needFull && snapshot.PortraitMaxDecodeEdge == 0))
                return;

            if (_activeCutoutView is { } editing) _ = RefreshReferenceAsync(editing, snapshot, revision);
            HidePreviewErrorBanner();
            _stageLogos = result.StageLogos;
            if (_stageSelection == StageSelection.Logo && GetLogoGeometry(_logoOnBack) is null)
                _stageSelection = StageSelection.None;
            if (_proof.IsVisible) ToggleProof();
            WriteOrReplaceStageBitmap(ref _bitmap, result.Preview, _frontStage);
            if (result.BackPreview is { } back)
            {
                WriteOrReplaceStageBitmap(ref _backBitmap, back, _backStage);
            }
            else
            {
                var oldBack = _backBitmap;
                _backBitmap = null;
                _backStage.SetBaseBitmap(null);
                oldBack?.Dispose();
            }
            if (_activeHandle == TransformHandle.None && revision == _revision)
            {
                HideLiveDragGhost();
                HideLiveBackDragGhost();
            }
            ApplyFaces();
            SyncOverlay(force: true);

            // Retain only the current document's full-resolution surfaces across tab changes.
            if (_result is { Layers.Count: > 0 } && !ReferenceEquals(_result, result))
            {
                if (_activeTab != PreviewTab.Promo) _promoView.InvalidateResult();
                if (_activeTab != PreviewTab.Acrylic3D) _acrylic3DView.InvalidateResult();
                if (_activeTab != PreviewTab.Layers) _layersView.InvalidateResult();
            }
            _result = result;
            _renderedRevision = revision;
            if (fullQuality)
                _fullQualityRevision = revision;
            bool canExport = result.Diagnostic is null && !_exportGuard.IsExportBlocked(out _);
            _png.IsEnabled = _psd.IsEnabled = _exportBoth.IsEnabled = canExport;
            string suffix = extPkg is null ? "" : "  ·  .akmt";
            SetStatus(en => $"{(en ? template.EnglishName : template.ChineseName)}  ·  {template.Width} × {template.Height} px  ·  {template.Dpi} DPI{suffix}");

            // Keep active inline tab live-updated!
            if (_activeTab == PreviewTab.Promo)
                _promoView.SetSource(snapshot, result, extPkg, _promoBgColor, _pass2BgOpacity, _npHoleBox.IsChecked == true, revision);
            else if (_activeTab == PreviewTab.Acrylic3D)
                _acrylic3DView.SetSource(result, _assets, GetActive3DThemeColor(), _npHoleBox.IsChecked == true, resetCamera: false, mainRevision: revision);
            else if (_activeTab == PreviewTab.Layers)
                _layersView.SetResult(result, revision);

            // Lazily warm up drag proxy/sandwich ONLY outside _busy so typing never stalls!
            if (snapshot.HasPortrait && (!_dragLayersCurrent || _portraitProxyBmp is null) && !_sandwichBusy)
            {
                _sandwichDelay.Stop();
                _sandwichDelay.Start();
            }
            if (SupportsBackImage(template.Id) && !snapshot.BackImageAsset.IsEmpty
                && (!_backDragLayersCurrent || _backProxyBmp is null) && !_backSandwichBusy)
            {
                _backSandwichDelay.Stop();
                _backSandwichDelay.Start();
            }
        }
        catch (Exception ex)
        {
            if (!_closed && ReferenceEquals(template, _selectedTemplate))
            {
                var baseEx = ex.GetBaseException();
                string msg = baseEx.Message;
                if (_exportGuard.TryAcceptRenderFailure(template.Id, revision, msg))
                {
                    if (_proof.IsVisible) ToggleProof();
                    HideLiveDragGhost();
                    HideLiveBackDragGhost();
                    _png.IsEnabled = _psd.IsEnabled = _exportBoth.IsEnabled = false;
                    string subMsg = I18n.T(_english, $"当前预览失败，无法导出：{msg}", $"Preview failed, export blocked: {msg}");
                    _promoView.InvalidateResult(subMsg);
                    _acrylic3DView.InvalidateResult(subMsg);
                    _layersView.InvalidateResult(subMsg);
                    ShowPreviewErrorBanner(msg, baseEx is PortraitSourceException);
                    SetStatus(en => I18n.T(en, $"预览失败：{msg}", $"Preview failed: {msg}"));
                }
            }
        }
        finally
        {
            _busy = false;
            if (_closed) _renderer.Dispose();
            else if (revision != _revision && !_timerArmed)
            {
                _ = RefreshAsync();
            }
        }
    }

    // These private MemoryStreams have zero origin and are never reused after encoding.
    // Keep only the written range, excluding any unused capacity from validation and output.
    private static ReadOnlyMemory<byte> EncodedBytes(MemoryStream stream) =>
        stream.GetBuffer().AsMemory(0, checked((int)stream.Length));

    private async Task HandleDroppedFileAsync(string path, SlotImportTicket? preReservedTicket = null)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".tfproj") { await OpenProjectAsync(path); return; }
        if (ext is ".akmt" or ".zip")
        {
            await ImportTemplateAsync(path);
            return;
        }
        if (!CutoutStudioView.IsSupported(path)) return;
        if (_activeTab == PreviewTab.Cutout)
        {
            if (_activeCutoutView is { } view) await view.LoadPathAsync(path);
            return;
        }
        if (ext == ".psd")
        {
            await LoadPsdPortraitAsync(path, preReservedTicket);
            return;
        }
        var ticket = preReservedTicket ?? _importCoordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        try
        {
            int natW = 0, natH = 0;
            string? token = null;
            var original = ImmutableMediaBytes.Empty;
            await Task.Run(() =>
            {
                var (fs, stamp) = PortraitSourceValidator.OpenAndStampReadableFile(path, true);
                using (fs)
                {
                    token = stamp.ContentToken;
                    original = ImmutableMediaBytes.FromStream(fs);
                    (natW, natH) = ProjectMediaValidator.ValidateRaster(original);
                }
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || _activeTab == PreviewTab.Cutout) return;

            // Commit only after full probe succeeds so failed imports never wipe the active portrait!
            _importCoordinator.CommitFrontChange();
            NextPortraitRevision();
            _portraitMedia = ImmutableMediaBytes.Empty;
            _portraitFilePath = path;
            ProtectPath(path);
            _portraitToken = token;
            _linkedOriginal = original;
            _portraitNatW = natW;
            _portraitNatH = natH;
            _portraitMask = null;
            _portraitCrop = null;
            if (_face == CanvasFace.Back) { _face = CanvasFace.Front; ApplyFaces(); }
            _stageSelection = StageSelection.FrontPortrait;
            ClearPortraitProxy();
            ClearDragLayers();
            ClearBackDragLayers();
            string fn = Path.GetFileName(path);
            RememberAsset(path, ImportSlotKind.FrontPortrait, original);
            UpdateModePillsStyle();
            UpdatePortraitLabels();
            SyncOverlay();
            SetStatus(en => I18n.T(en, $"已加载立绘：{fn}（{natW}×{natH}）", $"Loaded portrait: {fn} ({natW}×{natH})"));
            Schedule();
        }
        catch (Exception ex)
        {
            if (!_closed && _importCoordinator.IsRequestCurrent(ticket) && _activeTab != PreviewTab.Cutout)
            {
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"立绘导入失败：{msg}", $"Portrait import failed: {msg}"));
            }
        }
    }

    private async Task PickBgOrPsdAsync()
    {
        var ticket = _importCoordinator.BeginRequest(ImportSlotKind.Background);
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.T(_english, "选择拱形窗背景立绘 / 分层 PSD", "Pick Arch Background / Layered PSD"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Image / PSD") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.psd"] }]
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket)) return;
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) await HandleDroppedBgOrPsdAsync(path, ticket);
        }
        catch (Exception ex)
        {
            if (!_closed && _importCoordinator.IsRequestCurrent(ticket))
            {
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"背景选择失败：{msg}", $"Background picker failed: {msg}"));
            }
        }
    }

    private async Task HandleDroppedBgOrPsdAsync(string path, SlotImportTicket? preReservedTicket = null)
    {
        var template = _selectedTemplate;
        if (template is null) return;
        string templateId = template.Id;
        var ticket = preReservedTicket ?? _importCoordinator.BeginRequest(ImportSlotKind.Background);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".psd")
        {
            if (_activeTab == PreviewTab.Cutout)
            {
                if (await ShowChoiceDialogAsync(I18n.T(_english, "导入 PSD 背景", "Import PSD Background"),
                        I18n.T(_english, "工作台内仅可导入合并背景。要分离正面与背景，请先返回主画布。",
                            "Only a flattened background can be imported here. Return to the canvas to split the PSD."),
                        I18n.T(_english, "仅替换背景", "Replace Background Only"), null,
                        I18n.T(_english, "取消", "Cancel"), defaultCancel: true) == 0 && !_closed && _importCoordinator.IsRequestCurrent(ticket))
                    await LoadFlattenedPsdBackgroundAsync(path, templateId, ticket);
                return;
            }
            // Item 17: When a front portrait already exists, explicitly let user choose BG-only vs Split Front+BG vs Cancel!
            if (HasActivePortrait)
            {
                int choice = await ShowChoiceDialogAsync(
                    I18n.T(_english, "从背景入口导入 PSD", "Import PSD via Background Slot"),
                    I18n.T(_english, "当前已加载正面立绘。请选择如何处理这份 PSD 文件：",
                        "A front portrait is already loaded. Choose how to import this PSD:"),
                    I18n.T(_english, "仅替换拱形窗背景（保留正面）", "Replace Background Only"),
                    I18n.T(_english, "分离导入正面 + 背景（替换当前立绘）", "Split Front + Background"),
                    I18n.T(_english, "取消", "Cancel"));
                if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || choice == 2 || choice < 0) return;
                if (choice == 0)
                {
                    await LoadFlattenedPsdBackgroundAsync(path, templateId, ticket);
                    return;
                }
            }
            // Item 16: Before splitting PSD into Front+BG, verify NO newer front portrait committed while picker/dialog waited!
            if (_closed || !_importCoordinator.CanCommitBackgroundPsdSplit(ticket))
                return;
            if (_activeTab == PreviewTab.Cutout) return;
            var frontTicket = _importCoordinator.BeginRequest(ImportSlotKind.FrontPortrait);
            await LoadPsdPortraitAsync(path, frontTicket, ticket);
            return;
        }
        if (ext is ".png" or ".jpg" or ".jpeg" or ".webp")
        {
            try
            {
                var media = await Task.Run(() =>
                {
                    var loaded = ImmutableMediaBytes.FromFile(path);
                    ProjectMediaValidator.ValidateRaster(loaded);
                    return loaded;
                });
                if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                    return;
                ProtectPath(path);
                _bgMedia = media;
                _bgFileName = Path.GetFileName(path);
                RememberAsset(path, ImportSlotKind.Background, media);
                ClearDragLayers();
                UpdatePortraitLabels();
                SetStatus(en => I18n.T(en, $"已加载拱形窗背景：{_bgFileName}", $"Loaded arch background: {_bgFileName}"));
                Schedule();
            }
            catch (Exception ex)
            {
                if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                    return;
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"背景导入失败：{msg}", $"Background import failed: {msg}"));
            }
        }
    }

    private async Task LoadFlattenedPsdBackgroundAsync(string path, string templateId, SlotImportTicket ticket)
    {
        try
        {
            SetStatus(en => I18n.T(en, "正在解析 PSD 作为背景图…", "Parsing PSD for background…"));
            var media = await Task.Run(() =>
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536);
                var flat = PsdReader.ReadFlattened(fs);
                using var ms = new MemoryStream();
                PngExport.Write(ms, flat, 300);
                ms.Position = 0;
                return ImmutableMediaBytes.FromStream(ms);
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                return;
            ProtectPath(path);
            _bgMedia = media;
            _bgFileName = Path.GetFileName(path);
            RememberAsset(path, ImportSlotKind.Background, media);
            ClearDragLayers();
            UpdatePortraitLabels();
            SetStatus(en => I18n.T(en, $"已仅替换背景图：{_bgFileName}（已保留当前正面立绘）", $"Replaced background only: {_bgFileName} (front preserved)"));
            Schedule();
        }
        catch (Exception ex)
        {
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || !string.Equals(_selectedTemplate?.Id, templateId, StringComparison.OrdinalIgnoreCase))
                return;
            string msg = ex.GetBaseException().Message;
            SetStatus(en => I18n.T(en, $"背景 PSD 解析失败：{msg}", $"Background PSD parse failed: {msg}"));
        }
    }

    private async Task PickPortraitOrPsdAsync()
    {
        if (_activeTab == PreviewTab.Cutout)
        {
            if (_activeCutoutView is { } view) await view.PickAsync();
            return;
        }
        // BeginRequest only advances async request sequence, NOT CommittedFrontVersion — so pressing Esc
        // to cancel this picker never invalidates an active Cutout Studio session or draft (Item 01 / 19).
        var ticket = _importCoordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.ImportPortrait(_english),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Image / PSD") { Patterns = CutoutStudioView.ImagePatterns }]
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || _activeTab == PreviewTab.Cutout) return;
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) await HandleDroppedFileAsync(path, ticket);
        }
        catch (Exception ex)
        {
            if (!_closed && _importCoordinator.IsRequestCurrent(ticket))
            {
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"立绘选择失败：{msg}", $"Portrait picker failed: {msg}"));
            }
        }
    }

    private async Task PickImageAsync(ImportSlotKind slot, Action<ImmutableMediaBytes, string> assign, Func<bool, string> title, Func<bool, string, string> status,
        bool allowSvg = false, string? sourcePath = null)
    {
        var templateId = _selectedTemplate?.Id;
        var ticket = _importCoordinator.BeginRequest(slot);
        try
        {
            var path = sourcePath;
            if (path == null)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title(_english),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Image") { Patterns = allowSvg
                        ? ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.svg"] : ["*.png", "*.jpg", "*.jpeg", "*.webp"] }]
                });
                if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || templateId != _selectedTemplate?.Id) return;
                path = files.FirstOrDefault()?.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path)) return;
            }
            var media = await Task.Run(() =>
            {
                var loaded = ImmutableMediaBytes.FromFile(path);
                if (!allowSvg || !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    ProjectMediaValidator.ValidateRaster(loaded);
                }
                else
                {
                    // A recent SVG may have changed on disk since it was last imported.
                    using var stream = loaded.OpenReadStream();
                    using var svg = new Svg.Skia.SKSvg();
                    if (svg.Load(stream) is not { CullRect.IsEmpty: false })
                        throw new InvalidDataException("Invalid SVG file.");
                }
                return loaded;
            });
            if (_closed || !_importCoordinator.IsRequestCurrent(ticket) || templateId != _selectedTemplate?.Id) return;
            string fn = Path.GetFileName(path);
            ProtectPath(path);
            assign(media, fn);
            RememberAsset(path, slot, media);
            UpdatePortraitLabels();
            SetStatus(en => status(en, fn));
            Schedule();
        }
        catch (Exception ex)
        {
            if (!_closed && _importCoordinator.IsRequestCurrent(ticket) && templateId == _selectedTemplate?.Id)
            {
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"图片加载失败：{msg}", $"Image load failed: {msg}"));
            }
        }
    }

    private async Task LoadPsdPortraitAsync(string path, SlotImportTicket? preReservedFrontTicket = null, SlotImportTicket? preReservedBgTicket = null)
    {
        var templateId = _selectedTemplate?.Id;
        var frontTicket = preReservedFrontTicket ?? _importCoordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        var bgTicket = preReservedBgTicket ?? _importCoordinator.BeginRequest(ImportSlotKind.Background);
        bool StillCurrent() => !_closed && _importCoordinator.IsRequestCurrent(frontTicket)
            && templateId == _selectedTemplate?.Id && _activeTab != PreviewTab.Cutout;
        try
        {
            SetStatus(en => I18n.T(en, "正在解析分层 PSD…", "Parsing layered PSD…"));
            var (doc, split) = await Task.Run(() =>
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536);
                var d = PsdReader.Read(fs);
                return (d, PsdReader.SplitE2(d));
            });
            if (!StillCurrent()) return;
            if (split.LayerCount == 0 || (split.Portrait is null && split.Background is null))
            {
                SetStatus(en => I18n.T(en, "PSD 中未找到可用图层，未修改当前立绘。", "No usable layers found in PSD."));
                return;
            }

            // Item 04: If PSD has >=3 visible layers with unknown/ambiguous naming or hidden print character, let user pick layers with preview!
            if (split.IsAmbiguous)
            {
                var selection = await ShowPsdLayerPickerAsync(doc, split.PortraitLayerName, split.Recognition);
                if (selection is null)
                {
                    if (StillCurrent())
                        SetStatus(en => I18n.T(en, "已取消 PSD 导入，保留原有素材。", "Cancelled PSD import; existing assets preserved."));
                    return;
                }
                if (!StillCurrent()) return;
                var (pIdx, bgIndices) = selection.Value;
                split = await Task.Run(() => PsdReader.SplitE2(doc, pIdx, bgIndices));
                if (!StillCurrent()) return;
            }

            // Item 18: Encode both portrait & background PNGs completely on background thread!
            SetStatus(en => I18n.T(en, "正在编码 PSD 分离图层…", "Encoding split PSD layers…"));
            var encoded = await Task.Run(() =>
            {
                var pMedia = split.Portrait is not null
                    ? EncodeRgbaToImmutablePng(split.Portrait, 300)
                    : ImmutableMediaBytes.Empty;
                var bMedia = split.Background is not null
                    ? EncodeRgbaToImmutablePng(split.Background, 300)
                    : ImmutableMediaBytes.Empty;
                return (Portrait: pMedia, Background: bMedia,
                    NatW: split.Portrait?.Width ?? 0, NatH: split.Portrait?.Height ?? 0);
            });
            if (!StillCurrent()) return;

            // Commit atomically ONLY after decode + encode succeed!
            _importCoordinator.CommitFrontChange();
            ProtectPath(path);
            ForgetLink();
            _portraitMask = null;
            _portraitCrop = null;
            _portraitMedia = encoded.Portrait;
            _portraitFilePath = null;
            NextPortraitRevision();
            _portraitNatW = encoded.NatW;
            _portraitNatH = encoded.NatH;
            if (!encoded.Portrait.IsEmpty) RememberAsset(path, ImportSlotKind.FrontPortrait, encoded.Portrait);
            if (_importCoordinator.IsRequestCurrent(bgTicket))
            {
                _bgMedia = encoded.Background;
                _bgFileName = !encoded.Background.IsEmpty ? Path.GetFileName(path) : null;
            }
            if (!encoded.Portrait.IsEmpty)
                if (_face == CanvasFace.Back) { _face = CanvasFace.Front; ApplyFaces(); }
                _stageSelection = StageSelection.FrontPortrait;
            ClearPortraitProxy();
            ClearDragLayers();
            ClearBackDragLayers();
            int lc = split.LayerCount;
            string? subj = split.PortraitLayerName;
            var recognition = split.Recognition;
            UpdatePortraitLabels();
            if (recognition == PsdSplitRecognition.TerraForgePrintPsd)
            {
                SetStatus(en => I18n.T(en,
                    $"已识别印刷 PSD（{lc} 层），提取「{subj ?? "人物层"}」（不含背面/文字；印刷 PSD 无法反推原始排版参数）",
                    $"Print PSD recognized ({lc} layers), extracted '{subj ?? "Character"}' (back/text excluded; layout params cannot be reverse-engineered)"));
            }
            else
            {
                SetStatus(en => I18n.T(en,
                    $"PSD 分离完成（共 {lc} 层，主体：{subj ?? "无"}）",
                    $"PSD split complete ({lc} layers, subject: {subj ?? "none"})"));
            }
            Schedule();
        }
        catch (Exception ex)
        {
            if (StillCurrent())
            {
                string msg = ex.GetBaseException().Message;
                SetStatus(en => I18n.T(en, $"PSD 解析失败：{msg}", $"PSD parse failed: {msg}"));
            }
        }

        static ImmutableMediaBytes EncodeRgbaToImmutablePng(RgbaBuffer buf, int dpi)
        {
            using var ms = new MemoryStream();
            PngExport.Write(ms, buf, dpi);
            ms.Position = 0;
            return ImmutableMediaBytes.FromStream(ms);
        }
    }

    private async Task ImportTemplateAsync(string path)
    {
        if (_closed || LayoutBusy) return;
        try
        {
            var plan = _akmtStore.PrepareImport(path);
            var previous = plan.Previous;
            var candidate = plan.Candidate;
            if (plan.Identical && previous is { IsInstalled: true })
            {
                _akmtStore.CommitImport(plan, _paths);
                SetStatus(en => I18n.T(en, $"相同模板已安装，当前编辑已保留：{previous.Manifest.Name}",
                    $"Identical template installed. Edits kept: {previous.Manifest.Name}"));
                return;
            }

            var selected = _selectedTemplate;
            bool active = previous != null && string.Equals(selected?.Id, previous.Id, StringComparison.OrdinalIgnoreCase);
            int index = _templateItems.FindIndex(t => t.Id == previous?.Id);
            if (previous != null && index < 0) throw new InvalidOperationException("Template list changed.");
            if (plan.RequiresConfirmation)
            {
                string backup = previous!.IsInstalled
                    ? PT("旧版将备份到用户数据目录的 template-backups，可重新导入。",
                        "The old version will be saved in template-backups under user data for reimport.")
                    : PT("原本地模板文件将保留。", "The original local file will be kept.");
                int answer = await ShowChoiceDialogAsync(PT("更新同 ID 的模板？", "Update template with the same ID?"),
                    PT($"“{previous.Manifest.Name}”与“{candidate.Manifest.Name}”的 ID 相同（{previous.Id}），内容不同。更新会影响使用它的工程，画布和图层可能变化。保留参数、素材和当前编辑历史。{backup}",
                        $"“{previous.Manifest.Name}” and “{candidate.Manifest.Name}” share ID {previous.Id} but differ in content. Projects using this template may change in size or layout. Parameters, images and current edit history will be kept. {backup}"),
                    PT("更新并保留编辑", "Update and keep edits"), null, PT("取消", "Cancel"), defaultCancel: true);
                if (answer != 0) return;
            }
            // Updating an inactive template never leaves the current document or its draft.
            if ((previous == null || active && !plan.Identical) && !await ConfirmLeaveCutoutAsync()) return;
            if (_closed || LayoutBusy || !ReferenceEquals(selected, _selectedTemplate)) return;
            var pkg = _akmtStore.CommitImport(plan, _paths, confirmReplacement: plan.RequiresConfirmation);
            if (previous == null)
            {
                ReloadTemplateList(pkg.Id);
                ApplyTemplateDefaults();
            }
            else if (plan.Identical)
            {
                // Installing a local package changes only its origin, even in Cutout Studio.
                if (active) _removeAkmtBtn.IsVisible = true;
                RebuildTemplatePills();
            }
            else
            {
                // Retain unrelated definitions by reference, including any in-flight render.
                var definition = pkg.ToDefinition();
                _templateItems[index] = definition;
                _styleCache.Remove(pkg.Id);
                if (active) _selectedTemplate = definition;
                RebuildTemplatePills();
                UpdateDirText();
                if (active) ApplyTemplate(keepEdits: true);
            }
            SetStatus(en => I18n.T(en, $"已导入外部模板：{pkg.Manifest.Name}", $"Imported template: {pkg.Manifest.Name}"));
        }
        catch (Exception ex)
        {
            string msg = ex.Message;
            SetStatus(en => I18n.T(en, $"导入模板失败：{msg}", $"Template import failed: {msg}"));
        }
    }

    private async Task ImportAkmtAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = I18n.ImportAkmt(_english),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("AKMT Template") { Patterns = ["*.akmt", "*.zip"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await HandleDroppedFileAsync(path);
    }

    private async Task RemoveSelectedAkmtAsync()
    {
        if (_selectedTemplate is not { } template || _akmtStore.TryGet(template.Id) is not { IsInstalled: true } package) return;
        string file = Path.GetFileName(package.SourcePath);
        var choice = await ShowChoiceDialogAsync(
            I18n.T(_english, "移除外部模板", "Remove External Template"),
            I18n.T(_english, $"要移除「{template.ChineseName}」吗？将删除已安装的副本（{file}）和当前模板设置。需要重新导入才能再次使用。",
                $"Remove “{template.EnglishName}”? This deletes the installed copy ({file}) and its settings. Import it again to use it."),
            I18n.T(_english, "确认移除", "Remove"), null, I18n.T(_english, "取消", "Cancel"), defaultCancel: true);
        if (choice != 0 || !await ConfirmLeaveCutoutAsync() || _closed || _selectedTemplate?.Id != template.Id ||
            !ReferenceEquals(package, _akmtStore.TryGet(template.Id))) return;
        try
        {
            if (!_akmtStore.RemoveInstalled(template.Id))
            {
                SetStatus(en => I18n.T(en, "模板已变化，未移除", "Template changed. Nothing removed."));
                return;
            }
            _savedByTemplate.Remove(template.Id);
            _browse.RemoveTemplate(template.Id);
            ReloadTemplateList(null);
            ApplyTemplateDefaults();
            SetStatus(en => I18n.T(en, $"已移除外部模板：{template.ChineseName}", $"Removed external template: {template.EnglishName}"));
        }
        catch (Exception ex)
        {
            SetStatus(en => I18n.T(en, $"移除模板失败：{ex.Message}", $"Could not remove template: {ex.Message}"));
        }
    }

    private async Task OpenLibraryAsync()
    {
        var win = new CustomLibraryWindow(_library, _english, _theme);
        await win.ShowDialog(this);
        if (win.Changed)
        {
            LoadBrandsAndFactions();
            UpdateDirText();
            Schedule();
        }
    }

    private void SavePrefs()
    {
        _prefsDelay.Stop();
        try
        {
            Directory.CreateDirectory(_paths.UserData);
            string id = _selectedTemplate?.Id ?? "ram";
            foreach (var (templateId, snapshot) in _savedByTemplate)
                _logoPlacements[templateId] = StageElementPlacement.LogoPlacement(snapshot);
            if (_activeTemplateId == id)
            {
                bool brand = id is "skinpass" or "hangtag";
                _logoPlacements[id] = new(ReadOffset(brand ? _brandX : _logoX), ReadOffset(brand ? _brandY : _logoY),
                    (float)(brand ? _brandScale : _logoScale).Value);
            }
            var promoSnap = _promoSettings.Snapshot;
            _promoBgColor = promoSnap.BgColor;
            _pass2BgOpacity = promoSnap.Pass2BgOpacity;
            File.WriteAllText(PrefsPath, JsonSerializer.Serialize(new UiPrefs(_english, id, promoSnap.BgColor, _nameplateHasHole,
                promoSnap.Pass2BgOpacity, _theme.IsLight, _logoPlacements, _snapping, _recentProjects.ToArray(), _layout, _canvasPrefs,
                _recentColors.ToArray(), _favoriteColors.ToArray(), _browse.Favorites.ToArray(),
                _browse.Recent.ToArray(), _browse.Assets.ToArray(), _outputOptions, promoSnap.Layout, _acrylic3DView.Bookmark, _theme.IsIndustrial)));
        }
        catch { }

        float ReadOffset(TextBox box) => StageOffset(box);
    }

    private void QueuePreferences()
    {
        if (_closed || _suppressSchedule) return;
        _prefsDelay.Stop();
        _prefsDelay.Start();
    }

    private static string SafeFileStem(string templateId)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(templateId.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private async Task<bool> RelocatePortraitSourceAsync()
    {
        if (_activeTab == PreviewTab.Cutout) return false;
        var revision = _portraitAssetRev;
        var token = _portraitToken;
        var ticket = _importCoordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = I18n.T(_english, "重新定位原图文件", "Relocate Missing Portrait Source"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Image") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }]
        });
        string? newPath = files.FirstOrDefault()?.TryGetLocalPath();
        if (_closed || _activeTab == PreviewTab.Cutout || string.IsNullOrWhiteSpace(newPath)) return false;
        try
        {
            var stamp = await Task.Run(() => PortraitSourceValidator.ProbeReadableFile(newPath, true));
            if (_closed || _activeTab == PreviewTab.Cutout || _portraitAssetRev != revision ||
                !_importCoordinator.IsRequestCurrent(ticket) || token == null) return false;
            PortraitSourceValidator.CheckContent(newPath, token, stamp);
            ProtectPath(newPath);
            _portraitFilePath = newPath;
            _importCoordinator.CommitFrontChange();
            _compositionHistory.Map(c => c.Media.Token == token ? c with { Media = c.Media with { Path = newPath } } : c);
            ClearPortraitProxy();
            ClearDragLayers();
            UpdatePortraitLabels();
            ScheduleImmediate();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(en => I18n.T(en, $"定位失败，已保留编辑内容。{ex.Message}", $"Relocation failed. Edits preserved. {ex.Message}"));
            return false;
        }
    }

    private async Task<bool> HandlePortraitSourceErrorForExportAsync(PortraitSourceException ex)
    {
        if (_activeTab == PreviewTab.Cutout)
        {
            SetStatus(en => I18n.T(en, "主画布原图不可用。请先返回主画布重新定位或移除立绘。",
                "Source unavailable. Return to the canvas to relocate or remove the portrait."));
            return false;
        }
        int choice = await ShowChoiceDialogAsync(
            I18n.T(_english, "原图素材不可用，已阻止导出", "Portrait Source Unavailable — Export Blocked"),
            I18n.T(_english,
                $"无法读取原图文件（{ex.Message}）。为防止导出空白人物层，请选择重新定位原图或明确移除当前立绘：",
                $"Cannot read portrait source ({ex.Message}). Export was blocked to prevent a blank character layer:"),
            I18n.T(_english, "重新定位原图", "Relocate Source"),
            I18n.T(_english, "移除立绘（留空导出）", "Remove Portrait"),
            I18n.T(_english, "取消导出", "Cancel"));
        if (choice == 0)
            return await RelocatePortraitSourceAsync();
        return choice == 1 && await ClearFrontPortraitAsync(confirmed: true);
    }

    private async Task<bool> ConfirmCutoutOutputAsync(bool config)
    {
        if (_activeTab != PreviewTab.Cutout) return true;
        if (_activeCutoutView is not { IsBusy: false } view || _leavingCutoutPromptActive)
        {
            SetStatus(en => I18n.T(en, "请等待工作台操作完成后再试", "Wait for Cutout Studio to finish and retry."));
            return false;
        }
        if (!view.HasUnsavedChanges) return true;
        _leavingCutoutPromptActive = true;
        try
        {
            var choice = await ShowChoiceDialogAsync(
                I18n.T(_english, "有尚未应用的抠图更改", "Unapplied Cutout Edits"),
                I18n.T(_english, "使用主画布将忽略本次草稿并保留工作台。应用草稿会返回主画布，之后取消文件保存也不会撤销应用。",
                    "Using the main canvas keeps the draft open and excludes its changes. Applying returns to the canvas even if you cancel the file picker.")
                    + (view.HasOriginalDraft ? I18n.T(_english, "应用新图会释放原草稿。", " Applying the new portrait releases the original draft.") : "")
                    + (config ? I18n.T(_english, "配置只保存参数，不含图片。", " Configs store parameters only, without images.") : ""),
                config ? I18n.T(_english, "应用并保存配置", "Apply & Save Config") : I18n.T(_english, "应用并导出", "Apply & Export"),
                config ? I18n.T(_english, "仅保存主画布配置", "Save Canvas Config") : I18n.T(_english, "仅导出主画布", "Export Canvas Only"),
                I18n.T(_english, "取消", "Cancel"), defaultCancel: true);
            if (_closed || _activeCutoutView != view || view.IsBusy) return false;
            return choice == 1 || (choice == 0 && await view.ApplyForLeaveAsync());
        }
        finally { _leavingCutoutPromptActive = false; }
    }

    private async Task<(TemplateDefinition Template, int Revision, DocumentSnapshot Snapshot, AkmtTemplatePackage? ExtPkg, int PromoVersion)?> PrepareExportContextAsync(bool requiresPromoSettings)
    {
        var target = _selectedTemplate;
        if (target is null) return null;

        if (requiresPromoSettings && _promoSettings.HasInvalidBgDraft)
        {
            Notice(en => I18n.T(en, "宣传拼版背景色无效（请输入有效 #RRGGBB），已阻止导出。", "Promo background color is invalid (#RRGGBB); export blocked."), error: true);
            return null;
        }

        if (!await ConfirmCutoutOutputAsync(config: false) || _selectedTemplate != target) return null;

        if (_exportGuard.IsExportBlocked(out var blockReason))
        {
            if (_lastPreviewErrorIsPortraitSource && !string.IsNullOrWhiteSpace(_portraitFilePath))
            {
                var synthetic = new PortraitSourceException(_portraitFilePath, PortraitSourceFailureReason.Missing, blockReason ?? "Missing source");
                if (!await HandlePortraitSourceErrorForExportAsync(synthetic))
                    return null;
                target = _selectedTemplate;
                if (target is null) return null;
            }
            else
            {
                Notice(en => I18n.T(en, $"导出已阻止：{blockReason}", $"Export blocked: {blockReason}"), error: true);
                return null;
            }
        }

        int targetRev = _revision;
        var promo = _promoSettings.Snapshot;
        var doc = BuildSnapshot(target, forExport: true, promoSettings: promo);
        try
        {
            await Task.Run(() => PortraitSourceValidator.ValidateSnapshotSource(doc, requireFullContentHash: true));
        }
        catch (PortraitSourceException pex)
        {
            if (!await HandlePortraitSourceErrorForExportAsync(pex))
                return null;
            target = _selectedTemplate;
            if (target is null) return null;
            targetRev = _revision;
            promo = _promoSettings.Snapshot;
            doc = BuildSnapshot(target, forExport: true, promoSettings: promo);
            await Task.Run(() => PortraitSourceValidator.ValidateSnapshotSource(doc, requireFullContentHash: true));
        }
        if (_closed || !_exportGuard.CanCommitMainExport(target.Id, targetRev)
            || (requiresPromoSettings && !_promoSettings.CanCommitExport(promo.Version)))
        {
            Notice(en => I18n.T(en, "导出准备期间模板或参数已变更，请重试导出。", "Template or edits changed during export validation; please retry."), error: true);
            return null;
        }

        var extPkg = target.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? _akmtStore.TryGet(target.Id) : null;
        return (target, targetRev, doc, extPkg, promo.Version);
    }

    private Task SaveBothAsync() => RunOutputAsync(new OutputOptions(), advanced: false);

    private async Task WriteBothAsync(OutputOptions options, bool advanced)
    {
        try
        {
            var ctx = await PrepareExportContextAsync(requiresPromoSettings: true);
            if (ctx is not { } exportCtx) return;
            var (template, targetRev, doc, extPkg, targetPromoVer) = exportCtx;
            int sequence = _exportSequence;
            ReportStep(2, "选择文件夹并确认文件名", "Choosing destination and checking names");
            using var suggested = await OutputFolderAsync();

            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = I18n.T(_english, "选择导出文件夹（同时生成宣传 PNG 与分层 PSD）", "Select Output Folder (PNG + PSD)"),
                SuggestedStartLocation = suggested,
                AllowMultiple = false
            });
            using var folder = folders.FirstOrDefault();
            string? dir = folder?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(dir)) { CancelOutput(); return; }

            bool IsExportStillCurrent() => !_closed && !_exportGuard.IsExportBlocked(out _)
                && _selectedTemplate?.Id == template.Id && _revision == targetRev
                && _promoSettings.CanCommitExport(targetPromoVer);

            // Re-verify template/revision/guard after picker returns (Item 15)
            if (!IsExportStillCurrent())
            {
                Notice(en => I18n.T(en, "选择目录期间模板、参数或源图状态已变更，已取消旧任务导出，请重新导出。", "Template, edits, or source state changed during folder selection; export cancelled."), error: true);
                return;
            }

            string stem = options.Stem(SafeFileStem(template.Id), _projectPath);
            var plan = PairedExportWriter.Plan(dir, stem);
            PairedExportConflictAction conflictAction = PairedExportConflictAction.UseNumbered;
            if (plan.HasConflict)
            {
                string existing = string.Join(" / ", new[]
                {
                    plan.PngExists ? Path.GetFileName(plan.PngPath) : null,
                    plan.PsdExists ? Path.GetFileName(plan.PsdPath) : null
                }.Where(s => s is not null));
                int choice = await ShowChoiceDialogAsync(
                    I18n.T(_english, "目标文件夹存在同名文件", "Existing Files Detected"),
                    I18n.T(_english,
                        $"目标文件夹中已存在：{existing}\n默认保留原文件并成对保存为 {Path.GetFileName(plan.NumberedPngPath)} 与 {Path.GetFileName(plan.NumberedPsdPath)}。",
                        $"Already exists: {existing}\nBy default existing files are kept and saved as {Path.GetFileName(plan.NumberedPngPath)} & {Path.GetFileName(plan.NumberedPsdPath)}."),
                    I18n.T(_english, "保留原件并使用新编号", "Keep Existing (Numbered)"),
                    I18n.T(_english, "覆盖原文件", "Overwrite Existing"),
                    I18n.T(_english, "取消", "Cancel"));
                if (choice == 2 || choice < 0) { CancelOutput(); return; }
                if (!IsExportStillCurrent())
                {
                    Notice(en => I18n.T(en, "确认覆盖期间模板、参数或源图状态已变更，已取消旧任务导出。", "State changed during conflict confirmation; export cancelled."), error: true);
                    return;
                }
                conflictAction = choice == 1 ? PairedExportConflictAction.Overwrite : PairedExportConflictAction.UseNumbered;
            }

            if (conflictAction == PairedExportConflictAction.Overwrite)
            {
                GuardOutput(plan.PngPath);
                GuardOutput(plan.PsdPath);
            }
            var cachedResult = _renderedRevision == targetRev ? _result : null;
            bool portraitLarge = _portraitNatW > 2560 || _portraitNatH > 2560;

            ReportStep(3, $"渲染 {template.Dpi} DPI 印刷图", $"Rendering at {template.Dpi} DPI");
            var (pngBytes, psdBytes) = await Task.Run(() =>
            {
                var freshStamp = PortraitSourceValidator.ValidateSnapshotSource(doc, requireFullContentHash: true);
                bool canReuse = cachedResult is not null
                    && cachedResult.Diagnostic is null
                    && _exportGuard.CanReuseCachedResult(template.Id, targetRev, cachedResult.Layers.Count > 0, portraitLarge, freshStamp?.CacheToken);
                var exportResult = canReuse
                    ? cachedResult!
                    : _renderer.Render(doc, _assets, extPkg, _library);
                if (!string.Equals(exportResult.Template.Id, template.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Export template mismatch.");
                ReportEncoding(sequence, "PNG");
                using var pms = new MemoryStream();
                PngExport.Write(pms, _renderer.RenderPromo(doc, exportResult, _assets, extPkg), exportResult.Template.Dpi);
                ReportEncoding(sequence, "PSD");
                using var dms = new MemoryStream();
                PsdWriter.Write(dms, exportResult.Preview, exportResult.Layers, exportResult.Template.Dpi);
                return (EncodedBytes(pms), EncodedBytes(dms));
            });
            if (!IsExportStillCurrent())
            {
                Notice(en => I18n.T(en, "渲染期间模板、参数或源图状态已变更，已取消写入旧导出结果。", "State changed during render; canceled committing stale export."), error: true);
                return;
            }
            ReportStep(5, "安全写入 PNG 和 PSD", "Writing PNG and PSD");
            var (savedPng, savedPsd) = await Task.Run(() =>
                PairedExportWriter.CommitPair(dir, stem, pngBytes.Span, psdBytes.Span, conflictAction,
                    confirmedPlan: plan,
                    preCommitGuard: () => !_closed
                        && _exportGuard.CanCommitMainExport(template.Id, targetRev)
                        && _promoSettings.CanCommitExport(targetPromoVer)));
            string pngName = Path.GetFileName(savedPng), psdName = Path.GetFileName(savedPsd);
            OutputDone(options, advanced, en => I18n.T(en, $"已导出 {pngName} + {psdName}", $"Exported {pngName} + {psdName}"), savedPng, savedPsd);
        }
        catch (OperationCanceledException)
        {
            CancelOutput();
        }
        catch (PairedExportRollbackException rex)
        {
            string backups = rex.PreservedBackups.Count > 0
                ? string.Join(", ", rex.PreservedBackups.Select(Path.GetFileName))
                : "";
            Notice(en => I18n.T(en,
                $"导出中断且自动回滚未完全成功（请勿删除备份：{backups}）：{rex.Message}",
                $"Export failed with incomplete rollback (preserved backups: {backups}): {rex.Message}"), error: true);
        }
        catch (Exception ex)
        {
            string msg = ex.GetBaseException().Message;
            Notice(en => I18n.T(en, $"导出失败：{msg}", $"Export failed: {msg}"), error: true);
        }
    }

    private async Task ExportConfigAsync()
    {
        if (!await ConfirmCutoutOutputAsync(config: true) || _selectedTemplate is not { } t) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = I18n.T(_english, "保存配置 JSON（仅保存参数，不含素材与本地路径）", "Save Config JSON (Parameters Only, No Media/Paths)"),
                SuggestedFileName = $"{SafeFileStem(t.Id)}-config",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            using var sf = file;
            var path = sf.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                throw new IOException(I18n.T(_english, "请选择本地文件以安全保存配置。", "Select a local file to save the config safely."));
            GuardOutput(path);
            var snap = WithoutFront(BuildSnapshot(t)) with
            {
                BackgroundAsset = ImmutableMediaBytes.Empty,
                BackImageAsset = ImmutableMediaBytes.Empty,
                CustomLogoAsset = ImmutableMediaBytes.Empty
            };
            await Task.Run(() => PairedExportWriter.WriteBatch([
                (path, stream => JsonSerializer.Serialize(stream, snap, new JsonSerializerOptions { WriteIndented = true }))
            ]));
            string fn = sf.Name;
            Notice(en => I18n.T(en, $"已保存参数配置 {fn}（仅参数，不含素材图片）", $"Saved config {fn} (parameters only, no images)"));
        }
        catch (Exception ex)
        {
            string msg = ex is PairedExportRollbackException ? ex.Message : ex.GetBaseException().Message;
            Notice(en => I18n.T(en, $"导出配置失败：{msg}", $"Config export failed: {msg}"), error: true);
        }
    }

    private async Task ImportConfigAsync()
    {
        if (_activeTab == PreviewTab.Cutout && !await ConfirmLeaveCutoutAsync())
            return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.T(_english, "读取配置 JSON（仅恢复参数，保留当前素材）", "Load Config JSON (Parameters Only, Keeps Media)"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
            });
            string? path = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            var loaded = JsonSerializer.Deserialize<DocumentSnapshot>(await File.ReadAllTextAsync(path));
            if (loaded is null || string.IsNullOrWhiteSpace(loaded.TemplateId.Value))
                throw new InvalidDataException("Invalid or empty config JSON.");
            if (!_templateItems.Any(t => string.Equals(t.Id, loaded.TemplateId.Value, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Config template '{loaded.TemplateId.Value}' is not available in this edition.");
            if (loaded.PortraitCrop is { IsValid: false })
                throw new InvalidDataException(I18n.T(_english, "配置中的裁切范围无效。", "Invalid crop bounds in config."));
            if (_activeTab == PreviewTab.Cutout) SwitchTabCore(PreviewTab.Cards);
            _nameplateHasHole = loaded.NameplateHasHole;
            _pass2BgOpacity = float.IsFinite(loaded.Pass2BgOpacity) ? Math.Clamp(loaded.Pass2BgOpacity, 0.1f, 1f) : 0.7f;
            if (!string.IsNullOrWhiteSpace(loaded.PromoBgColor) && SwatchStore.Normalize(loaded.PromoBgColor) is { } pbg)
                _promoBgColor = pbg;
            _promoSettings.ApplyExternal(_promoBgColor, _pass2BgOpacity, _nameplateHasHole, loaded.PromoLayout);

            // Keep existing media for the target template without leaking unrelated template slots across templates (Item 21).
            bool sameTemplate = string.Equals(_activeTemplateId, loaded.TemplateId.Value, StringComparison.OrdinalIgnoreCase);
            var existingTarget = _savedByTemplate.TryGetValue(loaded.TemplateId.Value, out var prev) ? prev : null;
            var keepBg = sameTemplate ? _bgMedia : (existingTarget?.BackgroundAsset ?? ImmutableMediaBytes.Empty);
            var keepBack = sameTemplate ? _backImgMedia : (existingTarget?.BackImageAsset ?? ImmutableMediaBytes.Empty);
            var keepLogo = sameTemplate ? _customLogoMedia : (existingTarget?.CustomLogoAsset ?? ImmutableMediaBytes.Empty);

            _savedByTemplate[loaded.TemplateId.Value] = WithoutFront(loaded) with
            {
                PortraitRevision = _portraitAssetRev,
                BackgroundAsset = keepBg,
                BackImageAsset = keepBack,
                CustomLogoAsset = keepLogo,
                NameplateLine1 = loaded.NameplateLine1 ?? new NameplateLine("", 0, 0, 1f),
                NameplateLine2 = loaded.NameplateLine2 ?? new NameplateLine("", 0, 0, 1f)
            };
            ReloadTemplateList(loaded.TemplateId.Value);
            _canvasAlignedPortraitRevision = loaded.PortraitCanvasAligned ? _portraitAssetRev : null;
            ApplyTemplateDefaults();
            string fn = Path.GetFileName(path);
            Notice(en => I18n.T(en, $"已导入参数配置 {fn}（当前素材已保留）", $"Imported parameters from {fn} (media preserved)"));
        }
        catch (Exception ex)
        {
            string msg = ex.GetBaseException().Message;
            Notice(en => I18n.T(en, $"导入配置失败：{msg}", $"Config import failed: {msg}"), error: true);
        }
    }

    private UiPrefs LoadPrefs()
    {
        try
        {
            if (File.Exists(PrefsPath))
                return JsonSerializer.Deserialize<UiPrefs>(File.ReadAllText(PrefsPath)) ?? new();
        }
        catch { }
        return new();
    }

    private void ClearPreview()
    {
        ClearDragLayers();
        ClearPortraitProxy();
        ClearBackDragLayers();
        ClearBackProxy();
        _frontStage.SetBaseBitmap(null);
        _backStage.SetBaseBitmap(null);
        _bitmap?.Dispose(); _backBitmap?.Dispose();
        _bitmap = _backBitmap = null;
        ApplyFaces();
        SyncOverlay(force: true);
    }

    private static void WriteOrReplaceStageBitmap(ref WriteableBitmap? slot, RgbaBuffer source, LivePortraitStageControl stage)
    {
        if (slot is not null && slot.PixelSize.Width == source.Width && slot.PixelSize.Height == source.Height)
        {
            using (var lk = slot.Lock())
            {
                int stride = source.Width * 4;
                for (int y = 0; y < source.Height; y++)
                    Marshal.Copy(source.Pixels, y * stride, lk.Address + y * lk.RowBytes, stride);
            }
            stage.InvalidateVisual();
            return;
        }
        var old = slot;
        var next = MakeBitmap(source);
        slot = next;
        stage.SetBaseBitmap(next);
        old?.Dispose();
    }

    private static WriteableBitmap MakeBitmap(RgbaBuffer source)
    {
        var bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        try
        {
            using var target = bitmap.Lock();
            int stride = source.Width * 4;
            for (int y = 0; y < source.Height; y++)
                Marshal.Copy(source.Pixels, y * stride, target.Address + y * target.RowBytes, stride);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private Task SaveAsync(bool psd) => RunOutputAsync(new OutputOptions(psd ? OutputKind.Print : OutputKind.Promo), advanced: false);

    private async Task WriteSingleAsync(OutputOptions options, bool advanced)
    {
        bool psd = options.Kind == OutputKind.Print;
        string extension = psd ? "psd" : "png";
        try
        {
            var ctx = await PrepareExportContextAsync(requiresPromoSettings: !psd);
            if (ctx is not { } exportCtx) return;
            var (template, targetRev, doc, extPkg, targetPromoVer) = exportCtx;
            int sequence = _exportSequence;
            string stem = options.Stem(SafeFileStem(template.Id), _projectPath);
            ReportStep(2, "选择导出文件", "Choosing destination");
            using var suggested = await OutputFolderAsync();

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = psd ? I18n.ExportPsd(_english) : I18n.ExportPng(_english),
                SuggestedStartLocation = suggested,
                SuggestedFileName = Path.GetFileNameWithoutExtension(options.Files(stem)[0]),
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) { CancelOutput(); return; }
            using var savedFile = file;
            GuardOutput(file.TryGetLocalPath());

            bool IsExportStillCurrent() => !_closed && !_exportGuard.IsExportBlocked(out _)
                && _selectedTemplate?.Id == template.Id && _revision == targetRev
                && (psd || _promoSettings.CanCommitExport(targetPromoVer));

            if (!IsExportStillCurrent())
            {
                Notice(en => I18n.T(en, "选择路径期间模板、参数或源图状态已变更，已取消旧任务导出，请重新导出。", "Template, edits, or source state changed during save dialog; export cancelled."), error: true);
                return;
            }

            var cachedResult = _renderedRevision == targetRev ? _result : null;
            bool portraitLarge = _portraitNatW > 2560 || _portraitNatH > 2560;

            ReportStep(3, $"渲染 {template.Dpi} DPI 图像", $"Rendering at {template.Dpi} DPI");
            ReadOnlyMemory<byte> encoded = await Task.Run(() =>
            {
                var freshStamp = PortraitSourceValidator.ValidateSnapshotSource(doc, requireFullContentHash: true);
                bool canReuse = cachedResult is not null
                    && cachedResult.Diagnostic is null
                    && _exportGuard.CanReuseCachedResult(template.Id, targetRev, cachedResult.Layers.Count > 0, portraitLarge, freshStamp?.CacheToken);
                var exportResult = canReuse
                    ? cachedResult!
                    : _renderer.Render(doc, _assets, extPkg, _library);
                if (!string.Equals(exportResult.Template.Id, template.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Export template mismatch.");
                ReportEncoding(sequence, extension.ToUpperInvariant());
                using var buffer = new MemoryStream();
                if (!psd)
                    PngExport.Write(buffer, _renderer.RenderPromo(doc, exportResult, _assets, extPkg), exportResult.Template.Dpi);
                else
                    PsdWriter.Write(buffer, exportResult.Preview, exportResult.Layers, exportResult.Template.Dpi);
                return EncodedBytes(buffer);
            });
            if (!IsExportStillCurrent())
            {
                Notice(en => I18n.T(en, "渲染期间模板、参数或源图状态已变更，已取消写入旧导出结果。", "State changed during render; canceled committing stale export."), error: true);
                return;
            }
            ReportStep(5, "安全写入文件", "Writing file");
            string? localPath = savedFile.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await Task.Run(() => PairedExportWriter.WriteSingleAtomic(localPath, encoded.Span, isPsd: psd,
                    preCommitGuard: () => !_closed
                        && _exportGuard.CanCommitMainExport(template.Id, targetRev)
                        && (psd || _promoSettings.CanCommitExport(targetPromoVer))));
            }
            else
            {
                await using var output = await savedFile.OpenWriteAsync();
                if (!IsExportStillCurrent())
                {
                    Notice(en => I18n.T(en, "写入前模板、参数或源图状态已变更，已取消写入旧导出结果。", "State changed before write; canceled committing stale export."), error: true);
                    return;
                }
                if (output.CanSeek) output.SetLength(0);
                await output.WriteAsync(encoded);
            }
            string savedName = savedFile.Name;
            OutputDone(options, advanced, en => I18n.T(en, $"已导出 {savedName}", $"Exported {savedName}"), localPath);
        }
        catch (Exception ex)
        {
            string msg = ex.GetBaseException().Message;
            Notice(en => I18n.T(en, $"导出失败：{msg}", $"Export failed: {msg}"), error: true);
        }
    }

    internal async Task<int> ShowChoiceDialogAsync(string title, string message, string primaryText,
        string? secondaryText, string cancelText, bool defaultCancel = false)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = _theme.Bg,
            RequestedThemeVariant = ActualThemeVariant
        };
        var msgBlock = new TextBlock
        {
            Text = message,
            Foreground = _theme.Text,
            FontSize = UiTypography.Body,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        var primaryBtn = new Button { Content = primaryText, IsDefault = !defaultCancel };
        var secondaryBtn = new Button { Content = secondaryText, IsVisible = secondaryText is not null };
        var cancelBtn = new Button { Content = cancelText, IsCancel = true, IsDefault = defaultCancel };
        if (defaultCancel) dialog.Opened += (_, _) => cancelBtn.Focus();
        _theme.StyleDialogPrimary(primaryBtn);
        _theme.StyleDialogSecondary(secondaryBtn);
        _theme.StyleDialogCancel(cancelBtn);
        primaryBtn.Click += (_, _) => dialog.Close(0);
        secondaryBtn.Click += (_, _) => dialog.Close(1);
        cancelBtn.Click += (_, _) => dialog.Close(2);

        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { cancelBtn, secondaryBtn, primaryBtn }
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 14,
            Children = { msgBlock, buttons }
        };
        _theme.FrameDialog(dialog, defaultCancel ? "!" : "TF");
        int? result = await dialog.ShowDialog<int?>(this);
        return result ?? 2;
    }

    private async Task<(int PortraitIndex, int[] BackgroundIndices)?> ShowPsdLayerPickerAsync(PsdDocument doc, string? suggestedSubject, PsdSplitRecognition recognition)
    {
        var dialog = new Window
        {
            Title = I18n.T(_english, "选择 PSD 导入图层", "Select PSD Layers to Import"),
            Width = 520,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            Background = _theme.Bg,
            RequestedThemeVariant = ActualThemeVariant
        };

        var hint = new TextBlock
        {
            Text = recognition == PsdSplitRecognition.TerraForgePrintPsd
                ? I18n.T(_english,
                    "检测到印刷 PSD 的人物层已隐藏或结构异常，请明确勾选「主立绘层」（印刷文字/背面默认不勾选，取消将保留原有素材）：",
                    "Detected a print PSD with a hidden or ambiguous character layer. Confirm the portrait layer (text/back layers are unchecked by default; Cancel keeps existing assets):")
                : I18n.T(_english,
                    "检测到多图层未知结构 PSD，请勾选「主立绘层」及可选的「背景层」（取消将保持原有素材不变）：",
                    "Multiple layers detected in an unrecognized PSD. Pick the portrait layer and optional background layers (Cancel keeps existing assets):"),
            Foreground = _theme.Muted,
            FontSize = UiTypography.Compact,
            TextWrapping = TextWrapping.Wrap
        };

        var (defaultPortrait, defaultBgSet) = PsdReader.ComputePickerDefaults(doc, suggestedSubject, recognition);

        var rows = new StackPanel { Spacing = 6 };
        var portraitRadios = new List<(int Index, RadioButton Radio)>();
        var bgChecks = new List<(int Index, CheckBox Check)>();
        var thumbs = new List<WriteableBitmap>();
        var okBtn = new Button { Content = I18n.T(_english, "导入选中图层", "Import Selected"), IsDefault = true };

        for (int i = doc.Layers.Count - 1; i >= 0; i--)
        {
            var layer = doc.Layers[i];
            if (layer.Width <= 0 || layer.Height <= 0) continue;
            int idx = i;
            var radio = new RadioButton
            {
                GroupName = "PsdPortraitLayer",
                IsChecked = i == defaultPortrait,
                Content = I18n.T(_english, "人物", "Portrait"),
                Foreground = _theme.Text,
                FontSize = UiTypography.Compact,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bgCheck = new CheckBox
            {
                IsChecked = defaultBgSet.Contains(i),
                Content = I18n.T(_english, "背景", "BG"),
                Foreground = _theme.Text,
                FontSize = UiTypography.Compact,
                VerticalAlignment = VerticalAlignment.Center
            };
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked == true)
                {
                    bgCheck.IsChecked = false;
                    okBtn.IsEnabled = true;
                }
            };
            portraitRadios.Add((idx, radio));
            bgChecks.Add((idx, bgCheck));

            var thumbImg = new Image { Width = 36, Height = 36, Stretch = Stretch.Uniform };
            try
            {
                var thumbBuf = MakeThumbnail(layer.Image, 48);
                var bmp = MakeBitmap(thumbBuf);
                thumbs.Add(bmp);
                thumbImg.Source = bmp;
            }
            catch { }

            var info = new TextBlock
            {
                Text = $"[{i}] {layer.Name} ({layer.Width}×{layer.Height}){(layer.Visible ? "" : I18n.T(_english, " · 隐藏", " · Hidden"))}",
                Foreground = layer.Visible ? _theme.Text : _theme.Muted,
                FontSize = UiTypography.Compact,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
            var thumbBox = new Border { Width = 38, Height = 38, Background = _theme.Checkerboard, BorderBrush = _theme.Border, BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Field, Child = thumbImg };
            if (_theme.IsIndustrial)
            {
                ToolTip.SetTip(info, info.Text);
                thumbBox.CornerRadius = new(2);
            }
            rowGrid.Children.Add(thumbBox);
            Grid.SetColumn(info, 1); rowGrid.Children.Add(info);
            Grid.SetColumn(radio, 2); rowGrid.Children.Add(radio);
            Grid.SetColumn(bgCheck, 3); rowGrid.Children.Add(bgCheck);
            rows.Children.Add(new Border { Background = _theme.PanelAlt, BorderBrush = _theme.Border, BorderThickness = new Thickness(1), CornerRadius = _theme.FrameRadius(UiMetrics.Toolbar), Padding = new Thickness(8, 5), Child = rowGrid });
        }

        okBtn.IsEnabled = portraitRadios.Any(r => r.Radio.IsChecked == true);
        var cancelBtn = new Button { Content = I18n.T(_english, "取消", "Cancel"), IsCancel = true };
        _theme.StyleDialogPrimary(okBtn);
        _theme.StyleDialogCancel(cancelBtn);
        okBtn.Click += (_, _) =>
        {
            var selected = portraitRadios.FirstOrDefault(r => r.Radio.IsChecked == true);
            if (selected.Radio is null) return;
            int pIdx = selected.Index;
            var bgs = bgChecks.Where(c => c.Check.IsChecked == true && c.Index != pIdx).Select(c => c.Index).ToArray();
            dialog.Close((pIdx, bgs));
        };
        cancelBtn.Click += (_, _) => dialog.Close(null);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancelBtn, okBtn } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 10, Margin = new Thickness(16) };
        root.Children.Add(hint);
        if (_theme.IsIndustrial) rows.Margin = new Thickness(0, 0, 12, 0);
        var scroller = new WheelScrollViewer { Content = rows };
        Grid.SetRow(scroller, 1); root.Children.Add(scroller);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        dialog.Content = root;
        _theme.FrameDialog(dialog, "PSD");

        try
        {
            return await dialog.ShowDialog<(int, int[])?>(this);
        }
        finally
        {
            foreach (var t in thumbs) t.Dispose();
        }

        static RgbaBuffer MakeThumbnail(RgbaBuffer src, int maxEdge)
        {
            float scale = Math.Min(1f, maxEdge / (float)Math.Max(src.Width, src.Height));
            int tw = Math.Max(1, (int)MathF.Round(src.Width * scale));
            int th = Math.Max(1, (int)MathF.Round(src.Height * scale));
            var dst = new byte[tw * th * 4];
            for (int y = 0; y < th; y++)
            {
                int sy = Math.Min(src.Height - 1, (int)((long)y * src.Height / th));
                for (int x = 0; x < tw; x++)
                {
                    int sx = Math.Min(src.Width - 1, (int)((long)x * src.Width / tw));
                    int si = (sy * src.Width + sx) * 4;
                    int di = (y * tw + x) * 4;
                    dst[di] = src.Pixels[si];
                    dst[di + 1] = src.Pixels[si + 1];
                    dst[di + 2] = src.Pixels[si + 2];
                    dst[di + 3] = src.Pixels[si + 3];
                }
            }
            return new RgbaBuffer(tw, th, dst);
        }
    }
}
