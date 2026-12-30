"""Drives the installed APK on an Android emulator through adb, like a finger would. Needs `adb root` and
fake-sensor.js on the host. The sensor's address is redirected to the host, so the APK under test is unchanged."""
import json, re, socket, subprocess, time, urllib.request, xml.etree.ElementTree as ET

import websocket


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


def sensor(word):
    with socket.create_connection(("127.0.0.1", 11051)) as s:
        s.sendall(word.encode())
        s.recv(2)


class Page:
    """uiautomator waits until the screen is still, and here it changes four times a second. So the running page is read
    through the WebView's debugging port, which is open on emulator images only; the taps are still real ones."""

    def __init__(self, button, bounds):
        pid = adb("shell", "pidof", "app.touchtest").decode().split()[0]
        adb("forward", "tcp:9333", "localabstract:webview_devtools_remote_" + pid)
        url = json.load(urllib.request.urlopen("http://127.0.0.1:9333/json"))[0]["webSocketDebuggerUrl"]
        self.ws, self.n = websocket.create_connection(url, suppress_origin=True, timeout=30), 0
        x, y, self.scale = self.place(button)[:3]
        self.dx, self.dy = (bounds[0] + bounds[2]) / 2 - x * self.scale, (bounds[1] + bounds[3]) / 2 - y * self.scale

    def js(self, code):
        self.n += 1
        self.ws.send(json.dumps({"id": self.n, "method": "Runtime.evaluate", "params": {"expression": code, "returnByValue": True}}))
        while True:
            r = json.loads(self.ws.recv())
            if r.get("id") == self.n:
                return r["result"]["result"].get("value")

    def place(self, id):
        return self.js("(e=>{const r=e.getBoundingClientRect();return[r.x+r.width/2,r.y+r.height/2,devicePixelRatio,e.disabled]})(document.getElementById('%s'))" % id)

    def wait(self, id, pattern, seconds=60):
        end = time.time() + seconds
        while time.time() < end:
            text = self.js("document.getElementById('%s').textContent" % id)
            if re.search(pattern, text):
                print(id, text, flush=True)
                return
            time.sleep(.3)
        raise SystemExit(f"{id} is not {pattern} but {text}")

    def tap(self, id):
        self.js("document.getElementById('%s').scrollIntoView({block:'center'})" % id)
        time.sleep(.5)
        x, y, k, off = self.place(id)
        assert not off, id + " is disabled"
        adb("shell", "input", "tap", str(int(x * k + self.dx)), str(int(y * k + self.dy)))
        print("tap", id, flush=True)


try:
    adb("shell", "am", "start", "-W", "-n", "app.touchtest/app.bumptest.MainActivity")
    text, bounds = wait("^Подключить датчик$", seconds=90)
    page = Page("conn", bounds)
    page.tap("conn")
    page.wait("go", "Записать")
    time.sleep(5)
    page.tap("go")
    page.wait("state", "Выше границ ничего нет")
    time.sleep(5)
    page.wait("state", "Выше границ ничего нет", 1)
    shot("1-good")
    sensor("worse")
    page.wait("state", "раза больше, чем «до»", 10)
    time.sleep(3)
    shot("2-grown")
    adb("shell", "input", "swipe", "500", "1900", "500", "500", "600")
    time.sleep(1)
    shot("3-charts")
    page.tap("after")
    page.wait("pairMsg", "«После»: .* мм/с", 5)
    sensor("away")
    page.wait("log", "связь восстановлена")
    time.sleep(3)
    page.wait("info", "24 кГц$", 5)  # without a lag
    page.tap("conn")
    page.wait("state", "Нет датчика", 5)
    page.tap("pair")
    wait(r"(?i)sharing 2 files|do \d.*\.anl", seconds=30)
    time.sleep(2)
    shot("4-pair")
    files = adb("shell", "ls -l /data/data/app.touchtest/cache/share").decode()
    print(files, flush=True)
    assert len(re.findall(r" \d{6,7} .*\.anl", files)) == 2
    adb("shell", "input", "keyevent", "BACK")
    time.sleep(2)
    tap("^Поделиться записью$", scroll=True)
    wait(r"Vibro_.*\.zip", seconds=30)
    time.sleep(2)
    shot("5-share")
    print("PASS")
finally:
    shot("last")
    log = adb("logcat", "-d", check=False)
    open("logcat.txt", "wb").write(log)
    for line in log.decode(errors="replace").split("\n"):
        if re.search(r" W Sensor|FATAL EXCEPTION|chromium.*(Error|error)", line):
            print("log", line[:220])
