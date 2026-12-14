package local.nwos.mobile;

import android.app.Activity;
import android.graphics.Color;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.view.ViewGroup;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.TextView;

import com.chaquo.python.Python;
import com.chaquo.python.android.AndroidPlatform;

import java.io.OutputStream;
import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.atomic.AtomicBoolean;

public final class MainActivity extends Activity {
    private static final String DASHBOARD_URL = "http://127.0.0.1:47632/";
    private static final AtomicBoolean CORE_START_REQUESTED = new AtomicBoolean(false);
    private static final String TAG = "NWOS";
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private WebView webView;
    private volatile boolean startupFailed;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().setStatusBarColor(Color.rgb(11, 18, 32));
        getWindow().setNavigationBarColor(Color.rgb(11, 18, 32));
        showStartingMessage();
        startPortableCore();
    }

    private void showStartingMessage() {
        TextView message = new TextView(this);
        message.setText("NWOS startet den lokalen Python-Kern …");
        message.setTextSize(18);
        message.setTextColor(Color.WHITE);
        message.setPadding(28, 48, 28, 48);
        message.setBackgroundColor(Color.rgb(11, 18, 32));
        setContentView(message);
    }

    private void startPortableCore() {
        if (CORE_START_REQUESTED.compareAndSet(false, true)) {
            Thread coreThread = new Thread(() -> {
                try {
                    if (isFinishing() || isDestroyed()) {
                        CORE_START_REQUESTED.set(false);
                        return;
                    }
                    if (!Python.isStarted()) {
                        Python.start(new AndroidPlatform(getApplicationContext()));
                    }
                    Python.getInstance()
                            .getModule("nwos_mobile")
                            .callAttr("start");
                    CORE_START_REQUESTED.set(false);
                } catch (RuntimeException error) {
                    CORE_START_REQUESTED.set(false);
                    mainHandler.post(() -> {
                        if (isFinishing() || isDestroyed()) {
                            return;
                        }
                        startupFailed = true;
                        showStartupError(error.getMessage());
                    });
                }
            }, "nwos-python-core");
            coreThread.setDaemon(true);
            coreThread.start();
        }

        Thread readinessThread = new Thread(this::waitForDashboard, "nwos-dashboard-readiness");
        readinessThread.setDaemon(true);
        readinessThread.start();
    }

    private void waitForDashboard() {
        for (int attempt = 0; attempt < 40 && !startupFailed; attempt++) {
            HttpURLConnection connection = null;
            try {
                connection = (HttpURLConnection) new URL(DASHBOARD_URL).openConnection();
                connection.setConnectTimeout(500);
                connection.setReadTimeout(500);
                if (connection.getResponseCode() == HttpURLConnection.HTTP_OK) {
                    mainHandler.post(this::showDashboard);
                    return;
                }
            } catch (IOException error) {
                Log.d(TAG, "Waiting for the local NWOS dashboard.", error);
            } finally {
                if (connection != null) {
                    connection.disconnect();
                }
            }
            try {
                Thread.sleep(250);
            } catch (InterruptedException error) {
                Thread.currentThread().interrupt();
                return;
            }
        }
        if (!startupFailed) {
            mainHandler.post(() -> {
                if (!startupFailed && !isFinishing() && !isDestroyed()) {
                    startupFailed = true;
                    showStartupError("Der lokale NWOS-Dienst wurde nicht rechtzeitig erreichbar.");
                }
            });
        }
    }

    private void showDashboard() {
        if (isFinishing() || isDestroyed() || startupFailed) {
            return;
        }
        webView = new WebView(this);
        webView.setBackgroundColor(Color.rgb(11, 18, 32));
        webView.getSettings().setJavaScriptEnabled(true);
        webView.getSettings().setDomStorageEnabled(false);
        webView.getSettings().setAllowFileAccess(false);
        webView.getSettings().setAllowContentAccess(false);
        webView.setWebChromeClient(new WebChromeClient());
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                URI uri = URI.create(request.getUrl().toString());
                return !"http".equals(uri.getScheme())
                        || !"127.0.0.1".equals(uri.getHost())
                        || uri.getPort() != 47632;
            }
        });
        setContentView(webView, new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT));
        webView.loadUrl(DASHBOARD_URL);
    }

    private void showStartupError(String detail) {
        TextView message = new TextView(this);
        message.setText("NWOS konnte nicht gestartet werden.\n\n" + (detail == null ? "Unbekannter Fehler" : detail));
        message.setTextSize(16);
        message.setTextColor(Color.WHITE);
        message.setPadding(28, 48, 28, 48);
        message.setBackgroundColor(Color.rgb(11, 18, 32));
        setContentView(message);
    }

    @Override
    protected void onDestroy() {
        if (isFinishing() && CORE_START_REQUESTED.get()) {
            Thread shutdownThread = new Thread(this::requestCoreShutdown, "nwos-core-shutdown");
            shutdownThread.setDaemon(true);
            shutdownThread.start();
        }
        if (webView != null) {
            webView.stopLoading();
            webView.destroy();
            webView = null;
        }
        super.onDestroy();
    }

    private void requestCoreShutdown() {
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL("http://127.0.0.1:47632/api/shutdown").openConnection();
            connection.setRequestMethod("POST");
            connection.setConnectTimeout(1000);
            connection.setReadTimeout(1000);
            connection.setDoOutput(true);
            connection.setRequestProperty("Origin", "http://127.0.0.1:47632");
            connection.setRequestProperty("Content-Type", "application/json");
            byte[] body = "{}".getBytes(StandardCharsets.UTF_8);
            connection.setFixedLengthStreamingMode(body.length);
            try (OutputStream output = connection.getOutputStream()) {
                output.write(body);
            }
            int responseCode = connection.getResponseCode();
            if (responseCode != HttpURLConnection.HTTP_OK) {
                Log.e(TAG, "The local NWOS core refused shutdown (HTTP " + responseCode + ").");
            }
            CORE_START_REQUESTED.set(false);
        } catch (IOException | RuntimeException error) {
            Log.e(TAG, "Could not stop the local NWOS core cleanly.", error);
            CORE_START_REQUESTED.set(false);
        } finally {
            if (connection != null) {
                connection.disconnect();
            }
        }
    }
}
