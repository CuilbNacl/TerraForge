using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private sealed record ProjectCard(DocumentSnapshot Document, TemplateSlotNames Names, CardGuides Guides, EditorView? View);
    private sealed record ProjectData(ProjectCard[] Cards, StudioPages? Studio, int Width, int Height);
    private sealed record Project(ProjectData Data, Dictionary<string, ImmutableMediaBytes> Images);
    private Task _studioOpen = Task.CompletedTask;
    private string? _projectPath;
    private string? _projectRevision;
    private bool _tracking, _loadingProject, _saving, _dirtyProject, _closingPrompt;
    private long _editNumber, _autoNumber;
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _writer = new(1,1);
    private string RecoveryPath => _sessionRecovery ??= RecoveryFiles().OrderBy(p => File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue).First();
    private string? _sessionRecovery;
    private string[] RecoveryFiles() => [Path.Combine(_paths.UserData, "recovery.tfproj"), Path.Combine(_paths.UserData, "recovery-2.tfproj")];
    private bool IsRecovery(string path) => RecoveryFiles().Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase);
    private string PT(string zh, string en) => I18n.T(_english, zh, en);

    private void UpdateProjectTitle()
    {
        string title = I18n.AppTitle(_english, _catalog.Edition.ToString());
        if (_projectPath != null) title += "  ·  " + Path.GetFileName(_projectPath);
        Title = (_dirtyProject ? "● " : "") + title;
        _projectButton.Content = (_dirtyProject ? "● " : "") + PT("工程 ▾", "Project ▾");
        RefreshProjectState();
    }
    private void MarkEdited()
    {
        if (_closed || !_tracking || _loadingProject || _suppressSchedule) return;
        ++_editNumber;
        if (_dirtyProject) return;
        _dirtyProject = true;
        UpdateProjectTitle();
    }
    private bool CanSnapshot() => _scrubbing == null && _selectedTemplate != null && !_loadingProject && !IsTransformGesture &&
        _activeGuide == null && _draggingSlider == null && (_activeTab != PreviewTab.Cutout || _activeCutoutView is { CanSnapshot: true });

    private Project SnapshotProject()
    {
        var template = _selectedTemplate!;
        var front = _portraitMedia.IsEmpty ? _linkedOriginal : _portraitMedia;
        var images = new Dictionary<string, ImmutableMediaBytes> { ["front"] = front };
        var pages = _activeCutoutView?.CapturePages(images);
        var cards = new List<ProjectCard>();
        void Add(DocumentSnapshot source, TemplateSlotNames names, CardGuides guides, EditorView? view)
        {
            int i = cards.Count;
            images["bg-" + i] = source.BackgroundAsset;
            images["back-" + i] = source.BackImageAsset;
            images["logo-" + i] = source.CustomLogoAsset;
            var same = source.PortraitRevision == _portraitAssetRev;
            var doc = WithoutFront(source) with
            {
                PortraitMask = same ? source.PortraitMask : null, PortraitCrop = same ? source.PortraitCrop : null,
                PortraitCanvasAligned = _canvasAlignedPortraitRevision == _portraitAssetRev,
                BackgroundAsset = ImmutableMediaBytes.Empty, BackImageAsset = ImmutableMediaBytes.Empty,
                CustomLogoAsset = ImmutableMediaBytes.Empty
            };
            cards.Add(new(doc,names,guides,view));
        }
        Add(BuildSnapshot(template), new(_bgFileName,_backImgFileName), new(_guideSnapshot,_overlay.GuideOptions,_overlay.ShowRulers),
            _activeCutoutView?.EnvironmentState() ?? _studioViews.GetValueOrDefault(template.Id));
        foreach (var (id, doc) in _savedByTemplate)
        {
            if (id == template.Id || !_templateItems.Any(t=>t.Id == id)) continue;
            Add(doc, _slotNamesByTemplate.GetValueOrDefault(id) ?? new(null,null),
                _cardGuides.GetValueOrDefault(id) ?? new([],new(),false), _studioViews.GetValueOrDefault(id));
        }
        return new(new(cards.ToArray(),pages,_portraitNatW,_portraitNatH),images);
    }

    private static (Project Project, string Revision) ReadProject(string path)
    {
        var (data, images, revision) = ProjectArchive.LoadVersioned<ProjectData>(path);
        static void Check(bool ok) { if (!ok) throw new InvalidDataException("工程数据无效 / Invalid project data."); }
        static void ValidateShapes(IReadOnlyList<PortraitMaskShape> shapes) => Check(shapes.Count <= 10000 &&
            shapes.All(s => s != null && Enum.IsDefined(s.Operation) && s.Points is { Count: >= 3 and <= 200000 }));
        static void ValidateView(EditorView view) => Check(view.Options != null && view.Guides != null &&
            Enum.IsDefined(view.Tool) && Enum.IsDefined(view.Preview) && view.Opacity is >= 0 and <= 1);
        Check(data.Cards.Length is > 0 and <= 256);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in data.Cards)
        {
            var doc = card.Document;
            Check(!string.IsNullOrEmpty(doc.TemplateId.Value) && ids.Add(doc.TemplateId.Value) && doc.PortraitCrop is not { IsValid: false }
                && doc.PortraitFilePath == null && !doc.HasPortrait && doc.FloppyFrontSignature != null && doc.FloppyBackSignature != null
                && doc.NameplateLine2 != null && doc.SkinpassFrontBrand != null && doc.HangtagBrandTransform != null
                && card.Names != null && card.Guides.Lines != null && card.Guides.Options != null);
            if (doc.PortraitMask != null) ValidateShapes(doc.PortraitMask.Shapes);
            if (card.View != null) ValidateView(card.View);
        }
        ProjectMediaValidator.ValidateImages(images, data.Width, data.Height);
        if (data.Studio is { } pages)
        {
            void ValidatePage(DraftPage page, string key)
            {
                var state = page.State;
                ValidateShapes(state.Shapes);
                ValidateView(page.View);
                Check(page.Name != null && page.Zoom is > 0 and <= 32 && page.Width >= 0 && page.Height >= 0 && state.Crop is not { IsValid:false } &&
                    state.Transform.Scale > 0 && state.Base is >= 0 and <= 2 && state.Draft != null && state.Guides != null && Enum.IsDefined(state.Operation) &&
                    state.Active >= -1 && state.Active < state.Shapes.Length && state.Selected >= -1 &&
                    state.Selected < (state.Active < 0 ? state.Draft.Count : state.Shapes[state.Active].Points.Count) &&
                    images.ContainsKey(page.Replacement ? key : "front"));
            }
            ValidatePage(pages.Current,"trial");
            if (pages.Original != null) { Check(pages.Current.Replacement); ValidatePage(pages.Original,"original"); }
        }
        return (new Project(data, images), revision);
    }

    private async Task WriteProjectAsync(string path, bool automatic)
    {
        if (!CanSnapshot()) throw new InvalidOperationException(PT("请结束当前操作再保存。", "Finish the current edit before saving."));
        GuardOutput(path);
        var sameFile = !automatic && _projectPath != null && string.Equals(Path.GetFullPath(path),
            Path.GetFullPath(_projectPath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        var expectedRevision = sameFile ? _projectRevision : null;
        var snapshot = SnapshotProject();
        long serial = _editNumber;
        int generation = _projectGeneration;
        var preview = !automatic && _renderedRevision == _revision && _result?.Diagnostic == null &&
            _result?.Template.Id == _selectedTemplate?.Id ? _result?.Preview : null;
        await _writer.WaitAsync();
        try
        {
            var revision = await Task.Run(() =>
            {
                if (preview != null) AddProjectThumbnail(snapshot, preview);
                ProjectMediaValidator.ValidateImages(snapshot.Images, snapshot.Data.Width, snapshot.Data.Height);
                return ProjectArchive.SaveVersioned(path, snapshot.Data, snapshot.Images, expectedRevision);
            });
            if (generation != _projectGeneration || _closed) return;
            if (automatic)
            {
                _autoNumber = serial;
                _recoveryTime = File.GetLastWriteTime(path);
                UpdateProjectTitle();
                return;
            }
            _projectPath = path;
            _projectRevision = revision;
            _autoNumber = serial;
            RememberProject(path);
            _dirtyProject = _editNumber != serial;
            UpdateProjectTitle();
            Notice(en => I18n.T(en, $"已保存工程 {Path.GetFileName(path)}", $"Saved project {Path.GetFileName(path)}"));
        }
        finally { _writer.Release(); }
    }
    private void RememberProject(string path)
    {
        _recentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentProjects.Insert(0,path);
        if (_recentProjects.Count > 8) _recentProjects.RemoveRange(8,_recentProjects.Count-8);
        SavePrefs();
    }
    private static readonly FilePickerFileType ProjectType = new("TerraForge") { Patterns = ["*.tfproj"] };
    private async Task<bool> SaveProjectAsync(bool saveAs)
    {
        if (_saving || _loadingProject) return false;
        _saving = true;
        RefreshProjectState();
        try
        {
            string? path = saveAs ? null : _projectPath;
            if (path == null)
            {
                var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = PT("保存完整工程", "Save Project"), DefaultExtension = "tfproj", FileTypeChoices = [ProjectType],
                    SuggestedFileName = "TerraForge.tfproj", ShowOverwritePrompt = true
                });
                if (target == null) return false;
                path = target.TryGetLocalPath() ?? throw new IOException(PT("请选择本地文件。", "Choose a local file."));
            }
            if (!path.EndsWith(".tfproj", StringComparison.OrdinalIgnoreCase) || IsRecovery(path))
                throw new IOException(PT("请另存为 .tfproj 工程。", "Choose another .tfproj file."));
            await WriteProjectAsync(path,false);
            return !_dirtyProject;
        }
        catch (Exception ex) { ProjectError(ex); return false; }
        finally { _saving = false; RefreshProjectState(); }
    }
    private void ProjectError(Exception e) => Notice(en => e is ProjectConflictException
        ? I18n.T(en, "工程已被修改、移走或正在保存。当前编辑已保留，请另存为其他文件。",
            "This project changed, moved, or is being saved. Your edits are intact. Use Save As with a different name.")
        : I18n.T(en, $"工程操作失败：{e.Message}", $"Project operation failed: {e.Message}"), error: true);
    private async Task LoadProjectFileAsync(string path, bool recovery)
    {
        if (_loadingProject || _saving) return;
        _loadingProject = true;
        var content = (Control)Content!;
        content.IsEnabled = false;
        try
        {
            var (project, revision) = await Task.Run(() => ReadProject(path));
            var data = project.Data;
            var images = project.Images;
            var active = data.Cards[0].Document;
            // Package IDs are case-insensitive, including across an update and restart.
            var definitions = _templateItems.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
            var template = definitions.GetValueOrDefault(active.TemplateId.Value)
                ?? throw new InvalidDataException(PT("请先安装工程使用的模板。", "Install the required template first."));
            if (data.Cards.Any(c => !definitions.ContainsKey(c.Document.TemplateId.Value)))
                throw new InvalidDataException(PT("工程使用了尚未安装的模板。", "A project template is not installed."));
            if (data.Studio != null && !SupportsPenCutout(template)) throw new InvalidDataException("Template does not support this draft.");
            if (_closed) return;
            SwitchTabCore(PreviewTab.Cards);
            _savedByTemplate.Clear();
            _cardGuides.Clear();
            _studioViews.Clear();
            _slotNamesByTemplate.Clear();
            _activeTemplateId = null;
            _importCoordinator.CommitFrontChange();
            NextPortraitRevision();
            ForgetLink();
            _portraitFilePath = null;
            _portraitMedia = images.GetValueOrDefault("front",ImmutableMediaBytes.Empty);
            _portraitNatW = data.Width;
            _portraitNatH = data.Height;
            _canvasAlignedPortraitRevision = active.PortraitCanvasAligned ? _portraitAssetRev : null;
            ClearPortraitProxy(); ClearBackProxy(); ClearDragLayers(); ClearBackDragLayers();
            for (int i = 0; i < data.Cards.Length; i++)
            {
                var card = data.Cards[i];
                var id = definitions[card.Document.TemplateId.Value].Id;
                _savedByTemplate[id] = WithoutFront(card.Document) with
                {
                    TemplateId = new(id),
                    PortraitRevision = _portraitAssetRev,
                    BackgroundAsset = images.GetValueOrDefault("bg-"+i,ImmutableMediaBytes.Empty),
                    BackImageAsset = images.GetValueOrDefault("back-"+i,ImmutableMediaBytes.Empty),
                    CustomLogoAsset = images.GetValueOrDefault("logo-"+i,ImmutableMediaBytes.Empty)
                };
                _slotNamesByTemplate[id] = card.Names;
                _cardGuides[id] = card.Guides;
                if (card.View != null) _studioViews[id] = card.View;
            }
            _nameplateHasHole = active.NameplateHasHole;
            _pass2BgOpacity = active.Pass2BgOpacity;
            _promoBgColor = active.PromoBgColor;
            _promoSettings.ApplyExternal(_promoBgColor,_pass2BgOpacity,_nameplateHasHole,active.PromoLayout);
            ReloadTemplateList(template.Id);
            ApplyTemplateDefaults();
            if (data.Studio != null)
            {
                SwitchTabCore(PreviewTab.Cutout);
                await _studioOpen;
                var view = _activeCutoutView ?? throw new InvalidDataException("Unable to reopen Studio.");
                await view.RestorePagesAsync(data.Studio, images);
            }
            ++_projectGeneration;
            _recoveryTime = recovery ? File.GetLastWriteTime(path) : null;
            _projectPath = recovery ? null : path;
            _projectRevision = recovery ? null : revision;
            if (!recovery) RememberProject(path);
            _dirtyProject = recovery;
            _autoNumber = ++_editNumber;
            UpdateProjectTitle();
            Notice(en => I18n.T(en, "已打开工程，原图已内嵌。", "Opened project with embedded sources."));
        }
        finally { content.IsEnabled = true; _loadingProject = false; }
    }

    private async Task<bool> CanLeaveProjectAsync()
    {
        if (_saving || _loadingProject || _activeCutoutView is { IsBusy:true }) return false;
        if (!_dirtyProject) return true;
        int answer = await ShowChoiceDialogAsync(PT("保存工程更改？", "Save project changes?"),
            PT("工程会保留素材和未应用的抠图草稿。放弃后将无法从撤销面板找回。", "Projects keep images and pending drafts. Discarded edits cannot be undone."),
            PT("保存工程", "Save Project"), PT("放弃更改", "Discard changes"), PT("取消", "Cancel"), defaultCancel:true);
        return answer == 1 || answer == 0 && await SaveProjectAsync(false);
    }
    private async Task OpenProjectAsync(string? path = null, bool recovery = false)
    {
        try
        {
            if (_loadingProject || _saving || _closed) return;
            if (path == null)
            {
                var list = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = PT("打开工程", "Open Project"), FileTypeFilter = [ProjectType] });
                path = list.FirstOrDefault()?.TryGetLocalPath();
            }
            if (path == null || !await CanLeaveProjectAsync()) return;
            await LoadProjectFileAsync(path,recovery || IsRecovery(path));
        }
        catch (Exception e) { ProjectError(e); }
    }

    private void ProjectMenu()
    {
        var list = new StackPanel { Background = _theme.Panel, Spacing = 6, Width = 356 };
        var fly = new Flyout { Content = new WheelScrollViewer { Content = list, MaxHeight = Math.Min(570, Bounds.Height - 145) } };
        var title = BrowseLabel(ProjectName, 15, true);
        ToolTip.SetTip(title, _projectPath ?? ProjectName);
        list.Children.Add(_theme.PopupHeading(title, "PRJ"));
        list.Children.Add(BrowseLabel(SaveState + (_recoveryTime == null ? "" : "   ·   " + RecoveryText)));
        list.Children.Add(BrowseLabel(PT(".tfproj  保存原图、参数和抠图草稿。外部模板需另装。",
            ".tfproj  Images, settings and drafts. Install templates separately.")));
        void Item(string label, Func<Task> run, string? tip = null, bool primary = false)
        {
            var b = BrowseButton(label, primary);
            if (primary && _theme.IsIndustrial) _theme.StylePrimary(b);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            if (tip != null) ToolTip.SetTip(b, tip);
            b.Click += async (_, _) => { fly.Hide(); await run(); };
            list.Children.Add(b);
        }
        Item(PT("打开工程…    Ctrl+O", "Open project…    Ctrl+O"), () => OpenProjectAsync());
        Item(PT("保存工程    Ctrl+S", "Save project    Ctrl+S"), () => SaveProjectAsync(false), primary: true);
        Item(PT("工程另存为…    Ctrl+Shift+S", "Save as…    Ctrl+Shift+S"), () => SaveProjectAsync(true));
        list.Children.Add(BrowseLabel(PT(".json  仅保存参数，不含素材或未应用的草稿。", ".json  Parameters only. No images or pending drafts.")));
        var config = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 6 };
        foreach (var button in new[] { BrowseButton(PT("保存参数 JSON", "Save JSON")), BrowseButton(PT("读取参数 JSON", "Load JSON")) })
        {
            bool save = config.Children.Count == 0;
            Grid.SetColumn(button, config.Children.Count);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Click += async (_, _) => { fly.Hide(); if (save) await ExportConfigAsync(); else await ImportConfigAsync(); };
            config.Children.Add(button);
        }
        list.Children.Add(config);
        list.Children.Add(BrowseLabel(PT("本机恢复副本  ·  每 15 秒检查更改", "Local recovery  ·  Checks for changes every 15 s"), 12, true));
        var copies = RecoveryFiles().Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
        if (copies.Length == 0) list.Children.Add(BrowseLabel(PT("尚无恢复副本", "No recovery copies yet")));
        foreach (var saved in copies)
            Item(PT("恢复自动保存   ", "Restore   ") + File.GetLastWriteTime(saved).ToString("yyyy-MM-dd  HH:mm:ss"), () => OpenProjectAsync(saved,true), saved);
        if (_recentProjects.Count > 0) list.Children.Add(BrowseLabel(PT("最近工程", "Recent projects"), 12, true));
        foreach (var path in _recentProjects.ToArray())
        {
            var button = RecentProjectButton(path);
            button.Click += async (_, _) => { fly.Hide(); await OpenProjectAsync(path); };
            list.Children.Add(button);
        }
        fly.ShowMenuAt(_projectButton);
    }

    private bool _autoBusy;
    private async Task AutoSaveAsync()
    {
        if (_autoBusy || _saving || _closed || !_dirtyProject || _autoNumber == _editNumber || !CanSnapshot()) return;
        _autoBusy = true;
        try
        {
            Directory.CreateDirectory(_paths.UserData);
            await WriteProjectAsync(RecoveryPath,true);
        }
        catch (Exception e) { ProjectError(e); }
        finally { _autoBusy = false; }
    }
    private void StartProjects()
    {
        _projectButton.Click += (_,_) => ProjectMenu();
        _autoTimer.Tick += async (_,_) => await AutoSaveAsync();
        _autoTimer.Start();
        _tracking = true;
        UpdateProjectTitle();
        if (RecoveryFiles().Any(File.Exists))
            _projectButton.Content = PT("工程 · 可恢复 ▾", "Project · Recovery ▾");
    }
}
