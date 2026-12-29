using System.IO;
using System.Text.RegularExpressions;

namespace InputLab;

internal static partial class Bridge
{
    const string Local = "/data/local/tmp/inputlab-local";
    const string PositionDir = "/data/local/tmp/inputlab-position";
    const string PanelStatus = "content call --uri content://dev.inputdock.position --method status";
    static string Provisioned => Path.Combine(Root,".inputlab","headset.txt");

    public static async Task<string> InstallHeadset(string? pinned, Distances defaults)
    {
        var device = await ReadUsb(pinned);
        string serial = device.Serial;
        if (serial.Contains(':') || !device.Supported || device.Policy == "" || !defaults.Valid)
            throw new IOException("Connect the supported B3110 over USB with debugging enabled.");
        async Task<string> Shell(string command) => await Adb("-s",serial,"shell",command);
        var version = await Shell("dumpsys package dev.inputdock.position | grep versionCode || true");
        bool update = !Regex.IsMatch(version,@"versionCode=5\b");
        if (device.SessionFile && !await PreviousBoot(serial) &&
            (update || device.Position is not { Timed:false }))
            throw new IOException("Stop the current session before updating the companion.");
        if (update || !device.SessionFile) {
            // An explicit install while idle also accepts a locally rebuilt APK
            // with the same version. Release the dashboard pipes before replacing it.
            await Shell($"if [ -d {Local} ]; then echo updating > {Local}/lease; fi");
            var installed = await Adb("-s",serial,"install","--no-incremental","-r","-g","tools/out/position/position.apk");
            if (!installed.Contains("Success")) throw new IOException("Companion installation failed.");
        }
        await Shell($"umask 077; mkdir -p {Local} {PositionDir} && chmod 700 {Local} {PositionDir}");
        foreach (var (file,name) in new[] {("tools/out/configtool/configtool.jar","bridge.jar"),("tools/position/session.sh","session.sh")}) {
            await Adb("-s",serial,"push",file,$"{Local}/{name}.new");
            await Shell($"cd {Local} && chmod 600 {name}.new && mv {name}.new {name} && " +
                $"if [ -d {Remote} ]; then cp {name} {Remote}/{name}.new && mv {Remote}/{name}.new {Remote}/{name}; fi");
        }
        var limits = device.Position?.Limits ?? defaults;
        await Shell($"cd {PositionDir} && umask 077 && if [ ! -f choice ]; then echo 1 {limits.Wire} > choice; fi");
        await Shell("am start -n dev.inputdock.position/.Dashboard");
        await Activate(serial);
        Directory.CreateDirectory(Path.GetDirectoryName(Provisioned)!);
        File.WriteAllText(Provisioned,serial);
        return "Headset dashboard ready. USB can be disconnected.";
    }

    static async Task<bool> PreviousBoot(string serial) =>
        (await Adb("-s",serial,"shell",$"if [ -s {PositionDir}/session.boot ]; then " +
            $"if [ \"$(cat {PositionDir}/session.boot)\" != \"$(cat /proc/sys/kernel/random/boot_id)\" ]; then echo previous; fi; fi")).Trim() == "previous";

    static async Task Activate(string serial)
    {
        string lease = Guid.NewGuid().ToString("N");
        await Adb("-s",serial,"shell",$"cd {Local} && umask 077 && echo {lease} > lease && " +
            "cat /proc/sys/kernel/random/boot_id > active.boot && " +
            $"(CLASSPATH={Local}/bridge.jar nohup setsid app_process /system/bin dev.inputdock.configtool.Headset {lease} </dev/null > log 2>&1 &)");
        for (int i=0;i<20;i++) {
            await Task.Delay(400);
            var state = await Adb("-s",serial,"shell",PanelStatus);
            if (!state.Contains("connected=true") || !state.Contains(lease)) continue;
            var live = await ReadUsb(serial);
            if (state.Contains("enabled=true") ? live.Position != null : !live.SessionFile)
                return;
        }
        throw new IOException("Headset control did not confirm startup. Check the local helper log.");
    }

    // Only a previously provisioned USB headset can be reactivated. A live
    // helper needs neither PC polling nor the Wi-Fi listener to stay running.
    public static async Task<bool> RestoreHeadset(string? pinned)
    {
        if (!File.Exists(Provisioned)) return false;
        var serial = File.ReadAllText(Provisioned).Trim();
        if (string.IsNullOrWhiteSpace(serial) || serial.Contains(':') || (pinned != null && serial != pinned)) return false;
        var state = await Adb("-s",serial,"shell",$"if [ -f {Local}/bridge.jar ] && [ -f {Local}/session.sh ]; then {PanelStatus}; fi");
        if (!state.Contains("connected=false")) return false;
        var device = await ReadUsb(serial);
        bool reboot = (device.SessionFile && await PreviousBoot(serial)) ||
            (await Adb("-s",serial,"shell",$"cd {Local} && if [ -s active.boot ] && " +
                "[ \"$(cat active.boot)\" != \"$(cat /proc/sys/kernel/random/boot_id)\" ]; then echo previous; fi")).Trim() == "previous";
        if (!device.Supported || device.Policy == "" ||
            (device.SessionFile && device.Position is not { Timed:false } && !reboot)) return false;
        await Activate(serial);
        // The per-boot Wi-Fi listener has exited. Allow USB monitoring while
        // the user chooses when to pair again on a trusted network.
        if (reboot && Wifi?.Serial == serial) {
            Wifi = null;
            if (File.Exists(Saved)) File.Delete(Saved);
        }
        return true;
    }
}
