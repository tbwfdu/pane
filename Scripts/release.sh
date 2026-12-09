#!/usr/bin/env bash
# Builds Pane.app (release), signs it with Developer ID, optionally notarises and staples it, and zips it.
#
#   SIGN_ID         Developer ID Application identity. Default "-": sign ad hoc, for local testing only
#                   (not notarisable).
#   NOTARY_PROFILE  notarytool keychain profile. Set to notarise and staple (needs a Developer ID SIGN_ID).
#
# Output: .build/Pane.app and .build/Pane-<version>.zip (the zip to publish as a GitHub release).
# Run it in a Terminal on the Mac itself: signing needs the login keychain.
set -euo pipefail
cd "$(dirname "$0")/.."

SIGN_ID="${SIGN_ID:--}"
APP=".build/Pane.app"

echo "==> Building"
PANE_SIGN_IDENTITY="$SIGN_ID" Scripts/make-app.sh
VERSION="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$APP/Contents/Info.plist")"

if [[ "$SIGN_ID" != "-" ]]; then
  echo "==> Signing Pane $VERSION ($SIGN_ID)"
  codesign --force --options runtime --timestamp --entitlements Packaging/Pane.entitlements --sign "$SIGN_ID" "$APP"
else
  echo "==> Ad hoc signature (not for release)"
fi
codesign --verify --strict --verbose=2 "$APP"

if [[ -n "${NOTARY_PROFILE:-}" ]]; then
  if [[ "$SIGN_ID" == "-" ]]; then
    echo "Notarisation needs a Developer ID Application identity in SIGN_ID." >&2
    exit 1
  fi
  echo "==> Notarising"
  ditto -c -k --keepParent "$APP" ".build/Pane-notarise.zip"
  xcrun notarytool submit ".build/Pane-notarise.zip" --keychain-profile "$NOTARY_PROFILE" --wait
  rm -f ".build/Pane-notarise.zip"
  xcrun stapler staple "$APP"
  xcrun stapler validate "$APP"
  spctl --assess --type execute --verbose=2 "$APP"
fi

# Zip last, so a notarised build ships with its ticket stapled.
ZIP=".build/Pane-$VERSION.zip"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"
echo "==> Done: $APP"
echo "    $ZIP"
