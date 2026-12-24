// iPhone shell for the GoPlant client page. The page itself (index.html) is bundled, so it also opens
// when the phone is on the sensor's Wi-Fi without internet. The shell adds what Safari cannot do:
//  - a TCP socket to WiSER 3X: webkit.messageHandlers.wiser → window.wiserTcp
//  - the system share sheet for files: navigator.share / navigator.canShare
import Network
import UIKit
import WebKit

@main
final class AppDelegate: UIResponder, UIApplicationDelegate {
    func application(_ application: UIApplication, configurationForConnecting session: UISceneSession,
                     options: UIScene.ConnectionOptions) -> UISceneConfiguration {
        let config = UISceneConfiguration(name: nil, sessionRole: session.role)
        config.delegateClass = SceneDelegate.self
        return config
    }
}

final class SceneDelegate: UIResponder, UIWindowSceneDelegate {
    var window: UIWindow?

    func scene(_ scene: UIScene, willConnectTo session: UISceneSession, options: UIScene.ConnectionOptions) {
        guard let scene = scene as? UIWindowScene else { return }
        let window = UIWindow(windowScene: scene)
        window.rootViewController = PageController()
        window.makeKeyAndVisible()
        self.window = window
    }
}

/// Serves the bundled page as goplant://app/, which gives it a stable origin and therefore persistent storage.
final class BundleHandler: NSObject, WKURLSchemeHandler {
    func webView(_ webView: WKWebView, start task: WKURLSchemeTask) {
        guard let url = task.request.url, url.path.isEmpty || url.path == "/",
              let file = Bundle.main.url(forResource: "index", withExtension: "html"),
              let data = try? Data(contentsOf: file) else {
            task.didFailWithError(URLError(.fileDoesNotExist))
            return
        }
        task.didReceive(URLResponse(url: url, mimeType: "text/html", expectedContentLength: data.count, textEncodingName: "utf-8"))
        task.didReceive(data)
        task.didFinish()
    }

    func webView(_ webView: WKWebView, stop task: WKURLSchemeTask) {}
}

final class PageController: UIViewController, WKScriptMessageHandler, WKScriptMessageHandlerWithReply, WKUIDelegate, WKNavigationDelegate {
    private var web: WKWebView!
    private var socket: NWConnection?
    private var upload: (url: URL, handle: FileHandle)?

    // Files go to the app in pieces: one message with a 30 MB string would double the memory use.
    private static let shareScript = """
    navigator.canShare = d => !!(d && d.files && d.files.length === 1);
    navigator.share = async d => {
      const f = d.files[0], app = window.webkit.messageHandlers.share, part = 786432;
      await app.postMessage({op: 'begin', name: f.name});
      for (let at = 0; at < f.size; at += part) {
        const u = new Uint8Array(await f.slice(at, at + part).arrayBuffer());
        let s = '';
        for (let i = 0; i < u.length; i += 8192) s += String.fromCharCode.apply(null, u.subarray(i, i + 8192));
        await app.postMessage({op: 'part', data: btoa(s)});
      }
      if (!await app.postMessage({op: 'end'})) throw new DOMException('Share canceled', 'AbortError');
    };
    """

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = UIColor(red: 0x12 / 255, green: 0x40 / 255, blue: 0xe0 / 255, alpha: 1)
        let config = WKWebViewConfiguration()
        config.setURLSchemeHandler(BundleHandler(), forURLScheme: "goplant")
        let content = config.userContentController
        content.add(WeakHandler(self), name: "wiser")
        content.addScriptMessageHandler(WeakReplyHandler(self), contentWorld: .page, name: "share")
        content.addUserScript(WKUserScript(source: Self.shareScript, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        web = WKWebView(frame: view.bounds, configuration: config)
        web.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        web.scrollView.contentInsetAdjustmentBehavior = .never // the page handles safe areas itself
        web.isOpaque = false
        web.backgroundColor = .clear
        web.uiDelegate = self
        web.navigationDelegate = self
        view.addSubview(web)
        web.load(URLRequest(url: URL(string: "goplant://app/")!))
    }

    override var preferredStatusBarStyle: UIStatusBarStyle { .lightContent }

    // MARK: Sensor socket

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any], let op = body["op"] as? String else { return }
        switch op {
        case "open":
            guard let host = body["host"] as? String, let port = body["port"] as? Int else { return }
            open(host: host, port: port)
        case "send":
            guard let text = body["data"] as? String, let data = Data(base64Encoded: text) else { return }
            socket?.send(content: data, completion: .contentProcessed { _ in })
        case "close":
            close()
        default:
            break
        }
    }

    private func open(host: String, port: Int) {
        close()
        var host = host
        #if targetEnvironment(simulator)
        host = ProcessInfo.processInfo.environment["GP_SENSOR_HOST"] ?? host
        #endif
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let params = NWParameters(tls: nil, tcp: tcp)
        #if !targetEnvironment(simulator)
        params.requiredInterfaceType = .wifi // the sensor's network has no internet, iOS would prefer cellular
        #endif
        let conn = NWConnection(host: NWEndpoint.Host(host), port: NWEndpoint.Port(rawValue: UInt16(clamping: port))!, using: params)
        socket = conn
        UIApplication.shared.isIdleTimerDisabled = true
        conn.stateUpdateHandler = { [weak self, weak conn] state in
            guard let self, let conn, self.socket === conn else { return }
            switch state {
            case .ready:
                self.call("open", "")
                self.receive(conn)
            case .failed(let error):
                self.lost(error.localizedDescription)
            default:
                break // .waiting also covers the local network permission prompt; the page has its own timeout
            }
        }
        conn.start(queue: .main)
    }

    private func receive(_ conn: NWConnection) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 65536) { [weak self, weak conn] data, _, done, error in
            guard let self, let conn, self.socket === conn else { return }
            if let data, !data.isEmpty { self.call("data", data.base64EncodedString()) }
            if let error { self.lost(error.localizedDescription) } else if done { self.lost("") } else { self.receive(conn) }
        }
    }

    private func lost(_ reason: String) {
        close()
        call("close", reason)
    }

    private func close() {
        socket?.stateUpdateHandler = nil
        socket?.cancel()
        socket = nil
        UIApplication.shared.isIdleTimerDisabled = false
    }

    private func call(_ function: String, _ argument: String) {
        guard let json = try? JSONSerialization.data(withJSONObject: [argument]), let text = String(data: json, encoding: .utf8) else { return }
        web.evaluateJavaScript("window.wiserTcp&&wiserTcp.\(function)(\(text)[0]);0")
    }

    // MARK: Share sheet

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage,
                               replyHandler: @escaping (Any?, String?) -> Void) {
        guard let body = message.body as? [String: Any], let op = body["op"] as? String else { return replyHandler(nil, "bad message") }
        do {
            switch op {
            case "begin":
                let name = (body["name"] as? String ?? "file").replacingOccurrences(of: "/", with: "_")
                let dir = FileManager.default.temporaryDirectory.appendingPathComponent("share", isDirectory: true)
                try? FileManager.default.removeItem(at: dir)
                try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
                let url = dir.appendingPathComponent(name)
                try Data().write(to: url)
                upload = (url, try FileHandle(forWritingTo: url))
                replyHandler(true, nil)
            case "part":
                guard let text = body["data"] as? String, let data = Data(base64Encoded: text), let upload else { return replyHandler(nil, "bad part") }
                try upload.handle.write(contentsOf: data)
                replyHandler(true, nil)
            case "end":
                guard let upload else { return replyHandler(nil, "no file") }
                self.upload = nil
                try upload.handle.close()
                let sheet = UIActivityViewController(activityItems: [upload.url], applicationActivities: nil)
                sheet.completionWithItemsHandler = { _, completed, _, error in
                    if let error { replyHandler(nil, error.localizedDescription) } else { replyHandler(completed, nil) }
                }
                sheet.popoverPresentationController?.sourceView = view
                sheet.popoverPresentationController?.sourceRect = CGRect(x: view.bounds.midX, y: view.bounds.midY, width: 1, height: 1)
                present(sheet, animated: true)
            default:
                replyHandler(nil, "unknown operation")
            }
        } catch {
            upload = nil
            replyHandler(nil, error.localizedDescription)
        }
    }

    // MARK: Page dialogs and links

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo,
                 completionHandler: @escaping () -> Void) {
        let alert = UIAlertController(title: nil, message: message, preferredStyle: .alert)
        alert.addAction(UIAlertAction(title: "OK", style: .default) { _ in completionHandler() })
        present(alert, animated: true)
    }

    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo,
                 completionHandler: @escaping (Bool) -> Void) {
        let alert = UIAlertController(title: nil, message: message, preferredStyle: .alert)
        alert.addAction(UIAlertAction(title: "Отмена", style: .cancel) { _ in completionHandler(false) })
        alert.addAction(UIAlertAction(title: "OK", style: .default) { _ in completionHandler(true) })
        present(alert, animated: true)
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url, action.targetFrame?.isMainFrame != false, url.scheme == "https" || url.scheme == "http" else {
            return decisionHandler(.allow)
        }
        decisionHandler(.cancel)
        UIApplication.shared.open(url)
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        close()
        webView.reload()
    }

    #if targetEnvironment(simulator)
    // CI only: runs a script in the page and prints what it returns.
    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard let path = ProcessInfo.processInfo.environment["GP_TEST_SCRIPT"], let script = try? String(contentsOfFile: path, encoding: .utf8) else { return }
        webView.callAsyncJavaScript(script, arguments: [:], in: nil, in: .page) { result in
            print("GP_TEST \(result)")
            fflush(stdout)
        }
    }
    #endif
}

/// The content controller keeps its handlers alive; these break the cycle.
final class WeakHandler: NSObject, WKScriptMessageHandler {
    private weak var target: WKScriptMessageHandler?
    init(_ target: WKScriptMessageHandler) { self.target = target }
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        target?.userContentController(controller, didReceive: message)
    }
}

final class WeakReplyHandler: NSObject, WKScriptMessageHandlerWithReply {
    private weak var target: WKScriptMessageHandlerWithReply?
    init(_ target: WKScriptMessageHandlerWithReply) { self.target = target }
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage,
                               replyHandler: @escaping (Any?, String?) -> Void) {
        guard let target else { return replyHandler(nil, "closed") }
        target.userContentController(controller, didReceive: message, replyHandler: replyHandler)
    }
}
