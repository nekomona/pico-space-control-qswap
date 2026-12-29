package dev.inputdock.configtool;

import java.io.*;
import java.net.*;
import java.nio.file.*;
import java.security.*;
import java.security.cert.Certificate;
import java.security.cert.CertificateFactory;
import java.security.spec.PKCS8EncodedKeySpec;
import java.util.Base64;
import java.util.concurrent.*;
import java.util.concurrent.locks.ReentrantLock;
import java.util.regex.*;
import javax.net.ssl.*;

// USB-provisioned companion process. Only the fixed Input Lab operations below
// are available over TLS. No client-supplied command, path or configuration key.
public final class Wireless {
    private static final File ROOT = new File("/data/local/tmp/inputlab-wifi");
    private static final File POSITION = new File(ROOT.getParentFile(),"inputlab-position");
    private static final File SESSION = new File(ROOT.getParentFile(),"inputdock-session.jar");
    private static final File EVENTS = new File(POSITION,"events");
    private static final File LEASE = new File(ROOT,"lease");
    private static final Pattern TOUCH = Pattern.compile("activemonitor touchedge key=\\w+Touch action=(press|release)\\b");
    private static final ReentrantLock CONTROL = new ReentrantLock();
    private volatile long lastUse = System.nanoTime();
    private volatile boolean stopping;
    private byte[] token;

    static String line(BufferedReader reader, int max) throws IOException {
        StringBuilder s = new StringBuilder();
        while (s.length() <= max) {
            int ch = reader.read();
            if (ch < 0) throw new EOFException();
            if (ch == '\n') return s.toString();
            if (ch < 32 || ch > 126) break;
            s.append((char)ch);
        }
        throw new IOException("Bad request");
    }

    static String lastEvent() throws IOException {
        if (!EVENTS.isFile()) return "";
        try (RandomAccessFile f = new RandomAccessFile(EVENTS,"r")) {
            f.seek(Math.max(0,f.length()-512));
            String last = "", row;
            while ((row=f.readLine())!=null) last=row;
            return last;
        }
    }

    private static void position(int near, int drop, int instant) throws Exception {
        position(ROOT,near,drop,instant);
    }

    static void position(File root, int near, int drop, int instant) throws Exception {
        Proximity.validate(near,drop,instant);
        if (SESSION.exists()) throw new IOException("Session busy");
        POSITION.mkdirs();
        Files.deleteIfExists(new File(POSITION,"stop").toPath());
        Files.copy(new File(root,"bridge.jar").toPath(),SESSION.toPath());
        try {
            new FileOutputStream(EVENTS).close();
            new ProcessBuilder("/system/bin/sh",new File(root,"session.sh").getPath(),"0",
                    Integer.toString(near),Integer.toString(drop),Integer.toString(instant))
                    .directory(POSITION).redirectInput(new File("/dev/null"))
                    .redirectErrorStream(true).redirectOutput(ProcessBuilder.Redirect.appendTo(EVENTS)).start();
        } catch (Exception e) {
            SESSION.delete();
            throw e;
        }
        for (int i=0;i<80;i++) {
            Thread.sleep(100);
            if (lastEvent().startsWith("pose ") && SESSION.exists()) return;
            if (!SESSION.exists()) break;
        }
        new File(POSITION,"stop").createNewFile();
        throw new IOException("Position startup failed");
    }

    static void off() throws Exception {
        if (!SESSION.exists() || !lastEvent().startsWith("pose ")) throw new IOException("No running Position session");
        File temp = new File(POSITION,"wifi-stop.tmp");
        Files.write(temp.toPath(),new byte[]{1});
        if (!temp.renameTo(new File(POSITION,"stop"))) throw new IOException("Stop request failed");
        for (int i=0;i<55;i++) {
            Thread.sleep(100);
            if (!SESSION.exists() && lastEvent().startsWith("restored 1 ")) return;
        }
        throw new IOException("Automatic mode unconfirmed");
    }

    private static void snapshot(PrintWriter out) throws Exception {
        Process p = new ProcessBuilder("/system/bin/sh",new File(ROOT,"snapshot.sh").getPath()).start();
        try (BufferedReader r = new BufferedReader(new InputStreamReader(p.getInputStream()))) {
            String row;
            while ((row=r.readLine())!=null) out.println(row);
            if (p.waitFor()!=0) throw new IOException("Status failed");
        } finally { p.destroy(); }
    }

    private static void test(BufferedReader reader, PrintWriter out, boolean touch) throws Exception {
        if (!SESSION.createNewFile()) throw new IOException("Session busy");
        Process logs=null;
        try {
            ConfigTool tool = new ConfigTool();
            if (touch) {
                logs=new ProcessBuilder("/system/bin/logcat","-v","epoch","-T",
                        String.format(java.util.Locale.ROOT,"%.3f",System.currentTimeMillis()/1000.0),
                        "-s","InputDeviceManager:I").start();
                Process source=logs;
                new Thread(() -> {
                    try (BufferedReader r=new BufferedReader(new InputStreamReader(source.getInputStream()))) {
                        String row;
                        while ((row=r.readLine())!=null) {
                            Matcher m=TOUCH.matcher(row);
                            if (m.find()) out.println(m.group());
                        }
                    } catch (IOException ignored) {}
                    if (source.isAlive()) out.println("error Touch listener stopped");
                },"Touch").start();
            }
            tool.inputSession(reader,out,true);
        } finally {
            if (logs!=null) logs.destroy();
            SESSION.delete();
        }
    }

    private void serve(SSLSocket socket) {
        try (SSLSocket s=socket) {
            s.setSoTimeout(3000);
            s.startHandshake();
            BufferedReader reader=new BufferedReader(new InputStreamReader(s.getInputStream(),"US-ASCII"));
            if (!MessageDigest.isEqual(token,line(reader,64).getBytes("US-ASCII"))) return;
            String command=line(reader,24);
            lastUse=System.nanoTime();
            PrintWriter out=new PrintWriter(s.getOutputStream(),true);
            try {
                if (command.equals("snapshot")) {
                    out.println("instantDrop=1");
                    snapshot(out);
                }
                else if (!CONTROL.tryLock()) throw new IOException("A test is already running");
                else try {
                    if (stopping) return;
                    if (command.equals("shutdown")) stopping=true;
                    else if (command.equals("off")) off();
                    else if (command.matches("on [0-9]{1,2}")) {
                        int near = Integer.parseInt(command.substring(3))*10;
                        position(near,near+60,(near+60)*3/2);
                    } else if (command.matches("(on|limits) [0-9]{2,3} [0-9]{2,3} [0-9]{2,4}")) {
                        String[] args=command.split(" ");
                        int n=Integer.parseInt(args[1]), d=Integer.parseInt(args[2]), i=Integer.parseInt(args[3]);
                        if (args[0].equals("on")) position(n,d,i);
                        else {
                            Proximity.validate(n,d,i);
                            if (!SESSION.exists() || !lastEvent().startsWith("pose ")) throw new IOException("Position is off");
                            File temp=new File(POSITION,"limits.wifi");
                            Files.write(temp.toPath(),(n+" "+d+" "+i).getBytes("US-ASCII"));
                            if (!temp.renameTo(new File(POSITION,"limits"))) throw new IOException("Distance update failed");
                        }
                    }
                    else if (command.equals("reset") && !SESSION.exists()) new ConfigTool().selectInput("1");
                    else if (command.equals("test") || command.equals("touch")) {
                        s.setSoTimeout(5000);
                        test(reader,out,command.equals("touch"));
                    } else throw new IOException("Unsupported request or session busy");
                } finally { CONTROL.unlock(); }
                out.println("ok");
            } catch (Exception e) { out.println("error "+e.getMessage()); }
        } catch (IOException ignored) {}
    }

    private void listen(String ip, String lease) throws Exception {
        File boot = new File(ROOT,"bootstrap");
        String[] lines;
        try { lines = Files.readAllLines(boot.toPath()).toArray(new String[0]); }
        finally { boot.delete(); }
        token=lines[0].getBytes("US-ASCII");
        if (token.length!=64) throw new IOException("Missing pairing");
        PrivateKey key = KeyFactory.getInstance("RSA").generatePrivate(new PKCS8EncodedKeySpec(Base64.getDecoder().decode(lines[1])));
        Certificate cert = CertificateFactory.getInstance("X.509").generateCertificate(
                new ByteArrayInputStream(Base64.getDecoder().decode(lines[2])));
        KeyStore keys = KeyStore.getInstance(KeyStore.getDefaultType());
        keys.load(null,null);
        char[] password=lines[0].toCharArray();
        keys.setKeyEntry("pair",key,password,new Certificate[]{cert});
        KeyManagerFactory managers=KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
        managers.init(keys,password);
        SSLContext context=SSLContext.getInstance("TLS");
        context.init(managers.getKeyManagers(),null,null);
        ThreadPoolExecutor workers = new ThreadPoolExecutor(0,6,10,TimeUnit.SECONDS,new SynchronousQueue<>());
        try (SSLServerSocket server=(SSLServerSocket)context.getServerSocketFactory().createServerSocket(0,6,InetAddress.getByName(ip))) {
            server.setEnabledProtocols(new String[]{"TLSv1.3","TLSv1.2"});
            server.setSoTimeout(1500);
            System.out.println("ready "+server.getLocalPort());
            System.out.flush();
            while (!stopping && System.nanoTime()-lastUse < TimeUnit.HOURS.toNanos(8)
                    && LEASE.exists() && lease.equals(new String(Files.readAllBytes(LEASE.toPath()),"US-ASCII").trim())) {
                try {
                    SSLSocket s=(SSLSocket)server.accept();
                    try { workers.execute(() -> serve(s)); }
                    catch (RejectedExecutionException full) { s.close(); }
                } catch (SocketTimeoutException idle) {}
            }
        } finally { workers.shutdown(); }
    }
    public static void main(String[] args) throws Exception {
        new Wireless().listen(args[0],args[1]);
    }
}
