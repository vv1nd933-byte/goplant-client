#!/bin/bash
# Builds the app without an Xcode project: build.sh iphoneos|iphonesimulator → build/<sdk>/GoPlant.app, plus GoPlant.ipa for iphoneos.
# The .ipa is not signed for a device: Sideloadly or AltStore signs it with the owner's Apple ID.
set -euo pipefail
cd "$(dirname "$0")/.."
sdk=$1; out=build/$sdk; app=$out/Payload/GoPlant.app
case $sdk in
  iphoneos) target=arm64-apple-ios15.0; platform=iPhoneOS;;
  iphonesimulator) target=$(uname -m)-apple-ios15.0-simulator; platform=iPhoneSimulator;;
  *) echo "unknown sdk $sdk" >&2; exit 1;;
esac
rm -rf "$out"; mkdir -p "$app"
xcrun --sdk "$sdk" swiftc -target "$target" -sdk "$(xcrun --sdk "$sdk" --show-sdk-path)" \
  -swift-version 5 -parse-as-library -O -module-name GoPlant ios/App.swift -o "$app/GoPlant"
cp ios/Info.plist index.html ios/Icon@2x.png ios/Icon@3x.png "$app/"
version=$(xcrun --sdk "$sdk" --show-sdk-version)
plutil -insert CFBundleSupportedPlatforms -json "[\"$platform\"]" "$app/Info.plist"
plutil -insert DTPlatformName -string "$sdk" "$app/Info.plist"
plutil -insert DTPlatformVersion -string "$version" "$app/Info.plist"
plutil -insert DTSDKName -string "$sdk$version" "$app/Info.plist"
plutil -replace CFBundleVersion -string "${GITHUB_RUN_NUMBER:-1}" "$app/Info.plist"
plutil -convert binary1 "$app/Info.plist"
codesign --force --sign - "$app"
if [ "$sdk" = iphoneos ]; then (cd "$out" && zip -qry ../GoPlant.ipa Payload); fi
