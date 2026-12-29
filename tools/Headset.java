package dev.inputdock.configtool;

import android.os.SystemClock;
import java.io.*;
import java.nio.channels.FileLock;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;

// Local-only control. Both pipes go through the shell-only APK provider.
// No network listener, arbitrary commands, paths or settings are exposed.
public final class Headset {
    private static final File ROOT = new File("/data/local/tmp/inputlab-local");
    private static final File SESSION = new File(ROOT.getParentFile(),"inputdock-session.jar");
    private static final File CHOICE = new File(ROOT.getParentFile(),"inputlab-position/choice");
    private static final File LEASE = new File(ROOT,"lease");
    private static final String URI = "content://dev.inputdock.position/";
    private static final String DEFAULTS = "1 140 200 300";

    static void save(boolean on,int near,int drop,int instant) throws IOException {
        String row = (on ? "1 " : "0 ")+near+" "+drop+" "+instant;
        File tmp = new File(CHOICE.getParentFile(),"choice.tmp");
        Files.write(tmp.toPath(),row.getBytes("US-ASCII"));
        Files.move(tmp.toPath(),CHOICE.toPath(),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
    }
    private static String choice() throws IOException {
        if (!CHOICE.isFile()) return DEFAULTS;
        String row = new String(Files.readAllBytes(CHOICE.toPath()),"US-ASCII").trim();
        if (!row.matches("[01] [0-9]{2,3} [0-9]{2,3} [0-9]{2,4}")) throw new IOException("Bad saved limits");
        return row;
    }
    private static void enable(String saved) throws Exception {
        String[] a = saved.split(" ");
        Wireless.position(ROOT,Integer.parseInt(a[1]),Integer.parseInt(a[2]),Integer.parseInt(a[3]));
    }
    private static Process pipe(String verb,String path) throws Exception {
        return new ProcessBuilder("/system/bin/content",verb,"--uri",URI+path)
                .redirectError(ProcessBuilder.Redirect.INHERIT).start();
    }
    private static boolean active(String lease) throws IOException {
        return LEASE.exists() && lease.equals(new String(Files.readAllBytes(LEASE.toPath()),"US-ASCII").trim());
    }
    private static void run(String lease) throws Exception {
        ConfigTool config = new ConfigTool();
        File marker = new File(CHOICE.getParentFile(),"session.boot");
        if (SESSION.isFile() && marker.isFile()) {
            String previous = new String(Files.readAllBytes(marker.toPath()),"US-ASCII").trim();
            String boot = new String(Files.readAllBytes(new File("/proc/sys/kernel/random/boot_id").toPath()),"US-ASCII").trim();
            if (previous.matches("[0-9a-f-]{36}") && boot.matches("[0-9a-f-]{36}") && !previous.equals(boot)) {
                Files.delete(SESSION.toPath());
                Files.delete(marker.toPath());
            }
        }
        while (active(lease)) {
            Process requests = pipe("read","requests"), updates = null;
            try {
                updates = pipe("write","updates");
                try (BufferedReader in = new BufferedReader(new InputStreamReader(requests.getInputStream()));
                     PrintWriter out = new PrintWriter(updates.getOutputStream(),true)) {
                    long next = 0;
                    boolean first = true;
                    while (active(lease) && requests.isAlive() && updates.isAlive()) {
                        if (!in.ready()) { SystemClock.sleep(100); continue; }
                        String cmd = Wireless.line(in,12);
                        // A fresh provider heartbeat avoids relaunching while
                        // Android is shutting down and the pipes are closing.
                        if (first) {
                            first = false;
                            if (!SESSION.exists()) {
                                config.restoreAfterBoot(CHOICE.getParentFile());
                                String saved = choice();
                                if (saved.startsWith("1 ") && !cmd.equals("off")) {
                                    try { enable(saved); }
                                    catch (Exception e) { System.err.println("Restore failed: "+e); }
                                }
                            }
                        }
                        if (cmd.equals("idle") && SystemClock.elapsedRealtime() < next) continue;
                        next = SystemClock.elapsedRealtime()+2000;
                        String result = "ok";
                        try {
                            if (cmd.equals("on")) { enable(choice()); result="done"; }
                            else if (cmd.equals("off")) { Wireless.off(); result="done"; }
                            else if (!cmd.equals("idle") && !cmd.equals("show")) continue;
                        } catch (Exception e) {
                            System.err.println("Position request: "+e);
                            result = "failed";
                        }
                        boolean busy = SESSION.exists();
                        String event = busy ? Wireless.lastEvent() : "";
                        if (!event.startsWith("pose ")) event = busy ? "busy" : "off";
                        out.println(result+"-"+lease+" "+config.inputMode()+" "+choice()+" "+event);
                        if (out.checkError()) break;
                    }
                }
            } catch (EOFException closed) {
                // The companion was updated or its process exited.
            } finally {
                requests.destroy();
                if (updates != null) updates.destroy();
            }
            SystemClock.sleep(1000);
        }
    }
    public static void main(String[] args) throws Exception {
        try (RandomAccessFile file = new RandomAccessFile(new File(ROOT,"lock"),"rw");
             FileLock lock = file.getChannel().lock()) {
            if (active(args[0])) run(args[0]);
        }
    }
}
