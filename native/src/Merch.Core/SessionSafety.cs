using System.Collections.Immutable;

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

internal readonly record struct CutoutTransform(float Scale, float X, float Y)
{
    public const float MinScale = 0.1f;
    public const float MaxScale = 5f;
}

internal readonly record struct CanvasGuide(bool Vertical, double Position);
internal readonly record struct SnapMatch(double Delta, double? Target);

internal sealed class CanvasSnapSettings
{
    public bool Enabled { get; set; } = true;
    public bool Center { get; set; } = true;
    public bool Edges { get; set; } = true;
    public bool Guides { get; set; } = true;

    // Compare all candidates in document space using a constant viewport radius.
    public SnapMatch Find(bool vertical, double extent, double zoom, bool showRulers,
        ImmutableList<CanvasGuide> guides, bool bypass, params double[] values)
    {
        if (!Enabled || bypass || !(zoom > 0)) return default;
        double best = 8 / zoom;
        SnapMatch match = default;
        if (Center) Compare(extent / 2);
        if (Edges) { Compare(0); Compare(extent); }
        if (Guides && showRulers)
            foreach (var guide in guides)
                if (guide.Vertical == vertical) Compare(guide.Position);
        return match;

        void Compare(double target)
        {
            foreach (double value in values)
            {
                double distance = Math.Abs(target - value);
                if (distance > best || (distance == best && match.Target.HasValue)) continue;
                best = distance;
                match = new(target - value, target);
            }
        }
    }

    // Uniform scaling can satisfy only one axis unless both imply the same factor.
    public static (double Factor, double? Vertical, double? Horizontal) Scale(double factor, double min, double max,
        double axisX, double axisY, double zoomX, double zoomY, SnapMatch x, SnapMatch y)
    {
        double fx = Math.Abs(axisX * zoomX) > 1 && x.Target.HasValue ? factor + x.Delta / axisX : double.NaN;
        double fy = Math.Abs(axisY * zoomY) > 1 && y.Target.HasValue ? factor + y.Delta / axisY : double.NaN;
        bool validX = fx >= min && fx <= max;
        bool validY = fy >= min && fy <= max;
        bool useX = validX && (!validY || Math.Abs(fx - factor) <= Math.Abs(fy - factor));
        bool useY = validY && (!useX || Math.Abs(fx - fy) < 0.0001);
        return (useX ? fx : useY ? fy : factor, useX ? x.Target : null, useY ? y.Target : null);
    }
}

// Closed shapes are replaced on edit. Persistent open paths share unchanged
// anchors between history entries, including both Bézier control points.
internal sealed record CutoutEditState(PortraitMaskShape[] Shapes, int Base, bool Invert, float Feather,
    CutoutTransform Transform, ImmutableList<MaskAnchor> Draft, PortraitMaskOperation Operation, int Active, int Selected, PortraitCrop? Crop = null)
{
    public ImmutableList<CanvasGuide> Guides { get; init; } = [];
    public CutoutEditState DiscardOpenPath() => this with { Draft = [], Selected = -1 };
    public CutoutEditState ClearPaths() => DiscardOpenPath() with { Shapes = [], Active = -1 };
}

internal sealed class CutoutHistory
{
    private readonly List<CutoutEditState> _undo = [];
    private readonly Stack<CutoutEditState> _redo = new();
    public int Cursor => _undo.Count;
    public CutoutEditState[] States(CutoutEditState current) => [.. _undo, current, .. _redo];
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Reset()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public void Push(CutoutEditState before)
    {
        if (_undo.Count >= 100) _undo.RemoveAt(0);
        _undo.Add(before);
        _redo.Clear();
    }

    public CutoutEditState? Undo(CutoutEditState current)
    {
        if (_undo.Count == 0) return null;
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(current);
        return previous;
    }

    public CutoutEditState? Redo(CutoutEditState current)
    {
        if (!_redo.TryPop(out var next)) return null;
        _undo.Add(current);
        return next;
    }
}

// One state per completed canvas edit. Immutable source assets are shared across states.
internal sealed class CompositionHistory<T> where T : class
{
    private readonly List<T> _states = [];
    private int _cursor = -1;
    private object? _group;
    public T? Current => _cursor < 0 ? null : _states[_cursor];
    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor + 1 < _states.Count;

    public void Reset(T initial)
    {
        _states.Clear();
        _states.Add(initial);
        _cursor = 0;
        _group = null;
    }

    public void Record(T next, object? group = null)
    {
        if (Equals(Current, next)) return;
        if (group is not null && ReferenceEquals(group, _group) && CanUndo)
            _states[_cursor] = next;
        else
        {
            if (CanRedo) _states.RemoveRange(_cursor + 1, _states.Count - _cursor - 1);
            _states.Add(next);
            if (_states.Count > 101) _states.RemoveAt(0);
            _cursor = _states.Count - 1;
        }
        _group = group;
        if (CanUndo && Equals(_states[_cursor - 1], next))
        {
            _states.RemoveAt(_cursor--);
            _group = null;
        }
    }

    public IReadOnlyList<T> States => _states;
    public int Cursor => _cursor;
    public T? Jump(int index)
    {
        if ((uint)index >= (uint)_states.Count) return null;
        _group = null;
        return _states[_cursor = index];
    }

    public void Map(Func<T, T> update)
    {
        for (int i = 0; i < _states.Count; i++) _states[i] = update(_states[i]);
    }

    // Count immutable compressed assets once. Always keep the last replacement undoable.
    public void TrimMedia(Func<T, IEnumerable<ImmutableMediaBytes>> assets, long budget = 384L << 20)
    {
        var seen = new HashSet<long>();
        long size = 0;
        for (int i = _cursor; i >= 0; i--)
        {
            foreach (var asset in assets(_states[i])) if (seen.Add(asset.AssetId)) size += asset.Length;
            if (size <= budget || i >= _cursor - 1) continue;
            _states.RemoveRange(0, i + 1);
            _cursor -= i + 1;
            break;
        }
    }

    public T? Step(bool redo)
    {
        _group = null;
        if (redo ? !CanRedo : !CanUndo) return null;
        _cursor += redo ? 1 : -1;
        return _states[_cursor];
    }
}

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
    private bool _renderedForExport;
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
            _renderedForExport = false;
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

    public bool TryAcceptRenderSuccess(string templateId, int revision, bool fullQuality, string? portraitStampToken = null,
        bool renderedForExport = false)
    {
        lock (_gate)
        {
            if (!string.Equals(templateId, _activeTemplateId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (revision < _renderedRevision)
                return false;
            _renderedTemplateId = templateId;
            _renderedRevision = revision;
            // Only an uncapped print render can prove that a large source was not downsampled.
            _renderedForExport = fullQuality && renderedForExport;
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
                || _documentRevision != targetRevision || _renderedRevision != targetRevision
                || (portraitExceedsPreviewEdge && !_renderedForExport)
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
    int Version,
    PromoLayout Layout = PromoLayout.Template);

/// <summary>
/// Thread-safe, validated, versioned promo settings shared between PromoView, MainWindow top-bar
/// exports (Export PNG / Export Both), and ui-prefs persistence. Separates invalid/incomplete draft
/// input from the last validated color so stale async renders or invalid drafts can never diverge
/// across export entry points or overwrite preferences.
/// </summary>
public sealed class PromoSettingsState
{
    private readonly object _gate = new();
    private PromoLayout _layout;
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
                return new PromoSettingsSnapshot(_bgColor, _pass2BgOpacity, _nameplateHasHole, _version, _layout);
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

    public bool SetLayout(PromoLayout value)
    {
        lock (_gate)
        {
            if (!Enum.IsDefined(value) || value == _layout) return false;
            _layout = value;
            _version++;
            return true;
        }
    }

    public PromoSettingsSnapshot ApplyExternal(string? bgColor, float pass2Opacity, bool nameplateHole, PromoLayout? layout = null)
    {
        var norm = SwatchStore.Normalize(bgColor) ?? "#282828";
        float clamped = float.IsFinite(pass2Opacity) ? Math.Clamp(pass2Opacity, 0.1f, 1f) : 0.7f;
        lock (_gate)
        {
            var nextLayout = layout ?? _layout;
            if (!Enum.IsDefined(nextLayout)) nextLayout = PromoLayout.Template;
            bool changed = _layout != nextLayout || !string.Equals(_bgColor, norm, StringComparison.OrdinalIgnoreCase)
                || MathF.Abs(_pass2BgOpacity - clamped) > 0.0005f
                || _nameplateHasHole != nameplateHole;
            _layout = nextLayout;
            _bgColor = norm;
            _pass2BgOpacity = clamped;
            _nameplateHasHole = nameplateHole;
            _hasInvalidBgDraft = false;
            if (changed)
                _version++;
            return new PromoSettingsSnapshot(_bgColor, _pass2BgOpacity, _nameplateHasHole, _version, _layout);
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
