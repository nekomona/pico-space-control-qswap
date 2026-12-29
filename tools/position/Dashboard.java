package dev.inputdock.position;

import android.app.Activity;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.*;
import android.view.*;
import android.widget.*;
import java.util.Locale;

public final class Dashboard extends Activity {
    private static final int INK=0xffeff6ff, SUB=0xff9fb4cd, MINT=0xff61e6cd, WARN=0xffffc486;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Runnable update = this::refresh;
    private TextView status, title, note, policy, active, left, right, lQuality, rQuality, limits, reason;
    private Switch toggle;
    private boolean enabled;

    private int dp(int n) { return Math.round(n * getResources().getDisplayMetrics().density); }
    private LinearLayout group(LinearLayout parent,boolean row,boolean card) {
        LinearLayout v = new LinearLayout(this);
        v.setOrientation(row ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        if (row) v.setGravity(Gravity.CENTER_VERTICAL);
        if (card) {
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(0xff172539);
            bg.setCornerRadius(dp(18));
            bg.setStroke(dp(1),0xff273c54);
            v.setBackground(bg);
            v.setPadding(dp(18),dp(15),dp(18),dp(15));
        }
        if (parent != null) {
            boolean split = parent.getOrientation()==LinearLayout.HORIZONTAL;
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(split ? 0 : -1,-2,split ? 1 : 0);
            if (split && parent.getChildCount()>0) p.leftMargin=dp(12);
            if (!split) p.topMargin=dp(12);
            parent.addView(v,p);
        }
        return v;
    }
    private TextView text(LinearLayout p,String value,int size,int color) {
        TextView v = new TextView(this);
        v.setText(value);
        v.setTextSize(size);
        v.setTextColor(color);
        v.setPadding(0,dp(2),0,dp(2));
        if (size >= 20) v.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        p.addView(v);
        return v;
    }
    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(0xff0c1420);
        LinearLayout body = group(null,false,false);
        body.setPadding(dp(24),dp(18),dp(24),dp(24));
        scroll.addView(body,new ScrollView.LayoutParams(-1,-2));
        LinearLayout head = group(body,true,false);
        TextView brand=text(group(head,false,false),"Input Lab",25,INK);
        android.graphics.drawable.Drawable icon=getApplicationInfo().loadIcon(getPackageManager());
        icon.setBounds(0,0,dp(32),dp(32));
        brand.setCompoundDrawables(icon,null,null,null);
        brand.setCompoundDrawablePadding(dp(10));
        status = text(head,"Connecting…",15,SUB);
        LinearLayout mode = group(body,true,true);
        LinearLayout info = group(mode,false,false);
        title = text(info,"Position mode",22,INK);
        note = text(info,"Checking headset…",15,SUB);
        toggle = new Switch(this);
        toggle.setContentDescription("Position mode");
        toggle.setMinWidth(dp(80));
        toggle.setMinHeight(dp(64));
        toggle.setSwitchMinWidth(dp(64));
        toggle.setThumbTintList(android.content.res.ColorStateList.valueOf(MINT));
        toggle.setOnClickListener(v -> { toggle.setChecked(enabled); Panel.request(!enabled); render(); });
        mode.addView(toggle);
        LinearLayout inputs = group(body,true,true);
        LinearLayout a = group(inputs,false,false), b = group(inputs,false,false);
        text(a,"SYSTEM POLICY",13,SUB);
        policy = text(a,"—",22,INK);
        text(b,"ACTIVE INPUT",13,SUB);
        active = text(b,"—",22,INK);
        LinearLayout pairs = group(body,true,false);
        a = group(pairs,false,true);
        b = group(pairs,false,true);
        text(a,"LEFT",13,SUB);
        left = text(a,"—",22,INK);
        lQuality = text(a,"",15,MINT);
        text(b,"RIGHT",13,SUB);
        right = text(b,"—",22,INK);
        rQuality = text(b,"",15,MINT);
        LinearLayout footer = group(body,false,false);
        limits = text(footer,"",15,SUB);
        reason = text(footer,"",15,SUB);
        setContentView(scroll);
    }

    @Override protected void onStart() {
        super.onStart();
        Panel.showing = true;
        refresh();
    }
    @Override protected void onStop() {
        Panel.showing = false;
        main.removeCallbacks(update);
        super.onStop();
    }
    private void refresh() { render(); main.postDelayed(update,300); }
    private static int number(String s) {
        try { return Integer.parseInt(s); } catch (NumberFormatException e) { return -3; }
    }
    private static String cm(String s) {
        int n=number(s);
        return (n%10==0 ? Integer.toString(n/10) : String.format(Locale.getDefault(),"%.1f",n/10.0))+" cm";
    }
    private static String input() {
        try {
            String code = (String)Class.forName("android.os.SystemProperties").getMethod("get",String.class)
                    .invoke(null,"sys.pxr.tracking.active_input_device");
            return "1".equals(code) ? "Hands" : "2".equals(code) ? "Controllers" : "—";
        } catch (Exception ignored) { return "—"; }
    }
    private static void pair(TextView label,TextView quality,String[] f,int side) {
        if (f==null) { label.setText("—"); quality.setText("No live reading"); quality.setTextColor(SUB); return; }
        int mm=number(f[9+side]), code=number(f[15+side]);
        label.setText(mm==-1 ? "No hand" : mm==-2 ? "Pad lost" : mm==-4 ? "Out of range" :
                mm==-5 ? "Unreliable" : mm<0 ? "No data" : cm(f[9+side]));
        quality.setTextColor(code!=1 ? WARN : mm<0 ? SUB : MINT);
        quality.setText(code==2 ? "Fallback" : code!=1 ? "Low confidence" :
                mm<0 ? "Waiting for pose" : mm<=number(f[13]) ? "In pickup range" :
                mm>number(f[18]) ? "Instant drop" : mm>=number(f[17]) ? "Far" : "Between");
    }
    private void render() {
        long now=SystemClock.elapsedRealtime();
        if (Panel.pending!=0 && now-Panel.pending>11000) { Panel.pending=0; Panel.failed=now; }
        boolean live=Panel.online(), waiting=Panel.pending!=0;
        String[] f=live ? Panel.frame : null;
        boolean saved=Panel.prefs(this).getBoolean("enabled",true);
        boolean pose=live && f.length==19;
        if (pose) {
            try { long age=now-Long.parseLong(f[12]); pose=age>=0 && age<=3000; }
            catch (NumberFormatException e) { pose=false; }
        }
        boolean busy=live && !pose && !"off".equals(f[6]);
        enabled=pose;
        status.setText(live ? "●  Connected" : "●  Waiting for activation");
        status.setTextColor(live ? MINT : WARN);
        toggle.setEnabled(live && !waiting && !busy);
        toggle.setChecked(pose);
        title.setText("Position mode" + (!live || busy ? "" : pose ? "   On" : "   Off"));
        note.setText(waiting ? "Waiting for confirmation…" :
                !live ? "Saved " + (saved ? "On" : "Off") + ". Connect USB and select Install / start in PC Input Lab." :
                Panel.failed>0 && now-Panel.failed<5000 ? "Could not confirm the change. Try again." :
                busy ? "Another session is active." :
                pose ? "Runs on this headset. Switch off for PICO OS Automatic." :
                "1".equals(f[1]) ? "PICO OS controls switching." : "Turn on to manage switching.");
        policy.setText(!live ? "—" : "1".equals(f[1]) ? "Automatic" : "2".equals(f[1]) ? "Hands" : "Controllers");
        active.setText(input());
        pair(left,lQuality,pose ? f : null,0);
        pair(right,rQuality,pose ? f : null,1);
        String[] values=pose ? new String[]{f[13],f[17],f[18]} :
                Panel.prefs(this).getString("limits","140 200 300").split(" ");
        limits.setText("Pickup  "+cm(values[0])+"     •     Drop  "+cm(values[1])+"     •     Instant  "+cm(values[2]));
        reason.setText(pose && !"startup".equals(f[11]) ? "Last switch   ·   "+f[11].replace('-',' ') :
                "Touch a button near the matching hand to pick up.");
    }
}
