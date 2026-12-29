package dev.inputdock.position;

import android.content.*;
import android.database.Cursor;
import android.net.Uri;
import android.os.*;
import java.io.*;
import java.util.concurrent.atomic.AtomicBoolean;

public final class PositionProvider extends ContentProvider {
    static final AtomicBoolean busy = new AtomicBoolean();
    private static native int sample(long now);
    private static native int buttons(int side);
    private static native double value(int side, int index);
    @Override public boolean onCreate() { return true; }
    @Override public Bundle call(String method,String arg,Bundle extras) {
        if (Binder.getCallingUid()!=2000 || !"status".equals(method)) throw new SecurityException();
        Bundle status = new Bundle();
        status.putBoolean("connected",Panel.online());
        status.putBoolean("enabled",Panel.prefs(getContext()).getBoolean("enabled",true));
        if (Panel.online()) status.putString("reading",String.join(" ",Panel.frame));
        return status;
    }
    @Override public String getType(Uri u) { return "text/plain"; }
    @Override public Uri insert(Uri u, ContentValues v) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri u,String q,String[] a) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri u,ContentValues v,String q,String[] a) { throw new UnsupportedOperationException(); }
    @Override public Cursor query(Uri u,String[] p,String q,String[] a,String s) { throw new UnsupportedOperationException(); }

    private int distance(int side, long now, int status) {
        if (status == -100) return -3;
        if (value(side,0) != 0) return -3;
        return PoseDistance.measure(now,value(side,4),status==0 ? (int)value(side,3) : 0,
                value(side,2),(int)value(side,1),value(side,5),value(side,6),value(side,7),
                value(side,8),value(side,9),value(side,10),value(side,11),
                value(side,12),value(side,13),value(side,14),(int)value(side,15));
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (Binder.getCallingUid() != 2000) throw new SecurityException();
        if ("/requests".equals(uri.getPath()) && "r".equals(mode)) return Panel.open(getContext(),true);
        if ("/updates".equals(uri.getPath()) && "w".equals(mode)) return Panel.open(getContext(),false);
        if (!"r".equals(mode) || !"/mm".equals(uri.getPath()))
            throw new SecurityException();
        if (!busy.compareAndSet(false,true)) throw new FileNotFoundException("Busy");
        try {
            ParcelFileDescriptor[] pipe = ParcelFileDescriptor.createPipe();
            new Thread(() -> stream(pipe[1]), "Position reader").start();
            return pipe[0];
        } catch (IOException e) {
            busy.set(false);
            throw new FileNotFoundException(e.getMessage());
        }
    }

    private int confidence(int side, int status) {
        return status == 0 ? (int)value(side,15) : -1;
    }

    private void stream(ParcelFileDescriptor fd) {
        try (PrintWriter out = new PrintWriter(new ParcelFileDescriptor.AutoCloseOutputStream(fd))) {
            System.loadLibrary("position");
            // The shell's content reader holds the provider reference for the
            // entire stream. End on pipe closure, including when the reader dies.
            while (true) {
                long sent = SystemClock.elapsedRealtime();
                long now = System.nanoTime();
                int status = sample(now);
                int left = distance(0,now,status);
                int right = distance(1,now,status);
                out.println(sent+" "+left+" "+right+" "+buttons(0)+" "+buttons(1)
                        +" "+confidence(0,status)+" "+confidence(1,status));
                if (out.checkError()) break;
                SystemClock.sleep(15);
            }
        } finally {
            busy.set(false);
        }
    }
}
