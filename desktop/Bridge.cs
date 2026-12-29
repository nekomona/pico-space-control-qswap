using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace InputLab;

// Millimetres in the headset protocol. The desktop controls display centimetres.
internal record Distances(int Pickup, int Drop, int Instant)
{
    public static readonly Distances Defaults = new(140,200,300);
    public bool Valid => Pickup is >= 50 and <= 300 && Pickup % 10 == 0 &&
        Drop > Pickup && Drop <= 600 && Drop % 10 == 0 && Instant > Drop && Instant <= 1200 && Instant % 5 == 0;
    public string Wire => $"{Pickup} {Drop} {Instant}";
    public string Summary => $"{Pickup/10} / {Drop/10} / {Instant/10.0:0.#} cm";
}

internal record PositionReading(string Left, string Right, string Reason, int Near, bool Timed,
    string LeftConfidence, string RightConfidence, Distances? Limits);

internal record Snapshot(string Serial, string Model, string Version, string Policy,
    string Input, string Interaction, string Left, string Right, string State,
    bool SessionFile, PositionReading? Position, bool SupportsInstantDrop)
{
    public bool Supported => Model == "B3110" && Version == "6.3.3";
}

internal static partial class Bridge
{
    private const string Tool = "tools/input-mode.mjs";
    private static readonly string Root = Locate();
    static string DistancesPath => Path.Combine(Root,".inputlab","distances.txt");
    public static Distances LoadDistances()
    {
        try {
            if (File.Exists(DistancesPath)) {
                var values = File.ReadAllText(DistancesPath).Split(' ');
                if (values.Length == 3 && int.TryParse(values[0],out int n) && int.TryParse(values[1],out int d) &&
                    int.TryParse(values[2],out int i) && new Distances(n,d,i) is { Valid:true } saved) return saved;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {}
        return Distances.Defaults;
    }
    public static void SaveDistances(Distances limits)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DistancesPath)!);
        File.WriteAllText(DistancesPath,limits.Wire);
    }
    static string Locate()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, Tool))) return dir.FullName;
        return AppContext.BaseDirectory;
    }

    static ProcessStartInfo Command(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    static async Task<string> Adb(params string[] args)
    {
        using var proc = Process.Start(Command("adb", args))!;
        var output = proc.StandardOutput.ReadToEndAsync();
        var errors = proc.StandardError.ReadToEndAsync();
        using var timer = new CancellationTokenSource(args.Contains("install") ? 30000 : 5000);
        try { await proc.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException) {
            if (!proc.HasExited) proc.Kill();
            throw new IOException("ADB timed out. Check the USB connection.");
        }
        if (proc.ExitCode != 0) throw new IOException((await errors).Trim());
        return await output;
    }

    public static async Task<Snapshot> Read(string? pinned)
    {
        if (Wifi is not {} wifi) return await ReadUsb(pinned);
        if (pinned != null && pinned != wifi.Serial) throw new IOException("Device changed.");
        return Parse(wifi.Serial, await wifi.Request("snapshot"));
    }

    static async Task<Snapshot> ReadUsb(string? pinned)
    {
        var devices = (await Adb("devices")).Split('\n')
            .Select(line => line.Trim().Split('\t')).Where(parts => parts.Length == 2).ToList();
        var target = pinned ?? Environment.GetEnvironmentVariable("ANDROID_SERIAL");
        if (!string.IsNullOrWhiteSpace(target)) devices.RemoveAll(parts => parts[0] != target);
        if (devices.Count == 0) throw new IOException("Connect the headset and enable USB debugging.");
        if (devices.Count > 1) throw new IOException("Connect one headset or set ANDROID_SERIAL.");
        var serial = devices[0][0];
        if (devices[0][1] != "device") throw new IOException(devices[0][1] == "unauthorized"
            ? "Accept the USB debugging prompt on the headset." : "Device offline. Reconnect USB.");
        string script = File.ReadAllText(Path.Combine(Root,"tools/position/snapshot.sh")).Replace("\r","");
        return Parse(serial,await Adb("-s",serial,"shell",script));
    }

    internal static Snapshot Parse(string serial, string output)
    {
        string Field(string pattern, int group = 1) => Regex.Match(output, pattern).Groups[group].Value;
        const string ports = @"Controller connection status:\s*(\d+)\s+(\d+)";
        bool session = output.Contains("session=1");
        PositionReading? position = null;
        // A completed test's events file survives exit. Require a current
        // session and recent headset timestamps before reporting Position on.
        var pose = Regex.Match(output, @"(?m)^pose [012] [02] (-?\d+) (-?\d+) ([a-z-]+) (\d+) (\d+) (\d+)(?: (-?\d+) (-?\d+)(?: (\d+) (\d+))?)?\r?$");
        if (session && pose.Success && long.TryParse(Field(@"uptime=(\d+)"), out var uptime) &&
            long.TryParse(pose.Groups[4].Value,out var sent) && uptime - sent / 1000 is >= 0 and <= 3 &&
            int.TryParse(pose.Groups[5].Value,out int near) && near is >= 50 and <= 300)
            position = new(pose.Groups[1].Value,pose.Groups[2].Value,pose.Groups[3].Value,
                near / 10, pose.Groups[6].Value != "0",pose.Groups[7].Value,pose.Groups[8].Value,
                int.TryParse(pose.Groups[9].Value,out var drop) && int.TryParse(pose.Groups[10].Value,out var instant) &&
                new Distances(near,drop,instant) is { Valid:true } limits ? limits : null);
        return new(serial, Field(@"model=(\S+)"), Field(@"version=(\S+)"),
            Field("sys_tracking_hand_enable\",\"keyValue\":\"([012])"),
            Field(@"input device (\d+)"), Field(@"ui=(\d+)"), Field(ports), Field(ports, 2),
            Field(@"system state ([^,]+)"),session,position,Wifi == null || output.Contains("instantDrop=1"));
    }

    public static Process Launch(string serial, string policy, int? argument = null, Distances? limits = null)
    {
        if (!File.Exists(Path.Combine(Root, Tool)) ||
            !File.Exists(Path.Combine(Root, "tools/out/configtool/configtool.jar")))
            throw new IOException("Missing tools or configtool.jar. See README.md for build steps.");
        var start = Command("node", Tool, policy);
        if (argument.HasValue) start.ArgumentList.Add(argument.Value.ToString());
        if (limits != null)
            foreach (int mm in new[]{limits.Pickup,limits.Drop,limits.Instant})
                start.ArgumentList.Add((mm / 10m).ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Environment["ANDROID_SERIAL"] = serial;
        if (Wifi is {} wifi) {
            if (serial != wifi.Serial) throw new IOException("Device changed.");
            start.Environment["INPUT_LAB_WIFI"] = System.Text.Json.JsonSerializer.Serialize(wifi);
        } else start.Environment.Remove("INPUT_LAB_WIFI");
        start.Environment["INPUT_LAB_CONTROL"] = "1";
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        return Process.Start(start)!;
    }

    public static async Task<Snapshot> Tune(string serial, Distances limits)
    {
        if (!limits.Valid) throw new IOException("Invalid distances.");
        if (Wifi is {} wifi) {
            if (serial != wifi.Serial) throw new IOException("Device changed.");
            await wifi.Request("limits " + limits.Wire);
        } else {
            await Adb("-s",serial,"shell","cd /data/local/tmp/inputlab-position && " +
                "test -f /data/local/tmp/inputdock-session.jar && " +
                $"echo {limits.Wire} > limits.usb && mv limits.usb limits");
        }
        for (int i = 0; i < 6; i++) {
            await Task.Delay(120);
            var state = await Read(serial);
            if (state.Position?.Limits == limits) return state;
            if (!state.SessionFile) break;
        }
        throw new IOException("The headset did not confirm the new distances.");
    }

    public static async Task SetPosition(string serial, bool enable, Distances limits)
    {
        if (enable && !limits.Valid) throw new IOException("Invalid distances.");
        if (Wifi is {} wifi) {
            if (serial != wifi.Serial) throw new IOException("Device changed.");
            await wifi.Request(enable ? "on " + limits.Wire : "off");
            return;
        }
        using var proc = Launch(serial, enable ? "position-on" : "position-off", limits: enable ? limits : null);
        var errors = proc.StandardError.ReadToEndAsync();
        var messages = proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode == 0) return;
        var lines = (await errors).Split('\n',StringSplitOptions.TrimEntries);
        throw new IOException(lines.FirstOrDefault(l => l.StartsWith("Error:")) ??
            (await messages).Trim().Split('\n').LastOrDefault(l => l.Length > 0) ??
            "Position command failed. Check ADB and the headset.");
    }
}
