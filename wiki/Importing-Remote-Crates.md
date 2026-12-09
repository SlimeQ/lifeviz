# Importing remote crates
1. In the LifeViz output window menu, choose **Import Crates from URL…**.
2. Paste a page such as `http://media-server:8000/show/`, or paste an individual ZIP link. Click **Find crates**.
3. Choose or create a project folder on your local disk. Select the ZIPs you want and click **Download selected**.
4. When the import finishes, click **Open imported folder**. Add the media to layers or AutoClip as usual, then save your scene in the project folder.

Every successful import creates a dated folder in `<project>/Crates/` and keeps each archive's media and subfolders separate. The media plays from disk with the server offline, as long as the saved scene can still see the same local paths. This does not create or modify scene layers or rewrite media references if you move the project. To move a scene with its media, use **Share…**. Reimporting creates a new copy rather than replacing files a show might already use.

## Hosting
No new server or API is required. Serve ZIPs with ordinary HTML download links from a folder on a static web server. Link to ZIPs at the same origin inside that page’s folder; relative links, query strings and uppercase `.ZIP` work. For external storage, paste the direct ZIP’s final URL. Imports don't follow redirects, execute page scripts, or use sign-in cookies. Use HTTPS where available; only use HTTP on a network and server you trust.

Imports are limited to 32 archives, 2 GiB per ZIP, 8 GiB downloaded and 8 GiB extracted per batch. Allow space for the unpacked files and the largest single ZIP. The importer keeps supported visual/audio files, MilkDrop presets and accompanying text. It doesn't launch imported files. Failed or canceled imports do not publish a new crate folder.

## Check it before a show
Open the importer on Windows, paste the show URL, and compare the list with the page's ZIP choices. Import one small crate into a disposable local folder; repeat while canceling to confirm there are no published partial files. Add a WebM (and a MilkDrop preset, if present) to a disposable scene; disconnect from the server and reopen the scene to confirm both still load. No release or show-scene migration is needed to run this check on a development build.

Service smoke (no WPF or GPU required):
```sh
dotnet run --project tests/RemoteCrateSmoke
```
