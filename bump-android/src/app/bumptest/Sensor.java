package app.bumptest;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PatternMatcher;
import android.util.Log;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * TCP connection to WiSER 3X. The sensor's Wi-Fi has no internet, so Android would send the traffic through
 * the mobile network: the socket is therefore opened on the Wi-Fi network explicitly.
 * If the phone is not on the sensor's Wi-Fi yet, Android 10+ is asked to join it (the system shows its own dialog).
 * All callbacks come on the main thread.
 */
final class Sensor {
    interface Listener {
        void status(String text);
        void open();
        void closed();
        void failed(String text);
    }

    private static final String HOST = "192.168.4.1", SSID_PREFIX = "EIWISER", PASSWORD = "88888888";
    private static final int PORT = 11050, JOIN_TIMEOUT_MS = 90000, MAX_WAITING = 16 << 20;

    private final ConnectivityManager networks;
    private final WifiManager wifi;
    private final WifiManager.WifiLock fast, awake;
    private final ByteArrayOutputStream received = new ByteArrayOutputStream(); // guarded by itself; emptied by the page
    private final Listener listener;
    private final Handler main = new Handler(Looper.getMainLooper());

    private volatile int session; // changed on the main thread; grows on every open and close, late callbacks of old sessions are dropped
    private Socket socket;
    private Network current; // where the socket is
    private ExecutorService writer;
    private ConnectivityManager.NetworkCallback joined;

    Sensor(Context context, Listener listener) {
        networks = (ConnectivityManager) context.getSystemService(Context.CONNECTIVITY_SERVICE);
        wifi = (WifiManager) context.getApplicationContext().getSystemService(Context.WIFI_SERVICE);
        this.listener = listener;
        // Without the lock the phone's Wi-Fi dozes between packets and the signal comes in late bursts.
        // Phones without the low latency mode ignore the first lock; there the second one keeps power saving off.
        fast = lock(4 /* WIFI_MODE_FULL_LOW_LATENCY, API 29 */);
        awake = lock(WifiManager.WIFI_MODE_FULL_HIGH_PERF);
    }

    private WifiManager.WifiLock lock(int mode) {
        if (mode == 4 && Build.VERSION.SDK_INT < 29) mode = WifiManager.WIFI_MODE_FULL_HIGH_PERF;
        WifiManager.WifiLock lock = wifi.createWifiLock(mode, "bumptest");
        lock.setReferenceCounted(false);
        return lock;
    }

    /** Everything received since the last call. Called by the page on its own thread. */
    byte[] take() {
        synchronized (received) {
            byte[] bytes = received.toByteArray();
            received.reset();
            return bytes;
        }
    }

    void open() {
        close();
        final int id = session;
        if (!wifi.isWifiEnabled()) {
            fail(id, "На телефоне выключен Wi-Fi. Включите его и подключитесь ещё раз.");
            return;
        }
        new Thread("sensor-search") {
            @Override public void run() {
                for (Network network : networks.getAllNetworks()) {
                    NetworkCapabilities caps = networks.getNetworkCapabilities(network);
                    if (caps == null || !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) continue;
                    Socket found = connect(network, 2);
                    if (found != null) {
                        opened(id, network, found);
                        return;
                    }
                }
                main.post(new Runnable() {
                    @Override public void run() {
                        if (id == session) joinWifi(id);
                    }
                });
            }
        }.start();
    }

    void send(final byte[] bytes) {
        final Socket s = socket;
        if (s == null) return;
        writer.execute(new Runnable() {
            @Override public void run() {
                try {
                    s.getOutputStream().write(bytes);
                } catch (IOException e) {
                    shut(s); // the reading thread reports the loss
                }
            }
        });
    }

    /** Closes the socket but stays on the sensor's Wi-Fi, so that the page can still reopen(). */
    private void drop() {
        final ConnectivityManager.NetworkCallback keep = joined;
        joined = null; // close() must not leave the sensor's network
        close();
        joined = keep;
    }

    /** Connects again on the same Wi-Fi, which drops everything the sensor has queued. */
    void reopen() {
        final Network network = current;
        drop();
        final int id = session;
        new Thread("sensor-reconnect") {
            @Override public void run() {
                Socket s = network == null ? null : connect(network, 4);
                if (s != null) opened(id, network, s);
                else main.post(new Runnable() {
                    @Override public void run() {
                        if (id != session) return;
                        drop(); // the page decides whether to try again or to close()
                        listener.failed("Датчик не отвечает. Подключитесь ещё раз.");
                    }
                });
            }
        }.start();
    }

    void close() {
        session++;
        if (writer != null) {
            // The last command is "stop recording", so it is written before the socket is closed.
            final Socket s = socket;
            writer.execute(new Runnable() {
                @Override public void run() {
                    shut(s);
                }
            });
            writer.shutdown();
        }
        socket = null;
        writer = null;
        fast.release();
        awake.release();
        if (joined != null) networks.unregisterNetworkCallback(joined);
        joined = null;
    }

    private void joinWifi(final int id) {
        if (Build.VERSION.SDK_INT < 29) {
            fail(id, "Датчик не найден. Подключите телефон к Wi-Fi EIWISER (пароль " + PASSWORD + ") в настройках и повторите.");
            return;
        }
        NetworkRequest.Builder request = new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET);
        try {
            setSensorNetwork(request);
        } catch (ReflectiveOperationException e) {
            fail(id, "Подключите телефон к Wi-Fi EIWISER (пароль " + PASSWORD + ") в настройках и повторите.");
            return;
        }
        listener.status("Выберите сеть EIWISER в окне телефона.");
        joined = new ConnectivityManager.NetworkCallback() {
            private boolean used;

            @Override public void onAvailable(final Network network) {
                if (used) {
                    if (joined == this) current = network; // the phone came back to the sensor's Wi-Fi, reopen() will use it
                    return;
                }
                used = true;
                new Thread("sensor-connect") {
                    @Override public void run() {
                        Socket s = connect(network, 4);
                        if (s != null) opened(id, network, s);
                        else fail(id, "Телефон подключился к сети датчика, но датчик не отвечает. Повторите подключение.");
                    }
                }.start();
            }

            @Override public void onLost(Network network) {
                if (joined == this && network.equals(current)) current = null; // nothing to reopen() until it is back
            }

            // Android 8+: the network was not found or the user closed the dialog.
            public void onUnavailable() {
                fail(id, "Сеть EIWISER не выбрана. Проверьте, что датчик включён и рядом, и повторите.");
            }
        };
        networks.requestNetwork(request.build(), joined);
        final ConnectivityManager.NetworkCallback mine = joined;
        main.postDelayed(new Runnable() {
            @Override public void run() {
                if (joined == mine && socket == null) fail(id, "Сеть EIWISER не найдена. Проверьте, что датчик включён и рядом.");
            }
        }, JOIN_TIMEOUT_MS);
    }

    /** WifiNetworkSpecifier appeared in API 29; the app is compiled against API 23, hence the reflection. */
    private static void setSensorNetwork(NetworkRequest.Builder request) throws ReflectiveOperationException {
        Class<?> type = Class.forName("android.net.wifi.WifiNetworkSpecifier$Builder");
        Object builder = type.getConstructor().newInstance();
        type.getMethod("setSsidPattern", PatternMatcher.class).invoke(builder, new PatternMatcher(SSID_PREFIX, PatternMatcher.PATTERN_PREFIX));
        type.getMethod("setWpa2Passphrase", String.class).invoke(builder, PASSWORD);
        Object specifier = type.getMethod("build").invoke(builder);
        NetworkRequest.Builder.class.getMethod("setNetworkSpecifier", Class.forName("android.net.NetworkSpecifier")).invoke(request, specifier);
    }

    private static Socket connect(Network network, int attempts) {
        for (int i = 0; i < attempts; i++) {
            Socket s = null;
            try {
                s = network.getSocketFactory().createSocket();
                s.setTcpNoDelay(true);
                s.connect(new InetSocketAddress(HOST, PORT), 2500);
                return s;
            } catch (IOException e) {
                Log.w("Sensor", "network " + network + ": " + e);
                shut(s);
                if (i + 1 < attempts) android.os.SystemClock.sleep(500);
            }
        }
        return null;
    }

    private void opened(final int id, final Network network, final Socket s) {
        main.post(new Runnable() {
            @Override public void run() {
                if (id != session) {
                    shut(s);
                    return;
                }
                socket = s;
                current = network;
                take(); // leftovers of the previous connection
                fast.acquire();
                awake.acquire();
                writer = Executors.newSingleThreadExecutor();
                listener.open();
                read(id, s);
            }
        });
    }

    private void read(final int id, final Socket s) {
        new Thread("sensor-read") {
            @Override public void run() {
                byte[] buffer = new byte[65536];
                try {
                    InputStream in = s.getInputStream();
                    for (int n = in.read(buffer); n >= 0; n = in.read(buffer)) {
                        synchronized (received) {
                            if (id != session) return;
                            received.write(buffer, 0, n);
                            if (received.size() > MAX_WAITING) throw new IOException("the page does not take the data");
                        }
                    }
                } catch (IOException e) {
                    // reported below together with a normal end of the stream
                }
                main.post(new Runnable() {
                    @Override public void run() {
                        if (id != session) return;
                        drop();
                        listener.closed();
                    }
                });
            }
        }.start();
    }

    private void fail(final int id, final String text) {
        main.post(new Runnable() {
            @Override public void run() {
                if (id != session) return;
                close();
                listener.failed(text);
            }
        });
    }

    private static void shut(Socket s) {
        try {
            if (s != null) s.close();
        } catch (IOException e) {
            // nothing left to do with a socket that cannot be closed
        }
    }
}
