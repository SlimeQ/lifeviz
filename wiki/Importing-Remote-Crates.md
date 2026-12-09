# Syncing remote crates into the media library

1. In the LifeViz output window menu, choose **Sync Crates to Media Library…**.
2. Paste a page such as `http://media-server:8000/show/`, or paste an individual ZIP link. Click **Find crates**.
3. Choose or create one local media library folder. Select the ZIPs you want and click **Pull selected**.
4. Click **Open crate library**. Add clips to layers or AutoClip as usual. Point every scene that should share a clip at the same library file.

## Pull again to update scenes

LifeViz remembers the last library folder and the source address without its query string. On a later pull, a crate at the same host and URL path goes into the same folder under `<library>/Crates/`, even if its query string or its position on the page changes. Matching clip paths are updated, identical files aren't rewritten, and newly added files appear alongside them. Files removed from a published ZIP stay in the library, since other scenes may still use them. Renamed clips do not automatically replace the old name.

The library is local and works offline. A re-pull reloads changed file layers and playing clips in the current scene, including a scene-bank slot. The scene stays loaded and the microphone keeps listening. A changed clip may briefly hold its previous frame or restart while its decoder warms up. Other scenes use the refreshed files the next time you load them.

If a different program keeps a Windows file lock, the old copy stays intact and LifeViz reports the file as skipped. Close the program holding the file and pull again. Scene references continue to use their original paths. Use **Share…** to transport a scene and its media together.

## Hosting and limits

No new server or API is required. Link to ZIPs at the same origin inside the crate page’s folder. Relative links, query strings, and uppercase `.ZIP` work. For external storage, paste the final direct ZIP URL. Imports don't follow redirects, execute page scripts, or use sign-in cookies. Use HTTPS where available; only use HTTP on a network and server you trust.

Each pull allows 32 archives, 2 GiB per ZIP, and 8 GiB each for downloaded and extracted data. Leave space for the unpacked files and the largest ZIP. Only supported visual/audio formats, MilkDrop presets and text notes are unpacked. The importer stages every selected download before replacing files; it doesn't publish broken or canceled downloads. The importer replaces files individually and refreshes the open scene as the pull completes.

## Before releasing

Run `dotnet run --project tests/RemoteCrateSmoke` to check matching paths, unchanged pulls, and Windows lock handling. After building LifeViz, run `dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test file-replacement` to verify updated pixels through active file, sequence, and AutoClip decoders.

Service smoke (no WPF or GPU required):
```sh
dotnet run --project tests/RemoteCrateSmoke
```
