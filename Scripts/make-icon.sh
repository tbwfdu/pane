#!/bin/zsh
# Draws the app icon (Packaging/Icon/make-icon.swift) and builds Packaging/AppIcon.icns from it, in every
# size macOS asks for. Run after changing the drawing; make-app.sh copies the .icns into the app.
set -euo pipefail
cd "$(dirname "$0")/.."

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
swiftc -parse-as-library Packaging/Icon/make-icon.swift -o "$work/make-icon"
"$work/make-icon" Packaging/Icon/AppIcon-1024.png

set_dir="$work/AppIcon.iconset"
mkdir -p "$set_dir"
for size in 16 32 128 256 512; do
  sips -z $size $size Packaging/Icon/AppIcon-1024.png --out "$set_dir/icon_${size}x${size}.png" >/dev/null
  double=$((size * 2))
  sips -z $double $double Packaging/Icon/AppIcon-1024.png --out "$set_dir/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$set_dir" -o Packaging/AppIcon.icns
echo "Made Packaging/AppIcon.icns"
