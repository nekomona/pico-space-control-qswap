using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InputLab;

internal record Pairing(string Serial, string Host, int Port, string Pin, string Token)
{
    // The certificate and client secret are provisioned through authorized USB.
    // Accept only the exact certificate for this pairing, even on a new network.
    public async Task<string> Request(string command)
    {
        using var timeout = new CancellationTokenSource(command == "snapshot" ? 3500 : 12000);
        var ct = timeout.Token;
        using var client = new TcpClient();
        try {
            await client.ConnectAsync(IPAddress.Parse(Host),Port,ct);
            using var stream = new SslStream(client.GetStream(),false,(_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == Pin);
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = Host }, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(Token + "\n" + command + "\n"),ct);
            using var reader = new StreamReader(stream);
            var result = new StringBuilder();
            while (await reader.ReadLineAsync(ct) is string row) {
                if (row == "ok") return result.ToString();
                if (row.StartsWith("error ")) throw new IOException(row[6..]);
                result.AppendLine(row);
            }
            throw new IOException("The Wi-Fi session ended. Pair again over USB.");
        } catch (OperationCanceledException) { throw new IOException("Wi-Fi timed out. Check the network or pair again."); }
        catch (SocketException) { throw new IOException("Headset unavailable on Wi-Fi. Check the network or pair again."); }
    }
}

internal static partial class Bridge
{
    const string Remote = "/data/local/tmp/inputlab-wifi";
    static string Saved => Path.Combine(Root,".inputlab","pairing.bin");
    public static Pairing? Wifi { get; private set; } = LoadPairing();
    static Pairing? LoadPairing()
    {
        try {
            if (!File.Exists(Saved)) return null;
            return JsonSerializer.Deserialize<Pairing>(ProtectedData.Unprotect(File.ReadAllBytes(Saved), null,
                DataProtectionScope.CurrentUser));
        } catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException) {
            return null;
        }
    }

    public static async Task Pair(string serial)
    {
        var usb = await ReadUsb(serial);
        if (!usb.Supported || usb.SessionFile || serial.Contains(':'))
            throw new IOException("Stop active sessions and connect a supported headset over USB.");
        var wlan = await Adb("-s",serial,"shell","ip -4 addr show wlan0");
        if (!IPAddress.TryParse(Regex.Match(wlan,@"inet ([\d.]+)/").Groups[1].Value,out var address))
            throw new IOException("Connect the headset to Wi-Fi first.");
        string host = address.ToString(), lease = Guid.NewGuid().ToString("N");
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Input Lab",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30));
        string data = token + "\n" + Convert.ToBase64String(key.ExportPkcs8PrivateKey()) + "\n" +
            Convert.ToBase64String(cert.RawData) + "\n";
        var apk = await Adb("-s",serial,"shell","dumpsys package dev.inputdock.position | grep versionCode || true");
        if (!Regex.IsMatch(apk,@"versionCode=5\b")) {
            var installed = await Adb("-s",serial,"install","--no-incremental","-r","-g","tools/out/position/position.apk");
            if (!installed.Contains("Success")) throw new IOException("Companion install failed.");
        }
        await Adb("-s",serial,"shell",$"umask 077; mkdir -p {Remote} && chmod 700 {Remote} && echo {lease} > {Remote}/lease");
        await Adb("-s",serial,"push","tools/out/configtool/configtool.jar",Remote+"/bridge.jar");
        foreach (var name in new[]{"session.sh","snapshot.sh"})
            await Adb("-s",serial,"push","tools/position/"+name,Remote+"/"+name);
        // Keep the per-pair key out of command lines, logs and the PC filesystem.
        var boot = Command("adb","-s",serial,"shell","-T",
            $"cd {Remote} && umask 077 && cat > bootstrap && " +
            $"(CLASSPATH={Remote}/bridge.jar nohup setsid app_process /system/bin dev.inputdock.configtool.Wireless {host} {lease} </dev/null > log 2>&1 &)");
        boot.RedirectStandardInput = true;
        boot.StandardInputEncoding = new UTF8Encoding(false);
        using var proc = Process.Start(boot)!;
        using var timeout = new CancellationTokenSource(10000);
        try {
            await proc.StandardInput.WriteAsync(data);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(timeout.Token);
            if (proc.ExitCode != 0) throw new IOException("USB pairing failed.");
            for (int i=0;i<20;i++) {
                await Task.Delay(250);
                var log = await Adb("-s",serial,"shell",$"cat {Remote}/log");
                if (!int.TryParse(Regex.Match(log,@"(?m)^ready (\d+)").Groups[1].Value,out int port)) continue;
                var wifi = new Pairing(serial,host,port,cert.GetCertHashString(HashAlgorithmName.SHA256),token);
                if (!Parse(serial,await wifi.Request("snapshot")).Supported)
                    throw new IOException("Unsupported Wi-Fi device.");
                Directory.CreateDirectory(Path.GetDirectoryName(Saved)!);
                File.WriteAllBytes(Saved,ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(wifi),
                    null,DataProtectionScope.CurrentUser));
                Wifi = wifi;
                return;
            }
            throw new IOException("Wi-Fi startup failed. See the headset's inputlab-wifi/log.");
        } catch {
            if (!proc.HasExited) proc.Kill();
            await Adb("-s",serial,"shell",$"cd {Remote} && rm -f bootstrap lease");
            throw;
        }
    }

    public static async Task DisconnectWifi()
    {
        if (Wifi == null) return;
        try { await Wifi.Request("shutdown"); }
        catch {
            try { await Adb("-s",Wifi.Serial,"shell",$"rm -f {Remote}/lease"); }
            catch { throw new IOException("PC pairing removed. Headset link may stay open until reboot or 8 hours idle."); }
        } finally {
            Wifi = null;
            if (File.Exists(Saved)) File.Delete(Saved);
        }
    }
}
