namespace Merch.Core;

public enum PreviewSessionState
{
    Idle,
    Loading,
    Ready,
    Failed
}

public readonly record struct CutoutSessionBinding(
    string TemplateId,
    long PortraitRevision,
    int ImportRevision,
    string? PortraitFilePath,
    int PortraitBytesLength);

public sealed class CutoutSessionGuard
{
    public CutoutSessionBinding? ActiveBinding { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsOpen { get; private set; }
    public bool IsApplying { get; private set; }
    public int ApplyCount { get; private set; }

    public bool ShouldReuseExisting(CutoutSessionBinding requested) =>
        (IsOpen || IsLoading)
        && ActiveBinding is { } current
        && string.Equals(current.TemplateId, requested.TemplateId, StringComparison.OrdinalIgnoreCase)
        && current.PortraitRevision == requested.PortraitRevision
        && current.ImportRevision == requested.ImportRevision
        && string.Equals(current.PortraitFilePath, requested.PortraitFilePath, StringComparison.Ordinal)
        && current.PortraitBytesLength == requested.PortraitBytesLength;

    public void BeginLoad(CutoutSessionBinding binding)
    {
        ActiveBinding = binding;
        IsLoading = true;
        IsOpen = false;
        IsApplying = false;
        ApplyCount = 0;
    }

    public bool CompleteLoad(CutoutSessionBinding binding)
    {
        if (!IsLoading || ActiveBinding != binding)
            return false;
        IsLoading = false;
        IsOpen = true;
        return true;
    }

    public bool TryBeginApply(CutoutSessionBinding currentMainState, bool sourceReplacedInCutout, out string? mismatchReason, bool allowOverwriteChangedMainSource = false)
    {
        mismatchReason = null;
        if (!IsOpen || ActiveBinding is not { } bound)
        {
            mismatchReason = "Cutout session is not active.";
            return false;
        }
        if (IsApplying || ApplyCount > 0)
        {
            mismatchReason = "Cutout apply already executed for this session.";
            return false;
        }
        if (!string.Equals(bound.TemplateId, currentMainState.TemplateId, StringComparison.OrdinalIgnoreCase))
        {
            mismatchReason = $"Template changed from '{bound.TemplateId}' to '{currentMainState.TemplateId}'.";
            return false;
        }
        bool mainChanged = bound.PortraitRevision != currentMainState.PortraitRevision
            || bound.ImportRevision != currentMainState.ImportRevision
            || !string.Equals(bound.PortraitFilePath, currentMainState.PortraitFilePath, StringComparison.Ordinal)
            || bound.PortraitBytesLength != currentMainState.PortraitBytesLength;
        if (mainChanged && (!sourceReplacedInCutout || !allowOverwriteChangedMainSource))
        {
            mismatchReason = "Main window portrait changed after entering Cutout Studio.";
            return false;
        }
        IsApplying = true;
        return true;
    }

    public void CompleteApply(bool succeeded)
    {
        IsApplying = false;
        if (succeeded)
            ApplyCount++;
    }

    public void Reset()
    {
        ActiveBinding = null;
        IsLoading = false;
        IsOpen = false;
        IsApplying = false;
        ApplyCount = 0;
    }
}

public sealed class ExportStateGuard
{
    private readonly object _gate = new();
    private string? _activeTemplateId;
    private int _documentRevision;
    private PreviewSessionState _state = PreviewSessionState.Idle;
    private string? _renderedTemplateId;
    private int _renderedRevision = -1;
    private int _fullQualityRevision = -1;
    private string? _fullQualityPortraitStamp;
    private string? _lastError;

    public string? ActiveTemplateId { get { lock (_gate) return _activeTemplateId; } }
    public int DocumentRevision { get { lock (_gate) return _documentRevision; } }
    public PreviewSessionState State { get { lock (_gate) return _state; } }
    public string? RenderedTemplateId { get { lock (_gate) return _renderedTemplateId; } }
    public int RenderedRevision { get { lock (_gate) return _renderedRevision; } }
    public int FullQualityRevision { get { lock (_gate) return _fullQualityRevision; } }
    public string? FullQualityPortraitStamp { get { lock (_gate) return _fullQualityPortraitStamp; } }
    public string? LastError { get { lock (_gate) return _lastError; } }

    public bool HasStalePreview
    {
        get
        {
            lock (_gate)
            {
                return _renderedTemplateId is not null
                    && (_state == PreviewSessionState.Failed
                        || !string.Equals(_renderedTemplateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase)
                        || _renderedRevision != _documentRevision);
            }
        }
    }

    public void OnTemplateChanged(string templateId, int revision)
    {
        lock (_gate)
        {
            _activeTemplateId = templateId;
            _documentRevision = revision;
            _state = PreviewSessionState.Loading;
            _renderedTemplateId = null;
            _renderedRevision = -1;
            _fullQualityRevision = -1;
            _fullQualityPortraitStamp = null;
            _lastError = null;
        }
    }

    public void OnDocumentEdited(int revision)
    {
        lock (_gate)
        {
            _documentRevision = revision;
            if (_state == PreviewSessionState.Failed || _renderedRevision != revision)
            {
                _state = PreviewSessionState.Loading;
                _lastError = null;
            }
        }
    }

    public bool TryAcceptRenderSuccess(string templateId, int revision, bool fullQuality, string? portraitStampToken = null)
    {
        lock (_gate)
        {
            if (!string.Equals(templateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (revision < _renderedRevision)
                return false;
            _renderedTemplateId = templateId;
            _renderedRevision = revision;
            if (fullQuality)
            {
                _fullQualityRevision = revision;
                _fullQualityPortraitStamp = portraitStampToken;
            }
            if (revision == _documentRevision)
            {
                _state = PreviewSessionState.Ready;
                _lastError = null;
            }
            return true;
        }
    }

    public bool TryAcceptRenderFailure(string templateId, int revision, string error)
    {
        lock (_gate)
        {
            if (!string.Equals(templateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (revision != _documentRevision)
                return false;
            _state = PreviewSessionState.Failed;
            _lastError = error;
            return true;
        }
    }

    public bool IsExportBlocked(out string? reason)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_activeTemplateId))
            {
                reason = "No active template selected.";
                return true;
            }
            if (_state == PreviewSessionState.Failed)
            {
                reason = _lastError ?? "Current preview failed.";
                return true;
            }
            reason = null;
            return false;
        }
    }

    /// <summary>
    /// Thread-safe commit-boundary check for main toolbar exports (which render targetRevision directly).
    /// Blocks if template changed, document edited past targetRevision, or preview entered Failed state.
    /// </summary>
    public bool CanCommitMainExport(string targetTemplateId, int targetRevision)
    {
        lock (_gate)
        {
            return _state != PreviewSessionState.Failed
                && string.Equals(_activeTemplateId, targetTemplateId, StringComparison.OrdinalIgnoreCase)
                && _documentRevision == targetRevision;
        }
    }

    /// <summary>
    /// Thread-safe commit-boundary check for inline sub-tabs (Promo / Layers / 3D) whose pixels were
    /// pre-rendered at sourceRevision. Rejects whenever main document has advanced or failed (HasStalePreview).
    /// </summary>
    public bool IsMainStateCurrentForSubTab(string sourceTemplateId, int sourceRevision)
    {
        lock (_gate)
        {
            return _state == PreviewSessionState.Ready
                && string.Equals(_activeTemplateId, sourceTemplateId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_renderedTemplateId, sourceTemplateId, StringComparison.OrdinalIgnoreCase)
                && _documentRevision == sourceRevision
                && _renderedRevision == sourceRevision;
        }
    }

    public bool CanReuseCachedResult(
        string targetTemplateId,
        int targetRevision,
        bool hasFullLayers,
        bool portraitExceedsPreviewEdge,
        string? currentPortraitStampToken = null)
    {
        lock (_gate)
        {
            if (_state != PreviewSessionState.Ready
                || !hasFullLayers
                || portraitExceedsPreviewEdge
                || !string.Equals(_renderedTemplateId, targetTemplateId, StringComparison.OrdinalIgnoreCase)
                || _fullQualityRevision != targetRevision)
            {
                return false;
            }
            if (currentPortraitStampToken is not null || _fullQualityPortraitStamp is not null)
                return string.Equals(_fullQualityPortraitStamp, currentPortraitStampToken, StringComparison.Ordinal);
            return true;
        }
    }
}

public readonly record struct PromoSettingsSnapshot(
    string BgColor,
    float Pass2BgOpacity,
    bool NameplateHasHole,
    int Version);

/// <summary>
/// Thread-safe, validated, versioned promo settings shared between PromoView, MainWindow top-bar
/// exports (Export PNG / Export Both), and ui-prefs persistence. Separates invalid/incomplete draft
/// input from the last validated color so stale async renders or invalid drafts can never diverge
/// across export entry points or overwrite preferences.
/// </summary>
public sealed class PromoSettingsState
{
    private readonly object _gate = new();
    private string _bgColor;
    private float _pass2BgOpacity;
    private bool _nameplateHasHole;
    private int _version;
    private bool _hasInvalidBgDraft;

    public PromoSettingsState(string? initialBgColor = "#282828", float initialPass2Opacity = 0.7f, bool initialNameplateHole = true)
    {
        _bgColor = SwatchStore.Normalize(initialBgColor) ?? "#282828";
        _pass2BgOpacity = float.IsFinite(initialPass2Opacity) ? Math.Clamp(initialPass2Opacity, 0.1f, 1f) : 0.7f;
        _nameplateHasHole = initialNameplateHole;
        _version = 1;
    }

    public string BgColor { get { lock (_gate) return _bgColor; } }
    public float Pass2BgOpacity { get { lock (_gate) return _pass2BgOpacity; } }
    public bool NameplateHasHole { get { lock (_gate) return _nameplateHasHole; } }
    public int Version { get { lock (_gate) return _version; } }
    public bool HasInvalidBgDraft { get { lock (_gate) return _hasInvalidBgDraft; } }

    public bool CanCommitExport(int expectedVersion)
    {
        lock (_gate)
            return _version == expectedVersion && !_hasInvalidBgDraft;
    }

    public PromoSettingsSnapshot Snapshot
    {
        get
        {
            lock (_gate)
                return new PromoSettingsSnapshot(_bgColor, _pass2BgOpacity, _nameplateHasHole, _version);
        }
    }

    /// <summary>
    /// An invalid draft invalidates pending exports while preserving the last valid color.
    /// </summary>
    public bool TrySetBgDraft(string? draftHex, out bool committedChanged)
    {
        var norm = SwatchStore.Normalize(draftHex);
        lock (_gate)
        {
            if (norm is null)
            {
                if (!_hasInvalidBgDraft)
                    _version++;
                _hasInvalidBgDraft = true;
                committedChanged = false;
                return false;
            }
            _hasInvalidBgDraft = false;
            if (!string.Equals(_bgColor, norm, StringComparison.OrdinalIgnoreCase))
            {
                _bgColor = norm;
                _version++;
                committedChanged = true;
            }
            else
            {
                committedChanged = false;
            }
            return true;
        }
    }

    public bool SetPass2Opacity(float value, out bool changed)
    {
        float clamped = float.IsFinite(value) ? Math.Clamp(value, 0.1f, 1f) : 0.7f;
        lock (_gate)
        {
            if (MathF.Abs(_pass2BgOpacity - clamped) > 0.0005f)
            {
                _pass2BgOpacity = clamped;
                _version++;
                changed = true;
            }
            else
            {
                changed = false;
            }
            return true;
        }
    }

    public bool SetNameplateHole(bool value, out bool changed)
    {
        lock (_gate)
        {
            if (_nameplateHasHole != value)
            {
                _nameplateHasHole = value;
                _version++;
                changed = true;
            }
            else
            {
                changed = false;
            }
            return true;
        }
    }

    public void ClearInvalidDraft()
    {
        lock (_gate)
            _hasInvalidBgDraft = false;
    }

    public PromoSettingsSnapshot ApplyExternal(string? bgColor, float pass2Opacity, bool nameplateHole)
    {
        var norm = SwatchStore.Normalize(bgColor) ?? "#282828";
        float clamped = float.IsFinite(pass2Opacity) ? Math.Clamp(pass2Opacity, 0.1f, 1f) : 0.7f;
        lock (_gate)
        {
            bool changed = !string.Equals(_bgColor, norm, StringComparison.OrdinalIgnoreCase)
                || MathF.Abs(_pass2BgOpacity - clamped) > 0.0005f
                || _nameplateHasHole != nameplateHole;
            _bgColor = norm;
            _pass2BgOpacity = clamped;
            _nameplateHasHole = nameplateHole;
            _hasInvalidBgDraft = false;
            if (changed)
                _version++;
            return new PromoSettingsSnapshot(_bgColor, _pass2BgOpacity, _nameplateHasHole, _version);
        }
    }
}

public enum ImportSlotKind
{
    FrontPortrait,
    Background,
    BackImage,
    CustomLogo
}

public readonly record struct SlotImportTicket(
    string TemplateId,
    int SwitchSeq,
    ImportSlotKind Slot,
    int RequestSeq,
    int CapturedCommittedFrontVersion);

/// <summary>
/// Separates asynchronous import request tickets (which advance on picker open / drop / clear /
/// template switch to prevent stale out-of-order writes — Item 16) from the committed front
/// portrait version (which advances ONLY when the front portrait is actually replaced, baked, or
/// cleared — Item 01 / 19). Canceling a file picker or failing to decode never invalidates an active
/// Cutout Studio session.
/// </summary>
public sealed class SlotImportCoordinator
{
    private readonly object _gate = new();
    private string _activeTemplateId = "";
    private int _switchSeq;
    private int _frontRequestSeq;
    private int _bgRequestSeq;
    private int _backRequestSeq;
    private int _logoRequestSeq;
    private int _committedFrontVersion;

    public string ActiveTemplateId { get { lock (_gate) return _activeTemplateId; } }
    public int TemplateSwitchSeq { get { lock (_gate) return _switchSeq; } }
    public int CommittedFrontVersion { get { lock (_gate) return _committedFrontVersion; } }

    public int OnTemplateSwitched(string templateId)
    {
        lock (_gate)
        {
            _activeTemplateId = templateId ?? "";
            _switchSeq++;
            _bgRequestSeq++;
            _backRequestSeq++;
            _logoRequestSeq++;
            return _switchSeq;
        }
    }

    public SlotImportTicket BeginRequest(ImportSlotKind slot)
    {
        lock (_gate)
        {
            int seq = slot switch
            {
                ImportSlotKind.FrontPortrait => ++_frontRequestSeq,
                ImportSlotKind.Background => ++_bgRequestSeq,
                ImportSlotKind.BackImage => ++_backRequestSeq,
                ImportSlotKind.CustomLogo => ++_logoRequestSeq,
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
            return new SlotImportTicket(_activeTemplateId, _switchSeq, slot, seq, _committedFrontVersion);
        }
    }

    public bool IsRequestCurrent(SlotImportTicket ticket)
    {
        lock (_gate)
        {
            if (ticket.SwitchSeq != _switchSeq
                || !string.Equals(ticket.TemplateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return ticket.Slot switch
            {
                ImportSlotKind.FrontPortrait => ticket.RequestSeq == _frontRequestSeq,
                ImportSlotKind.Background => ticket.RequestSeq == _bgRequestSeq,
                ImportSlotKind.BackImage => ticket.RequestSeq == _backRequestSeq,
                ImportSlotKind.CustomLogo => ticket.RequestSeq == _logoRequestSeq,
                _ => false
            };
        }
    }

    /// <summary>
    /// Verifies that a background PSD split request is still the latest background request for the
    /// active template AND that no newer front portrait was committed while the picker/choice dialog
    /// waited.
    /// </summary>
    public bool CanCommitBackgroundPsdSplit(SlotImportTicket bgTicket)
    {
        lock (_gate)
        {
            return bgTicket.Slot == ImportSlotKind.Background
                && bgTicket.SwitchSeq == _switchSeq
                && string.Equals(bgTicket.TemplateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase)
                && bgTicket.RequestSeq == _bgRequestSeq
                && bgTicket.CapturedCommittedFrontVersion == _committedFrontVersion;
        }
    }

    /// <summary>
    /// Marks a slot as cleared/invalidated so any in-flight async import for that slot is rejected.
    /// Clearing FrontPortrait also advances CommittedFrontVersion because the active asset changed.
    /// </summary>
    public void InvalidateSlot(ImportSlotKind slot)
    {
        lock (_gate)
        {
            switch (slot)
            {
                case ImportSlotKind.FrontPortrait:
                    _frontRequestSeq++;
                    _committedFrontVersion++;
                    break;
                case ImportSlotKind.Background:
                    _bgRequestSeq++;
                    break;
                case ImportSlotKind.BackImage:
                    _backRequestSeq++;
                    break;
                case ImportSlotKind.CustomLogo:
                    _logoRequestSeq++;
                    break;
            }
        }
    }

    /// <summary>
    /// Records an actual front portrait commit (PNG/PSD load or baked cutout apply), advancing both
    /// the committed front version and the front request sequence so any older in-flight front loads
    /// are invalidated.
    /// </summary>
    public int CommitFrontChange()
    {
        lock (_gate)
        {
            _frontRequestSeq++;
            return ++_committedFrontVersion;
        }
    }
}
