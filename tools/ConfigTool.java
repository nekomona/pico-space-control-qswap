package dev.inputdock.configtool;

import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.os.Process;
import android.os.SystemClock;

import java.io.BufferedReader;
import java.io.File;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.PrintWriter;
import java.lang.reflect.Method;

/**
 * Command-line client for PICO's ConfigurationService, driven through the firmware's own
 * com.pvr.configclientlibrary client so the parcel format is exactly what the vendor ships.
 *
 * Runs from the ADB shell via app_process (uid 2000) or inside an APK. The calling UID decides
 * write permission: the native gate accepts uid < 10000, otherwise a package in the allowlist.
 *
 * Usage: get <key>... | set <key> <value> <category> | setdirect <key> <value> <category>
 */
public final class ConfigTool {
    private static final String INPUT = "sys_tracking_hand_enable";
    private static final String BOTH = "sys_tracking_enable_controller_hand_both_running";
    private static final String CLIENT = "com.pvr.configclientlibrary.ConfigurationClientService";

    private final Object service;
    private final Method get;
    private final Method set;
    private final Method setDirect;
    private final String pkg = "uid" + Process.myUid();

    ConfigTool() throws Exception {
        Class<?> client = Class.forName(CLIENT);
        Handler handler = Looper.myLooper() == null ? null : new Handler(Looper.myLooper());
        service = client.getMethod("getInstance", Context.class, Handler.class).invoke(null, null, handler);
        get = client.getMethod("getConfigProperty", String.class, int.class, String.class, String.class);
        set = client.getMethod("setConfigProperty", String.class, int.class, String.class,
                String.class, String.class, int.class);
        setDirect = client.getMethod("setConfigPropertyDirectAccess", String.class, int.class, String.class,
                String.class, String.class, int.class);
    }

    public static void main(String[] args) {
        try {
            new ConfigTool().run(args);
        } catch (Throwable error) {
            Throwable cause = error.getCause() == null ? error : error.getCause();
            System.out.println("error uid=" + Process.myUid() + " " + cause);
            System.exit(2);
        }
    }

    String inputMode() throws Exception {
        return readSetting(INPUT);
    }

    private String readSetting(String key) throws Exception {
        String value = (String) get.invoke(service, pkg, 0, key, "");
        if (!("0".equals(value) || "1".equals(value) || "2".equals(value))) {
            throw new IllegalStateException("Unexpected input setting " + value);
        }
        return value;
    }

    void selectInput(String mode) throws Exception {
        writeSetting(INPUT, mode);
    }

    void restoreAfterBoot(File dir) throws Exception {
        File pending = new File(dir,"restore-both-off");
        if (!pending.exists()) return;
        if ("1".equals(readSetting(BOTH))) writeSetting(BOTH,"0");
        java.nio.file.Files.deleteIfExists(pending.toPath());
    }

    private void writeSetting(String key, String mode) throws Exception {
        if (!Boolean.TRUE.equals(set.invoke(service, pkg, 0, key + "," + mode, "system", "", 0))
                || !mode.equals(readSetting(key))) {
            throw new IllegalStateException("Could not verify input mode " + mode);
        }
    }

    // A single foreground session avoids a fresh VM startup on every sensor event.
    // The host repeats its requested mode every second. Stop if it disappears.
    void inputSession(BufferedReader reader, PrintWriter out, boolean timedSocket) throws Exception {
        String original = inputMode();
        String requested = original;
        out.println("ready " + original);
        long deadline = SystemClock.elapsedRealtime() + 5000;
        try {
            while (SystemClock.elapsedRealtime() < deadline) {
                if (!timedSocket && !reader.ready()) {
                    SystemClock.sleep(25);
                    continue;
                }
                String line = timedSocket ? Wireless.line(reader,4) : reader.readLine();
                if (line == null || "stop".equals(line)) break;
                if (!("0".equals(line) || "1".equals(line) || "2".equals(line))) {
                    throw new IllegalArgumentException("Expected mode 0, 1, 2 or stop");
                }
                if (!inputMode().equals(requested)) {
                    throw new IllegalStateException("Another client changed the input setting");
                }
                deadline = SystemClock.elapsedRealtime() + 5000;
                if (!line.equals(requested)) {
                    requested = line;
                    selectInput(requested);
                }
                out.println("mode " + requested);
            }
        } finally {
            String current = inputMode();
            if (current.equals(requested) && !current.equals(original)) selectInput(original);
            out.println("final " + inputMode());
        }
    }

    private void position(int seconds, int near, String active, int drop, int instant) throws Exception {
        if (seconds < 0 || seconds > 86400) throw new IllegalArgumentException("Invalid duration");
        boolean continuous = seconds == 0;
        File stop = new File("/data/local/tmp/inputlab-position/stop");
        File events = new File(stop.getParentFile(), "events");
        File limits = new File(stop.getParentFile(), "limits");
        File incoming = new File(stop.getParentFile(), "limits.read");
        java.lang.Process feed = new ProcessBuilder("/system/bin/content","read","--uri",
                "content://dev.inputdock.position/mm").redirectError(ProcessBuilder.Redirect.INHERIT).start();
        try (BufferedReader in = new BufferedReader(new InputStreamReader(feed.getInputStream()))) {
            String original = inputMode(), requested = original, both = readSetting(BOTH);
            // Active device 2 means controllers, while the policy uses 0.
            boolean controllers = "2".equals(active) || (!"1".equals(active) && "0".equals(original));
            Proximity policy = new Proximity(near,drop,instant,controllers);
            String exitPolicy = continuous ? "1" : original;
            long deadline = continuous ? Long.MAX_VALUE : SystemClock.elapsedRealtime() + seconds * 1000L;
            System.out.println("start " + original + " " + both);
            try {
                if ("0".equals(both)) {
                    // The shell cleanup trap also runs during shutdown, when the
                    // configuration service may have already stopped responding.
                    new File(stop.getParentFile(),"restore-both-off").createNewFile();
                    writeSetting(BOTH,"1");
                }
                long report = 0, checkLimits = 0, lastGood = SystemClock.elapsedRealtime();
                boolean save = continuous;
                while (!stop.exists() && SystemClock.elapsedRealtime() < deadline) {
                    if (!in.ready()) {
                        if (!feed.isAlive() || SystemClock.elapsedRealtime()-lastGood > 3000)
                            throw new IOException("Position feed ended. Check the Input Lab Position app.");
                        SystemClock.sleep(10);
                        continue;
                    }
                    String[] fields = in.readLine().split(" ");
                    if (fields.length != 7) throw new IOException("Update the Input Lab Position APK.");
                    long sent = Long.parseLong(fields[0]);
                    int left = Integer.parseInt(fields[1]), right = Integer.parseInt(fields[2]);
                    int leftKeys = Integer.parseInt(fields[3]), rightKeys = Integer.parseInt(fields[4]);
                    long now = SystemClock.elapsedRealtime();
                    if (now >= deadline || stop.exists()) break;
                    if (now >= checkLimits) {
                        checkLimits = now + 100;
                        if (limits.exists() && limits.renameTo(incoming)) {
                            try {
                                String[] values = new String(java.nio.file.Files.readAllBytes(incoming.toPath())).trim().split(" ");
                                if (values.length != 3) continue;
                                int n = Integer.parseInt(values[0]), d = Integer.parseInt(values[1]), i = Integer.parseInt(values[2]);
                                policy.setLimits(n,d,i);
                                near = n;
                                drop = d;
                                instant = i;
                                save = continuous;
                                report = 0;
                            } catch (IllegalArgumentException | IOException ignored) {
                                // Retain the last valid values. The PC checks the next pose for confirmation.
                            } finally { incoming.delete(); }
                        }
                    }
                    if (now - sent > 100 || sent > now) left = right = -3;
                    if (left != -3 || right != -3) lastGood = now;
                    if (now - lastGood > 1500) throw new IOException("Tracking unavailable. Check Hand Tracking permission.");
                    if (left == -3 && right == -3) {
                        policy.mode(-3,-3,-1,-1,sent);
                        continue;
                    }
                    String next = policy.mode(left,right,leftKeys,rightKeys,sent);
                    if (!next.equals(requested) || now >= report) {
                        if (!requested.equals(inputMode()) || !"1".equals(readSetting(BOTH)))
                            throw new IOException("Settings changed by another client");
                        if (!next.equals(requested)) {
                            requested = next;
                            selectInput(next);
                        }
                        if (save) {
                            Headset.save(true,near,drop,instant);
                            save = false;
                        }
                        // The shell opens stdout in append mode. Bound long-running telemetry.
                        if (continuous && events.length() > 262144) new java.io.FileOutputStream(events).close();
                        System.out.println("pose " + original + " " + requested + " " + left + " " + right
                                + " " + policy.reason() + " " + sent + " " + near + " " + seconds
                                + " " + fields[5] + " " + fields[6] + " " + drop + " " + instant);
                        System.out.flush();
                        report = now + 250;
                    }
                }
            } finally {
                if (stop.length() > 0) exitPolicy = "1";
                try {
                    if (!exitPolicy.equals(requested) && requested.equals(inputMode())) selectInput(exitPolicy);
                } finally {
                    if ("0".equals(both)) restoreAfterBoot(stop.getParentFile());
                }
                if (!exitPolicy.equals(inputMode()) || !both.equals(readSetting(BOTH)))
                    throw new IOException("Restore unconfirmed. Check input and simultaneous tracking.");
                if (continuous && stop.exists()) Headset.save(false,near,drop,instant);
            }
            System.out.println("restored " + exitPolicy + " " + both);
        } finally {
            feed.destroy();
        }
    }

    private void run(String[] args) throws Exception {
        System.out.println("uid=" + Process.myUid());
        switch (args[0]) {
            case "position":
                int near = Integer.parseInt(args[2]);
                int drop = args.length > 4 ? Integer.parseInt(args[4]) : near + 60;
                position(Integer.parseInt(args[1]),near,args[3],drop,
                        args.length > 5 ? Integer.parseInt(args[5]) : drop * 3 / 2);
                break;
            case "input-session":
                inputSession(new BufferedReader(new InputStreamReader(System.in)), new PrintWriter(System.out,true),false);
                break;
            case "get":
                for (int i = 1; i < args.length; i++) {
                    System.out.println(args[i] + "=" + get.invoke(service, pkg, 0, args[i], ""));
                }
                break;
            case "set":
            case "setdirect": {
                // The service splits the payload at its first comma: "key,value". type must be 0.
                Method write = args[0].equals("set") ? set : setDirect;
                String payload = args[1] + "," + args[2];
                Object before = get.invoke(service, pkg, 0, args[1], "");
                Object result = write.invoke(service, pkg, 0, payload, args[3], "", 0);
                System.out.println(args[0] + " " + payload + " category=" + args[3]
                        + " result=" + result + " before=" + before
                        + " after=" + get.invoke(service, pkg, 0, args[1], ""));
                break;
            }
            default:
                System.out.println("usage: get <key>... | set <key> <value> <category>"
                        + " | setdirect <key> <value> <category> | input-session");
                System.exit(1);
        }
    }
}
