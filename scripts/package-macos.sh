#!/bin/sh
# Packs a published macOS build into ThixCleaner.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag ThixCleaner into "Programme").
#
#   [MAC_SIGN_IDENTITY=<certificate>] scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a Dock icon; with "Anwendung ins Tray minimieren"
# (a setting, not Info.plist) it keeps a menu bar icon and is in the Dock only while its window is open.
# Without an Apple Developer ID the app is signed with a certificate of our own or ad hoc (see the signature below); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). The disk analyzer and the duplicate finder read folders the user chooses,
# also in Documents, Desktop, Downloads, on external and network drives (the usage descriptions say why); Safari's history and the Trash need
# Full Disk Access, which the user grants. The login items of Autostart are Apple events to System Events (osascript): without
# NSAppleEventsUsageDescription macOS refuses them (-1743) without ever asking, so the key must stay. A hardened-runtime signature would also
# need the entitlement com.apple.security.automation.apple-events.
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<ThixCleanerMajor>\(.*\)</ThixCleanerMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<ThixCleanerMinor>\(.*\)</ThixCleanerMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/ThixCleaner.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/ThixCleaner"

# App icon from the rendered branding (tools/render-icons.js): the macOS variant keeps Apple's margin around the tile.
iconset="$work/ThixCleaner.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/thixcleaner-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/thixcleaner-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/ThixCleaner.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.thixcleaner</string>
  <key>CFBundleName</key>
  <string>ThixCleaner</string>
  <key>CFBundleDisplayName</key>
  <string>ThixCleaner</string>
  <key>CFBundleExecutable</key>
  <string>ThixCleaner</string>
  <key>CFBundleIconFile</key>
  <string>ThixCleaner</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>ThixCleaner ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSDocumentsFolderUsageDescription</key>
  <string>ThixCleaner liest die Ordner, die du für die Speicheranalyse, die Duplikatsuche oder ein Reinigungsprofil wählst – auch in „Dokumente“.</string>
  <key>NSDesktopFolderUsageDescription</key>
  <string>ThixCleaner liest die Ordner, die du für die Speicheranalyse, die Duplikatsuche oder ein Reinigungsprofil wählst – auch auf dem Schreibtisch.</string>
  <key>NSDownloadsFolderUsageDescription</key>
  <string>ThixCleaner liest die Ordner, die du für die Speicheranalyse, die Duplikatsuche oder ein Reinigungsprofil wählst – und alte Installationsdateien in „Downloads“.</string>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>ThixCleaner liest die Ordner auf externen Laufwerken, die du für die Speicheranalyse oder die Duplikatsuche wählst.</string>
  <key>NSNetworkVolumesUsageDescription</key>
  <string>ThixCleaner liest die Ordner auf Netzlaufwerken, die du für die Speicheranalyse oder die Duplikatsuche wählst.</string>
  <key>NSAppleEventsUsageDescription</key>
  <string>ThixCleaner liest, deaktiviert und stellt deine Anmeldeobjekte („Bei der Anmeldung öffnen“) über „System Events“ wieder her.</string>
</dict>
</plist>
PLIST

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/ThixCleaner" "info.schmoldt.thixcleaner/$rid"

# The signature (Apple Silicon runs only signed code). macOS keeps every permission (Full Disk Access, Automation, the folders) for the
# "designated requirement" of the app. An ad-hoc signature's requirement is its cdhash, which changes with every build: after each update
# macOS no longer applies the permission although its switch still shows it on. MAC_SIGN_IDENTITY names a code-signing certificate of our
# own (self-signed is enough, CI imports it from a secret – .github/workflows/desktop.yml): the requirement is then "identifier
# info.schmoldt.thixcleaner and certificate …", the same for every build, so the permissions survive updates. Without it (a fork, a build
# by hand) the app is signed ad hoc, and the permissions have to be switched off and on again after an update (README › Hinweise).
# A Developer ID signature + notarization can replace both later (it then needs --options runtime and the entitlement
# com.apple.security.automation.apple-events).
identity="${MAC_SIGN_IDENTITY:-}"
if [ -n "$identity" ]; then
  codesign --force --deep --sign "$identity" --identifier info.schmoldt.thixcleaner "$app"
  requirement=$(codesign -d -r- "$app" 2>&1)
  echo "$requirement"
  case "$requirement" in
    *cdhash*) echo "The designated requirement still names a cdhash: the permissions would not survive an update." >&2; exit 1 ;;
  esac
else
  echo "No MAC_SIGN_IDENTITY: signed ad hoc (the macOS permissions must be granted again after every update)."
  codesign --force --deep --sign - "$app"
fi
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/ThixCleaner-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
hdiutil create -volname "ThixCleaner" -srcfolder "$dmg_root" -ov -format UDZO "$out/ThixCleaner-macOS-${arch}.dmg" >/dev/null

rm -rf "$work"
ls -l "$out"
