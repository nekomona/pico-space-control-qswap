#if LIVE_TEST
using System.Windows;
using System.Windows.Controls;
using System.IO;

namespace InputLab;

// Opt-in hardware integration test. This build uses the same UI events as a regular session.
public partial class MainWindow
{
    void CheckDistanceUI()
    {
        poll.Stop();
        refreshVersion++;
        problem = "";
        current = Bridge.Parse("sample","model=B3110\nversion=6.3.3\ninstantDrop=1\nsession=1\nuptime=12\n" +
            "pose 1 2 301 300 left-instant-drop 12000 140 0 1 1 200 300\n");
        Display();
        if (Selected != Distances.Defaults || LeftRange.Text != "Instant drop" || RightRange.Text != "Far")
            throw new Exception("Instant drop boundary or readback failed");
        Near.Value = 13;
        if (Selected != new Distances(130,190,285)) throw new Exception("Pickup linkage failed");
        NormalDrop.Value = 23;
        if (Instant.Value != 34.5) throw new Exception("Normal drop linkage failed");
        Instant.Value = 37.5;
        Near.Value = 15;
        Display();
        if (!ApplyLimits.IsEnabled || Selected != new Distances(150,230,375) || LeftRange.Text != "Instant drop")
            throw new Exception("Pending tuning changed live status");
        NormalDrop.Value = 6;
        Instant.Value = 6.5;
        if (!Selected.Valid) throw new Exception("Overlapping thresholds");
        Click(ResetLimits);
        if (Selected != Distances.Defaults) throw new Exception("Defaults failed");
        current = Bridge.Parse("sample","model=B3110\nversion=6.3.3\nsession=1\nuptime=13\n" +
            "pose 1 2 -5 -1 left-low-confidence 13000 140 0 2 3 200 300\n");
        Display();
        if (LeftDistance.Text != "Unreliable" || LeftRange.Text != "Fallback" ||
            RightDistance.Text != "No hand" || RightRange.Text != "Low confidence")
            throw new Exception("Fallback telemetry or missing hand status failed");
        Log("Pass","Distance sliders, pending edits and telemetry");
    }

    internal void PrepareLiveTest()
    {
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Loaded += async (_, _) => {
            try {
                if (Environment.GetCommandLineArgs().Contains("--distance-ui")) {
                    CheckDistanceUI();
                    Close();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--install-headset")) {
                    await Until(() => InstallButton.IsEnabled && current != null, "USB install ready");
                    Click(InstallButton);
                    await Until(() => !changing && Events.Items.Cast<Entry>().Any(e =>
                        e.Note.StartsWith("Headset dashboard ready")), "APK and local dashboard ready",350);
                    Close();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--restore-headset")) {
                    await Until(() => Events.Items.Cast<Entry>().Any(e =>
                        e.Note.StartsWith("Restored headset controls")) && current?.Position is { Timed:false },
                        "Automatic USB recovery with Position on",280);
                    Close();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--status-only")) {
                    await Until(() => current != null || problem != "", "Status check");
                    if (current == null) throw new IOException(problem);
                    Log("Status", $"Instant drop support {current.SupportsInstantDrop}, session active {current.SessionFile}");
                    Close();
                    return;
                }
                await Until(() => PositionSwitch.IsEnabled ||
                    (Environment.GetCommandLineArgs().Contains("--unpair") && WifiButton.IsEnabled), "Ready");
                if (Environment.GetCommandLineArgs().Contains("--pair")) {
                    if (Bridge.Wifi != null || !WifiButton.IsEnabled) throw new Exception("Expected idle USB");
                    Click(WifiButton);
                    await Until(() => Bridge.Wifi != null && !changing && PositionSwitch.IsEnabled, "Wi-Fi paired",300);
                    if (Environment.GetCommandLineArgs().Contains("--pair-only")) { Close(); return; }
                }
                if (Environment.GetCommandLineArgs().Contains("--wifi") && Bridge.Wifi == null)
                    throw new Exception("Expected Wi-Fi");
                if (Environment.GetCommandLineArgs().Contains("--unpair")) {
                    Click(WifiButton);
                    await Until(() => Bridge.Wifi == null && !changing && PositionSwitch.IsEnabled,"USB restored",220);
                    Close();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--restart-position")) {
                    if (current?.Position is not { Timed:false, Limits:{} limits } || limits != Selected)
                        throw new Exception("Expected continuous Position with known distances");
                    for (int i = 1; i <= 3; i++) {
                        Click(PositionSwitch);
                        await Until(() => ReadyForNextTest() && PositionSwitch.IsEnabled &&
                            PositionSwitch.IsChecked == false, $"Cycle {i} Automatic");
                        Click(PositionSwitch);
                        await Until(() => !changing && PositionSwitch.IsChecked == true &&
                            current?.Position is { Timed:false } reading && reading.Limits == limits,
                            $"Cycle {i} Position confirmed on first click");
                        await Task.Delay(4000);
                        var live = await Bridge.Read(current.Serial);
                        if (live.Position?.Limits != limits || live.Policy is not ("0" or "2") ||
                            Events.Items.Cast<Entry>().Any(e => e.Type == "Error"))
                            throw new Exception("Position failed after restart");
                        Log("Pass",$"Cycle {i} fresh telemetry at {limits.Summary}");
                    }
                    Close();
                    return;
                }
                if (current?.Policy != "1") throw new Exception("Expected Automatic before testing");
                if (!HomePage.IsVisible || TestsPage.IsVisible || current.Position != null)
                    throw new Exception("Expected Home with Position off");
                if (Bridge.Wifi is {} wifi && Environment.GetCommandLineArgs().Contains("--loss-test")) {
                    // One mode request followed by a silent connection. The local
                    // watchdog must restore the policy without any PC cleanup.
                    var silent = wifi.Request("test\n2");
                    await Until(() => current?.Policy == "2" && current.SessionFile, "Wi-Fi test active");
                    try { await silent; throw new Exception("Missing heartbeat accepted"); }
                    catch (IOException) {}
                    await Until(ReadyForNextTest,"Wi-Fi timeout restored");
                    Close();
                    return;
                }
                var previous = saved;
                SetSliders(Distances.Defaults);
                Near.Value = 13;
                if (Selected != new Distances(130,190,285)) throw new Exception("Default distances did not follow pickup");
                Click(PositionSwitch);
                await Until(() => !changing && PositionSwitch.IsChecked == true &&
                    current?.Position is { Near: 13, Timed: false, Limits: {Drop:190,Instant:285}, LeftConfidence.Length: > 0, RightConfidence.Length: > 0 } && LeftDistance.Text != "—" &&
                    RightDistance.Text != "—", "Continuous Position on");
                NormalDrop.Value = 23;
                if (Instant.Value != 34.5) throw new Exception("Expected 1.5 times normal drop");
                Instant.Value = 37.5;
                Near.Value = 15;
                await Task.Delay(950);
                if (!ApplyLimits.IsEnabled || Selected != new Distances(150,230,375))
                    throw new Exception("Edited distances did not survive refresh");
                Click(ApplyLimits);
                await Until(() => !changing && current?.Position?.Limits == new Distances(150,230,375),
                    "Live pickup / drop / instant confirmed");
                SetSliders(previous);
                editing = true;
                ShowLimits();
                Click(ApplyLimits);
                await Until(() => !changing && current?.Position?.Limits == previous, "Distances restored");
                TestsTab.IsChecked = true;
                if (!TestsPage.IsVisible || StartTest.IsEnabled || Reset.IsEnabled)
                    throw new Exception("Tests must not compete with Position");
                HomeTab.IsChecked = true;
                Click(PositionSwitch);
                await Until(() => !changing && PositionSwitch.IsChecked == false && current?.Policy == "1" &&
                    StartTest.IsEnabled, "Off to Automatic");
                if (Environment.GetCommandLineArgs().Contains("--position-only")) { Close(); return; }
                TestsTab.IsChecked = true;
                Run("reset");
                await Until(ReadyForNextTest, "Automatic reset");
                Seconds.Text = "0";
                if (StartTest.IsEnabled) throw new Exception("Invalid duration enabled");
                Seconds.Text = "15";
                Click(StartTest);
                await Until(() => ready && current?.Policy == "2", "Hands");
                ((RadioButton)Manual.Children[2]).IsChecked = true;
                await Until(() => current?.Policy == "0", "Controllers");
                Click(StopTest);
                await Until(ReadyForNextTest, "Manual restored");
                ((RadioButton)Tabs.Children[1]).IsChecked = true;
                Seconds.Text = "2";
                Click(StartTest);
                await Until(() => ready && current?.Policy == "2", "Touch listener");
                await Until(ReadyForNextTest, "Timer restored");
                ((RadioButton)Tabs.Children[3]).IsChecked = true;
                Seconds.Text = "25";
                Click(StartTest);
                await Until(() => Contact.Text == "LTriggerTouch", "Replay pressed");
                await Until(() => Contact.Text == "Released", "Replay released");
                await Until(ReadyForNextTest, "Replay restored", 300);
                if (Events.Items.Cast<Entry>().Count(e => e.Type == "Contact" && e.Note == "Released") != 3)
                    throw new Exception("Expected three recorded releases");
                ((RadioButton)Tabs.Children[2]).IsChecked = true;
                Seconds.Text = "15";
                Click(StartTest);
                await Until(() => ready && current?.Policy == "2", "Both docked");
                LeftDock.IsChecked = false;
                Click(LeftDock);
                await Until(() => current?.Policy == "0", "Left removed");
            } catch (Exception ex) {
                Log("Error", ex.Message);
                Environment.ExitCode = 1;
            }
            Close();
        };
        Closed += (_, _) => {
            if (uncertain || Busy) Environment.ExitCode = 1;
            File.WriteAllLines("live-test.log", Events.Items.Cast<Entry>().Select(e => $"{e.Time} {e.Type} {e.Note}"));
        };
    }

    bool ReadyForNextTest() => !Busy && current?.Policy == "1" && !uncertain && StartTest.IsEnabled;
    static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    async Task Until(Func<bool> condition, string step, int attempts = 80)
    {
        for (int tries = 0; tries < attempts && !condition(); tries++) await Task.Delay(100);
        if (!condition()) throw new Exception("Timed out at " + step);
        Log("Pass", step);
    }
}
#endif
