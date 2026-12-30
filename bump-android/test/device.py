"""Drives the installed APK on an Android emulator through adb, like a finger would. Needs `adb root` and
fake-sensor.js on the host. The sensor's address is redirected to the host, so the APK under test is unchanged."""
import re, subprocess, sys, time, xml.etree.ElementTree as ET


def adb(*a, check=True):
    return subprocess.run(["adb", *a], check=check, capture_output=True, timeout=60).stdout


def screen():
    adb("shell", "rm", "-f", "/sdcard/ui.xml")  # a failed dump must not leave the previous one
    adb("shell", "uiautomator", "dump", "/sdcard/ui.xml", check=False)
    try:
        nodes = list(ET.fromstring(adb("exec-out", "cat", "/sdcard/ui.xml").decode()).iter("node"))
    except ET.ParseError:
        return []
    return [((n.get("text") or n.get("content-desc") or ""), [int(v) for v in re.findall(r"\d+", n.get("bounds"))], n.get("enabled") == "true") for n in nodes]


def wait(pattern, seconds=90, scroll=False, visible=True, up=False, low=9999):
    end = time.time() + seconds
    texts = []
    while time.time() < end:
        nodes = screen()
        texts = [t for t, _, _ in nodes if t]
        for t, b, on in nodes:
            if re.search(pattern, t) and (not visible or on and b[3] - b[1] > 20 and b[3] < low):
                return t, b
        if up:
            adb("shell", "input", "swipe", "500", "900", "500", "1500", "300")
        if scroll:
            adb("shell", "input", "swipe", "500", "1500", "500", "900", "300")
    raise SystemExit(f"not found: {pattern}\non screen: {texts}")


def tap(pattern, low=2280, **kw):
    t, b = wait(pattern, low=low, **kw)  # not half under the navigation bar
    adb("shell", "input", "tap", str((b[0] + b[2]) // 2), str((b[1] + b[3]) // 2))
    print("tap", t, flush=True)


def shot(name):
    open(name + ".png", "wb").write(adb("exec-out", "screencap", "-p"))


try:
    adb("shell", "am", "start", "-W", "-n", "app.bumptest/.MainActivity")
    tap("^Подключить датчик$", seconds=90)
    wait("123456", visible=False)
    time.sleep(1)
    shot("1-connected")
    wait("запас есть", visible=False)
    wait("^ПРОБИЛ$", visible=False)
    time.sleep(1)
    shot("2-live")
    tap("^Точка 3, записано", up=True)
    time.sleep(1.5)
    tap("^Начать сбор$", scroll=True)
    wait("Точка 3, замер 1 записан: 20 с", visible=False)
    wait("Точка 3, замер 1: 20 с", visible=False)
    time.sleep(1)
    shot("3-recorded")
    # the strikes must survive a restart of the app
    adb("shell", "am", "force-stop", "app.bumptest")
    adb("shell", "am", "start", "-W", "-n", "app.bumptest/.MainActivity")
    wait("^Подключить датчик$")  # the page is back
    tap("^Поделиться архивом$", scroll=True)
    wait(r"BumpTest_.*\.zip", seconds=30)
    time.sleep(2)
    shot("4-share")
    print("shared:", adb("shell", "ls -la /data/data/app.bumptest/cache/share/").decode())
    adb("shell", "input", "keyevent", "BACK")
    tap("^Сохранить в телефон$")
    tap("(?i)^(save|сохранить)$", low=9999)
    wait("Архив сохранён")
    files = adb("shell", "ls -d /sdcard/*/*.zip").decode().split("\n")
    subprocess.run(["adb", "pull", files[0], "saved.zip"], check=True)
    print("PASS")
finally:
    shot("last")
    log = adb("logcat", "-d", check=False)
    open("logcat.txt", "wb").write(log)
    for line in log.decode(errors="replace").split("\n"):
        if re.search(r" W Sensor|NetworkMonitor/|ConnectivityService: .*CONNECTED|wpa_supplicant.*(CTRL-EVENT-(DIS)?CONNECTED)|FATAL EXCEPTION|ActivityTaskManager: (START|Displayed)|ActivityManager: (Killing|Force stopping|Process)", line):
            print("log", line[:220])
