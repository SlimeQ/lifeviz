# Build & Install

## Optional MilkDrop 3.40 player

The build and installer have no dependency on MilkDrop 3. For **MilkDrop 3 Live**, install the Windows player separately from [the publisher](https://milkdrop3.com/). Keep its files outside LifeViz packages. See [player setup](MilkDrop-projectM.md#milkdrop-3-live).

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test milkdrop3
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test milkdrop3-live
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test projectm
```

The first smoke checks persistence, group disable and bake validation without requiring the player. The live smoke requires an open, unminimized MilkDrop 3.40 window showing an animated preset. It waits up to 20 seconds for changing, nonblack video, checks group compositing and verifies reconnection after re-enabling the group. The projectM smoke covers the bundled engine and preview independently.

## Validate the Scene Tree

After `dotnet build -c Release`, run `dotnet .\bin\Release\net9.0-windows\lifeviz.dll --smoke-test scene-tree`. The smoke opens an isolated editor and checks nested rows, Enter and Escape, live and draft changes, simulation toggles, name round-trips for every source type, reorder targets in expanded and collapsed groups, edge scrolling during a drag, and hover expansion before a drop between children. Pass an optional PNG path after `scene-tree` to save the Scene Tree and two examples of drag indicators.

## Validate the Crate Library

Run `dotnet run --project tests/RemoteCrateSmoke` to check saved hosts, cached listings, and crate syncing. After a Release build, run `dotnet .\bin\Release\net9.0-windows\lifeviz.dll --smoke-test crate-library` to exercise the library window with an isolated catalog. Pass an optional PNG path to save a preview.

## Validate a live scene bank

After `dotnet build -c Release`, run the scene-bank smoke test:

```powershell
dotnet .\bin\Release\net9.0-windows\lifeviz.dll --smoke-test scene-bank
```

This exercises creating and reopening a bank, replacing the scene in the existing window, using the popout and simulated Xbox controls, keeping the current scene after failed preparation, preserving microphone analysis, and restoring the editor scene on unload. To rehearse with the actual files and hardware, load the bank with **Scene Controls** and try every scene in the main LifeViz window. See [Live scene bank setup](Configuration-and-Controls.md#live-scene-banks).

Update prompts launched through the Scene Editor's App Controls are owned by the editor and appear on its monitor. Main-window update prompts stay with the main window; later prompts fall back there if the initiating editor closes.

## Validate beat tracking

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test beat-tracking
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test beat-tracking-file "C:\path\to\track.flac"
```

`beat-tracking` runs `BeatTracker` + `BeatClock` against synthetic drums: four-on-the-floor at 100–174 BPM, 70 BPM half-time, a 174 BPM breakbeat, ±12 ms jitter, a 124→140 BPM change, and a 4 s dropout. It requires tempo within 0.5–0.7 BPM, phase error under 10 ms, a forward-only clock, and a continuous manual clock when the BPM changes. `beat-tracking-file` is a diagnostic for real tracks (any FFmpeg-readable audio or video). It logs tempo, confidence and lock every 5 s (set `LIFEVIZ_BEAT_LOG_INTERVAL` to change this) and prints a summary with first-lock time, tempo jumps and estimate jitter; compare it against the track's known tempo. The release build's FFmpeg bundle step needs `artifacts/ffmpeg/ffmpeg-9.0.1-essentials_build.zip`. In a fresh git worktree, copy it from the main checkout if the upstream download URL is unavailable; the SHA-256 check still applies. See [Beat Clock and Tempo Tracking](Beat-Clock.md).

## Validate auto gain

```powershell
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test audio-auto-gain
```

Synthetic 124 BPM music checks:
- **Quiet mic:** a copy 34 dB quieter, with Auto gain on, reaches the same level and band readings and the same tempo as the loud reference.
- **No boost:** without Auto gain, that quiet copy reads clearly weaker.
- **Loud input:** a loud input is left nearly alone.
- **Sudden blast:** a blast drops the gain by more than 25 dB within 0.5 s.
- **Silence:** silence holds the gain.

## Validate tempo-synced video loops

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test tempo-sync
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test tempo-sync-app
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test tempo-sync-loops "C:\path\to\loop-folder"
```

`tempo-sync` generates lossless loops whose pixel colour encodes the frame index. It asserts:
- exact frames for streamed and cached playback, direct and CPU scaling, 24/28 fps, loop wraps and a backwards downbeat resync;
- live following of 150/95 BPM clocks (at most 2 frames behind, a single decoder);
- cache accounting and eviction;
- AutoClip switches landing on bar lines;
- layer-config persistence.

The tempo-sync test checks exact frame size and transparency for a crate-backed AutoClip in **Fit** mode at an odd output width. `tempo-sync` also includes the overload regression (bounded decoder restarts and live processes). `tempo-sync-file <video>` and `profile-current-scene-tempo` are diagnostics for long or heavy files and for your saved scene; current-scene smokes never write the user's `config.json`. `tempo-sync-app` checks a synced File layer inside a real `MainWindow`: beat-clock adapter, resync, scene persistence and switching off. `tempo-sync-loops` is a diagnostic over a folder of real loops: streaming versus cached, frames per second, longest hold, cache size. The AutoClip editor bindings for **Sync to beat**, the loop-BPM box and bulk **Tag Selected** are covered by `autoclip-takeover`, which needs the one-second fixture described in [AutoClip takeover regression](#autoclip-takeover-regression). See [Tempo-Synced Video Loops](Tempo-Synced-Video.md).

## Validate Fluid and Life controls

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test simulation-controls
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test field-effects-editor
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test mapping-options
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test gpu-injection-mode
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test gpu-bitwise
./tests/Test-FieldEffects.ps1
```

`simulation-controls` builds an isolated static scene through the real inline GPU Sim Group path. It asserts visible differences for Flow, Persistence and Swirl; feeds generated pulsed 110/880 Hz PCM through the analyzer and Fluid preset; verifies deterministic audio replay; and checks positive/negative Level → Opacity direction in rendered pixels. It also checks hue integration and threshold crossings, all three Life modes' injection/dropout behavior, and grayscale/RGB CPU/GPU Conway evolution with Fill/Binary at depths 3, 24, 72 and 96. Images are written under `control-audit` beside the executable. The editor test checks all Fluid sliders and live readouts; mapping-options checks Life-mode filtering. These fixtures do not establish whether audio is reaching a different computer's endpoint; use the new live mapping readouts there.

## Validate simulation audio response

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test audio-response
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test audio-response-editor
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test mapping-options
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test audio-capture
./tests/Test-FieldEffects.ps1
```

The analyzer checks equal-amplitude 100/900/4,500 Hz tones at five packet sizes, synthetic onset timing, silence, frame-rate independence, jitter reduction, and stale live input. The runtime smoke checks every supported output across all eleven sim types for signed travel, envelope propagation, presets and persistence. The editor smoke exercises actual strength/attack/release sliders, live/draft isolation, scene cloning and the preset button; it saves `smoke-audio-response-editor.png` beside the executable. The capture check requires a default Windows output device and opens it for 500 ms, logging callback sizes without saving PCM or playing a test tone.

`tests/Test-FieldEffects.ps1` now generates a video with pulsed 110/880/3,500 Hz audio, then compares two lossless 90-frame bakes per selected effect. Default selection covers all eight newer effects; `-ToysOnly`, `-KaleidoscopeOnly`, and `-ExecutablePath <lifeviz.exe>` retain their behavior. Fixtures and logs stay under `artifacts/field-effects-bake-*`. Use its generated `source.mp4` with `--smoke-test live-video-audio <path>` and `--smoke-test offline-video-audio <path>` to check real decoding. The live check stalls analysis for 350 ms and verifies that returned audio remains bounded at 2,048 samples. These tests do not replace measuring the full hardware/display path with the user's scene.

## Validate the four additional simulations

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test toy-effects
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test toy-effects-editor
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test mapping-options
./tests/Test-FieldEffects.ps1 -ToysOnly
```

The GPU smoke checks all four effects and every control, all new reactive outputs, deterministic reset/replay, still-source evolution, transparent/partial-alpha input, complete trail fadeout, exact neutral behavior, independent RGB channel retention, GPU publication, recording channel order, resize reset, and the Ripple field memory budget. It writes representative PNGs under `toy-effects-smoke` beside the executable. The editor smoke exercises every actual slider in live and draft modes, cloning and project roundtrips, and captures editor PNGs. The mapping smoke covers all eleven sim types.

`tests/Test-FieldEffects.ps1` now tests all eight newer effects by default. `-ToysOnly` selects Particle Erosion, Ripple Field, Chromatic Memory, and Contour Current; `-KaleidoscopeOnly` retains its existing behavior. The two selection switches cannot be combined. Pass `-ExecutablePath <lifeviz.exe>` to test a published payload. Each selected effect gets two 90-frame lossless background bakes; decoded frames must match across runs and show animation. Fixtures and logs remain in private `artifacts/field-effects-bake-*` folders. No new build or runtime dependency is required.

## Validate Feedback Kaleidoscope and mapping filters

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test kaleidoscope
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test kaleidoscope-editor
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test mapping-options
./tests/Test-FieldEffects.ps1 -KaleidoscopeOnly
```

The GPU smoke verifies evolving feedback, deterministic replay, all six geometric controls, fold symmetry, zero-feedback independence, transparent input, GPU publication, recording channel order, audio propagation/reset, persistence, and dimension resets. Frames are written to `kaleidoscope-smoke` beside the executable. The editor smoke checks default mappings, real slider bindings, live/draft isolation and scene roundtrips. The mapping smoke checks the actual dropdowns for all eleven simulation types, selection preservation, collection replacement, cloning and incompatible saved outputs. Editor and dropdown PNGs are saved beside the executable.

`tests/Test-FieldEffects.ps1` includes all eight newer effects by default; `-KaleidoscopeOnly` selects just this layer. Each selected effect gets two three-second background bakes, with all 90 decoded frames compared for identical output. Pass `-ExecutablePath <lifeviz.exe>` to test a published build. Fixtures and diagnostics stay under `artifacts/field-effects-bake-*`. No new runtime dependency or installation step is required.

## Validate field simulations

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test field-effects
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test field-effects-editor
./tests/Test-FieldEffects.ps1
```

The GPU smoke checks all three effects for evolving output, deterministic reset/replay, audio-to-control propagation and reset, autosave clones, transparent and partial-alpha input, GPU publication, recording channel order, dimension resets, and the 4K time-history budget. It saves representative frames under `bin/Release/net9.0-windows/field-effects-smoke`. The editor smoke checks add/default controls, live updates, project/draft roundtrips and settings isolation, and saves editor PNGs beside the executable. Existing `datamosh`, `gpu-pixel-sort`, `simulation-blending`, and `group-transparency` checks cover the shared infrastructure.

`tests/Test-FieldEffects.ps1` generates a video/audio fixture and runs all eight newer effects through two three-second lossless background bakes. It checks completion, exactly 90 decoded frames, animation, and identical decoded frames across repeated bakes, including consistent audio from frame zero while video metadata initializes. Use `-ExecutablePath <lifeviz.exe>` to validate a published payload. Videos, previews, requests and logs remain in isolated `artifacts/field-effects-bake-*` folders; it does not load or change the user's scene. The regular build compiles and embeds all three new shader entry points; the installer requires no additional dependencies for these layers.

## Bundled projectM

The `projectm` smoke also exercises the preset picker's native animated preview: library/playlist/import selection, debounce, pause, audio input, invalid-file recovery, draft isolation, and cleanup on close. Its `projectm-smoke/playlist-controls.png` includes the rendered preview pane for layout inspection.

Windows builds target x64 and require .NET 9 plus Visual Studio 2022 **Desktop development with C++**, including CMake and a Windows SDK. Runtime users need an OpenGL 3.3 graphics driver; they do not need build tools, projectM, or a separate preset download.

Initialize the pinned engine and its evaluator with `git submodule update --init --recursive`. The `Native/projectm` gitlink and `Prepare-ProjectM.ps1` pin the same upstream revision. Keep those pins synchronized when updating the engine; commit any engine modifications in its repository and update the parent gitlink so builds never depend on untracked native edits.

`Prepare-ProjectM.ps1` runs before an ordinary build/publish. It verifies the SHA-256 of the pinned upstream Windows distribution, builds an unmodified development 4.2.0 engine as a separate DLL, and creates `artifacts/projectm/bundle`. Run the script directly to prefetch dependencies; run `./Prepare-ProjectM.ps1 -Rebuild` to regenerate a damaged bundle. First preparation needs network access; complete caches and submodules allow subsequent offline builds. The script discovers CMake from PATH or Visual Studio, rejects mismatched/dirty native source, and serializes competing preparations. Build warnings from unmodified upstream C++ may be printed.

The deployed `projectm` directory includes the engine, compressed presets/textures, complete corresponding source, license texts and notices. Explicit project content items make this work on the first build and in published/ClickOnce layouts. `Publish-Installer.ps1` verifies each deployed projectM file against the prepared payload before installer creation. Presets are extracted to a versioned per-user cache on first use; long preset filenames stay out of installer paths. See [MilkDrop / projectM](MilkDrop-projectM.md) and [notices](../ProjectM-NOTICES.md) for the engine's selected LGPL version and the preset collection's separate permissions.

Validation:

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test projectm
# includes a live check that preset loads/switches never block the frame loop (>= 250 ms fails)
./tests/Test-ProjectM.ps1
```

The native smoke checks ordered/shuffle/beat scheduling, scene round trips, PCM, actual OpenGL frames, resizing, transitions, group compositing and failure recovery; it writes QA PNGs to the build's `projectm-smoke` folder. `Test-ProjectM.ps1` creates its own audio/video fixture, runs a real two-second background worker, and checks that all 60 frames decode and animate. It keeps its video and diagnostics under a unique `artifacts/projectm-bake-*` directory. Use `-ExecutablePath <published-lifeviz.exe>` to run the export check against an installed/published layout.

## Validate Datamosh

Ordinary builds compile and embed `Assets/GpuDatamosh.hlsl` with the existing Windows SDK shader compiler; no additional install dependency is needed. Scene project exports now use version 12, while earlier versions still load. To validate the feature without changing the saved user scene:

```powershell
dotnet build -c Debug
dotnet bin/Debug/net9.0-windows/lifeviz.dll --smoke-test datamosh
dotnet bin/Debug/net9.0-windows/lifeviz.dll --smoke-test datamosh-editor
dotnet bin/Debug/net9.0-windows/lifeviz.dll --smoke-test datamosh-transparency
```

`datamosh` checks actual GPU history, displacement, deterministic reset/replay, zero-feedback passthrough, premultiplied alpha decay, recording channel order, presentation surfaces, band mappings/no-input fallback, autosave conversion, and bake-spec cloning. `datamosh-editor` checks adding the layer, default mappings, live editor/runtime refresh, draft cloning, and scene-project save/load. `datamosh-transparency` runs the existing CPU/GPU group-alpha and grouped DVD Bounce fixture with a Datamosh layer. The shared backend's regression checks remain `gpu-pixel-sort`, `pixel-sort-editor-roundtrip`, and `group-transparency`.

The `background-bake` smoke also verifies exit confirmation: an idle queue does not prompt; declining exit before worker startup or during rendering preserves queued jobs and ongoing frame progress; confirming exit prompts once and finalizes partial output before closing. It supplies confirmation responses through a smoke-only callback while exercising the real main-window close handler.

After `dotnet build -c Release`, run `dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test group-transparency` for changes to group alpha. It checks real GPU and CPU composites, Pixel Sort alpha, transparent/partial/opaque black pixels, source/group opacity, and a transparent DVD Bounce image grouped over a colored background at several animation times. Fixtures are synthetic and isolated from the saved scene.

Shader compilation runs before `PrepareForBuild`, so WPF embeds the shaders generated by that build. `GpuFinalComposite.hlsl` produces separate display (`PSMain`, opaque) and intermediate-group (`PSGroupMain`, alpha-preserving) resources. A single ordinary build or release publish includes current shader code.

After `dotnet build`, run `dotnet bin\Debug\net9.0-windows\lifeviz.dll --smoke-test file-replacement` to check replacing media without recreating a layer. It verifies nested layer identity/order, settings and animations, new image pixels/dimensions, filename/label updates (including same-file selection), missing/corrupt-file rejection, draft isolation/Apply, app-config persistence, and scene export/import. Fixtures are isolated from the user's saved scene.

Background bakes ship in the ordinary application payload; no service or extra installation is required. `Program` reserves the internal `--background-bake <job-directory>` switch for queue workers. Users start work through **Render Fixed Duration...** and manage it in **Bake Queue...**. Wait for completed bakes before updating; closing LifeViz cancels the session queue and finalizes active partial output. See [Background Baking](Background-Baking.md).

Run `dotnet bin\Debug\net9.0-windows\lifeviz.dll --smoke-test background-bake` after a Debug build. This integration smoke runs real workers for captured red/blue scenes and verifies decoded output colors, dimensions, FPS, frame counts, separate destinations, editor dispatcher activity, queued removal, active cancellation, failure continuation, and scratch cleanup. It also verifies a Pixel Sort simulation group, closes and reopens the queue window during work, and checks graceful app-exit cancellation. The smoke also reproduces the old access-denied status-file failure, keeps both legacy status paths blocked while a real worker completes, tests bounded status delivery with a stalled receiver and a failing writer, and verifies retained diagnostics for an actual output-folder failure. Fixtures use a private temporary directory; failures retain their output for diagnosis.

The `background-bake` smoke also holds real status pipes open after Completed, Cancelled, and Failed messages and requires each result to arrive without EOF. It verifies cancellation of a pending pipe read and that a Rendering update at 100% is not treated as encoder completion. This reproduces the completion-timeout regression without requiring a long video.

## Measure background bake throughput

After a Release build, use PowerShell 7 to run `./tests/Measure-BackgroundBake.ps1 -RequestPath <job-folder>/request.json -ExecutablePath bin/Release/net9.0-windows/lifeviz.exe` to investigate slow fixed-duration exports. Active or retained failed job requests are under `%TEMP%\lifeviz-bakes`. The script reads that snapshot without editing it, redirects output to a fresh `artifacts/bake-profile-*` directory, and runs sequential ten-second probes at BelowNormal and AboveNormal process priority. It leaves reports, logs, and videos for inspection. It does not stop or reprioritize an existing bake, but probes share hardware with running apps and can temporarily slow them down.

Use `-DurationSeconds 20` (allowed range 1–30), `-Priorities BelowNormal,AboveNormal,AboveNormal,BelowNormal` for a repeated comparison, or `-OutputRoot <new-artifact-folder>` to choose the report destination. Existing probe directories are rejected. Each worker has a three-minute timeout. Output includes overall export FPS (including initialization/finalization inside the render operation), settled FPS after two seconds of output frames when available, and the JSON frame-stage profile path. Short-run results include decoder startup and randomized AutoClip selection; compare repeated runs under comparable load rather than promising a fixed multiple of realtime.

Profiling uses optional internal request fields `Profile` and `ProfilePriority`; ordinary queued jobs do not collect timings or accept a priority override. Profile requests are limited to 30 seconds. The shipping worker uses AboveNormal process and render-thread priority; the script changes only process priority for comparison.

The `offline-render` smoke requests cancellation through the progress interface at the first submitted frame and validates exactly one decoded frame. Its cancellation point is independent of dispatcher timing under machine load; the background queue smoke separately checks editor dispatcher activity during rendering.

## Prerequisites

- .NET SDK 9 (for local dev & running)
- Visual Studio Build Tools 2022 or Visual Studio with MSBuild & ClickOnce components (for publishing)
- GitHub CLI (`gh`) authenticated to your repo account (required only for pushing GitHub releases)

- Internet access on the first build to restore the pinned FFmpeg archive (subsequent builds use the verified local cache).

LifeViz includes FFmpeg in builds and installers. Runtime lookup prefers `ffmpeg\ffmpeg.exe` relative to the running application, so guest accounts need no FFmpeg installation, PATH change, or runtime download. The executable beside the app and then `PATH` remain compatibility fallbacks for older/manual layouts; Chocolatey shims are resolved to their real package binary. Explicit executable paths are still honored. Resolution is cached once per process and creates no media cache.

The bundled FFmpeg exposes the `libvpx` VP8 decoder and `libvpx-vp9` decoder for transparent WebM input. LifeViz selects them only when the existing cached input probe reports the matching VP8/VP9 codec plus an alpha tag; ordinary WebM and other inputs keep FFmpeg's default/native decoder path. Alpha-tagged **Fit** output uses transparent-black padding. The metadata extension and decoder choice do not add another probe, a persistent media cache, or ongoing disk writes.

### Bundled FFmpeg

`Prepare-Ffmpeg.ps1` runs automatically before normal builds, including the ClickOnce publish used by `Publish-Installer.ps1`, `install.ps1`, `deploy.ps1`, and `Publish-GitHubRelease.ps1`. Run `./Prepare-Ffmpeg.ps1` directly to prefetch or repair the bundle. It downloads the pinned Gyan FFmpeg 9.0.1 Windows x64 static essentials ZIP from Gyan's permanent GitHub release mirror (`GyanD/codexffmpeg`), falling back to gyan.dev, verifies its SHA-256, and stages only `ffmpeg.exe`, `LICENSE`, and `README.txt` under ignored `artifacts/ffmpeg/runtime/`. The archive stays in `artifacts/ffmpeg/`; a corrupt archive fails the build with a removal/retry instruction. Each build checks staged files against the verified archive and repairs missing/modified files without rewriting unchanged files.

MSBuild includes these three files as content under `ffmpeg/` in build output, ordinary publish output, and the versioned ClickOnce application directory and manifest. `Publish-Installer.ps1` rejects missing or mismatched FFmpeg payloads before either standalone installer is bundled. Installation simply copies this payload, including the upstream GPLv3 license and README with source revision, build configuration, and library versions. FFmpeg runs as a separate process. It is not installed globally or added to PATH. The bundled binary is Windows x64, matching the standalone installer, and includes `libx264`, FFV1, and `libvpx` support.

To update FFmpeg, change the version and independently verified upstream SHA-256 together in `Prepare-Ffmpeg.ps1` (gyan.dev removes superseded builds from its `/packages` path, so the GitHub release mirror is tried first and a 404 from gyan.dev alone does not fail the build), build/publish, and run `dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test ffmpeg-bundle`. This test clears PATH, asserts application-relative resolution, and runs real recording encode/decode round trips plus child-process lifecycle/cleanup checks. Run it against the versioned published application too when changing packaging. Build a transferable installer without installing locally with `./install.ps1 -BundleInstaller -NoRun`; the result is `artifacts/local-install/lifeviz_installer.exe`.

### Repairing old installs through updates

The existing **Update to Latest Release...** action fetches the public GitHub latest release's `lifeviz_installer.exe`; the downloaded bootstrapper carries the new helper and FFmpeg files, so the old account needs no working FFmpeg to update. `Install-ClickOnce.ps1` stages the entire replacement, validates all three FFmpeg files against SHA-256 digests in the incoming application manifest, waits for the outgoing app, promotes the replacement, validates it again before removing the rollback directory, and refreshes shortcuts. It does not validate or reuse the old install's missing files. A same-version reinstall uses this same replacement flow. User settings/scenes are outside this install tree and are preserved. Run the installer manually under the affected Windows account if the old app cannot open its update menu.

`install.ps1` and `Publish-GitHubRelease.ps1` now fail on a bootstrapper publish error and copy only the exact executable from its publish directory, so an intermediate build executable cannot be released accidentally.

After publishing, run `./tests/Test-InstallerTransaction.ps1 -PublishedPayloadPath bin/Release/net9.0-windows/publish -TimeoutSeconds 120`. In addition to existing directory-lock and scoped legacy-process tests, this optional integration path rejects missing/corrupt incoming FFmpeg without changing the old install, upgrades an incomplete old layout with no FFmpeg, deletes FFmpeg and the starter video and repairs the same installed version, checks transaction cleanup, and runs `ffmpeg-bundle` plus `starter-project` from the repaired installation with PATH cleared. It uses disposable directories and a helper copy that suppresses actual Start Menu/Desktop shortcut writes. Omit `-PublishedPayloadPath` for the lightweight transaction tests; use `-KeepArtifacts` to retain fixtures.

## Local Development

### Starter demo generation

`Assets/Starter/lifeviz-loop.mp4` is a checked-in, silent H.264 video: 960x540, 30 fps, 180 frames/six seconds, about 1 MB. It is copied into every build and publish payload, including ClickOnce. `Publish-Installer.ps1` verifies the published video against the checked-in asset before packaging. Normal builds and end-user installs require no Blender or network access for this asset.

Run `./Build-StarterDemo.ps1` to regenerate it using Blender 4.4 and the bundled FFmpeg. Pass `-BlenderPath 'C:\path\to\blender.exe'` to select Blender; `-PreviewOnly` writes five still previews without changing the shipped MP4. The deterministic recipe lives in `tools/render_starter_demo.py`. It uses only Blender geometry, materials, and its built-in font, with no third-party image/font downloads. The editable `lifeviz-starter.blend`, PNG frames, endpoint verification image, and encoded preview stay under ignored `artifacts/starter-demo/`.

All motion is periodic over six seconds. Frame 181 reproduces frame 1; the generator checks pixel equality through FFmpeg PSNR and encodes only frames 1–180, avoiding a duplicate endpoint hold. The MP4 loops through the normal file-source decoder, with no sound or runtime generation. Regenerate and review the video after changing the recipe; update the checked-in MP4 in the same change.

`--smoke-test starter-project` exercises the actual first-run/default scene, New Project in both Live Mode states, repeated reset, recovery checkpoints, preserved recording preferences, portable export/autosave reload, playback through the loop seam, and minimum-size toolbar layout (`smoke-new-project-editor.png` in the build directory). `--smoke-test scene-persistence` verifies that the new control still fits alongside recovery/load/save/apply and that existing persistence protections remain intact.

The starter smoke also writes `smoke-starter-scene.png` for visual review and `starter.lifevizlayers.json` as a loadable copy of the built-in scene in the build directory.

```powershell
dotnet build
dotnet run
```

Rider users can open `lifeviz.sln` and choose the built-in **lifeviz: Run App** configuration.
For ClickOnce publish payloads inside Rider, use the shared **lifeviz: Publish Installer (MSBuild.exe)** run configuration (in `.run/`); it shells out to `Publish-Installer.ps1` so full MSBuild is used. The auto-generated Rider publish config uses `dotnet msbuild` and will trip `MSB4803`.
If you still publish via Rider's generated config, the project automatically disables the ClickOnce bootstrapper under `dotnet msbuild` so the build completes (no `setup.exe`); use the MSBuild.exe-backed script/config when you need the bootstrapper.

## Runtime Smoke Tests

For fixed-duration export changes, run the Release checks (requires Windows Media Foundation and FFmpeg with `libx264` and `ffv1`):

```powershell
dotnet build -c Release
dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test offline-recording
dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test offline-render
```

`offline-recording` verifies exact BGRA scaling against an independent coordinate reference, checks oversized pooled buffers and queue sizing, and reports legacy/new scaler timings. It encodes and decodes 90 changing frames through High, Crisp, and Lossless with live/offline session settings, checking dimensions, count, timestamps, and unique frame hashes. Timings include encoder finalization and are informational; run repeatedly under comparable load for performance comparisons. `offline-render` exercises the actual fixed-duration loop with a synthetic scene, checks 90 frames at 30 FPS, and cancels at the first UI yield to verify a valid one-frame partial video and released state. It holds the editor interaction throttle during export to catch virtual-frame skipping. Both targets use temporary files and remove them afterward; they do not change saved scenes or the recording folder preference.

### Profile nested simulation groups

Run `dotnet build -c Release`, then `dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test profile-inline-groups`. The D3D11 test uses synthetic 720p scenes with pinned frames. One scene nests Edge Detect. A second adds a 4:3 branch, Life, Contour Current, Chromatic Memory and nested media groups. Each scene warms up for 12 frames and reports the median time per frame over five batches of 12. Each batch reads back its final image to wait for GPU completion. The test rejects intermediate group snapshots and reports the final image hash and source pass count.

Compare timings under similar GPU load. This measures the render path, excluding device capture, video decoding, projectM generation and display pacing.

After building the sandbox output, you can validate the GPU sim path and startup path directly:

```powershell
dotnet build /p:UseAppHost=false /p:OutputPath=bin\Debug\net9.0-windows-sbx\
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-benchmark
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-handoff
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-rgb-threshold
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-frequency-hue
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test simulation-reactive-mappings
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test simulation-reactive-persistence
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test simulation-reactive-legacy-migration
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pixel-sort-editor-roundtrip
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-pixel-sort
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test sim-group-pixel-sort-color
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-bitwise
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-injection-mode
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-file-injection-mode C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-sim
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-source
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test chroma-key
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test color-plane
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gif-source-recovery
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test source-reset
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-render
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test gpu-snapshot-order
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-mainloop
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-240
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-480
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-rgb-240
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-rgb-480
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-file-240 C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-file-480 C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-file-rgb-240 C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-file-rgb-480 C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-visible
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-fullscreen
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-bisect
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-720
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-visible-720
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-fullscreen-720
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-presets
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-visible-presets
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-fullscreen-presets
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test profile-current-scene-interaction
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pacing-current-scene-visible-presets
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pacing-current-scene-fullscreen-presets
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pacing-current-scene-interaction
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pacing-current-scene-overlay-fullscreen-144
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test pacing-current-scene-suite
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test frame-pump-thread-safety
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test dimensions
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test shutdown
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test startup
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test ffmpeg-lifecycle
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test live-video-audio C:\path\to\video-with-audio.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test autoclip C:\path\to\video.mp4
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test webm-alpha C:\path\to\transparent.webm
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --smoke-test all
```

- `gpu-benchmark` logs average GPU sim inject/step/fill timings plus GPU source-composite upload/draw/readback timings using synthetic workloads so you can see whether readback is still dominating.
- `gpu-handoff` instantiates `MainWindow` without showing it and verifies that a GPU-built composite can inject directly into the GPU simulation backend with zero CPU composite readback bytes.
- `gpu-rgb-threshold` drives the RGB composite-injection threshold path with a pure-white source and fails if white pixels stop injecting into all three channels.
- `gpu-frequency-hue` verifies that a simulation layer's per-layer frequency-driven hue mapping changes the resolved presentation hue numerically while the underlying RGB simulation buffer remains unchanged in the live GPU path.
- `passthrough-underlay-only` now drives the real frame tick and verifies that with zero active simulation layers, source capture/composite refresh still happens and passthrough still presents the source composite instead of falling to black.
- `simulation-reactive-mappings` validates the modular per-layer simulation mapping system (`Level -> Opacity`, `Level -> Framerate`, `Frequency -> Hue Shift`) against known normalized audio inputs, including each row's input `Min` / `Max` threshold normalization, with the legacy global audio-reactivity master toggle forced off so the new mapping path cannot accidentally depend on it.
- `simulation-reactive-persistence` round-trips those per-layer reactive mappings through both scene-project persistence and app-config normalization so save/load regressions are caught automatically.
- `simulation-reactive-legacy-migration` verifies that old whole-scene `Level -> Framerate` / `Level -> Life Opacity` settings are converted into per-layer mappings and then cleared, so the runtime does not keep both systems active.
- `pixel-sort-editor-roundtrip` adds a `Pixel Sort` child through the Scene Editor, applies live edits, refreshes the editor model, and fails unless the runtime layer type plus `Cell Width`/`Cell Height` survive that whole loop unchanged.
- `pixel-sort-reactive-cell-size` drives a live GPU `Pixel Sort` layer with `Cell Width` / `Cell Height` reactive mappings and fails unless the runtime cell size actually changes while the sorted output still preserves the source histogram.
- `gpu-pixel-sort` verifies the GPU pixel-sort layer backend by injecting a live GPU composite, resolving the sort on-GPU, and failing unless the published output surface actually changes from the input pattern while preserving the original pixel histogram.
- `sim-group-pixel-sort-color` pushes a `Pixel Sort` layer through the real inline `Sim Group` path and fails unless the resolved group output still preserves the source histogram. This is the regression smoke for the old "wrong texture type / underlay added twice" pixel-sort color blowout.
- `gpu-bitwise` verifies the `Bitwise RGB` life mode on the GPU path by injecting a live GPU composite and failing unless the rendered output reconstructs the original RGB bytes from the 24 Conway bit planes.
- `gpu-injection-mode` drives the GPU composite-injection path with a mid-gray source and fails unless `Threshold`, `Random Pulse`, and `Pulse Width Modulation` still produce distinct output densities.
- `gpu-file-injection-mode <video>` runs that same density comparison against a real decoded file frame, which is the right tool when a report reproduces only on actual media.
- `gpu-sim` verifies the D3D11 simulation backend end to end in both `Naive Grayscale` and `RGB Channel Bins`.
- `gpu-source` instantiates `MainWindow` without showing it and verifies that the GPU source compositor actually executes through the normal `BuildCompositeFrame` path.
- `chroma-key` verifies exact green, blue, and red keys through both CPU and GPU compositors, including standard `#RRGGBB` handling over BGRA frame memory, and fails on red/blue channel swaps.
- `color-plane` verifies exact solid-color output, capture-loop survival, grouped and deferred-editor rendering, app/scene-project persistence, invalid-edit preservation, and aspect-neutral behavior for procedural Color Plane layers.
- `gif-source-recovery [path.gif]` verifies nonblocking GIF setup, bounded resident buffers, content-changing streamed playback, active pause/resume, prompt session removal, and terminal error detection/removal for corrupt GIF data. With no path it generates its own animation; pass a reported GIF (or set `LIFEVIZ_SMOKE_GIF`) to exercise the valid-file checks against that exact file. `all` also drives a corrupt GIF through a hidden `MainWindow` and verifies the isolated persisted scene drops the failed path.
- `source-reset` clears the scene source stack, preserves passthrough state, re-adds a synthetic source, and fails unless the source composite becomes visible again.
- `gpu-render` launches a hidden `MainWindow` and verifies that the real GPU composite pipeline initializes through the normal render backend path.
- `sim-group-inline-presentation` now uses the minimal repro stack for the inline flicker bug: rainbow background, inline `Sim Group` with `Pixel Sort`, and a portrait-style static source above it at `240p`. It has a dynamic phase that requires the presented output to keep changing with the evolving scene, a static phase that fails unless the presented frame stays bit-stable for the whole dwell window, and a redraw-pressure phase that hammers the chrome/UI invalidation path while manual redraw requests and frame submits keep running, failing unless the presented frame stays stable with zero inline GPU-present fallbacks.
- `sim-group-inline-presentation` also includes a real file-backed `480p` hover phase plus an exact-repro `480p` phase that uses the copied rainbow JPG and converted Mona Lisa PNG from `Assets/SmokeRepro`. The exact phase keeps the real three-layer stack static and fails unless both the resolved inline composite and the presented frame remain bit-stable through hover pressure. It now also asserts that the inline scene was handed to presentation through the dedicated GPU snapshot ring instead of directly through a live source-compositor shared texture.
- `gpu-snapshot-order` is the deterministic inline-snapshot ordering gate. It encodes increasing frame IDs across every pixel of an opaque top layer above an inline Sim Group, adds redraw pressure, and forcibly exercises both producer- and consumer-query not-ready paths until the consumer ring saturates. Repeated IDs are allowed while the GPU catches up. The run fails on backwards/future IDs, any torn frame whose pixels disagree on the ID, insufficient presentation progress, excessive lag, inadequate producer-handle rotation, missing held snapshots, insufficient lease retirement/consumer occupancy, failure to drain active consumer queries, repeated paced redraw amplification, or shared-resource open counts beyond the per-handle cache allowance.
- `dimensions` changes project FPS through the Scene Editor path and verifies that the automatic live-video decode cap follows the new scene rate, so existing sessions cannot remain stuck at an obsolete cap. It also asserts Auto and explicit-cap resolution plus the exact generated filter order/string: the live unknown-rate-safe `fps` expression precedes scale/crop, while offline scale/crop precedes exact export FPS. These are command/filter-plan assertions, not an end-to-end decode of an unknown-rate media file or a test of actual adaptive decoder dimensions.
- `current-scene-hover-presentation` loads the saved scene, applies hover-style chrome invalidation pressure while the live frame pump is running, and compares presented-frame delta statistics against a baseline window. It is useful when an interaction-only flicker still does not show up in the synthetic sim-group scene.
- `profile-mainloop` runs the real frame loop against a hidden synthetic scene, writes a JSON timing report to `%LOCALAPPDATA%\lifeviz\profiles` in normal app runs, and writes to `bin\Debug\net9.0-windows-sbx\profiles\` in smoke-test mode so local test runs stay self-contained. The exported report also includes frame-gap spike counters (`>25ms`, `>33ms`, `>50ms`) so pacing regressions can be diagnosed separately from average stage cost.
- `profile-mainloop-sim-group` runs that same hidden-scene profiler with an embedded `Sim Group` in the synthetic scene, which is the fastest way to compare inline scene-stack sim cost against the plain source-stack baseline after renderer changes.
- `profile-240` / `profile-480` run the same hidden-scene profiler at fixed grayscale resolutions.
- `profile-rgb-240` / `profile-rgb-480` run the profiler with the reference simulation layer forced to `RGB Channel Bins`, which is the right target when performance work touches RGB injection or Conway stepping.
- `profile-file-240` / `profile-file-480` run that same profiler against a real file source instead of synthetic buffers, and now fail if the file source stops publishing fresh frame tokens during the run.
- `profile-file-rgb-240` / `profile-file-rgb-480` do the same with the reference simulation layer pinned to `RGB Channel Bins`, which is the right target when file-video playback performance only collapses once RGB layers are enabled.
- `profile-current-scene` loads the persisted user config/scene and profiles it headlessly, which is the fastest way to capture real-stage timings from the current setup without manually reading the on-screen overlay.
- `profile-current-scene-visible` does the same in a visible window so display/presentation pacing regressions can be measured against the actual desktop composition path. It now also logs file-video freshness/age metrics (`capture_file_fresh_frame_ratio`, `capture_file_frame_age_ms`) so "smooth life, slideshow underlay" regressions can be diagnosed directly.
- `profile-current-scene-bisect` reruns that real-scene visible profile across fresh startup variants (`baseline`, `no-audio`, `no-video`, `no-sim-groups`, and `first-static-only`) so config-dependent regressions can be narrowed to audio loopback, video decode, sim-group work, or general source complexity.
- Current-scene profile smokes now include an explicit warmup window before profiling begins, then validate the settled run against source freshness thresholds (`capture_*_frame_age_ms`, `capture_*_fresh_frame_ratio`) instead of relying on startup-skewed averages. That makes them much better at catching real slideshow regressions after the scene has fully settled.
- `profile-current-scene-fullscreen` does the same after forcing the main output window into fullscreen, and now also fails if the presented image collapses into the old tiny centered/top-centered rectangle instead of occupying the expected fullscreen display rect.
- `profile-current-scene-<144|240|480|720|1080|1440|2160>`, `profile-current-scene-visible-<...>`, and `profile-current-scene-fullscreen-<...>` force the real saved scene to that exact preset height before profiling, which is the right tool when a regression only appears at a specific output size.
- `profile-current-scene-presets`, `profile-current-scene-visible-presets`, and `profile-current-scene-fullscreen-presets` sweep the full preset ladder (`144/240/480/720/1080/1440/2160`) automatically so resolution cliffs are caught without manually relaunching the app seven times. The preset suite uses a shorter per-preset dwell than the single-target profiles so the full ladder remains practical to run as a routine smoke.
- `profile-current-scene-interaction` performs that same real-scene visible run, opens the Scene Editor, verifies that the main output does not remain interaction-throttled while the editor is open, then cycles the root context menu and fails unless post-interaction frame pacing recovers to the pre-interaction baseline.
- `gpu-passthrough-signed-model` verifies that passthrough uses the signed additive/subtractive composition model whenever a passthrough baseline is present, including the shared-GPU underlay path, so layer-opacity modulation cannot incorrectly fade the underlay.
- Profile and pacing smokes now disable smoke-only CPU fallback color-buffer capture for GPU simulation layers, so their render timings reflect the live shared-texture presentation path instead of the validation path used by correctness smokes.
- `pacing-current-scene-visible-presets` and `pacing-current-scene-fullscreen-presets` are the hard pacing/underrun suites. They take the real saved scene, force a stable `60 fps` target, walk the realtime preset ladder (`144/240/480`), and fail on explicit frame-gap budgets plus underrun ratios (`>25ms`, `>33ms`, `>50ms`) instead of merely exporting a profile.
- `pacing-current-scene-interaction` runs the same hard pacing assertions around the `480p` interaction case with the Scene Editor and root context menu.
- `pacing-current-scene-overlay-fullscreen-144` enables `Show FPS` in fullscreen at `144p` and fails if the diagnostic overlay itself causes pacing regressions.
- `pacing-current-scene-suite` runs the visible preset pacing ladder plus the interaction pacing case as one regression pass.
- `frame-pump-thread-safety` opens the real Scene Editor and then evaluates the frame-pump interaction state from a worker thread, which catches cross-thread WPF access regressions in the timer-driven frame scheduler.
- Pass the file path as the third argument or set `LIFEVIZ_SMOKE_VIDEO` before launching the smoke test.
- `dimensions` applies a live height/depth change through `MainWindow`, forces the reference simulation layer into `RGB Channel Bins`, then drives the real Scene Editor height dropdown in both Live Mode and deferred Apply mode, and verifies that every simulation layer plus the presentation surface resize together.
- `shutdown` opens the real `MainWindow`, opens the Scene Editor, then closes the main window and fails if close-time teardown captures any exception or if the owned editor-close path throws.
- `startup` skips the saved user project/audio devices, then verifies first-run decisions, the bundled video plus one Life Sim, actual video decoding, portable media persistence, and preservation of deliberately empty scenes. `starter-project` additionally exercises live/deferred New Project resets, recovery checkpoints, preference preservation, repeated reset, autosave/export reload, and toolbar layout.
- `ffmpeg-lifecycle` launches a controlled FFmpeg child through an isolated process manager, verifies that the child is tracked and receives the external temporary working directory, closes the manager's Windows Job Object, and fails if the child remains alive. It also exercises direct FFmpeg executable resolution, including Chocolatey shim bypass when applicable.
- `live-video-audio <path>` uses a real video with audio to verify direct-playback clock/audio activation. It pauses and resumes the session, requires the public clock to remain held until a genuinely fresh post-resume frame token is published, then briefly suspends its isolated video decoder and requires the shared output filter plan to catch up without a pacing reset. It also covers 1024-sample/48 kHz normalization and movie-clock PCM scheduling.
- `autoclip <path>` uses one real video to cover deterministic offline clip/delay/audio/fade behavior and the live handoff contract. It verifies the unified live output `realtime` plan with no input `-re`, the stable movie-clock pacing anchor, cached source-FPS parsing, expected realtime/arealtime reset-warning suppression, offline filter selection, a playback clock held before publication and advancing afterward, repeated pause/resume generations that remain held until a fresh token, and an active performance-triggered decoder restart that preserves the same phase. Its zero-delay case forces a tail-adjacent non-loop selection and a `100 ms` promotion delay for three consecutive handoffs, requires the outgoing `FramePublishTimestamp` to keep moving, and fails if publication is stale for more than `300 ms`. It caps owned/tracked sessions and newly observed FFmpeg PIDs at two during each seam, requires one session after promotion, and verifies final session/process cleanup. Delayed/offline plans stay sequential and exact. The target uses the normal in-memory decode path and creates no library-wide prewarm, persistent frame/transcode cache, staged transcode, or disk writes.
- `webm-alpha <path>` expects an alpha-tagged VP8 or VP9 WebM. It exercises the existing cached metadata probe plus a real first-frame BGRA decode and fails if the matching `libvpx` decoder is not selected, the frame contains no non-opaque alpha, or the alpha-aware **Fit** plan stops using transparent padding. This target is intentionally scoped to alpha-tagged VP8/VP9; it does not change or characterize ordinary opaque WebM decoding.
- `all` runs `gpu-sim` plus the combined GPU handoff/passthrough-render/source/render UI smoke suite. That combined UI suite includes `gpu-snapshot-order`, including its forced producer/consumer not-ready and final consumer-query drain checks.
- `all` runs the generated bounded-GIF recovery smoke, the hidden-window corrupt-source persistence check, `gpu-sim`, and the combined GPU handoff/passthrough-render/source/render UI smoke suite.

## Normal-Startup Diagnostics

Use `--diagnostic-test` when smoke mode looks healthy but the normal saved-scene startup path still misbehaves:

```powershell
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --diagnostic-test profile-current-scene-visible-144
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --diagnostic-test profile-current-scene-visible-480
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --diagnostic-test profile-current-scene-visible-720
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --diagnostic-test profile-current-scene-interaction
dotnet bin\Debug\net9.0-windows-sbx\lifeviz.dll --diagnostic-test profile-current-scene-soak-720
```

- Diagnostic tests run the normal persisted scene/config startup path instead of `App.IsSmokeTestMode`.
- Reports are written under the current build output's `profiles\` directory so the artifact and its traces stay together.
- The visible/fullscreen preset targets are for launch-time and desktop-composition divergences; the soak target is for stalls that appear only after the scene has been running for a while.
- Settled validation now checks actual presented cadence too (`presentation_draw_fps`), not just frame-loop gap metrics.
- If the saved-scene diagnostics look clean but the currently loaded live session does not, use **Export Live Profile...** from the root context menu. That writes a six-second profile of the current in-memory session to the normal profiles directory and copies the path to the clipboard.

## Local Smoke Test Install

`install.ps1` publishes a ClickOnce payload and, by default, runs the local `Install-ClickOnce.ps1` flow against that fresh output:

```powershell
.\install.ps1
```

By default, `install.ps1` now publishes and then runs `Install-ClickOnce.ps1` directly against the fresh publish output. The helper stages the payload under `%LOCALAPPDATA%\lifeviz-clickonce`, removes stale `LifeViz` `.appref-ms` ClickOnce shortcuts, and creates normal `LifeViz` Start Menu/Desktop shortcuts that launch the staged `lifeviz.exe` directly. Installer launchers and helpers explicitly work from the artifact/extracted-temp directory rather than inheriting a current directory below the staged install, so the installer cannot hold its own transaction target open. This keeps Start Menu launches on the freshly staged build without showing the ClickOnce update/install UI. If you specifically need the single-file wrapper installer, pass `-BundleInstaller`.

Optional parameters:

```powershell
.\install.ps1 -Configuration Release -NoRun
.\install.ps1 -BundleInstaller
```

Run the Windows-only transaction regression against an isolated temporary install tree:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-InstallerTransaction.ps1
```

`tests/Test-InstallerTransaction.ps1` does not replace the user's installation or rewrite real shortcuts. It verifies that an inherited current directory below the old install blocks its atomic parent rename and that the rename succeeds after the holder exits. Its control case runs an executable copied inside the old tree with an external current directory and confirms that the mapped image alone does not block the rename. The suite also statically checks safe working-directory handoffs in the updater plus release/local bootstrappers, runs a disposable copy of `Install-ClickOnce.ps1` from a deliberately locked old-version directory, proves that the scoped legacy `ffmpeg.exe` holder is retired without stopping an unrelated FFmpeg process, verifies promotion of the validated payload, and fails if transaction debris remains. Use `-KeepArtifacts` to retain the `%TEMP%\lifeviz-installer-regression-*` audit tree or `-TimeoutSeconds <5-120>` to adjust its process timeout.

## Branded Icon

The custom neon "LV" mark lives in `Assets/lifeviz.ico` and is referenced via `<ApplicationIcon>` inside `lifeviz.csproj`, so binaries and installers both pick it up.

## One-Click Installer Payload

1. Open a **Developer PowerShell** or Command Prompt that exposes `MSBuild.exe` from Visual Studio / Build Tools.
2. From the repo root, run the deployment script:

   ```powershell
   .\deploy.ps1
   ```

   Behind the scenes this script:
   - Executes `dotnet build -c Release`.
   - Calls `Publish-Installer.ps1`, which locates `MSBuild.exe` and runs:

     ```
     msbuild lifeviz.csproj /t:Publish /p:PublishProfile=Properties/PublishProfiles/WinClickOnce.pubxml /p:Configuration=Release
     ```

     while stamping a time-based ClickOnce version so updates are always detected.
   - Runs `Install-ClickOnce.ps1` against the newly published output to stage the payload, refresh shortcuts, and launch the staged exe directly.

3. Artifacts land in `bin\Release\net9.0-windows\publish\`:
   - `lifeviz.application` - ClickOnce manifest used as publish metadata.
- `Application Files\lifeviz_<version>\` - versioned payload.
- `setup.exe` - optional bootstrapper for first-time installs.
- `Install-ClickOnce.ps1` - helper script that stages the payload to `%LOCALAPPDATA%\lifeviz-clickonce`, removes stale ClickOnce `.appref-ms` shortcuts, creates direct `LifeViz` Start Menu/Desktop shortcuts to the current staged exe, and launches that exe. Pass `-RegisterClickOnce` only if you explicitly need legacy appref registration.

## Updating Existing Installs

Because `deploy.ps1` embeds a unique version for every publish and restages the payload before refreshing shortcuts, Start Menu launches point at the latest staged build. Use `setup.exe` only when onboarding a clean machine that lacks prerequisites.

For end users, the custom title and a disabled context-menu row show the running release identity. **Update to Latest Release...** downloads the newest GitHub release `lifeviz_installer.exe`, passes the current process identity into the installer, gives the installer a temporary working directory outside `%LOCALAPPDATA%\lifeviz-clickonce`, and closes LifeViz. The self-extracting bootstrapper also releases any inherited staged-install current directory and launches its PowerShell helper from the extracted temp directory. The installer copies and validates the new release in a sibling transaction directory first, retries transient `robocopy` failures, detects legacy staged instances itself, waits for the staged process to exit and inherited current-directory handles inside the old tree to release, and only then swaps the validated payload into place. A mapped executable image alone does not block the atomic parent-directory rename when that process's current directory is outside the tree. The helper narrowly terminates legacy processes named `ffmpeg.exe` only when their current directory is proven to be inside the old install root. Unrelated FFmpeg work is not touched, and non-FFmpeg current-directory holders are reported without being terminated. A pre-swap failure leaves the previous install intact. The bootstrapper waits for completion, writes `%TEMP%\lifeviz-install.log`, and presents failures instead of silently disappearing.

LifeViz's managed FFmpeg launch path follows the same rule: decoders, probes, audio workers, and recorders receive an external temporary working directory when the caller has not supplied one. This prevents a long-running or legacy-orphaned child from blocking an install solely because it inherited LifeViz's versioned application directory as its current directory.

## Publish a Windows Release to GitHub

Use `Publish-GitHubRelease.ps1` to package and upload a ClickOnce build as a GitHub release:

```powershell
gh auth login # one-time
.\Publish-GitHubRelease.ps1 -NotesPath release-notes.md
```

What it does:

- Prompts for the release vibe (tiny tweak / glow-up / new era) and auto-bumps the semantic version/tag based on the existing highest `v*` tag. You can still pass `-Tag` to override if needed.
- Builds in Release with the normalized tag stamped into .NET product/file/informational metadata, then calls `Publish-Installer.ps1` with that `ProductVersion`, a matching ClickOnce `ApplicationVersion`, and the optional `-ApplicationRevision`. `Publish-Installer.ps1` clears its prior publish directory first, so historical `Application Files` payloads are not recompressed, copied, or installed again. The same tag is stamped into the single-file installer bootstrapper. Local builds default to a commit-backed `0.0.0-dev` identity instead of the misleading SDK `1.0.0` default.
- Bundles the publish payload into a single self-extracting `lifeviz_installer.exe` (stored in `artifacts/github-release/`).
- Refuses to release from a dirty/uncommitted worktree, then creates a GitHub release for the supplied tag (draftable via `-Draft`) and uploads only that exe as the release asset. If the tag does not yet exist, the script passes the exact built `HEAD` commit to `gh release create --target`; the resulting GitHub tag therefore identifies the committed source that produced the stamped installer rather than implicitly using whatever commit the default branch currently references.

Downloaders should grab the single `lifeviz_installer.exe` from the release and run it; it self-extracts the payload, changes away from any inherited staged-install working directory, and launches `Install-ClickOnce.ps1` with the extracted temp directory as the helper's working directory. The helper transactionally stages and validates the new payload, waits for any running staged LifeViz instance, narrowly retires only legacy `ffmpeg.exe` processes proven to have a current directory below that install root, swaps the validated directory into place, rewrites the manifest for consistency, removes old `.appref-ms` shortcuts, and creates normal `LifeViz` shortcuts to the staged exe. The bootstrapper removes its extracted temp payload after success and retains an install log/error message on failure.
## Troubleshooting

- `MSB4803` or similar errors usually mean you ran `dotnet publish` instead of full MSBuild; re-run through `Publish-Installer.ps1`/`deploy.ps1` (or the **lifeviz: Publish Installer (MSBuild.exe)** run config in Rider).
- If Rider/VS doesn't see the run configs, ensure the `.run/` folder and `.idea` contents are checked out.
- Window capture requires desktop composition (Aero); minimized or hidden windows cannot be sampled.
- ClickOnce `.appref-ms` entries or "already installed from a different location" errors: rerun `Install-ClickOnce.ps1` without `-RegisterClickOnce`. The default flow stages to `%LOCALAPPDATA%\lifeviz-clickonce`, removes stale appref shortcuts, and replaces them with a direct `LifeViz.lnk`.
- Installer popup or nonzero exit: read `%TEMP%\lifeviz-install.log`, which contains the complete captured helper output even when the popup is closed. Pre-swap failures leave the old install intact. Close LifeViz and retry the downloaded installer; if the log still says `%LOCALAPPDATA%\lifeviz-clickonce` is in use, attach that log to the report. The helper may terminate a legacy process named `ffmpeg.exe` whose current directory is proven to be inside that install root, but it deliberately does not stop unrelated FFmpeg jobs or any non-FFmpeg holder elsewhere on the machine.

## AutoClip takeover regression

Build, create a disposable one-second fixture, then exercise the real AutoClip export scheduler and CPU/GPU compositors:

```powershell
dotnet build
New-Item -ItemType Directory -Force artifacts/takeover | Out-Null
ffmpeg -hide_banner -loglevel error -f lavfi -i "testsrc2=size=32x32:rate=30:duration=1" -an -c:v libx264 -pix_fmt yuv420p -y artifacts/takeover/one-second.mp4
dotnet bin/Debug/net9.0-windows/lifeviz.dll --smoke-test autoclip-takeover artifacts/takeover/one-second.mp4
```

The `autoclip-takeover` fixture must be one second long. The smoke checks repeated whole-file ordered playback, initial gaps, fades, CPU/GPU parity, transparent takeover holes, independent background/logo layers, disabled/failed controllers, sibling isolation, group-driven takeovers from nested AutoClips, application/scene persistence, editor bindings, and playlist reordering. It writes `takeover-editor.png` and `takeover-editor.playback.png` beside the fixture for visual inspection and checks that the settings pane scrolls. Run the existing `autoclip` smoke with a longer video to validate live pause/resume and decoder handoffs as well. Smokes skip the user's saved scene and configuration writes.

## Graphics recovery and playlist validation

`autoclip-takeover` also checks nonadjacent multi-selection, group moves and boundary no-ops, top/bottom ordering, selection retention, bulk removal, remove-all, override identity, and synchronization of persisted playback paths.

The same smoke checks AutoClip edits during preparation, clips and gaps, decoder/clock continuity, appended and reordered playback, removal of the active file, draft-model Apply, sibling order, explicit reset with initial delay, and empty/repopulated playlists. It verifies the reset button is disabled in draft mode and stale scene-tree drag state is cleared. The `autoclip` smoke uses explicit resets when setting up independent startup/handoff scenarios and verifies that edits preserve a live handoff. Pass an absolute video path to `autoclip`, since its direct session setup is also used by child decoder processes.

```powershell
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test render-failure-cleanup
```

`render-failure-cleanup` checks fatal HRESULT classification (including wrapped exceptions) and idempotent cleanup of initialized rendering resources. It does not induce a real driver/standby fault or exercise the native Retry dialog. For a running old version stuck in rendering-error popups, use the latest standalone `lifeviz_installer.exe` from GitHub Releases rather than relying on that process's updater UI. Keep `%APPDATA%\lifeviz\logs\render-failure-last.log` when reporting a repeat after installing the recovery update.

## Validate movie playlists

Subtitle timing checks cover positive/negative SRT and embedded offsets at nonzero seeks, paused still refresh with a held clock, signed per-entry scene/autosave round trips, draft/exact/reset controls, and player nudges targeting the playing entry. The live test checks actual changing caption pixels, uninterrupted audio delivery, an advancing movie clock, and unchanged video/audio process IDs and generations across commands and rapid small nudges. The bundled FFmpeg supports runtime `setpts` expressions; no additional dependency or installation step is required.

Sync checks include subtitles Off, SRT and Embedded with alternating 300-ms video-only and audio-only decoder stalls. Actual movie-frame time is encoded in pixels and PCM time in a lossless stereo amplitude ramp; both must recover to within 250 ms of the movie clock, and PCM must resume promptly. The shared PCM scheduler limits lookahead and discards expired samples. Negative controls using either the old short video reset or independent audio pacing must fail the Off case. `live-video-audio` additionally uses the shared video filter plan and an actual isolated decoder stall to require catch-up without a pacing reset. No runtime dependency or install step is added.

The same suite also generates a longer lossless 23.976-fps fixture with encoded source-frame numbers and PCM audio. A saved +84-second offset is checked against actual movie-frame time through multiple cue boundaries, live nudges, and repeated 300-ms video-only decoder stalls, for both SRT and embedded tracks. Capped/native cadence cases must recover to within 250 ms of the movie/audio clock without replacing decoders. A negative control using the old short pacing-reset threshold must fail this drift check. This guards against video slowly falling behind even when the UI bookmark and audio keep advancing.

The audio-picker regression opens the actual WPF popup and selects its generated items through the accessibility selection provider and mouse-up path, rather than calling the dropdown handlers directly. It checks that the ordinal is stored before close/focus events, that rebinding does not apply a choice, and that the real decoder emits the selected tone both immediately and after restarting the same movie.

The player regression also verifies that leaving/reselecting the playlist layer, moving the playlist or another scene layer, deferred control rebinding, and opening/closing Now playing without a new choice preserve the movie, timestamp, and pause state. Explicit dropdown and keyboard movie choices still navigate, including repeated navigation keys.

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test movie-playlist
```

This isolated smoke creates a four-second movie with an Italian-default 440 Hz audio track, an English 880 Hz track, two embedded text tracks with language/title/default/forced metadata, and an external SRT. It verifies selected-track PCM from the actual live and offline decoders, labelled audio selection, independent saved audio choices, missing-track fallback, and preserved time/pause when changing audio. It also checks ordered looping, duplicate entries, subtitle pixels and seek timing, filenames containing punctuation, resume on/off, pause, editing continuity, project/autosave persistence, missing captions, empty/repopulated playlists, and draft editor controls. Player checks cover scrub preview/seek, paused switching, Previous/Next wrapping, Now playing selection, Play/Pause, and labelled subtitle selection. It prints the temporary artifact directory containing `playlist-editor.png`. The user's saved scene is not loaded or modified. Audio/subtitle playback uses the existing bundled FFmpeg/libass runtime; no new installation step is needed. See [Movie Playlists](Movie-Playlists.md).

## Validate scene persistence

```powershell
dotnet build lifeviz.csproj -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test scene-persistence
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test scene-package
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test webcam-devices
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test config-save-coalescing
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test render-failure-cleanup
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test session-health
```

The persistence smoke also checks **Always on Top** defaults, menu check state, enabling/disabling while fullscreen, and autosave reload with the preference both on and off. It covers missing-input preservation (positions, nesting, neighbour edits, group deletion, mid-session detaches, **Forget Missing Inputs**) and the recovery file written while autosave is paused. `scene-package` exports a scene that uses every kind of media reference, imports it into an isolated folder after deleting the originals, and checks relinking, live-input omission, re-import reuse and path-traversal rejection; see [Sharing Scenes](Sharing-Scenes.md). `webcam-devices` checks that webcam layers survive absent, failing and unplugged cameras and that cameras can be swapped, using a fake camera list (no hardware needed). `webcam-devices-live` additionally requires frames from the first real camera before and after switching it to Any camera; see [Webcam Layers](Webcam-Layers.md). `session-health` covers unexpected-exit reports, session-log rotation and the UI freeze watchdog in an isolated temp folder; see [Logs and Crash Reports](Logs-and-Crash-Reports.md). Smoke and diagnostic runs log to `%APPDATA%\lifeviz\logs\lifeviz-test.log`, not the desktop app's `lifeviz.log`.

The persistence smoke uses a unique temporary directory and leaves failed fixtures for diagnosis. It also writes `smoke-scene-recovery-editor.png` beside the test executable for layout inspection. It verifies real locked-file retry, backups/corruption/conflict behavior, and an in-flight save during shutdown without overwriting the user's scene. See [Scene Saving & Recovery](Scene-Saving-and-Recovery.md). Changes take effect in builds/installers containing this code; existing installed releases retain their previous behavior.

## Validate the stream audio relay

```powershell
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test stream-audio-relay
```

Needs two virtual output devices so nothing is audible: VB-Audio CABLE and/or Voicemeeter inputs. **CABLE Input** and **CABLE In 16ch** are the same cable and count as one. Without them the test prints *SKIPPED* and exits 0. A helper process (`--smoke-test stream-audio-relay-tone`) plays 440 Hz on the analyzed device while the test process plays 660 Hz there. The relay must pick up the helper, deliver its tone to the relay device at full level with no mixer discontinuities, and exclude LifeViz's own 660 Hz tone. The test also checks the Discord process-name exclusions and a clean stop. Before the device test, it checks the **Stream Audio Relay** submenu: the analyzed device is disabled, the chosen device is checked and saved, a missing device fails cleanly, and the relay waits while the Audio Source is not an output device. See [Streaming Audio Relay](Streaming-Audio-Relay.md).

## Validate simulation group blending

```powershell
dotnet build -c Release
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test simulation-blending
dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test group-transparency
```

Run `dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test capture-fit` to check Fit and Fill for a shared window capture and an FFmpeg-backed AutoClip, at the root and inside a group on both compositors.

Run `dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test scene-canvas` to verify that replacing the primary layer preserves a fixed main canvas and that project and autosave persistence retain the lock.

Run `dotnet bin\Release\net9.0-windows\lifeviz.dll --smoke-test group-canvas` to verify automatic, aspect-locked and exact-resolution Layer Groups, including CPU/GPU output, nested simulation dimensions and scene persistence.

The isolated blending smoke exercises both compositors, all 64 simulation/group blend combinations, shared inputs, ordered clipping, stacked groups over successive frames, fresh Life input in a nested group with a different aspect ratio, first-child output sizing, more than eight outputs, empty/disabled groups, editor live/draft controls, and scene roundtrips. It writes `smoke-simulation-blending-editor.png` beside the executable for visual inspection. No saved user scene is loaded or modified. The group-transparency smoke checks the resolved group alpha and its subsequent Normal blend over the input stack separately.


### Movie clock regression

After a Release build, run `dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test movie-clock`. It checks the selected audio track with a 1.1-second delayed start, a 1.25-second packet gap and a seek after that gap. A separate 23.976-fps fixture encodes source time in video pixels and PCM, continuously limits raw-frame throughput to 13.33 fps, and verifies automatic resynchronization at 12 fps, actual frame/sample alignment and pause/play preservation. This accelerated overload regression takes about 45 seconds; it is not a 30-hour soak. The complete `movie-playlist` smoke includes these checks alongside caption, editor and persistence coverage. Both use isolated diagnostic sessions without changing the running feed or saved project.
