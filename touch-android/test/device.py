"""Drives the installed APK on an Android emulator through adb, like a finger would. Needs `adb root` and
fake-sensor.js on the host. The sensor's address is redirected to the host, so the APK under test is unchanged."""
import re, socket, subprocess, sys, time, xml.etree.ElementTree as ET


def adb(*a, check=True):
    return subprocess.run(["adb", *a], check=check, capture_output=True, timeout=60).stdout


def screen():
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


def sensor(word):
    with socket.create_connection(("127.0.0.1", 11051)) as s:
        s.sendall(word.encode())
        s.recv(2)


def state(pattern, seconds=60):
    wait(pattern, seconds=seconds, visible=False)
    print("state", pattern, flush=True)


try:
    adb("shell", "am", "start", "-W", "-n", "app.touchtest/app.bumptest.MainActivity")
    tap("^Подключить датчик$", seconds=90)
    state("^Готов$")
    tap("^Замерить фон$")
    state("^Крутите вал$")
    sensor("turn")
    tap("^Кручу, запомнить фон$")
    state("^Чисто$")
    shot("1-clean")
    sensor("rub")
    state("^КАСАНИЕ$")
    shot("2-touch")
    sensor("turn")
    tap("^Отвёл колесо, проверить$")
    time.sleep(13)
    tap("^Оборот сделан$")
    state("^ЧИСТО$")
    shot("3-good")
    tap("^Поделиться записью$", scroll=True)
    wait(r"Kasanie_.*\.zip", seconds=30)
    time.sleep(2)
    shot("4-share")
    print("PASS")
finally:
    shot("last")
    log = adb("logcat", "-d", check=False)
    open("logcat.txt", "wb").write(log)
    for line in log.decode(errors="replace").split("\n"):
        if re.search(r" W Sensor|FATAL EXCEPTION|chromium.*(Error|error)", line):
            print("log", line[:220])
