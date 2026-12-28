#!/bin/bash
# Builds Touch.apk without Gradle; the Java code is shared with bump-android. Ubuntu packages: aapt apksigner zipalign dalvik-exchange libandroid-23-java, plus a JDK.
# Usage: KEYSTORE=/path/bumptest.jks KEYSTORE_PASS=... touch-android/build.sh
# Updates install over the old version only when signed with the same key, so the key is kept outside the repository.
set -euo pipefail
cd "$(dirname "$0")"
sdk=${ANDROID_JAR:-/usr/share/java/com.android.android-23.jar}
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/classes"
javac -nowarn --release 8 -cp "$sdk" -d "$tmp/classes" ../bump-android/src/app/bumptest/*.java
dalvik-exchange --dex --min-sdk-version=26 --output="$tmp/classes.dex" "$tmp/classes"
# Android 11+ requires an uncompressed resources.arsc
aapt package -f -M AndroidManifest.xml -S res -A assets -I "$sdk" -0 arsc -F "$tmp/a.apk"
(cd "$tmp" && zip -q a.apk classes.dex)
zipalign -f 4 "$tmp/a.apk" "$tmp/b.apk"
apksigner sign --ks "$KEYSTORE" --ks-pass env:KEYSTORE_PASS --out Touch.apk "$tmp/b.apk"
rm -f Touch.apk.idsig
apksigner verify --min-sdk-version 26 Touch.apk
