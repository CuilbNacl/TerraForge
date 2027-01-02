using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly HashSet<string> _protectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _portraitToken;
    private ImmutableMediaBytes _linkedOriginal = ImmutableMediaBytes.Empty;
    private long _lastRevision;
    private long NextPortraitRevision() => _portraitAssetRev = _lastRevision = Math.Max(_lastRevision, _portraitAssetRev) + 1;

    internal void ProtectPath(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)) _protectedPaths.Add(Path.GetFullPath(path));
    }

    internal void GuardOutput(string? path) => PairedExportWriter.GuardSource(path, _protectedPaths.ToArray());

    internal async Task CheckOutputAsync(string? path)
    {
        GuardOutput(path);
        if (_portraitFilePath is not { } source) return;
        string? expected = _portraitToken;
        await Task.Run(() => { using var check = PortraitSourceValidator.OpenVerified(source, expected); });
    }

    private void ForgetLink()
    {
        _linkedOriginal = ImmutableMediaBytes.Empty;
        _portraitToken = null;
    }

    private sealed record MediaState(ImmutableMediaBytes Front, ImmutableMediaBytes Linked, string? Path,
        string? Token, long Revision, int Width, int Height, bool Aligned,
        ImmutableMediaBytes Background, string? BackgroundName, ImmutableMediaBytes Back, string? BackName,
        ImmutableMediaBytes Logo, int Mode, string? Brand, string? Faction)
    {
        public IEnumerable<ImmutableMediaBytes> Assets() => [Front, Linked, Background, Back, Logo];
    }

    private MediaState CaptureMedia() => new(_portraitMedia, _linkedOriginal, _portraitFilePath, _portraitToken,
        _portraitAssetRev, _portraitNatW, _portraitNatH, _canvasAlignedPortraitRevision == _portraitAssetRev,
        _bgMedia, _bgFileName, _backImgMedia, _backImgFileName, _customLogoMedia, _logoMode.SelectedIndex,
        (_brandSelect.SelectedItem as ChoiceOption)?.Value, (_factionSelect.SelectedItem as ChoiceOption)?.Value);

    private void RestoreMedia(MediaState media)
    {
        if (media == CaptureMedia()) return;
        if (media.Revision != _portraitAssetRev || media.Front != _portraitMedia || media.Path != _portraitFilePath)
        {
            _importCoordinator.CommitFrontChange();
            _portraitAssetRev = media.Revision;
            _portraitMedia = media.Front;
            _linkedOriginal = media.Linked;
            _portraitFilePath = media.Path;
            _portraitToken = media.Token;
            if (media.Path != null && !File.Exists(media.Path) && !media.Linked.IsEmpty)
            {
                _portraitMedia = media.Linked;
                _portraitFilePath = null;
                ForgetLink();
                _compositionHistory.Map(c => c.Media.Revision == media.Revision
                    ? c with { Media = c.Media with { Path = null, Token = null, Front = media.Linked, Linked = ImmutableMediaBytes.Empty } }
                    : c);
            }
            _portraitNatW = media.Width;
            _portraitNatH = media.Height;
            _stageSelection = HasActivePortrait ? StageSelection.FrontPortrait : StageSelection.None;
            ClearPortraitProxy();
        }
        _canvasAlignedPortraitRevision = media.Aligned ? media.Revision : null;
        if (_backImgMedia != media.Back)
        {
            _importCoordinator.InvalidateSlot(ImportSlotKind.BackImage);
            _backImgMedia = media.Back;
            _backDimensionsAssetId = 0;
            ClearBackProxy();
        }
        if (_bgMedia != media.Background) _importCoordinator.InvalidateSlot(ImportSlotKind.Background);
        _bgMedia = media.Background;
        _bgFileName = media.BackgroundName;
        _backImgFileName = media.BackName;
        if (_customLogoMedia != media.Logo) _importCoordinator.InvalidateSlot(ImportSlotKind.CustomLogo);
        _customLogoMedia = media.Logo;
        _logoMode.SelectedIndex = media.Mode;
        if (media.Brand != null) SelectChoice(_brandSelect, media.Brand);
        if (media.Faction != null) SelectChoice(_factionSelect, media.Faction);
    }
}
