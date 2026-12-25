# MilkDrop / projectM layers

LifeViz can render MilkDrop presets as ordinary source layers using projectM.
Choose **MilkDrop** in the Scene Editor's root or group add controls, or
**Add MilkDrop / projectM** in the Sources context menu. New layers start with
three bundled spectrum presets, shuffle playback, a 30-second duration and
3-second transitions.

The layer has the usual enable, opacity, scale, blend, keying and animation
controls. It can sit above or below media and feed a simulation group.
It fills the scene canvas and does not select a new scene aspect ratio.

## MilkDrop 3 Live

For [MilkDrop 3.40](https://github.com/milkdrop2077/MilkDrop3#history) buffer shaders and double presets, use the separate **MilkDrop 3 Live** source.

1. Install the Windows player from [MilkDrop 3](https://milkdrop3.com/). LifeViz ships without the player and its assets. The publisher reserves commercial and professional use for the PRO license.
2. Start **MilkDrop 3.exe** and keep the visualizer window open and unminimized. In LifeViz, choose **MilkDrop 3 Live** under **Add Root** or **Add Child**, or **Sources → Add MilkDrop 3 Live**. Apply a draft before using the live controls.
3. Select the layer to check connection status. **Open MilkDrop 3...** brings the player forward or prompts for the installed **MilkDrop 3.exe**. The download named **MilkDrop3.exe** is the installer.
4. **Load Preset...** sends one local `.milk`, `.milk2` or `.milk3` file to the running player. Keep the preset's textures and other dependencies available to MilkDrop. Use the player's own controls for audio input, webcam, shader settings, timing and playlists. Check MilkDrop for shader errors.

All live layers follow the same player. Preset changes affect every view, while each layer keeps its own LifeViz transforms, opacity and blend. Closing or minimizing the player clears the feed. The layer reconnects when its renderer returns. Saving a scene preserves the layer and its compositing settings. Opening a scene never launches an executable or changes the player's preset. LifeViz leaves MilkDrop running when you remove a layer or exit.

Live recording captures the composited video. Configure recording audio in LifeViz separately. The feed uses standard 8-bit window capture, so HDR is not preserved. Disable the live layer or its parent group for offline bakes. For independent per-layer playlists, built-in previews, LifeViz audio analysis and offline rendering, use the bundled **MilkDrop** (projectM) source.

## Preset library and playlists

Select the layer and open **Presets & Playback...**. The library includes the
9,795 Cream of the Crop presets from projectM's Windows 2.0.0-pre1 distributable,
plus its associated texture collection. Search matches category folders,
author names and preset names; multiple search words must all match.
Ctrl/Shift selects multiple entries. **Add Selected** adds them to this layer's
playlist; **Remove**, **Move Up** and **Move Down** edit that list. These controls
do not delete files. **Import .milk Files...** references additional local files;
keep their textures beside them or in a sibling `textures` directory.

The picker starts paused so browsing does not launch an extra renderer. Uncheck
**Pause preview** to see the animated **Preset preview** for your selection. With a
multi-selection, the most recently selected entry is auditioned. The preview
works in live and draft editing and has its own renderer; browsing never changes
the playing layer, adds a preset, or saves settings. **Use demo audio** supplies
a silent synthetic beat by default, so audio-reactive presets can be auditioned
without music playing. Uncheck it to use LifeViz's current Audio Source (silence
when no input is available). **Pause preview** freezes it; **Restart preview**
reloads the selected preset and can retry a failure. Missing or unsupported
presets show an inline error and clear the previous image. Closing the picker
releases its preview renderer.

**Save Playlist Settings** applies the dialog's edits. Cancel discards them.
In Scene Editor Live Mode this updates playback immediately; in draft mode it
updates the draft, which takes effect when the scene is applied. Live transport
buttons operate the existing playing playlist even while a settings dialog is
open; they are unavailable for drafts.

Each layer owns an independent playlist:

| Control | Behavior |
| --- | --- |
| Ordered loop | Follow list order and wrap to the beginning. |
| Shuffle without repeats | Shuffle a complete cycle, exhaust it, then reshuffle; avoid an immediate repeat at the cycle boundary. |
| After duration | Change when the elapsed preset duration is reached. |
| After duration, on next beat | Wait for the duration and minimum time, then change on the next newly detected beat. Silence holds the preset. |
| Every N detected beats | Count new detected beats since the last change, subject to the minimum time. These are detected audio beats, not inferred musical bars. |
| Hold / manual only | Keep the current preset until Previous or Next is used. |
| Duration | 0.1–86,400 seconds. |
| Transition | 0–30 seconds; zero is an immediate cut, otherwise projectM blends presets. Automatic changes wait for a transition to finish. |
| Beats per preset | 1–4,096 detected beats. |
| Minimum seconds | 0–86,400 seconds; protects beat-driven changes against rapid switching. |

**Previous** follows recent playback history, including shuffle history.
**Next** moves forward through that history before selecting a new entry.
**Retry / Restart** starts a fresh renderer and playlist sequence and retries
presets that failed earlier. Playback-option and playlist edits preserve the
current preset when it remains in the list. An empty playlist produces no layer
image. Missing or invalid presets are logged and skipped with bounded retries;
the settings window displays current playback or the failure reason.

## Audio and baking

The current preset continuously receives PCM samples from LifeViz's selected
**Audio Source**, with LifeViz's input gain applied. This includes microphone,
system output and **Video Stack (Silent)**. projectM does its own waveform and
spectrum analysis for rendering. Preset-change events use LifeViz's existing
beat counter, so changing audio inputs does not count a counter reset as a beat.
If a live audio endpoint stops delivering samples, the visualizer receives
silence after a short grace period instead of repeatedly reacting to stale data.

Background bakes use the worker's fixed frame clock and decoded video-stack
audio. They start a fresh projectM timeline and playlist; changing the editor
after queuing does not change the captured playlist. Baked output retains
LifeViz's existing silent-video behavior. A bake with a nonempty playlist and
no playable presets, or a failed native renderer, fails visibly rather than
silently exporting a missing layer. The saved shuffle seed reproduces selection
order, but projectM's preset randomness and GPU differences do not promise
bit-identical pixels across runs.

Disabled layers and layers inside disabled groups do not render. Enabled layers
hidden by opacity or a visibility-group takeover continue their timeline.

## Engine, assets and distribution

`Native/projectm` is a Git submodule pinned to
`1e7ef7803b69024d1e0656705670adda2ffac817`, with its own pinned projectm-eval
submodule. This development revision identifies as 4.2.0. The older engine in
the upstream Windows distributable lacks the frame-time API needed by bakes,
so LifeViz builds its own unmodified engine DLL while using that distributable's
preset and texture content.

`Prepare-ProjectM.ps1` verifies the pinned upstream archive, builds the engine
with Visual Studio C++/CMake, and assembles `artifacts/projectm/bundle`.
The installed `projectm` directory contains the DLL, `assets.zip`, complete
corresponding engine source in `projectM-source.zip`, license texts and notices.
The engine DLL can be replaced with an API-compatible build. No runtime integrity
check prevents replacement. See [Build & Install](Build-and-Install.md).

On first use the preset assets are extracted offline to
`%LOCALAPPDATA%/lifeviz/projectm/sdl-2.0.0-pre1-7129cae0-v1/`.
Live extraction runs in the background, with a preparing status. A bake waits
for extraction before producing its first frame. The versioned cache is shared
by the editor and bake workers, with a mutex and completion marker protecting
concurrent first use and interrupted extraction. Bundled playlist entries use
paths relative to the preset collection so moving or upgrading the installation
does not break the scene. Imported entries reference absolute file paths.

The source engine permits LGPL 2.1 or later. This bundle selects LGPL 3.0 to
accommodate its Apache-2.0 glad portions, and includes the required license and
source material. The preset collection has separate, less explicit permissions:
upstream assumes public-domain status for most presets based on their history
of free distribution, rather than collecting individual license grants. LifeViz
follows upstream packaging practice and preserves author names; it does not
claim to relicense these assets. See [full notices](../ProjectM-NOTICES.md).

## Rendering limits and verification

Each active layer owns a private OpenGL 3.3 context on its own render thread and
renders to an offscreen framebuffer at the scene's working resolution. BGRA pixels
are read back, flipped vertically, made opaque, and handed to LifeViz's existing
source compositor. Normal opacity, blending and keying then control transparency.
This implementation does not share OpenGL textures directly with Direct3D.

Live playback never blocks the UI thread on projectM. Preset loads (shader
compilation typically takes 0.5–2 s), renderer start-up and each frame's GPU
wait and readback all happen on the layer's render thread; the frame loop posts
the newest time/size/audio and shows the newest finished frame, one frame behind.

Preset changes are seamless. Each layer keeps a pair of renderers, each on its
own thread with its own OpenGL context. The next preset loads into the idle one
while the current preset keeps animating, plays off screen for 0.75 s (fed with
the live audio, so it is already in motion and warps the image that renderer
last showed, much like MilkDrop's own morph), then the two outputs crossfade over
the playlist's **Transition** time; the old renderer becomes the idle one for the
next change. Loading into the displayed renderer instead froze the layer's image
for 0.2–0.9 s on every change (longer for heavy presets). The pair is created
once, while the first preset loads, and the idle renderer renders once whenever
the scene size changes, because creating an OpenGL context or allocating a
renderer's scene-sized targets mid-switch also stalls the playing renderer.
Only one change runs at a time. With **Transition** at 0 the switch is a cut
after the pre-roll.

About one preset in ten only warps the image it is given and draws nothing
itself. If such a preset is still black after the pre-roll, LifeViz loads it
into the playing renderer with projectM's own soft transition instead (which
hands it the current image), accepting that renderer's brief load pause for just
that switch. Very heavy presets can still render slowly on their own; each
renderer logs any frame slower than 200 ms or preset load slower than 1 s
(at most one line per 10 s).

Because of the renderer pair, expect roughly twice projectM's memory per layer
(each instance holds several scene-sized float render targets; about 300 MB at
1080p). Before this, a
1080p layer used roughly two thirds of the UI thread (about 16 ms per frame) and
each preset change froze the window for up to two seconds, which with busy scenes
or the preset preview open left too little time for input and Windows reported
LifeViz as not responding. The preset preview in **Presets & Playback** uses its
own render thread, but it still shares GPU time with
the live output. Leave it paused while performing. Offline bakes still wait for each preset load and frame, so
exported frames stay tied to the fixed frame clock.

Windows x64 and an OpenGL 3.3 graphics driver are required. Profiling runs
(`--smoke-test profile-current-scene` and friends) now report
`capture_projectm_fresh_frame_ratio`, the share of frames in which a MilkDrop
layer delivered a new image.

Preset loads are logged (`projectM loading preset '...'`) so a freeze or crash
report can name the preset that was loading; see [Logs and Crash Reports](Logs-and-Crash-Reports.md).

After a Release build, run `dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test projectm`
for playlist, persistence, native rendering, audio, transition, resize, group
compositing and failure/recovery checks. It also runs live playback through a
renderer start and a preset switch and fails if any frame-loop tick blocks for
250 ms or more (measured worst tick is about 2–7 ms), and switches presets at a
real 30 fps: presets that draw on their own must crossfade from the standby
renderer without the layer's image pausing for 250 ms or more (measured 36 ms,
one frame), and a warp-only preset must not leave the layer black. PNG inspection artifacts are written
under `bin/Release/net9.0-windows/projectm-smoke/`.
Run `./tests/Test-ProjectM.ps1` to create a short audio fixture, launch a real
background bake worker and verify all 60 exported frames decode and animate.
It leaves the output and diagnostics in a unique `artifacts/projectm-bake-*` folder.
