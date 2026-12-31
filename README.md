# Wallpaperer

Version 1.2.0. Copyright © 2026 Pross Co.

Wallpaperer shows your monitors, lets you place a picture on each one, and applies them as a single spanned wallpaper on GNOME or Windows.

## Run

```bash
dotnet run --project src/Wallpaperer.csproj
```

## Monitor layout changes

Turn on **Keep per-monitor wallpapers** in the gear menu to start a small background watcher (`Wallpaperer --watch`) that also starts at login. It is off by default, and applying a wallpaper never turns it on. The watcher takes over the Wallpaperer wallpaper already on screen, if it fits the current monitors, and remembers what each monitor shows whenever you apply another. When monitors are disconnected or rearranged, the watcher waits three seconds and then shows each remaining monitor its own part of that wallpaper. When the original layout returns, it restores the original image.

While the watcher is on, **Show tray icon** (Windows) or **Show top bar icon** (Linux) appears in the gear menu and is on by default. Turning it off hides the icon while the watcher keeps running. Only that setting brings the icon back. The icon setting is hidden while the watcher is off.

The watcher's menu can open Wallpaperer or quit until the next login. Quitting leaves the setting on. To stop the watcher and remove it from login, turn **Keep per-monitor wallpapers** off. Saved layouts and the settings live in `~/.local/share/wallpaperer/layouts`, `~/snap/wallpaperer/common/layouts` for the snap, and `%AppData%\Wallpaperer\layouts` on Windows.

## Packages

`packaging/build.sh` publishes self-contained linux-x64 and win-x64 builds, packs them with Velopack, and writes:

- `dist/wallpaperer_amd64.deb`
- `dist/Wallpaperer-x86_64.AppImage`
- `dist/Wallpaperer-win-Setup.exe`
- `dist/releases.linux.json` and `dist/releases.win.json`
- the Velopack `.nupkg` files

Create a [GitHub Release](https://github.com/RossWright/Wallpaperer/releases) and attach those files. The website downloads the stable `.deb`, AppImage, and Windows setup names. An installed copy checks the release for its own operating system and shows **Update available** when a newer Velopack package is attached. The files are not committed.

## Site

`docs/` is the GitHub Pages site. Pages deploys from the `main` branch folder `/docs`. Drop screenshots in `docs/screenshots/` and add them to `docs/index.html`.

## Layout

```
src/                  app
tests/Wallpaperer.Tests/
packaging/            desktop entry, icons, package build
docs/                 website
dodalu.json           board
```
