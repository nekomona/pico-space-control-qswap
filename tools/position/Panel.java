package dev.inputdock.position;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import java.io.*;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.TimeUnit;

// In-process dashboard state. Saved preferences never count as live samples.
final class Panel {
    private static final ArrayBlockingQueue<String> requests = new ArrayBlockingQueue<>(1);
    static volatile boolean showing;
    static volatile long received, pending, failed;
    static volatile String[] frame;
    static SharedPreferences prefs(Context c) { return c.getSharedPreferences("position",0); }

    static void request(boolean enable) {
        if (pending != 0 || !online()) return;
        failed = 0;
        pending = SystemClock.elapsedRealtime();
        requests.offer(enable ? "on" : "off");
    }
    static boolean online() {
        return frame != null && SystemClock.elapsedRealtime()-received < 5500;
    }
    static ParcelFileDescriptor open(Context c,boolean read) throws FileNotFoundException {
        try {
            ParcelFileDescriptor[] pair = ParcelFileDescriptor.createPipe();
            if (read) new Thread(() -> send(pair[1]),"Dashboard controls").start();
            else new Thread(() -> receive(c,pair[0]),"Dashboard telemetry").start();
            return read ? pair[0] : pair[1];
        } catch (IOException e) { throw new FileNotFoundException(e.getMessage()); }
    }
    private static void send(ParcelFileDescriptor fd) {
        try (PrintWriter out = new PrintWriter(new ParcelFileDescriptor.AutoCloseOutputStream(fd),true)) {
            do {
                String action = requests.poll(showing ? 350 : 1100,TimeUnit.MILLISECONDS);
                out.println(action != null ? action : showing ? "show" : "idle");
            } while (!out.checkError());
        } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
    }
    private static void receive(Context c,ParcelFileDescriptor fd) {
        try (BufferedReader in = new BufferedReader(new InputStreamReader(new ParcelFileDescriptor.AutoCloseInputStream(fd)))) {
            String row;
            while ((row=in.readLine()) != null) {
                String[] f = row.split(" ");
                if (f.length != 7 && f.length != 19) continue;
                if ("pose".equals(f[6]) != (f.length == 19)) continue;
                long now = SystemClock.elapsedRealtime();
                if (!online()) c.getSystemService(android.app.NotificationManager.class).cancel(1);
                boolean saved = f[2].equals("1");
                SharedPreferences p = prefs(c);
                String limits = f[3]+" "+f[4]+" "+f[5];
                if (!limits.equals(p.getString("limits","")) || saved != p.getBoolean("enabled",true))
                    p.edit().putString("limits",limits).putBoolean("enabled",saved).apply();
                frame = f;
                received = now;
                if (f[0].startsWith("failed")) failed = now;
                if (!f[0].startsWith("ok")) pending = 0;
            }
        } catch (IOException ignored) {}
    }
}
