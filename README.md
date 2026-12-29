# Wallpaperer

Version 1.2.0. Copyright © 2026 Pross Co.

Wallpaperer shows your monitors, lets you place a picture on each one, and applies them as a single spanned wallpaper on GNOME or Windows.

## Run

```bash
dotnet run --project src/Wallpaperer.csproj
```

## Monitor layout changes

After you apply a wallpaper across two or more monitors, Wallpaperer remembers what each monitor showed and starts a small background watcher (`Wallpaperer --watch`) that also starts at login. When monitors are disconnected or rearranged, the watcher waits three seconds and then shows each remaining monitor its own part of that wallpaper. When the original layout returns, it restores the original image.

The watcher's tray menu can hide the icon until the watcher next starts, open Wallpaperer, or quit until the next login or apply. Saved layouts live in `~/.local/share/wallpaperer/layouts`, `~/snap/wallpaperer/common/layouts` for the snap, and `%AppData%\Wallpaperer\layouts` on Windows. To turn the watcher off for good, quit it and delete `~/.config/autostart/wallpaperer-watcher.desktop` (or disable its startup entry on Windows); applying another multi-monitor wallpaper turns it back on.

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
