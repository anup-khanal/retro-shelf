#!/bin/bash
# Builds RetroShelf.app (self-contained, no .NET install needed) and a DMG for Apple Silicon and Intel Macs.
# Usage: ./build-macos.sh            -> builds arm64 + x64
#        ./build-macos.sh arm64      -> builds only one architecture
set -euo pipefail
cd "$(dirname "$0")"

APP_NAME="RetroShelf"
BUNDLE_ID="io.github.retroshelf"
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' EverLoaderMac.csproj)
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
ARCHS=("${@:-arm64 x64}")
ARCHS=(${ARCHS[@]})
OUT="dist"
mkdir -p "$OUT"

# --- icon ---
ICONSET="$(mktemp -d)/AppIcon.iconset"; mkdir -p "$ICONSET"
for s in 16 32 128 256 512; do
  sips -z $s $s Assets/AppIcon.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  sips -z $((s*2)) $((s*2)) Assets/AppIcon.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$OUT/AppIcon.icns"

for ARCH in "${ARCHS[@]}"; do
  RID="osx-$ARCH"
  echo "==> Publishing $RID"
  PUB="$OUT/publish-$ARCH"
  rm -rf "$PUB"
  "$DOTNET" publish EverLoaderMac.csproj -c Release -r "$RID" --self-contained true \
      -p:PublishSingleFile=false -p:UseAppHost=true -p:DebugType=none -o "$PUB" >/dev/null

  APP="$OUT/$ARCH/$APP_NAME.app"
  rm -rf "$OUT/$ARCH"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
  cp -R "$PUB/." "$APP/Contents/MacOS/"
  cp "$OUT/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"
  cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$APP_NAME</string>
  <key>CFBundleDisplayName</key><string>$APP_NAME</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>$APP_NAME</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.games</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSRemovableVolumesUsageDescription</key><string>RetroShelf copies your games to the EverSD MicroSD card.</string>
</dict>
</plist>
PLIST
  chmod +x "$APP/Contents/MacOS/$APP_NAME"

  # ad-hoc signature (required to run on Apple Silicon). For distribution, sign with a
  # Developer ID instead: codesign --deep --force --options runtime -s "Developer ID Application: ..." "$APP"
  codesign --force --deep --sign - "$APP"

  echo "==> Creating DMG"
  STAGE="$(mktemp -d)"
  cp -R "$APP" "$STAGE/"
  ln -s /Applications "$STAGE/Applications"
  rm -f "$OUT/$APP_NAME-$VERSION-$ARCH.dmg"
  hdiutil create -volname "$APP_NAME" -srcfolder "$STAGE" -ov -format UDZO "$OUT/$APP_NAME-$VERSION-$ARCH.dmg" >/dev/null
  rm -rf "$STAGE" "$PUB"
  echo "    $OUT/$APP_NAME-$VERSION-$ARCH.dmg"
done
