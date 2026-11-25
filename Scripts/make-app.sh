#!/bin/zsh
# Builds Window Sill.app from the Swift package and signs it.
#
#   Scripts/make-app.sh             build .build/Window Sill.app (release)
#   Scripts/make-app.sh --debug     debug build
#   Scripts/make-app.sh --install   also copy it to /Applications
#   Scripts/make-app.sh --open      also open it
#
# Signs with the first "Apple Development" identity in your keychain, else ad hoc. An ad-hoc build
# gets a new signature each time, so the login keychain may ask again for the device key.
set -euo pipefail
cd "$(dirname "$0")/.."

config=release
install=0
open_after=0
for arg in "$@"; do
  case "$arg" in
    --debug) config=debug ;;
    --install) install=1 ;;
    --open) open_after=1 ;;
    *) echo "unknown option: $arg" >&2; exit 2 ;;
  esac
done

swift build -c "$config" --product WindowSill
bin="$(swift build -c "$config" --show-bin-path)/WindowSill"

app=".build/Window Sill.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$bin" "$app/Contents/MacOS/WindowSill"

# SwiftPM records the deployment target as the SDK the binary was built with (sdk 14.0), and macOS runs
# an app built "for" an old SDK in compatibility mode: no Liquid Glass, no floating sidebar, the old
# controls. Record the SDK it was really built with; the deployment target stays 14.0.
sdk="$(xcrun --sdk macosx --show-sdk-version)"
vtool -set-build-version macos 14.0 "$sdk" -replace -output "$app/Contents/MacOS/WindowSill" "$app/Contents/MacOS/WindowSill"
cp Packaging/Info.plist "$app/Contents/Info.plist"
if [[ -f Packaging/AppIcon.icns ]]; then
  cp Packaging/AppIcon.icns "$app/Contents/Resources/AppIcon.icns"
else
  echo "No Packaging/AppIcon.icns yet: run Scripts/make-icon.sh for the app's icon"
fi

identity="$(security find-identity -v -p codesigning 2>/dev/null | awk -F'"' '/Apple Development/ {print $2; exit}')"
if [[ -n "$identity" ]]; then
  codesign --force --options runtime --entitlements Packaging/WindowSill.entitlements -s "$identity" "$app"
  echo "Signed with: $identity"
else
  codesign --force --entitlements Packaging/WindowSill.entitlements -s - "$app"
  echo "Signed ad hoc (no Apple Development identity found)"
fi
echo "Built: $app"

if (( install )); then
  rm -rf "/Applications/Window Sill.app"
  cp -R "$app" "/Applications/Window Sill.app"
  app="/Applications/Window Sill.app"
  echo "Installed: $app"
fi
if (( open_after )); then open "$app"; fi
