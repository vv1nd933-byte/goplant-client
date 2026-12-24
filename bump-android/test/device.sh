#!/bin/bash
# Installs BumpTest.apk on the running emulator and runs device.py against fake-sensor.js on this machine.
set -euo pipefail
cd "$(dirname "$0")/../.."
HOST=0.0.0.0 node bump-android/test/fake-sensor.js > sensor.txt & sensor=$!
trap 'kill $sensor' EXIT
adb root; sleep 3; adb wait-for-device
adb shell iptables -t nat -A OUTPUT -p tcp -d 192.168.4.1 --dport 11050 -j DNAT --to-destination 10.0.2.2:11050
adb install bump-android/BumpTest.apk
python3 bump-android/test/device.py
