using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace lifeviz;

public partial class MainWindow
{
    internal void RunFileReplacementChecks(string directory)
    {
        if (!App.IsSmokeTestMode) throw new InvalidOperationException("File replacement checks require smoke mode.");
        _scenePersistenceTestPath = Path.Combine(directory, "session.json");
        _configReady = true;
        string first = WriteImage("first.png", 4, 4, 255, 0);
        string second = WriteImage("second.png", 8, 4, 0, 255);
        string corrupt = Path.Combine(directory, "corrupt.png");
        File.WriteAllText(corrupt, "not an image");

        var group = CaptureSource.CreateGroup("Keep parent");
        var sibling = CaptureSource.CreateColorPlane(1, 2, 3, "Keep sibling");
        _sources.Add(group);
        group.Children.Add(sibling);
        AddFileSourceFromEditor(first, group.Id);
        var source = group.Children.Last();
        var model = BuildLayerEditorSources()[0].Children.Last();
        model.Enabled = false;
        model.BlendMode = "Normal";
        model.FitMode = "Fit";
        model.Opacity = 0.43;
        model.Scale = 1.7;
        model.Mirror = true;
        model.KeyEnabled = true;
        model.KeyColorHex = "#12AB34";
        model.KeyTolerance = 0.21;
        model.VideoAudioEnabled = true;
        model.VideoAudioVolume = 0.36;
        model.VisibilityGroup = "Keep visibility";
        model.Animations.Add(new LayerEditorAnimation { Type = "Rotate", StartAngleDegrees = 37 });
        ApplySourceModel(source, model);
        source.SetDisplayName("Old layer name");
        source.VideoPlaybackPaused = true;
        var animation = source.Animations.Single();
        var expected = Snapshot();
        expected.Sources[0].Children[1].FilePath = second;
        expected.Sources[0].Children[1].DisplayName = "second.png";

        Require(ReplaceFileSourceFromEditor(source.Id, second, out var error), error ?? "Live replacement failed.");
        Require(ReferenceEquals(group.Children[1], source) && ReferenceEquals(group.Children[0], sibling) &&
            ReferenceEquals(source.Animations.Single(), animation) && source.VideoPlaybackPaused,
            "Live replacement recreated or reordered the layer or reset its animation/transport.");
        Require(JsonSerializer.Serialize(Snapshot().Sources) == JsonSerializer.Serialize(expected.Sources), "Replacement changed authored settings.");
        Require(source.FileWidth == 8 && source.FileHeight == 4 && source.LastFrame == null,
            "Replacement retained old dimensions/frame.");
        var frame = _fileCapture.CaptureFrame(second, 8, 4, FitMode.Stretch);
        Require(frame != null && frame.Value.OverlayDownscaled[2] == 0 && frame.Value.OverlayDownscaled[1] == 255,
            "Replacement did not decode the new image.");
        source.SetDisplayName("Stale name from an earlier replacement");
        Require(ReplaceFileSourceFromEditor(source.Id, second, out _) && source.DisplayName == "second.png",
            "Choosing the current file must refresh its name.");
        foreach (string badPath in new[] { Path.Combine(directory, "missing.png"), corrupt })
        {
            Require(!ReplaceFileSourceFromEditor(source.Id, badPath, out error) && !string.IsNullOrWhiteSpace(error),
                "Invalid replacement was accepted.");
            Require(source.FilePath == second && JsonSerializer.Serialize(Snapshot().Sources) == JsonSerializer.Serialize(expected.Sources),
                "Failed replacement changed the layer.");
        }

        // Draft edits must stay isolated until Apply and then reuse the same runtime layer.
        var draft = BuildLayerEditorSources();
        draft[0].Children[1].ReplaceFile(first);
        Require(draft[0].Children[1].DisplayName == "first.png" && draft[0].Children[1].TreeLabel.Contains("first.png"),
            "Draft replacement did not update the layer label.");
        var savedDraft = LayerConfigFile.FromEditorSources(draft, Array.Empty<LayerEditorSimulationLayer>(), GetProjectSettingsForEditor());
        Require(LayerConfigFile.Parse(JsonSerializer.Serialize(savedDraft)).ToEditorSources()[0].Children[1].DisplayName == "first.png",
            "Draft save lost the new layer name.");
        Require(source.FilePath == second && source.DisplayName == "second.png", "Draft file edit changed the live source before Apply.");
        ApplyLayerEditorSources(draft);
        expected.Sources[0].Children[1].FilePath = first;
        expected.Sources[0].Children[1].DisplayName = "first.png";
        Require(ReferenceEquals(group.Children[1], source) && source.FilePath == first &&
            JsonSerializer.Serialize(Snapshot().Sources) == JsonSerializer.Serialize(expected.Sources), "Draft apply lost the file edit or settings.");
        source.SetDisplayName("Stale name before draft reselect");
        draft = BuildLayerEditorSources();
        draft[0].Children[1].ReplaceFile(first);
        ApplyLayerEditorSources(draft);
        Require(source.DisplayName == "first.png", "Draft Apply did not refresh the name when reselecting the current file.");
        SaveConfig();
        FlushPendingConfigSave();
        using var saved = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        var savedSource = saved.RootElement.GetProperty("Sources")[0].GetProperty("Children")[1];
        Require(savedSource.GetProperty("FilePath").GetString() == first && savedSource.GetProperty("DisplayName").GetString() == "first.png",
            "App config did not persist the replacement path and name.");
        var roundTrip = LayerConfigFile.Parse(JsonSerializer.Serialize(Snapshot())).ToEditorSources();
        Require(roundTrip[0].Children[1].FilePath == first && roundTrip[0].Children[1].DisplayName == "first.png" && roundTrip[0].Children[1].Scale == 1.7 &&
            roundTrip[0].Children[1].Animations.Single().StartAngleDegrees == 37, "Scene export/import lost replacement settings.");

        // A crate refresh must keep the same authored layer and display name.
        source.SetDisplayName("Live crate still");
        string stagedImage = WriteImage("crate-update.png", 12, 4, 0, 255);
        RefreshCrateMedia(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first },
            () => File.Replace(stagedImage, first, null));
        var refreshed = _fileCapture.CaptureFrame(first, 12, 4, FitMode.Stretch);
        Require(ReferenceEquals(group.Children[1], source) && source.FilePath == first &&
            source.DisplayName == "Live crate still" && source.FileWidth == 12 &&
            refreshed?.OverlayDownscaled[1] == 255, "Crate refresh did not replace the loaded still in place.");

        TestLiveCrateVideo();

        void TestLiveCrateVideo()
        {
            string video = WriteVideo("active.mp4", "red");
            string staged = WriteVideo("crate-update.mp4", "blue");
            string other = WriteVideo("unchanged.mp4", "red");
            Require(_fileCapture.TryGetOrAdd(video, out var info, out var loadError), loadError ?? "Could not load crate video.");
            Require(_fileCapture.TryGetOrAdd(other, out var otherInfo, out loadError), loadError ?? "Could not load unchanged video.");
            var direct = CaptureSource.CreateFile(info.Path, "Live crate video", info.Width, info.Height);
            var unchanged = CaptureSource.CreateFile(otherInfo.Path, "Unchanged video", otherInfo.Width, otherInfo.Height);
            var movie = new MoviePlaylistEntry { FilePath = video };
            var playlist = new MoviePlaylistSettings { Movies = [new() { FilePath = other }, movie] };
            var sequence = new FileCaptureService.VideoSequenceSession([other, video], playlist);
            using var auto = new FileCaptureService.AutoClipSession([video], 30, 30, 0, 0);
            var playlistSource = CaptureSource.CreateVideoSequence(sequence);
            var autoSource = CaptureSource.CreateAutoClip(auto, 30, 30, 0, 0);
            _sources.AddRange([direct, unchanged, playlistSource, autoSource]);
            Require(sequence.JumpToMovie(movie.Id, 0.4), "Could not select the second movie.");

            CheckClip("direct", () => _fileCapture.CaptureFrame(video, 64, 64, FitMode.Stretch), blue: false);
            CheckClip("unchanged", () => _fileCapture.CaptureFrame(other, 64, 64, FitMode.Stretch), blue: false);
            CheckClip("playlist", () => sequence.CaptureFrame(64, 64, FitMode.Stretch, false), blue: false);
            CheckClip("AutoClip", () => auto.CaptureFrame(64, 64, FitMode.Stretch, false), blue: false);
            DateTime unchangedLoadTime = unchanged.AddedUtc;
            RefreshCrateMedia(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { video },
                () => File.Replace(staged, video, null));

            CheckClip("direct", () => _fileCapture.CaptureFrame(video, 64, 64, FitMode.Stretch), blue: true);
            CheckClip("playlist", () => sequence.CaptureFrame(64, 64, FitMode.Stretch, false), blue: true);
            CheckClip("AutoClip", () => auto.CaptureFrame(64, 64, FitMode.Stretch, false), blue: true);
            Require(sequence.GetBookmark().movieId == movie.Id && auto.CurrentPath == video &&
                direct.DisplayName == "Live crate video" && unchanged.AddedUtc == unchangedLoadTime,
                "Crate refresh reset the playlist or disturbed the unchanged decoder.");

            CheckCrateFollowing(video, other);
            CheckLayerSwitcher(video, other);
            CheckLayerDuplication(direct, video, other);
        }

        void CheckLayerDuplication(CaptureSource direct, string video, string alternate)
        {
            var parent = CaptureSource.CreateGroup("Sets");
            parent.SwitchChildren = true;
            var set = CaptureSource.CreateGroup("DJ One");
            var original = CaptureSource.CreateAutoClip(
                new FileCaptureService.AutoClipSession([video], 2, 6, 0, 3), 2, 6, 0, 3);
            original.Opacity = 0.63;
            original.AutoClipFadeSeconds = 0.9;
            original.AutoClipPlayInOrder = true;
            var animation = new LayerAnimation { Type = AnimationType.Rotate, StartAngleDegrees = 27 };
            original.Animations.Add(animation);
            set.Children.Add(original);
            parent.Children.Add(set);
            _sources.Add(parent);
            ApplySourceDecodeActivation();

            var editor = new LayerEditorWindow(this);
            try
            {
                var selected = editor.DuplicateLayerForSmoke(set.Id, liveMode: true);
                Require(parent.Children.Count == 2 && selected.Id == parent.Children[1].Id &&
                    selected.DisplayName == "DJ One Copy" && ReferenceEquals(parent.SelectedSwitchChild, set),
                    "Live duplication did not insert and select the copy beside the original.");
                var copy = parent.Children[1].Children.Single();
                Require(copy.Id != original.Id && !ReferenceEquals(copy.AutoClip, original.AutoClip) &&
                    copy.FilePaths.SequenceEqual(original.FilePaths) && copy.Opacity == original.Opacity &&
                    copy.AutoClipFadeSeconds == original.AutoClipFadeSeconds && copy.AutoClipPlayInOrder &&
                    copy.Animations.Single().Id != animation.Id && copy.Animations.Single().StartAngleDegrees == 27,
                    "The nested copy lost AutoClip settings or shared playback/animation identity.");

                UpdateAutoClipFromEditor(copy.Id, [alternate], 3, 7, 1, 3, []);
                Require(copy.AutoClip!.Paths.SequenceEqual([alternate]) && original.AutoClip!.Paths.SequenceEqual([video]),
                    "Editing the duplicate playlist changed the original.");

                var draft = editor.DuplicateLayerForSmoke(set.Id, liveMode: false);
                Require(draft.Id != set.Id && parent.Children.Count == 2 && FindSourceById(draft.Id) == null,
                    "Draft duplication changed the live scene before Apply.");
                var appliedId = editor.ApplyLayerDuplicateForSmoke();
                Require(parent.Children.Count == 3 && appliedId == parent.Children[1].Id &&
                    ReferenceEquals(parent.Children[0], set) &&
                    parent.Children[1].Children.Single().FilePaths.SequenceEqual([video]) &&
                    ReferenceEquals(parent.Children[2].Children.Single(), copy),
                    "Draft Apply did not add the copy without rebuilding the original.");

                var directCopyModel = LayerConfigFile.DuplicateLayer(BuildLayerEditorSources([direct], null).Single());
                Require(TryDuplicateLayerFromEditor(direct.Id, directCopyModel, out Guid directCopyId, out var error),
                    error ?? "Could not duplicate the direct video.");
                var directCopy = FindSourceById(directCopyId)!;
                Require(directCopy.IndependentFilePlayback && directCopy.FilePath == direct.FilePath,
                    "The direct copy lost its file reference or playback isolation.");
                CheckClip("copied direct clip", () => CaptureFileLayerFrame(directCopy, 64, 64, false), blue: true);
                Require(SetSourceVideoPlaybackPaused(directCopy, true) &&
                    TryGetSourceVideoPlaybackState(direct, out var originalState) && !originalState.IsPaused &&
                    TryGetSourceVideoPlaybackState(directCopy, out var copyState) && copyState.IsPaused,
                    "Pausing the duplicate paused the original video.");
                var directConfig = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([directCopy], null), [],
                    GetProjectSettingsForEditor());
                Require(LayerConfigFile.Parse(JsonSerializer.Serialize(directConfig)).ToEditorSources()
                    .Any(source => source.FilePath == video && source.IndependentFilePlayback),
                    "Scene save lost the copied file's own playback.");
                RemoveSource(directCopy);
                Require(_fileCapture.HasSession(video) && !_fileCapture.HasSession(video, directCopyId),
                    "Removing the duplicate changed or leaked a playback session.");
            }
            finally
            {
                editor.Close();
                _sources.Remove(parent);
                CleanupSource(parent);
            }
        }

        void CheckLayerSwitcher(string blueVideo, string redVideo)
        {
            var switcher = CaptureSource.CreateGroup("Sets");
            var skipped = CaptureSource.CreateColorPlane(1, 2, 3, "Disabled");
            skipped.Enabled = false;
            var namedAlternative = CaptureSource.CreateGroup("Second DJ");
            using var blueSession = new FileCaptureService.AutoClipSession([blueVideo], 15, 15, 0, 0);
            using var redSession = new FileCaptureService.AutoClipSession([redVideo], 15, 15, 0, 0);
            var blue = CaptureSource.CreateAutoClip(blueSession, 15, 15, 0, 0);
            var red = CaptureSource.CreateAutoClip(redSession, 15, 15, 0, 0);
            var background = CaptureSource.CreateColorPlane(4, 5, 6, "Keep visible");
            namedAlternative.Children.Add(red);
            switcher.Children.AddRange([skipped, blue, namedAlternative]);
            _sources.AddRange([background, switcher]);

            try
            {
                UpdateLayerSwitcherFromEditor(switcher.Id, enabled: true);
                Require(ReferenceEquals(switcher.SelectedSwitchChild, blue) && blue.IsEnabledInScene &&
                    !red.IsEnabledInScene && red.Enabled && background.IsEnabledInScene,
                    "The switcher did not start on the first enabled child or changed another layer.");
                CheckClip("first DJ", () => blueSession.CaptureFrame(64, 64, FitMode.Stretch, false), blue: true);

                _audioBeatDetector.BeginExternalInput();
                _audioBeatDetector.SetSmokeReactiveState(0.75, 0.5, 0.4, 0.3, 100, 60, 400, 2400);
                SceneBankDirection buttons = SceneBankDirection.Right;
                var controller = new SceneBankController(index => index == 0 ? buttons : null);
                PollSceneBankController(controller);
                Require(ReferenceEquals(switcher.SelectedSwitchChild, blue), "A held D-pad switched a set on connection.");
                buttons = SceneBankDirection.None;
                PollSceneBankController(controller);
                buttons = SceneBankDirection.Right;
                PollSceneBankController(controller);
                PollSceneBankController(controller);
                Require(ReferenceEquals(switcher.SelectedSwitchChild, namedAlternative) &&
                    blue.Enabled && !blue.IsEnabledInScene && red.IsEnabledInScene && background.IsEnabledInScene,
                    "D-pad Right did not select the nested alternative or repeated while held.");
                double frozen = blueSession.GetTimelineSecondsForSmoke();
                CheckClip("second DJ", () => redSession.CaptureFrame(64, 64, FitMode.Stretch, false), blue: false);
                Require(blueSession.GetTimelineSecondsForSmoke() == frozen && _audioBeatDetector.IsRunning &&
                    _audioBeatDetector.EnvelopeEnergy == 0.75, "An inactive AutoClip advanced or the mic state changed.");

                buttons = SceneBankDirection.Down;
                PollSceneBankController(controller);
                Require(ReferenceEquals(switcher.SelectedSwitchChild, blue), "D-pad Down did not return to the first enabled child.");
                Require(ApplyLayerSwitcherDirection(SceneBankDirection.Left) &&
                    ReferenceEquals(switcher.SelectedSwitchChild, namedAlternative), "Previous layer did not wrap.");
                switcher.Children.Remove(namedAlternative);
                switcher.Children.Insert(0, namedAlternative);
                ApplySourceDecodeActivation();
                Require(ReferenceEquals(switcher.SelectedSwitchChild, namedAlternative), "Reordering reset live selection.");

                var sourceConfig = BuildSourceConfigsWithMissingInputs().Last();
                var project = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([switcher], null), [], GetProjectSettingsForEditor());
                var restored = LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorSources()
                    .Single(source => source.DisplayName == switcher.DisplayName);
                Require(sourceConfig.SwitchChildren && restored.SwitchChildren &&
                    restored.Children[0].Enabled && !restored.Children[1].Enabled && restored.Children[2].Enabled,
                    "The switcher mode or authored enabled flags did not round-trip.");

                UpdateLayerSwitcherFromEditor(switcher.Id, enabled: false);
                Require(blue.IsEnabledInScene && red.IsEnabledInScene && !skipped.IsEnabledInScene && switcher.SelectedSwitchChild == null,
                    "Turning off the switcher did not restore ordinary group behavior.");
            }
            finally
            {
                _audioBeatDetector.Stop();
                _sources.Remove(switcher);
                _sources.Remove(background);
            }
        }

        void CheckCrateFollowing(string fixture, string unrelated)
        {
            string folder = Path.Combine(directory, "Crates",
                RemoteCrateImport.ArchiveFolderName(new Uri("https://example.com/DJ-set.zip")));
            string nested = Directory.CreateDirectory(Path.Combine(folder, "set")).FullName;
            string seed = Path.Combine(folder, "a-seed.mp4");
            string firstExtra = Path.Combine(folder, "z-extra.mp4");
            string omitted = Path.Combine(nested, "omitted.mp4");
            string newClip = Path.Combine(nested, "new.mp4");
            string settings = Path.Combine(directory, "crate-autoclip.json");
            foreach (string path in new[] { seed, firstExtra, omitted }) File.Copy(fixture, path);
            File.WriteAllText(Path.Combine(folder, "poster.png"), "Not a video");

            using var following = new FileCaptureService.AutoClipSession([seed], 15, 15, 0, 0);
            using var other = new FileCaptureService.AutoClipSession([unrelated], 15, 15, 0, 0);
            var linked = CaptureSource.CreateAutoClip(following, 15, 15, 0, 0);
            var unlinked = CaptureSource.CreateAutoClip(other, 15, 15, 0, 0);
            _sources.AddRange([linked, unlinked]);
            var previousLibrary = _autoClipCrates;
            try
            {
                _autoClipCrates = new SyncedCrateLibrary(settings);
                Require(RefreshSyncedCrates([folder]) == 0 && following.Paths.SequenceEqual([seed]),
                    "A crate was followed without opt-in.");

                CheckClip("crate seed", () => following.CaptureFrame(64, 64, FitMode.Stretch, false), blue: true);
                string relative = Path.GetRelativePath(folder, omitted);
                _autoClipCrates.SaveOptions(folder, new(true, [relative]));
                Require(RefreshSyncedCrates([folder]) == 1 && following.Paths.SequenceEqual([seed, firstExtra]),
                    "Opt-in failed to add eligible existing clips or included an omitted file.");

                File.Copy(fixture, newClip);
                Require(RefreshSyncedCrates([folder]) == 1 && following.Paths.SequenceEqual([seed, firstExtra, newClip]) &&
                    following.CurrentPath == seed && other.Paths.SequenceEqual([unrelated]),
                    "Re-pull disturbed existing playback or failed to append the new video.");
                Require(RefreshSyncedCrates([folder]) == 0 && linked.FilePaths.SequenceEqual([seed]),
                    "A repeat pull duplicated a clip or rewrote the authored source.");

                _autoClipCrates = new SyncedCrateLibrary(settings);
                var models = BuildLayerEditorSources([linked], null);
                var reloaded = BuildSourcesFromEditor(models, new Dictionary<Guid, CaptureSource>(),
                    new HashSet<Guid>(), [], []).Single();
                try
                {
                    Require(reloaded.AutoClip!.Paths.ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals([seed, firstExtra, newClip]), "The follow rule or omission was lost on scene reload.");
                }
                finally { reloaded.DisposeAutoClip(); }

                _autoClipCrates.SaveOptions(folder, new(true, [relative, Path.GetFileName(seed)]));
                Require(RefreshSyncedCrates([folder]) == 0 && following.Paths.SequenceEqual([firstExtra, newClip]) &&
                    linked.FilePaths.SequenceEqual([seed]), "Omitting the authored seed stopped crate following.");
                _autoClipCrates.SaveOptions(folder, new(true, []));
                Require(RefreshSyncedCrates([folder]) == 2 && following.Paths.Contains(omitted),
                    "Clearing an omission did not restore the video.");
                _autoClipCrates.SaveOptions(folder, new(false, [relative]));
                Require(RefreshSyncedCrates([folder]) == 0 && following.Paths.SequenceEqual([seed]),
                    "Turning crate following off did not restore the authored list.");

                string startEmpty = Path.Combine(directory, "Crates",
                    RemoteCrateImport.ArchiveFolderName(new Uri("https://example.com/Empty-set.zip")));
                Directory.CreateDirectory(startEmpty);
                Directory.CreateDirectory(Path.Combine(directory, "Crates", ".pull-in-progress"));
                var available = SyncedCrateLibrary.ListSyncedCrates(directory);
                Require(available.Select(crate => crate.Label).SequenceEqual(["DJ-set", "Empty-set"]),
                    "The local crate picker omitted synced crates or included a staging folder.");

                SetAutoClipCrateFromEditor(unlinked.Id, folder);
                Require(other.Paths.SequenceEqual([seed, newClip, firstExtra]) && unlinked.FilePaths.SequenceEqual([unrelated]),
                    "A direct crate choice needed a seed, ignored omissions, or replaced saved manual files.");
                string seedName = Path.GetRelativePath(folder, seed);
                string extraName = Path.GetRelativePath(folder, firstExtra);
                string newName = Path.GetRelativePath(folder, newClip);
                var edits = new CratePlaylistEdits([extraName, seedName, newName], [newName]);
                SetAutoClipCrateFromEditor(unlinked.Id, folder, edits);
                var crateRows = GetCratePlaylist(BuildLayerEditorSources([unlinked], null).Single());
                Require(other.Paths.SequenceEqual([firstExtra, seed]) &&
                    crateRows.Select(item => item.Enabled).SequenceEqual([true, true, false]),
                    "The authored crate order and toggle state did not match playback.");

                string late = Path.Combine(folder, "0-new-earlier-name.mp4");
                File.Copy(fixture, late);
                Require(RefreshSyncedCrates([folder]) == 1 && other.Paths.SequenceEqual([firstExtra, seed, late]) &&
                    following.Paths.SequenceEqual([seed]), "A re-pull changed edited order, re-enabled an omitted clip, or affected another layer.");

                var project = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([unlinked], null), [], GetProjectSettingsForEditor());
                var fromJson = LayerConfigFile.Parse(JsonSerializer.Serialize(project)).ToEditorSources();
                var restored = BuildSourcesFromEditor(fromJson, new Dictionary<Guid, CaptureSource>(), new HashSet<Guid>(), [], [])
                    .Single(source => source.Type == CaptureSource.SourceType.AutoClip);
                var autosaved = new List<CaptureSource>();
                try
                {
                    var saved = BuildSourceConfigs([unlinked]).Single();
                    RestoreSourceList([JsonSerializer.Deserialize<AppConfig.SourceConfig>(JsonSerializer.Serialize(saved))!], autosaved, [], []);
                    Require(restored.AutoClipCrateFolder == folder && restored.AutoClip!.Paths.SequenceEqual(other.Paths) &&
                        restored.FilePaths.SequenceEqual([unrelated]) && autosaved.Single().AutoClip!.Paths.SequenceEqual(other.Paths) &&
                        autosaved[0].FilePaths.SequenceEqual([unrelated]), "A synced crate did not survive scene or autosave restore.");

                    var package = ScenePackage.CreatePlan(project, resolveAutoClipCrate: GetSyncedAutoClipFiles);
                    var packagedClip = package.Scene.Sources.Single(source => source.Type == nameof(LayerEditorSourceKind.AutoClip));
                    Require(packagedClip.AutoClipCrateFolder == null && packagedClip.FilePaths.Count == other.Paths.Count &&
                        package.Media.Select(file => file.SourcePath).SequenceEqual(other.Paths) &&
                        project.Sources.Any(source => source.AutoClipCrateFolder == folder), "Share did not snapshot just the eligible crate clips.");
                }
                finally
                {
                    restored.DisposeAutoClip();
                    foreach (var layer in autosaved) layer.DisposeAutoClip();
                }

                string firstPreset = Path.Combine(folder, "a.milk");
                string secondPreset = Path.Combine(folder, "z.MILK");
                string laterPreset = Path.Combine(folder, "0.milk");
                File.WriteAllText(firstPreset, "[preset00]");
                File.WriteAllText(secondPreset, "[preset00]");
                var milkSettings = new ProjectMSettings
                {
                    Presets = ["manual.milk"], CrateFolder = folder, Order = "Ordered",
                    CrateEdits = new CratePlaylistEdits(["z.MILK", "a.milk"], ["a.milk"])
                };
                SyncedCrateLibrary library = _autoClipCrates;
                library.Invalidate(folder);
                var milk = CreateProjectMSource(milkSettings);
                ApplyProjectMSettings(milk, milkSettings);
                _sources.Add(milk);
                try
                {
                    Require(milk.ProjectMCratePresets.SequenceEqual([secondPreset]) && milk.ProjectM.Presets.SequenceEqual(["manual.milk"]),
                        "MilkDrop did not use only the checked crate presets.");
                    File.WriteAllText(laterPreset, "[preset00]");
                    Require(RefreshSyncedCrates([folder]) == 1 && milk.ProjectMCratePresets.SequenceEqual([secondPreset, laterPreset]),
                        "A re-pull did not append the new MilkDrop preset.");
                    var presetScene = LayerConfigFile.FromEditorSources(BuildLayerEditorSources([milk], null), [], GetProjectSettingsForEditor());
                    var restoredPreset = LayerConfigFile.Parse(JsonSerializer.Serialize(presetScene)).ToEditorSources()
                        .Single(item => item.IsProjectM);
                    Require(restoredPreset.ProjectM.CrateFolder == folder &&
                        GetCratePlaylist(restoredPreset).Select(entry => entry.Enabled).SequenceEqual([true, false, true]),
                        "MilkDrop crate choices were lost when reopening the scene.");
                    var package = ScenePackage.CreatePlan(presetScene, resolveMilkDropCrate: GetSyncedCratePresets);
                    var packagedPreset = package.Scene.Sources.Single(item => item.Type == nameof(LayerEditorSourceKind.ProjectM));
                    Require(packagedPreset.ProjectM.CrateFolder == null &&
                        package.Media.Select(item => item.SourcePath).SequenceEqual([secondPreset, laterPreset]),
                        "Share did not snapshot the checked MilkDrop presets in order.");
                    milkSettings.CrateFolder = null;
                    milkSettings.CrateEdits = null;
                    ApplyProjectMSettings(milk, milkSettings);
                    Require(milk.ProjectMCratePresets.Count == 0 && milk.ProjectM.Presets.SequenceEqual(["manual.milk"]),
                        "Switching MilkDrop back to manual presets lost the authored playlist.");
                }
                finally
                {
                    _sources.Remove(milk);
                    milk.ProjectMPlayback?.Dispose();
                }

                SetAutoClipCrateFromEditor(unlinked.Id, startEmpty);
                Require(other.Paths.Count == 0, "An empty crate fell back to the manual files.");
                string firstPull = Path.Combine(startEmpty, "first.mp4");
                File.Copy(fixture, firstPull);
                Require(RefreshSyncedCrates([startEmpty]) == 1 && other.Paths.SequenceEqual([firstPull]),
                    "A linked crate did not pick up its first video on re-pull.");
                SetAutoClipCrateFromEditor(unlinked.Id, null);
                Require(other.Paths.SequenceEqual([unrelated]) && unlinked.FilePaths.SequenceEqual([unrelated]),
                    "Switching back to manual files lost the original playlist.");
            }
            finally
            {
                _autoClipCrates = previousLibrary;
                _sources.Remove(linked);
                _sources.Remove(unlinked);
            }
        }

        void CheckClip(string label, Func<FileCaptureService.FileCaptureFrame?> capture, bool blue)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(8))
            {
                if (capture() is { } frame)
                {
                    byte[] pixels = frame.OverlayDownscaled;
                    if (pixels[blue ? 0 : 2] > 220 && pixels[blue ? 2 : 0] < 30) return;
                }
                Thread.Sleep(15);
            }
            throw new InvalidOperationException($"{label} never displayed the {(blue ? "updated" : "original")} crate video.");
        }

        string WriteVideo(string name, string color)
        {
            string path = Path.Combine(directory, name);
            var start = new ProcessStartInfo("ffmpeg") { CreateNoWindow = true, RedirectStandardError = true };
            foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi",
                "-i", $"color={color}:size=64x64:rate=10:duration=20", "-c:v", "libx264", "-preset", "ultrafast", path })
                start.ArgumentList.Add(arg);

            using var process = FfmpegProcessManager.Shared.Start(start);
            var stderr = process.StandardError.ReadToEndAsync();
            Require(process.WaitForExit(10000) && process.ExitCode == 0, "Could not generate " + name);
            Require(stderr.GetAwaiter().GetResult().Length == 0, "FFmpeg reported a fixture error.");
            return path;
        }

        LayerConfigFile Snapshot() => LayerConfigFile.FromEditorSources(BuildLayerEditorSources(), Array.Empty<LayerEditorSimulationLayer>(), GetProjectSettingsForEditor());
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        string WriteImage(string name, int width, int height, byte red, byte green)
        {
            byte[] pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 1] = green;
                pixels[i + 2] = red;
                pixels[i + 3] = 255;
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
            string path = Path.Combine(directory, name);
            using var stream = File.Create(path);
            encoder.Save(stream);
            return path;
        }
    }
}
