# Syncing remote crates into the media library

1. In the LifeViz output window menu, choose **Crate Library…**.
2. Click **Add Host…** and paste a crate page or direct ZIP address. Give it a name or keep the hostname. The last address saved by earlier versions appears as your first host.
3. Select a host in the sidebar, filter its listing, and check the crates you want. Choose a **Library Folder…** and click **Pull Selected**. All hosts share that local folder. **Downloaded** marks crates with local files.
4. In the Scene Editor, select an AutoClip or MilkDrop layer and click **Choose Synced Crate…**. For other layer types, use **Open Folder** to find the media files.

The library remembers each host’s last listing for offline browsing. Click **Refresh** for the current ZIPs. Removing a host leaves downloaded media on disk. Query strings stay in memory for the open window. Use **Edit…** to re-enter a signed address after reopening.

## Pull again to update scenes

LifeViz remembers the local library folder and each saved address without its query string. On a later pull, a crate at the same host and URL path goes into the same folder under `<library>/Crates/`, even if its query string or its position on the page changes. Matching clip paths are updated, identical files aren't rewritten, and newly added files appear alongside them. Files removed from a published ZIP stay in the library, since other scenes may still use them. Renamed clips do not automatically replace the old name.

The library is local and works offline. A re-pull reloads changed file layers and playing clips in the current scene, including a scene-bank slot. The scene stays loaded and the microphone keeps listening. A changed clip may briefly hold its previous frame or restart while its decoder warms up. Other scenes use the refreshed files the next time you load them.

If a different program keeps a Windows file lock, the old copy stays intact and LifeViz reports the file as skipped. Close the program holding the file and pull again. Scene references continue to use their original paths. Use **Share…** to transport a scene and its media together.

## Play a synced crate in AutoClip

Select an AutoClip layer and choose **AutoClip Settings → Choose Synced Crate…**. Pick a crate from the last media library you pulled to. The layer panel shows the crate videos. Check the ones you want to play. Drag a row or selected rows to the teal insertion line to arrange them. The playlist scrolls near its top and bottom edges, and **Esc** cancels a drag. **Move Up** and **Move Down** are also available. Enable **Play files in list order** to use the displayed order. The scene saves each layer’s choices, and a re-pull adds new eligible videos below the existing list.

**Crate Options…** still manages shared omissions across layers. Those videos are hidden from linked playlists. **Use Manual Files** restores the layer’s previous manually selected files. A video already playing or prepared for the next transition can finish.

## Play a synced crate in MilkDrop

In a MilkDrop layer, click **Choose Synced Crate…** and pick a crate containing `.milk` presets. The layer panel shows the presets and lets you check and reorder them. In **Presets & Playback…**, select **Ordered loop** to play in the displayed order or **Shuffle without repeats** to shuffle the checked presets. Re-pulls refresh the preset list. **Use Manual Presets** restores the previously selected presets.

Crate links use the local folder and work offline. **Share…** packages the checked videos and presets as fixed playlists so the recipient can play them without that library.

## Follow a crate from a manually selected clip

1. Add one video from the crate's local folder to the AutoClip layer you want to follow it.
2. In **Crate Library…**, select its host. Open **AutoClip…** beside the downloaded crate and enable **Also follow this crate in manual AutoClips**.
3. Select any videos you want to omit, then click **Save**. Open the same options and deselect a video to restore it.

Eligible videos already in the local crate folder become available immediately. New videos join the live AutoClip playlist after each re-pull. Any AutoClip with a video listed from that folder can follow it, including in a scene bank. A clip already playing or prepared for the next transition can finish. Uncheck **Also follow this crate in manual AutoClips** to return to the manually authored list.

LifeViz remembers the option and omissions for that local crate on this computer, including between launches and scene switches. Omissions apply wherever AutoClip follows that crate. The Layer Editor continues to show the manually authored clips. Automatically included clips use the layer's settings. To package a clip with a portable scene, add it to the authored list first.

## Hosting and limits

No new server or API is required. Link to ZIPs at the same origin inside the crate page’s folder. Relative links, query strings, and uppercase `.ZIP` work. For external storage, paste the final direct ZIP URL. Imports don't follow redirects, execute page scripts, or use sign-in cookies. Use HTTPS where available; only use HTTP on a network and server you trust.

Each pull allows 32 archives, 2 GiB per ZIP, and 8 GiB each for downloaded and extracted data. Leave space for the unpacked files and the largest ZIP. Only supported visual/audio formats, MilkDrop presets and text notes are unpacked. The importer stages every selected download before replacing files; it doesn't publish broken or canceled downloads. The importer replaces files individually and refreshes the open scene as the pull completes.

## Before releasing

Run `dotnet run --project tests/RemoteCrateSmoke` to check matching paths, unchanged pulls, and Windows lock handling. After building LifeViz, run `dotnet bin/Release/net9.0-windows/lifeviz.dll --smoke-test file-replacement` to verify updated pixels through active file, sequence, and AutoClip decoders and to check direct crate playlists, optional following from manually selected clips, persisted omissions, scene reloads, and Share snapshots.

Service smoke (no WPF or GPU required):
```sh
dotnet run --project tests/RemoteCrateSmoke
```
