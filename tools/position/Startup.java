package dev.inputdock.position;

import android.app.*;
import android.content.*;

// The normal app UID cannot start the shell policy writer on cold boot.
// Surface a saved On request until the authorized local link reconnects.
public final class Startup extends BroadcastReceiver {
    @Override public void onReceive(Context c,Intent intent) {
        if (!Intent.ACTION_BOOT_COMPLETED.equals(intent.getAction()) ||
                !Panel.prefs(c).getBoolean("enabled",true) || Panel.online()) return;
        NotificationManager nm=c.getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel("position","Position startup",NotificationManager.IMPORTANCE_DEFAULT));
        PendingIntent dashboard=PendingIntent.getActivity(c,0,new Intent(c,Dashboard.class),PendingIntent.FLAG_IMMUTABLE);
        nm.notify(1,new Notification.Builder(c,"position")
                .setSmallIcon(android.R.drawable.ic_dialog_info)
                .setContentTitle("Position is waiting for activation")
                .setContentText("Connect USB and select Install / start in PC Input Lab to restore Position.")
                .setContentIntent(dashboard).setAutoCancel(true).build());
    }
}
