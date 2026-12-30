#!/bin/bash
# Installs BumpTest.apk on the running emulator and runs device.py against fake-sensor.js on this machine.
set -euo pipefail
cd "$(dirname "$0")/../.."
node bump-android/test/fake-sensor.js > sensor.txt & sensor=$!
trap 'kill $sensor' EXIT
adb root; sleep 3; adb wait-for-device
# The launcher of a cold emulator may hang and cover the app with its own "not responding" window.
adb shell settings put global hide_error_dialogs 1
adb reverse tcp:11050 tcp:11050
adb shell iptables -t nat -A OUTPUT -p tcp -d 192.168.4.1 --dport 11050 -j DNAT --to-destination 127.0.0.1:11050
# The first boot brings Wi-Fi up late: start only when the sensor answers through it. Mobile data is off meanwhile,
# otherwise the answer could come through the mobile network while Wi-Fi has no address yet.
adb shell svc data disable
hello=
for i in $(seq 60); do
  # Sometimes the emulator's Wi-Fi does not come up at all until it is switched off and on.
  if [ $((i % 15)) = 0 ]; then adb shell svc wifi disable; sleep 2; adb shell svc wifi enable; fi
  if adb shell dumpsys connectivity | grep 'WIFI CONNECTED' > /dev/null; then
    hello=$(adb shell 'sleep 1 | nc -w 3 192.168.4.1 11050 | xxd -p' || true)
    [ "$hello" = 05 ] && break
  fi
  sleep 1
done
echo "sensor greets with: $hello"; [ "$hello" = 05 ]
adb shell svc data enable
adb install bump-android/BumpTest.apk
python3 bump-android/test/device.py
