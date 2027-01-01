package app;

import com.muoniumplayer.core.ncm.music.AudioPlayer;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.nio.file.DirectoryStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.nio.file.StandardCopyOption;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * 青瑶启动器「音乐」页的本地播放桥（端口 18392）。
 *
 * 不重复实现网易云解析：音频从同目录的 Server(18391) /api/stream 拉取（Server 负责解析地址与缓存），
 * 落到 data/playback/current.*，再用 MuoniumPlayer 自带的 JavaSound AudioPlayer 播放，
 * 这样原生 Avalonia 界面可以精确控制暂停 / 继续 / 拖动进度 / 音量，不需要依赖浏览器。
 *
 * GET /play?id=&quality=   开始播放（异步下载 + 播放）
 * GET /status              当前状态 JSON
 * GET /pause | /resume     暂停 / 继续
 * GET /stop                停止并释放播放器
 * GET /seek?ms=            跳到指定毫秒
 * GET /volume?v=0..1       设置音量
 */
public class QingyaoBridge {
    public static final int PORT = 18392;
    private static final int STREAM_PORT = 18391;

    private static final Object lock = new Object();
    private static AudioPlayer player;
    private static Path dataDir;
    private static Path playDir;
    private static volatile String state = "idle"; // idle / loading / playing / paused / ended / error
    private static volatile String error = "";
    private static volatile long currentId = -1;
    private static volatile String currentQuality = "";
    private static volatile float volume = 0.7f;
    private static volatile long playToken = 0;
    private static final ExecutorService worker = Executors.newSingleThreadExecutor();

    public static void main(String[] args) throws Exception {
        String d = System.getProperty("muonium.data",
                System.getProperty("java.io.tmpdir") + "/muonium-data");
        dataDir = Paths.get(d);
        playDir = dataDir.resolve("playback");
        Files.createDirectories(playDir);

        HttpServer server = HttpServer.create(new InetSocketAddress("127.0.0.1", PORT), 0);
        server.createContext("/play", QingyaoBridge::handlePlay);
        server.createContext("/status", QingyaoBridge::handleStatus);
        server.createContext("/pause", ex -> simple(ex, () -> {
            synchronized (lock) {
                if (player != null) {
                    player.pause();
                    state = "paused";
                }
            }
        }));
        server.createContext("/resume", ex -> simple(ex, () -> {
            synchronized (lock) {
                if (player != null) {
                    player.unpause();
                    state = "playing";
                }
            }
        }));
        server.createContext("/stop", ex -> simple(ex, QingyaoBridge::stopLocked));
        server.createContext("/seek", QingyaoBridge::handleSeek);
        server.createContext("/volume", QingyaoBridge::handleVolume);
        server.setExecutor(Executors.newFixedThreadPool(4));
        server.start();
        System.out.println("[qingyao-bridge] ready: http://127.0.0.1:" + PORT);
    }

    private interface Action {
        void run() throws Exception;
    }

    private static void simple(HttpExchange ex, Action action) throws IOException {
        try {
            action.run();
            sendJson(ex, 200, "{\"ok\":true}");
        } catch (Throwable t) {
            sendJson(ex, 500, "{\"ok\":false,\"error\":\"" + esc(String.valueOf(t)) + "\"}");
        }
    }

    private static Map<String, String> parseQuery(String q) {
        Map<String, String> m = new HashMap<>();
        if (q == null || q.isEmpty()) return m;
        for (String pair : q.split("&")) {
            int i = pair.indexOf('=');
            if (i > 0) {
                m.put(URLDecoderDecode(pair.substring(0, i)), URLDecoderDecode(pair.substring(i + 1)));
            }
        }
        return m;
    }

    private static String URLDecoderDecode(String s) {
        try {
            return java.net.URLDecoder.decode(s, StandardCharsets.UTF_8);
        } catch (Exception e) {
            return s;
        }
    }

    private static String esc(String s) {
        if (s == null) return "";
        return s.replace("\\", "\\\\").replace("\"", "\\\"")
                .replace("\n", "\\n").replace("\r", "\\r").replace("\t", "\\t");
    }

    private static String fmt(double v) {
        return String.format(Locale.ROOT, "%.3f", v);
    }

    private static void sendJson(HttpExchange ex, int code, String json) throws IOException {
        byte[] body = json.getBytes(StandardCharsets.UTF_8);
        ex.getResponseHeaders().set("Content-Type", "application/json; charset=utf-8");
        ex.getResponseHeaders().set("Access-Control-Allow-Origin", "*");
        ex.sendResponseHeaders(code, body.length);
        try (OutputStream os = ex.getResponseBody()) {
            os.write(body);
        }
    }

    // ───────────────────────── 播放 ─────────────────────────

    private static void handlePlay(HttpExchange ex) throws IOException {
        Map<String, String> q = parseQuery(ex.getRequestURI().getQuery());
        long id;
        try {
            id = Long.parseLong(q.getOrDefault("id", "-1"));
        } catch (Exception e) {
            id = -1;
        }
        String quality = q.getOrDefault("quality", "HIGHER").toUpperCase(Locale.ROOT);
        if (id < 0) {
            sendJson(ex, 400, "{\"ok\":false,\"error\":\"bad id\"}");
            return;
        }

        final long fid = id;
        final String fq = quality;
        final long token = ++playToken;
        synchronized (lock) {
            stopLocked();
            currentId = fid;
            currentQuality = fq;
            error = "";
            state = "loading";
        }
        worker.submit(() -> playAsync(fid, fq, token));
        sendJson(ex, 200, "{\"ok\":true,\"state\":\"loading\"}");
    }

    private static void stopLocked() {
        if (player != null) {
            try {
                player.close();
            } catch (Throwable ignore) {
            }
            player = null;
        }
        state = "idle";
    }

    private static String mimeExt(String contentType) {
        if (contentType == null) return "mp3";
        String c = contentType.toLowerCase(Locale.ROOT);
        if (c.contains("flac")) return "flac";
        if (c.contains("ogg")) return "ogg";
        if (c.contains("mp4") || c.contains("m4a") || c.contains("aac")) return "m4a";
        return "mp3";
    }

    private static void playAsync(long id, String quality, long token) {
        try {
            URL url = new URL("http://127.0.0.1:" + STREAM_PORT + "/api/stream?id=" + id
                    + "&quality=" + URLEncoder.encode(quality, StandardCharsets.UTF_8));
            HttpURLConnection conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(120000);
            int code = conn.getResponseCode();
            if (code != 200) {
                synchronized (lock) {
                    if (token == playToken) {
                        state = "error";
                        error = "取流失败（HTTP " + code + "）";
                    }
                }
                return;
            }

            String ext = mimeExt(conn.getContentType());
            Path file = playDir.resolve("current." + ext);
            Path tmp = playDir.resolve("current." + ext + ".part");

            try (DirectoryStream<Path> ds = Files.newDirectoryStream(playDir, "current.*")) {
                for (Path p : ds) {
                    if (token != playToken) return;
                    try {
                        Files.deleteIfExists(p);
                    } catch (Exception ignore) {
                    }
                }
            }

            try (InputStream in = conn.getInputStream(); OutputStream out = Files.newOutputStream(tmp)) {
                byte[] buf = new byte[64 * 1024];
                int n;
                long total = 0;
                while ((n = in.read(buf)) > 0) {
                    if (token != playToken) {
                        try {
                            Files.deleteIfExists(tmp);
                        } catch (Exception ignore) {
                        }
                        return;
                    }
                    out.write(buf, 0, n);
                    total += n;
                }
                if (total == 0) throw new IOException("空的音频流");
            }
            Files.move(tmp, file, StandardCopyOption.REPLACE_EXISTING);
            if (token != playToken) return;

            synchronized (lock) {
                if (token != playToken) return;
                if (player != null) {
                    try {
                        player.close();
                    } catch (Throwable ignore) {
                    }
                    player = null;
                }
                AudioPlayer p = new AudioPlayer(file.toFile());
                p.setVolume(volume);
                p.setAfterPlayed(() -> {
                    synchronized (lock) {
                        if (player == p && "playing".equals(state)) state = "ended";
                    }
                });
                player = p;
                p.play();
                state = "playing";
                error = "";
            }
        } catch (Throwable t) {
            synchronized (lock) {
                if (token == playToken) {
                    state = "error";
                    error = String.valueOf(t);
                }
            }
        }
    }

    private static void handleSeek(HttpExchange ex) throws IOException {
        Map<String, String> q = parseQuery(ex.getRequestURI().getQuery());
        float ms;
        try {
            ms = Float.parseFloat(q.getOrDefault("ms", "0"));
        } catch (Exception e) {
            ms = 0;
        }
        try {
            synchronized (lock) {
                if (player != null) player.setPlaybackTime(ms);
            }
            sendJson(ex, 200, "{\"ok\":true}");
        } catch (Throwable t) {
            sendJson(ex, 500, "{\"ok\":false,\"error\":\"" + esc(String.valueOf(t)) + "\"}");
        }
    }

    private static void handleVolume(HttpExchange ex) throws IOException {
        Map<String, String> q = parseQuery(ex.getRequestURI().getQuery());
        try {
            float v = Float.parseFloat(q.getOrDefault("v", String.valueOf(volume)));
            volume = Math.max(0f, Math.min(1f, v));
            synchronized (lock) {
                if (player != null) player.setVolume(volume);
            }
            sendJson(ex, 200, "{\"ok\":true,\"volume\":" + fmt(volume) + "}");
        } catch (Throwable t) {
            sendJson(ex, 500, "{\"ok\":false,\"error\":\"" + esc(String.valueOf(t)) + "\"}");
        }
    }

    private static void handleStatus(HttpExchange ex) throws IOException {
        double pos = 0;
        double dur = 0;
        String st = state;
        synchronized (lock) {
            if (player != null) {
                try {
                    pos = player.getCurrentTimeSeconds();
                    dur = player.getTotalTimeSeconds();
                    if ("playing".equals(st) && player.isFinished()) {
                        st = "ended";
                        state = "ended";
                    } else if ("playing".equals(st) && player.isPausing()) {
                        st = "paused";
                    }
                } catch (Throwable ignore) {
                }
            }
        }
        sendJson(ex, 200, "{\"state\":\"" + st + "\",\"pos\":" + fmt(pos) + ",\"duration\":" + fmt(dur)
                + ",\"id\":" + currentId + ",\"quality\":\"" + esc(currentQuality) + "\""
                + ",\"volume\":" + fmt(volume) + ",\"error\":\"" + esc(error) + "\"}");
    }
}
