#!/bin/bash
# Builds Witnix.app and a .dmg for Macs with Apple silicon, in artifacts/mac. Run on a Mac with
# the .NET SDK of global.json and the Xcode Command Line Tools.
#
# Usage: build/pack-mac.sh [version]
#   WITNIX_SIGN_IDENTITY   "Developer ID Application: ..." to sign for distribution; without it the
#                          app is signed ad hoc: it runs on this Mac, other Macs have to allow it in
#                          System Settings > Privacy & Security, and the permissions are asked again
#                          after every build
#   WITNIX_NOTARY_PROFILE  a notarytool keychain profile: notarizes and staples the .dmg
set -euo pipefail

version="${1:-1.0.0}"
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/artifacts/mac"
app="$out/Witnix.app"
bin="$app/Contents/MacOS"
resources="$app/Contents/Resources"
if pgrep -f "$bin/" > /dev/null; then
  echo "$app is running: quit it first, its files are about to be replaced" >&2
  exit 1
fi
rm -rf "$out"
mkdir -p "$bin" "$resources/pt-BR.lproj"

# the UI goes first: the others' own publish puts back what its copy of them lacks
for project in Witnix.App Witnix.Host Witnix.Worker Witnix.Mcp; do
  dotnet publish "$root/src/$project" -c Release -r osx-arm64 --self-contained -o "$bin" -p:Version="$version" --nologo -v quiet
done
find "$bin" -name '*.pdb' ! -name 'Witnix*' -delete
find "$bin/runtimes" -mindepth 1 -maxdepth 1 ! -name macos-arm64 -exec rm -rf {} + # whisper.cpp for other systems
find "$bin" -name '*.dSYM' -prune -exec rm -rf {} +

sed "s/@VERSION@/${version%%-*}/g" "$root/build/macos/Info.plist" > "$app/Contents/Info.plist"
cp "$root/build/macos/pt-BR.strings" "$resources/pt-BR.lproj/InfoPlist.strings"

# the icon, at every size macOS asks for
icons="$out/Witnix.iconset"
mkdir "$icons"
for size in 16 32 128 256 512; do
  sips -z $size $size "$root/build/macos/icon-1024.png" --out "$icons/icon_${size}x${size}.png" > /dev/null
  sips -z $((size * 2)) $((size * 2)) "$root/build/macos/icon-1024.png" --out "$icons/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$icons" -o "$resources/Witnix.icns"
rm -r "$icons"

identity="${WITNIX_SIGN_IDENTITY:--}"
options=(--force --sign "$identity")
[ "$identity" = "-" ] || options+=(--options runtime --timestamp)
# everything in Contents/MacOS counts as code and is signed on its own, the bundle last
find "$bin" -type f ! -name 'Witnix' ! -name 'Witnix.Host' ! -name 'Witnix.Worker' ! -name 'Witnix.Mcp' -print0 | xargs -0 -n 50 codesign "${options[@]}" 2> /dev/null
for exe in Witnix.Worker Witnix.Mcp Witnix.Host; do
  codesign "${options[@]}" --entitlements "$root/build/macos/entitlements.plist" --identifier "io.github.raphaelm22.witnix.${exe#Witnix.}" "$bin/$exe"
done
codesign "${options[@]}" --entitlements "$root/build/macos/entitlements.plist" "$app"
codesign --verify --strict --deep "$app"

dmg="$out/Witnix-$version-macos-arm64.dmg"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
ditto "$app" "$stage/Witnix.app"
ln -s /Applications "$stage/Applications"
hdiutil create -quiet -volname Witnix -srcfolder "$stage" -format UDZO "$dmg"
if [ "$identity" != "-" ]; then
  codesign --force --sign "$identity" --timestamp "$dmg"
  if [ -n "${WITNIX_NOTARY_PROFILE:-}" ]; then
    xcrun notarytool submit "$dmg" --keychain-profile "$WITNIX_NOTARY_PROFILE" --wait
    xcrun stapler staple "$dmg"
  fi
fi
echo "$dmg"
