#!/bin/zsh
# Builds Pane.app from the Swift package and signs it.
#
#   Scripts/make-app.sh             build .build/Pane.app (release)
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

swift build -c "$config" --product Pane
bin="$(swift build -c "$config" --show-bin-path)/Pane"

app=".build/Pane.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$bin" "$app/Contents/MacOS/Pane"

# SwiftPM records the deployment target as the SDK the binary was built with (sdk 14.0), and macOS runs
# an app built "for" an old SDK in compatibility mode: no Liquid Glass, no floating sidebar, the old
# controls. Record the SDK it was really built with; the deployment target stays 14.0.
sdk="$(xcrun --sdk macosx --show-sdk-version)"
vtool -set-build-version macos 14.0 "$sdk" -replace -output "$app/Contents/MacOS/Pane" "$app/Contents/MacOS/Pane"
cp Packaging/Info.plist "$app/Contents/Info.plist"
if [[ -f Packaging/AppIcon.icns ]]; then
  cp Packaging/AppIcon.icns "$app/Contents/Resources/AppIcon.icns"
else
  echo "No Packaging/AppIcon.icns yet: run Scripts/make-icon.sh for the app's icon"
fi

# PANE_SIGN_IDENTITY overrides the keychain lookup ("-" signs ad hoc); Scripts/release.sh sets it.
identity="${PANE_SIGN_IDENTITY-$(security find-identity -v -p codesigning 2>/dev/null | awk -F'"' '/Apple Development/ {print $2; exit}')}"
if [[ "$identity" == "-" ]]; then
  codesign --force --entitlements Packaging/Pane.entitlements -s - "$app"
  echo "Signed ad hoc (PANE_SIGN_IDENTITY=-)"
elif [[ -n "$identity" ]]; then
  codesign --force --options runtime --entitlements Packaging/Pane.entitlements -s "$identity" "$app"
  echo "Signed with: $identity"
else
  codesign --force --entitlements Packaging/Pane.entitlements -s - "$app"
  echo "Signed ad hoc (no Apple Development identity found)"
fi
echo "Built: $app"

if (( install )); then
  rm -rf "/Applications/Pane.app"
  cp -R "$app" "/Applications/Pane.app"
  app="/Applications/Pane.app"
  echo "Installed: $app"
fi
if (( open_after )); then open "$app"; fi
