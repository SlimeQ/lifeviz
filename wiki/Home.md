# LifeViz Wiki

Welcome to the documentation hub for LifeViz, a minimalist Windows 11 WPF experience that renders a depth-aware Game of Life stack on a pristine canvas.

## Pages

- [Beat Clock and Tempo Tracking](Beat-Clock.md)

- [Tempo-Synced Video Loops](Tempo-Synced-Video.md)

- [Simulation Audio Response](Audio-Response.md)

- [Streaming LifeViz with its audio (Stream Audio Relay)](Streaming-Audio-Relay.md)

- [Particle Erosion, Ripple Field, Chromatic Memory, and Contour Current](More-Simulations.md)

- [Feedback Kaleidoscope](Feedback-Kaleidoscope.md)

- [Fluid Ink, Time Displacement, and Reaction–Diffusion](Field-Simulations.md)

- [MilkDrop / projectM Layers](MilkDrop-projectM.md)

- [Android Player Plan (proposed)](Android-Player-Plan.md)
- [Outdoor ARM Player Plan (proposed)](Outdoor-ARM-Player-Plan.md)

- [Audio-reactive Datamosh](Datamosh.md)

- [AutoClip takeovers and playlists](AutoClip-Takeovers.md)

- [Movie Playlists and Subtitles](Movie-Playlists.md)

- [Rendering Pipeline](Rendering-Pipeline.md)
- [Background Baking](Background-Baking.md)
- [Configuration & Controls](Configuration-and-Controls.md)
- [Scene Saving & Recovery](Scene-Saving-and-Recovery.md)
- [Sharing Scenes](Sharing-Scenes.md)
- [Syncing remote crates](Importing-Remote-Crates.md)
- [Webcam Layers](Webcam-Layers.md)
- [Logs and Crash Reports](Logs-and-Crash-Reports.md)
- [Build & Install](Build-and-Install.md)
- [Optimizations](Optimizations.md)

## Quick Facts

- **Bitwise RGB:** `Life Sim` now includes a third life mode that injects the 24 RGB bits of the source image into 24 independent Conway planes and reconstructs visible color from those evolving bit planes.

- **Tech stack:** .NET 9 WPF, WriteableBitmap rendering, dispatcher-driven simulation loop, optional multi-source window injection via GDI capture plus webcam capture via WinRT `MediaCapture`, and audio reactivity via WinRT input capture + WASAPI loopback output capture.
- **Source layers:** scene stacks can combine captured windows, webcams, images/video, generated Color Planes, nested layer groups, and inline simulation groups. Color Planes are capture-free solid RGB sources that default to filling the current canvas without changing its aspect ratio.
- **Visual goals:** borderless feel, aspect-locked canvas, no visible chrome with controls primarily mediated through the right-click context menu plus the dedicated Scene Editor for source stack management.
- **Data model:** 3D Game of Life with configurable columns/depth; historical frames drive per-pixel RGB derived from binning modes (*Fill* default or *Binary*). Multiple window sources inject new frames directly into the stack and can render as an underlay after per-source compositing (Normal/Additive/Multiply/Screen/Overlay/Lighten/Darken/Subtractive, with optional Normal-mode keying). With passthrough enabled, the underlay is normally precomposited into the render buffer before simulation layers blend on top; a GPU blend fallback is used when buffers temporarily disagree (for example during resize). Simulation output is now authored through `Sim Group` items embedded in the main scene tree. Each sim group owns an ordered stack of simulation layers; all children read the same incoming surface and their outputs blend in list order. Separate Sim Groups provide serial processing. Layer types include `Life Sim` (Conway), `Pixel Sort` (GPU per-cell sort), `Datamosh` (audio-reactive block feedback), `Fluid Ink`, `Time Displacement`, `Reaction–Diffusion`, `Feedback Kaleidoscope`, `Particle Erosion`, `Ripple Field`, `Chromatic Memory`, and `Contour Current`, with shared per-layer blend/opacity/reactive controls. Video/YouTube layers can optionally play source audio (default off), with per-layer volume plus a global master toggle/volume in the Scene Editor header, and now support pause/play + scrubbing while always looping (video sequences loop by playlist). Sources without a playable audio stream stay silent and are logged. Framerate is selectable (15/30/60/144 fps), with optional audio-reactive level-to-FPS, level-to-opacity scalar, continuous level seeding, and beat-seeded pattern injection.

## Using this Wiki on GitHub

GitHub wikis are just git repos. To publish these pages:

```bash
git remote add wiki git@github.com:<org>/<repo>.wiki.git  # first time only
rsync -av --delete wiki/ ./tmp-lifeviz-wiki
cd ./tmp-lifeviz-wiki
git add .
git commit -m "Update wiki"
git push wiki main
```

Adjust remotes/branch names to match your setup. You can also copy the markdown files manually through GitHub's UI if preferred.
