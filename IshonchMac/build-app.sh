#!/bin/bash
# Ishonch.app (macOS) yig'ish: ./build-app.sh [osx-arm64|osx-x64]  →  dist/Ishonch-mac-<arch>.zip
set -euo pipefail
cd "$(dirname "$0")"
RID="${1:-osx-arm64}"
VERSION="${ISHONCH_VERSION:-}"
[ -n "$VERSION" ] || VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' IshonchMac.csproj | head -1)
OUT="bin/publish/$RID"
APP="dist/$RID/Ishonch.app"
rm -rf "$OUT" "$APP"
dotnet publish IshonchMac.csproj -c Release -r "$RID" --self-contained true -p:PublishSingleFile=false -p:DebugType=none -p:Version="$VERSION" -o "$OUT"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT"/. "$APP/Contents/MacOS/"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Ishonch</string>
  <key>CFBundleDisplayName</key><string>Ishonch-Abduxalil</string>
  <key>CFBundleIdentifier</key><string>uz.ishonch.abduxalil</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>Ishonch</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsArbitraryLoads</key><true/></dict>
</dict>
</plist>
PLIST
# Imzosiz ilova: ad-hoc imzo (Apple Silicon da talab qilinadi)
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || true
mkdir -p dist
(cd "dist/$RID" && ditto -c -k --keepParent Ishonch.app "../Ishonch-mac-$RID.zip")
echo "Tayyor: $(pwd)/dist/Ishonch-mac-$RID.zip"
