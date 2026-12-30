package app.bumptest;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.DialogInterface;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.util.Base64;
import android.view.WindowManager;
import android.webkit.JavascriptInterface;
import android.webkit.JsResult;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;

import org.json.JSONObject;

/** Shows assets/index.html, where all the measuring logic lives, and gives it the sensor and the files. */
public final class MainActivity extends Activity implements Sensor.Listener {
    private static final String PAGE = "https://bumptest.local/"; // never leaves the phone, see shouldInterceptRequest
    private static final int SAVE = 1;

    private WebView web;
    private Sensor sensor;
    private File archive; // the last file written by the page through Bridge
    private ArrayList<File> files = new ArrayList<>(); // all files of this sending

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        sensor = new Sensor(this, this);
        web = new WebView(this);
        setContentView(web);
        WebSettings settings = web.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setMediaPlaybackRequiresUserGesture(false);
        settings.setAllowFileAccess(false);
        settings.setTextZoom(100);
        web.addJavascriptInterface(new Bridge(), "BumpNative");
        web.setWebViewClient(new WebViewClient() {
            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                try {
                    if (PAGE.equals(request.getUrl().toString())) return new WebResourceResponse("text/html", "utf-8", getAssets().open("index.html"));
                } catch (IOException e) {
                    throw new IllegalStateException(e); // the page is part of the APK
                }
                return new WebResourceResponse("text/plain", "utf-8", 404, "Not found", null, new ByteArrayInputStream(new byte[0]));
            }

            @Override public boolean shouldOverrideUrlLoading(WebView view, String url) {
                return true;
            }
        });
        web.setWebChromeClient(new WebChromeClient() {
            @Override public boolean onJsConfirm(WebView view, String url, String message, final JsResult result) {
                new AlertDialog.Builder(MainActivity.this).setMessage(message)
                        .setPositiveButton("Удалить", new DialogInterface.OnClickListener() {
                            @Override public void onClick(DialogInterface dialog, int which) {
                                result.confirm();
                            }
                        })
                        .setNegativeButton("Отмена", new DialogInterface.OnClickListener() {
                            @Override public void onClick(DialogInterface dialog, int which) {
                                result.cancel();
                            }
                        })
                        .setOnCancelListener(new DialogInterface.OnCancelListener() {
                            @Override public void onCancel(DialogInterface dialog) {
                                result.cancel();
                            }
                        }).show();
                return true;
            }
        });
        web.loadUrl(PAGE);
    }

    @Override public void onBackPressed() {
        moveTaskToBack(true); // a stray "back" must not drop the sensor
    }

    @Override protected void onDestroy() {
        sensor.close();
        web.destroy();
        super.onDestroy();
    }

    private void call(String function, String argument) {
        web.evaluateJavascript("wiserTcp." + function + "(" + argument + ")", null);
    }

    private void keepScreenOn(boolean on) {
        if (on) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    }

    // ---------------- sensor → page

    @Override public void status(String text) {
        call("status", JSONObject.quote(text));
    }

    @Override public void open() {
        keepScreenOn(true);
        call("open", "");
    }

    @Override public void closed() {
        keepScreenOn(false);
        call("close", "");
    }

    @Override public void failed(String text) {
        keepScreenOn(false);
        call("fail", JSONObject.quote(text));
    }

    // ---------------- page → sensor and files; these methods run on a WebView thread

    private final class Bridge {
        private FileOutputStream out;

        @JavascriptInterface public void open() {
            runOnUiThread(new Runnable() {
                @Override public void run() {
                    sensor.open();
                }
            });
        }

        @JavascriptInterface public void reopen() {
            runOnUiThread(new Runnable() {
                @Override public void run() {
                    sensor.reopen();
                }
            });
        }

        @JavascriptInterface public void send(String base64) {
            final byte[] bytes = Base64.decode(base64, Base64.DEFAULT);
            runOnUiThread(new Runnable() {
                @Override public void run() {
                    sensor.send(bytes);
                }
            });
        }

        /** Received bytes in base64, empty when there is nothing new. */
        @JavascriptInterface public String take() {
            return Base64.encodeToString(sensor.take(), Base64.NO_WRAP);
        }

        @JavascriptInterface public void close() {
            runOnUiThread(new Runnable() {
                @Override public void run() {
                    sensor.close();
                    keepScreenOn(false);
                }
            });
        }

        @JavascriptInterface public boolean fileBegin(String name) {
            File dir = FileShare.dir(MainActivity.this);
            File[] old = dir.listFiles();
            if (old != null) for (File f : old) f.delete();
            files = new ArrayList<>();
            return fileNext(name);
        }

        /** One more file for the same sending. */
        @JavascriptInterface public boolean fileNext(String name) {
            File dir = FileShare.dir(MainActivity.this);
            try {
                if (!dir.isDirectory() && !dir.mkdirs()) return false;
                if (out != null) out.close();
                archive = new File(dir, name.replace('/', '_'));
                out = new FileOutputStream(archive);
                files.add(archive);
                return true;
            } catch (IOException e) {
                return false;
            }
        }

        @JavascriptInterface public boolean filePart(String base64) {
            try {
                out.write(Base64.decode(base64, Base64.DEFAULT));
                return true;
            } catch (IOException e) {
                return false;
            }
        }

        @JavascriptInterface public void fileEnd(final String how) {
            boolean closed;
            try {
                out.close();
                closed = true;
            } catch (IOException e) {
                closed = false;
            }
            out = null;
            final boolean ok = closed;
            runOnUiThread(new Runnable() {
                @Override public void run() {
                    if (!ok) call("saved", "false");
                    else if ("save".equals(how)) save();
                    else share();
                }
            });
        }
    }

    private void share() {
        ArrayList<Uri> uris = new ArrayList<>();
        for (File file : files) uris.add(FileShare.uri(this, file));
        Intent send = new Intent(uris.size() > 1 ? Intent.ACTION_SEND_MULTIPLE : Intent.ACTION_SEND).setType(FileShare.type(archive.getName()))
                .putExtra(Intent.EXTRA_SUBJECT, files.get(0).getName()).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        if (uris.size() > 1) send.putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris);
        else send.putExtra(Intent.EXTRA_STREAM, uris.get(0));
        ClipData clip = ClipData.newRawUri(files.get(0).getName(), uris.get(0));
        for (int i = 1; i < uris.size(); i++) clip.addItem(new ClipData.Item(uris.get(i)));
        send.setClipData(clip);
        startActivity(Intent.createChooser(send, null));
    }

    private void save() {
        startActivityForResult(new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                .setType("application/zip").putExtra(Intent.EXTRA_TITLE, archive.getName()), SAVE);
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        if (request != SAVE) return;
        if (result != RESULT_OK || data == null || data.getData() == null || archive == null) {
            call("saved", "false");
            return;
        }
        final Uri target = data.getData();
        final File source = archive;
        new Thread("save") {
            @Override public void run() {
                boolean ok = false;
                try (InputStream in = new FileInputStream(source); OutputStream to = getContentResolver().openOutputStream(target)) {
                    byte[] buffer = new byte[65536];
                    for (int n = in.read(buffer); n >= 0; n = in.read(buffer)) to.write(buffer, 0, n);
                    ok = true;
                } catch (IOException e) {
                    // the page shows that the archive was not saved
                }
                final boolean saved = ok;
                runOnUiThread(new Runnable() {
                    @Override public void run() {
                        call("saved", String.valueOf(saved));
                    }
                });
            }
        }.start();
    }
}
