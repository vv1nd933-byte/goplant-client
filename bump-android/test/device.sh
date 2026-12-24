#!/bin/bash
# Installs BumpTest.apk on the running emulator and runs device.py against fake-sensor.js on this machine.
set -euo pipefail
cd "$(dirname "$0")/../.."
node bump-android/test/fake-sensor.js > sensor.txt & sensor=$!
trap 'kill $sensor' EXIT
adb root; sleep 3; adb wait-for-device
for i in $(seq 40); do adb shell dumpsys connectivity | grep -q "WIFI CONNECTED" && break; sleep 1; done
adb shell dumpsys connectivity | grep -E "WIFI CONNECTED|MOBILE.* CONNECTED" | cut -c1-200 || true
# The launcher of a cold emulator may hang and cover the app with its own "not responding" window.
adb shell settings put global hide_error_dialogs 1
adb reverse tcp:11050 tcp:11050
adb shell iptables -t nat -A OUTPUT -p tcp -d 192.168.4.1 --dport 11050 -j DNAT --to-destination 127.0.0.1:11050
echo "sensor greets with: $(adb shell 'sleep 1 | nc -w 3 192.168.4.1 11050 | xxd -p' || true)"
adb install bump-android/BumpTest.apk
python3 bump-android/test/device.py
