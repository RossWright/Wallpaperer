#!/usr/bin/env bash
# Publish linux-x64 and pack a strict Snap (App Center install).
# Updates for snap installs come from snapd, not Velopack.
# This does not install the snap and it does not start the app.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"

VERSION="${VERSION:-1.2.0}"
CONFIGURATION="${CONFIGURATION:-Release}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --version|-v) VERSION="$2"; shift 2 ;;
    --configuration) CONFIGURATION="$2"; shift 2 ;;
    *)
      if [[ "$1" =~ ^[0-9] ]]; then
        VERSION="$1"
        shift
      else
        echo "Unknown argument: $1" >&2
        echo "Usage: $0 [--version 1.2.0]" >&2
        exit 1
      fi
      ;;
  esac
done

if ! command -v snapcraft >/dev/null 2>&1; then
  echo "snapcraft is required. Install with: sudo snap install snapcraft --classic" >&2
  exit 1
fi

if ! command -v dotnet >/dev/null 2>&1; then
  echo "error: dotnet was not found on PATH. Install the .NET 10 SDK and run this again." >&2
  exit 1
fi

PUBLISH_DIR="$ROOT/artifacts/snap/linux-x64-publish"
OUT_DIR="$ROOT/dist"
SNAPCRAFT_YAML="$ROOT/snap/snapcraft.yaml"
PROJECT="$ROOT/src/Wallpaperer.csproj"

rm -rf "$PUBLISH_DIR"
mkdir -p "$(dirname "$PUBLISH_DIR")"

echo "Restoring the linux-x64 target..."
dotnet restore "$PROJECT" --runtime linux-x64 --nologo

echo "Cleaning the Release linux-x64 output..."
dotnet clean "$PROJECT" \
  --configuration "$CONFIGURATION" \
  --runtime linux-x64 \
  --nologo

echo "Publishing Wallpaperer (linux-x64, self-contained)..."
dotnet publish "$PROJECT" \
  --configuration "$CONFIGURATION" \
  --runtime linux-x64 \
  --self-contained true \
  --nologo \
  -p:PublishTrimmed=false \
  -p:PublishSingleFile=false \
  -p:Version="$VERSION" \
  -o "$PUBLISH_DIR"

if [[ ! -x "$PUBLISH_DIR/Wallpaperer" || ! -f "$PUBLISH_DIR/libcoreclr.so" ]]; then
  echo "error: publish did not produce a self-contained Wallpaperer executable." >&2
  exit 1
fi

# Loaded ahead of the real libICE/libSM because LD_LIBRARY_PATH lists $SNAP/bin first.
# The real libSM aborts when GNOME has no session manager.
echo "Building session-manager stubs..."
as -o "$PUBLISH_DIR/session-stub.o" "$ROOT/packaging/session-stub.s"
ld -shared -soname libICE.so.6 -o "$PUBLISH_DIR/libICE.so.6" "$PUBLISH_DIR/session-stub.o"
ld -shared -soname libSM.so.6 -o "$PUBLISH_DIR/libSM.so.6" "$PUBLISH_DIR/session-stub.o"
rm -f "$PUBLISH_DIR/session-stub.o"
cp -f "$ROOT/packaging/restart-once" "$PUBLISH_DIR/restart-once"
chmod +x "$PUBLISH_DIR/restart-once"

mkdir -p "$ROOT/snap/gui"
cp -f "$ROOT/packaging/icons/hicolor/256x256/apps/wallpaperer.png" "$ROOT/snap/gui/wallpaperer.png"

if grep -qE '^version:' "$SNAPCRAFT_YAML"; then
  sed -i -E "s/^version: .*/version: \"$VERSION\"/" "$SNAPCRAFT_YAML"
fi

# A previous pack can leave desktop files in prime/. Snapcraft keeps those
# files, so an old launcher would be installed beside the current one.
rm -f "$ROOT/prime/meta/gui/"*.desktop

echo "Packing snap (destructive-mode on host)..."
cd "$ROOT"
# Host pack avoids Multipass/LXD for a prebuilt dump payload.
snapcraft pack --destructive-mode --verbosity brief

shopt -s nullglob
SNAPS=( "$ROOT"/wallpaperer_"${VERSION}"_amd64.snap "$ROOT"/wallpaperer_*.snap )
if [[ ${#SNAPS[@]} -eq 0 ]]; then
  echo "snapcraft finished but no .snap was found in $ROOT" >&2
  exit 1
fi

TARGET=""
for s in "${SNAPS[@]}"; do
  if [[ "$(basename "$s")" == "wallpaperer_${VERSION}_amd64.snap" ]]; then
    TARGET="$s"
    break
  fi
done
TARGET="${TARGET:-${SNAPS[0]}}"

mkdir -p "$OUT_DIR"
mv -f "$TARGET" "$OUT_DIR/"
SNAP_PATH="$OUT_DIR/$(basename "$TARGET")"

echo
echo "Snap package: $SNAP_PATH"
ls -lh "$SNAP_PATH"
echo
echo "Install locally (not from the Snap Store yet):"
echo "  sudo snap install --dangerous \"$SNAP_PATH\""
echo
echo "Snap Store (App Center lists the stable channel):"
echo "  snapcraft login"
echo "  snapcraft upload --release=edge \"$SNAP_PATH\""
echo "grade: devel can release to edge and beta only. After a smoke test,"
echo "set grade: stable, repack, and release to stable for App Center search."
echo
echo "Snap updates use snapd (snap refresh). Velopack in-app updates"
echo "apply to the .deb and AppImage builds, not the Snap."
echo
echo "The snap was not installed, and the app was not started."
