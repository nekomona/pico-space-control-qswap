using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace InputLab;

public partial class MainWindow : Window
{
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly Stopwatch elapsed = new();
    Snapshot? current;
    string tab = "manual", mode = "hands", problem = "";
    string? serial, original;
    Process? session;
    int duration;
    long nextDock;
    int refreshVersion;
    bool changing, pairing, polling, ready, stopping, resetting, closing, uncertain;
    bool adjusting, editing, applying, installing;
    long nextRestore;
    bool restoring;
    Distances saved = Bridge.LoadDistances();
    Distances Selected => new((int)(Near.Value*10),(int)(NormalDrop.Value*10),(int)(Instant.Value*10));
    bool Busy => session != null;
    bool Valid => int.TryParse(Seconds.Text, out var seconds) && seconds is >= 1 and <= 86400;
    string Bits => (LeftDock.IsChecked == true ? "1" : "0") + (RightDock.IsChecked == true ? "1" : "0");
    Brush Accent => (Brush)FindResource("Accent");
    Brush Dim => (Brush)FindResource("Dim");
    static string Policy(string value) => value switch {
        "0" or "controllers" => "Controllers", "1" or "auto" => "Automatic", "2" or "hands" => "Hands", _ => "—"
    };
    static string Active(string code) => code switch { "1" => "Hands", "2" => "Controllers", _ => "Unknown" };
    static string UI(string code) => code switch {
        "3" => "Gaze & pinch", "4" => "Controllers", "6" => "Mouse", "0" => "Dialog", "" => "—", _ => "Code " + code
    };
    static string Format(int seconds) => (seconds >= 3600 ? $"{seconds / 3600:D2}:" : "") +
        $"{seconds / 60 % 60:D2}:{seconds % 60:D2}";

    public MainWindow()
    {
        InitializeComponent();
        SetSliders(saved);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 8);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 8);
        Closing += OnClosing;
        poll.Tick += Refresh;
        ticker.Tick += Tick;
        Loaded += (_, e) => {
            Describe();
            UpdateButtons();
            Refresh(this, e);
            poll.Start();
            ticker.Start();
        };
    }

    void Log(string type, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var color = type switch {
            "Error" => Brushes.LightSalmon, "Input" => Accent, "Policy" => Brushes.LightSteelBlue,
            "Contact" or "Dock" => Brushes.Khaki, _ => Brushes.LightSkyBlue
        };
        if (Events.Items.Count >= 500) Events.Items.RemoveAt(0);
        Events.Items.Add(new Entry(DateTime.Now.ToString("HH:mm:ss.fff"), type, message, color));
        Feed.ScrollToEnd();
    }

    record Entry(string Time, string Type, string Note, Brush Color);
    void Clear(object sender, RoutedEventArgs e) => Events.Items.Clear();
    async void Copy(object sender, RoutedEventArgs e)
    {
        var data = Events.Items.Cast<Entry>().Select(row => $"{row.Time}\t{row.Type}\t{row.Note}");
        if (Events.Items.Count == 0) return;
        try {
            Clipboard.SetText(string.Join(Environment.NewLine, data));
            CopyText.Text = "Copied";
            await Task.Delay(1400);
            CopyText.Text = "Copy log";
        } catch (Exception ex) { Log("Error", ex.Message); }
    }

    async void Refresh(object? sender, EventArgs e)
    {
        if (polling || closing || changing) return;
        int version = refreshVersion;
        polling = true;
        var previous = current;
        try {
            if (!Busy && !restoring && (current == null || Bridge.Wifi == null) && Environment.TickCount64 >= nextRestore) {
                nextRestore = Environment.TickCount64 + 15000;
                RestoreLocal();
            }
            var snapshot = await Bridge.Read(serial);
            if (version != refreshVersion || serial != null && serial != snapshot.Serial) return;
            current = snapshot;
            bool fresh = previous?.Serial != snapshot.Serial;
            if (fresh) Log("Device", $"{snapshot.Model} connected   ·   PICO OS {snapshot.Version}");
            if (fresh || previous?.Policy != snapshot.Policy)
                Log("Policy", $"System policy   ·   {Policy(snapshot.Policy)}");
            if (fresh || previous?.Input != snapshot.Input || previous?.Interaction != snapshot.Interaction)
                Log("Input", $"{Active(snapshot.Input)}   ·   System UI   {UI(snapshot.Interaction)}");
            if (fresh || previous?.Left != snapshot.Left || previous?.Right != snapshot.Right)
                Log("Device", $"Controllers   ·   {Port("Left", snapshot.Left)}   ·   {Port("Right", snapshot.Right)}");
            if (!changing && !Busy) {
                if (snapshot.Position != null && (fresh || previous?.Position == null))
                    Log("Position", $"On   ·   Pickup {snapshot.Position.Near} cm");
                if (!fresh && previous?.Position != null && snapshot.Position == null && !snapshot.SessionFile)
                    Log("Position", "Off");
                if (snapshot.Position is { Reason: not "startup" } reading &&
                    previous?.Position?.Reason != reading.Reason)
                    Log("Position", "Last switch   ·   " + reading.Reason.Replace('-', ' '));
                if (snapshot.Position is {} pose && pose.LeftConfidence.Length > 0 &&
                    (previous?.Position?.LeftConfidence != pose.LeftConfidence || previous?.Position?.RightConfidence != pose.RightConfidence))
                    Log("Tracking", $"Controller confidence   ·   L {pose.LeftConfidence}   ·   R {pose.RightConfidence}");
            }
            problem = !snapshot.Supported ? "Requires B3110 with PICO OS 6.3.3." :
                snapshot.Policy == "" ? "Cannot read the system policy." : "";
        } catch (Exception ex) {
            if (version != refreshVersion) return;
            current = null;
            problem = ex is Win32Exception ? "ADB unavailable. Add platform-tools to PATH." : ex.Message;
        } finally {
            polling = false;
            Display();
        }
    }

    string? lastProblem;
    static string Port(string hand, string? status) => hand + "  " + (status switch {
        "1" => "Online", "0" => "Offline", _ => "—"
    });

    void Display()
    {
        if (problem != lastProblem && problem.Length != 0) Log("Error", problem);
        lastProblem = problem;
        Connection.Text = current == null ? (Bridge.Wifi == null ? "Waiting for headset" : "Reconnecting Wi-Fi") :
            problem != "" ? "Monitoring only" : Bridge.Wifi == null ? "ADB connected" : "Wi-Fi connected";
        Light.Fill = problem == "" ? Accent : Brushes.SandyBrown;
        Device.Text = problem == "" && current != null ? $"{current.Model}   ·   PICO OS {current.Version}" : problem;
        Device.ToolTip = Bridge.Wifi?.Host ?? current?.Serial ?? problem;
        Sample.Text = current == null ? "—" : DateTime.Now.ToString("HH:mm:ss");
        Artwork.Opacity = current == null ? .4 : 1;
        Input.Text = current == null ? "—" : Active(current.Input);
        Input.ToolTip = current == null ? null : $"Tracking service state  {current.State}";
        Setting.Text = Policy(current?.Policy ?? "");
        Interaction.Text = UI(current?.Interaction ?? "");
        LeftPort.Text = Port("L", current?.Left);
        RightPort.Text = Port("R", current?.Right);
        LeftPort.Foreground = current?.Left == "1" ? Accent : Dim;
        RightPort.Foreground = current?.Right == "1" ? Accent : Dim;
        UpdateButtons();
    }

    async void RestoreLocal()
    {
        restoring = true;
        try {
            if (await Bridge.RestoreHeadset(current?.Serial ?? Bridge.Wifi?.Serial))
                Log("Device","Restored headset controls over USB.");
        } catch (Exception ex) when (ex is IOException or Win32Exception) {
            // An unplugged PC is expected during wireless operation.
        } finally { restoring = false; }
    }

    async void InstallHeadset(object sender, RoutedEventArgs e)
    {
        if (Busy || changing || !InstallButton.IsEnabled) return;
        installing = changing = true;
        refreshVersion++;
        UpdateButtons();
        try {
            var result = await Bridge.InstallHeadset(current?.Serial ?? Bridge.Wifi?.Serial, saved);
            Log("Device",result);
        } catch (Exception ex) {
            Log("Error",ex is Win32Exception ? "Connect USB and install ADB." : ex.Message);
        } finally {
            installing = changing = false;
            UpdateButtons();
            if (closing) Close();
            else Refresh(this,EventArgs.Empty);
        }
    }

    async void ChangeWifi(object sender, RoutedEventArgs e)
    {
        if (Busy || changing || !WifiButton.IsEnabled) return;
        bool connect = Bridge.Wifi == null;
        pairing = changing = true;
        refreshVersion++;
        UpdateButtons();
        try {
            if (connect) await Bridge.Pair(current!.Serial);
            else await Bridge.DisconnectWifi();
            Log("Device",connect ? "Paired over Wi-Fi. You can unplug USB." : "Wi-Fi link disabled. Returning to USB.");
        } catch (Exception ex) { Log("Error",ex.Message); }
        finally {
            pairing = changing = false;
            current = null;
            UpdateButtons();
            if (closing) Close();
            else Refresh(this,EventArgs.Empty);
        }
    }

    void ChoosePage(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool home = sender == HomeTab;
        HomePage.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        TestsPage.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtons();
    }

    void ShowLimits()
    {
        var active = current?.Position;
        var live = active?.Limits;
        var values = live ?? Selected;
        Limits.Text = $"{Near.Value} cm";
        DropLimit.Text = $"{NormalDrop.Value} cm";
        InstantLimit.Text = active is { Limits:null } ? "—" : $"{Instant.Value:0.#} cm";
        PickupRule.Text = $"Touch or press a button within {values.Pickup/10} cm of the matching hand.";
        ReleaseRule.Text = active is { Limits:null } ? $"Keep your hand in view for over 1 second at {active.Near+6} cm or if tracking is lost." :
            $"Keep your hand in view. Beyond {values.Instant/10.0:0.#} cm, switch instantly. At {values.Drop/10} cm or more, or if tracking is lost, wait 1 second.";
        bool legacy = active is { Limits:null } || current?.SupportsInstantDrop == false;
        bool canEdit = !legacy && !changing && !Busy && !closing && (active != null || current?.SessionFile != true);
        Near.IsEnabled = NormalDrop.IsEnabled = Instant.IsEnabled = canEdit;
        ResetLimits.IsEnabled = canEdit && Selected != Distances.Defaults;
        ApplyLimits.IsEnabled = canEdit && (Selected != (live ?? saved) || Selected != saved);
        ApplyLimits.Content = active != null ? "Apply" : "Save";
        LimitNote.Text = applying ? "Applying distances…" : legacy ? "Update the Position helper." :
            live != null && Selected != live ? $"Active   ·   {live.Summary}" :
            active == null && Selected != saved ? "Used when you turn Position on." :
            Instant.Value == NormalDrop.Value * 1.5 ? "Instant drop is 1.5× the drop distance." : "Custom instant drop distance";
    }

    void SetSliders(Distances values)
    {
        adjusting = true;
        Near.Value = values.Pickup / 10;
        NormalDrop.Value = values.Drop / 10;
        Instant.Value = values.Instant / 10.0;
        adjusting = false;
    }

    void DefaultDistances(object sender, RoutedEventArgs e)
    {
        SetSliders(Distances.Defaults);
        editing = Selected != (current?.Position?.Limits ?? saved);
        ShowLimits();
    }

    bool SaveSelection(Distances selection)
    {
        editing = false;
        try {
            Bridge.SaveDistances(selection);
            saved = selection;
            return true;
        } catch (Exception ex) {
            Log("Error","Could not save distances on this PC. " + ex.Message);
            return false;
        }
    }

    async void ApplyDistances(object sender, RoutedEventArgs e)
    {
        if (!ApplyLimits.IsEnabled || changing || Busy) return;
        var selection = Selected;
        bool live = current?.Position != null;
        applying = changing = true;
        refreshVersion++;
        UpdateButtons();
        try {
            if (live) current = await Bridge.Tune(current!.Serial,selection);
            if (SaveSelection(selection) || live)
                Log("Position",(live ? "Applied" : "Saved") + "   ·   Pickup / drop / instant   " + selection.Summary);
        } catch (Exception ex) { Log("Error",ex.Message); }
        finally {
            applying = changing = false;
            Display();
            if (closing) Close();
            else Refresh(this,EventArgs.Empty);
        }
    }

    void DisplayPosition()
    {
        var reading = current?.Position;
        bool on = reading != null;
        bool blocked = current?.SessionFile == true && !on;
        bool supported = current != null && problem.Length == 0;
        PositionSwitch.IsChecked = on;
        PositionSwitch.IsEnabled = supported && !blocked && !Busy && !changing && !closing && (on || current!.SupportsInstantDrop);
        if (!editing && reading != null) {
            int near = reading.Near*10;
            var values = reading.Limits ?? new Distances(near,near+60,(near+60)*3/2);
            if (values != Selected) SetSliders(values);
        }
        ShowLimits();
        PositionState.Text = installing ? "Starting…" : applying ? "Saving…" : pairing ? "Connecting…" : changing ? (on ? "Turning off…" : "Turning on…") :
            !supported ? "Unavailable" : on ? "On" : blocked && !Busy ? "Busy" : "Off";
        PositionState.Foreground = on ? Accent : Dim;
        PositionSummary.Text = changing ? "Waiting for confirmation from the headset…" :
            !supported ? "Connect the headset to check Position mode." :
            Busy ? "A test is running. Stop it on the Tests page to enable Position." :
            blocked ? "Another session or a leftover session file is blocking Position." :
            current?.SupportsInstantDrop == false ? "Turn off Position and Wi-Fi, then pair again over USB to update." :
            reading is { Limits:null } ? "Restart Position to enable distance tuning." :
            on ? (reading!.Timed ? "A timed Position session is running on the headset." :
                "Running on the headset. Off returns control to PICO OS Automatic.") :
            current?.Policy == "1" ? "PICO OS controls input automatically." :
                $"The headset policy is {Policy(current?.Policy ?? "")}. Enable Position to take control.";
        Distance(LeftDistance, LeftRange, reading?.Left, reading?.LeftConfidence);
        Distance(RightDistance, RightRange, reading?.Right, reading?.RightConfidence);
    }

    async void TogglePosition(object sender, RoutedEventArgs e)
    {
        if (current == null || changing || Busy || !PositionSwitch.IsEnabled) return;
        string target = current.Serial;
        bool enable = current.Position == null;
        changing = true;
        refreshVersion++;
        UpdateButtons();
        var selection = Selected;
        Log("Request",enable ? $"Enable Position   ·   {selection.Summary}" : "Disable Position and return control to PICO OS");
        try {
            await Bridge.SetPosition(target,enable,selection);
            var result = await Bridge.Read(target);
            current = result;
            if (enable ? result.Position?.Limits != selection : result.Position != null || result.Policy != "1")
                throw new IOException("Headset state could not be confirmed. Check the system policy.");
            if (enable) SaveSelection(selection);
            uncertain = false;
            Log("Position",enable ? "On   ·   Running on the headset" : "Off   ·   PICO OS Automatic confirmed");
        } catch (Exception ex) {
            Log("Error",ex is Win32Exception ? "Cannot launch Node.js. Check PATH." : ex.Message);
            current = null;
            problem = "Rechecking the headset…";
        } finally {
            changing = false;
            Display();
            if (closing) Close();
            else Refresh(this,EventArgs.Empty);
        }
    }

    void Describe()
    {
        ShowLimits();
        Manual.Visibility = tab == "manual" ? Visibility.Visible : Visibility.Collapsed;
        DockSwitches.Visibility = tab == "dock" ? Visibility.Visible : Visibility.Collapsed;
        Touch.Visibility = tab is "touch" or "touch-replay" ? Visibility.Visible : Visibility.Collapsed;
        LeftDock.Content = LeftDock.IsChecked == true ? "Left   ·   Docked" : "Left   ·   Out";
        RightDock.Content = RightDock.IsChecked == true ? "Right   ·   Docked" : "Right   ·   Out";
        ContactLabel.Text = tab == "touch" ? "LIVE CONTACT" : "RECORDED CONTACT";
        Hint.Text = tab switch {
            "touch" => "Start with fingers clear. Touch a trigger to request controllers. Release all sensed surfaces to return to hands.",
            "touch-replay" => "Replay three recorded trigger touches on the live headset. The test ends after the recording or at the time limit.",
            "dock" => $"Simulated sensors   {Bits}   →   {(Bits == "11" ? "Hands" : "Controllers")}. Both docked selects hands. Take either out to select controllers.",
            _ => (mode switch {
                "auto" => "PICO OS chooses the active input.",
                "hands" => "Keep hand input active during controller motion.",
                _ => "Select controllers even at rest. Connect at least one."
            }) + " Switch modes during a test."
        };
    }

    void ChooseTab(object sender, RoutedEventArgs e)
    {
        tab = (string)((RadioButton)sender).Tag;
        if (!IsLoaded) return;
        Contact.Text = "Waiting for test";
        Describe();
        UpdateButtons();
    }
    void LimitsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || adjusting) return;
        adjusting = true;
        double previousDrop = sender == NormalDrop ? e.OldValue : NormalDrop.Value;
        bool linked = Instant.Value == previousDrop * 1.5;
        if (sender == Near && previousDrop == e.OldValue + 6) NormalDrop.Value = Near.Value + 6;
        NormalDrop.Value = Math.Max(NormalDrop.Value,Near.Value+1);
        if (sender != Instant && linked) Instant.Value = NormalDrop.Value * 1.5;
        Instant.Value = Math.Max(Instant.Value,NormalDrop.Value + 0.5);
        adjusting = false;
        editing = Selected != (current?.Position?.Limits ?? saved);
        ShowLimits();
    }
    void Distance(TextBlock label, TextBlock range, string? value, string? confidence)
    {
        label.ToolTip = string.IsNullOrEmpty(confidence) ? null : "Controller confidence code " + confidence;
        if (!int.TryParse(value, out var mm)) {
            label.Text = "—";
            label.Foreground = Dim;
            range.Text = "";
            return;
        }
        var active = current?.Position?.Limits ?? Selected;
        bool unreliable = confidence is not (null or "" or "1") || mm == -5;
        range.Text = confidence == "2" ? "Fallback" : unreliable ? "Low confidence" : mm < 0 ? "" : mm <= active.Pickup ? "In range" :
            current?.Position?.Limits != null && mm > active.Instant ? "Instant drop" :
            mm >= active.Drop ? "Far" : "Between";
        range.Foreground = unreliable ? Brushes.SandyBrown : mm <= active.Pickup ? Accent : Dim;
        label.Text = mm switch {
            -1 => "No hand", -2 => "Pad lost", -3 => "No data", -4 => "Out of range",
            -5 => "Unreliable", _ => $"{mm / 10.0:0.0} cm"
        };
        label.Foreground = mm < 0 ? Dim : mm <= active.Pickup ? Accent : Brushes.White;
    }
    void ChooseMode(object sender, RoutedEventArgs e)
    {
        mode = (string)((RadioButton)sender).Tag;
        if (!IsLoaded) return;
        Describe();
        if (ready && !stopping) {
            Log("Request", Policy(mode));
            Send(mode);
        }
    }
    void DockChanged(object sender, RoutedEventArgs e)
    {
        Describe();
        if (ready && !stopping) PushDock(true);
    }
    void PushDock(bool announce)
    {
        if (announce) Log("Dock", $"{Bits}   →   {(Bits == "11" ? "Hands" : "Controllers")}");
        Send(Bits);
        nextDock = elapsed.ElapsedMilliseconds + 900;
    }
    void Preset(object sender, RoutedEventArgs e) => Seconds.Text = (string)((Button)sender).Tag;
    void DurationChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateButtons();
    }

    void UpdateButtons()
    {
        DisplayPosition();
        bool usable = current != null && problem == "" && !closing && !changing && !current.SessionFile;
        InstallButton.IsEnabled = !Busy && !changing && !closing && !restoring && current?.Position?.Timed != true;
        InstallButton.Content = installing ? "Starting…" : "Install / start";
        WifiButton.Content = pairing ? "Please wait…" : Bridge.Wifi == null ? "Pair Wi-Fi" : "Wi-Fi off";
        WifiButton.IsEnabled = !Busy && !changing && !closing && (Bridge.Wifi != null || usable);
        WifiButton.ToolTip = Bridge.Wifi == null ? "Connect USB and join the same trusted Wi-Fi network. Stop active sessions first." :
            "Disable wireless monitoring and control. Position keeps running.";
        Tabs.IsEnabled = Durations.IsEnabled = !Busy && !changing;
        Manual.IsEnabled = DockSwitches.IsEnabled = !Busy || ready && !stopping;
        Reset.IsEnabled = !Busy && usable;
        StartTest.IsEnabled = !Busy && usable && Valid;
        StopTest.IsEnabled = Busy && !stopping && !resetting;
        SessionState.Text = !Busy ? (uncertain ? "CHECK POLICY" : "IDLE") :
            resetting ? "RESETTING" : stopping ? "RESTORING" : ready ? "RUNNING" : "STARTING";
        SessionState.Foreground = !Busy && uncertain ? Brushes.LightSalmon : Busy ? Accent : Dim;
        Foot.Foreground = !Busy && (uncertain || !Valid) ? Brushes.LightSalmon : Dim;
        Foot.Text = Busy ? (resetting ? "Applying automatic mode…" : original == null ? "Stay connected." :
            $"Restores {Policy(original)} on exit.") :
            !Valid ? "Enter 1 to 86400 seconds." : uncertain ? "Check the policy before restarting." :
            "Restores the starting policy on exit.";
        if (!Busy) Clock.Text = Valid ? Format(int.Parse(Seconds.Text)) : "—";
        if (!Busy && (changing || current?.Position != null))
            Foot.Text = "Turn off Position on Home to start a test.";
        else if (!Busy && current?.SessionFile == true)
            Foot.Text = "Another session is blocking tests.";
    }

    void Tick(object? sender, EventArgs e)
    {
        if (!ready || stopping) return;
        int remaining = Math.Max(0, duration - (int)elapsed.Elapsed.TotalSeconds);
        Clock.Text = Format(remaining);
        if (remaining == 0) { RequestStop(); return; }
        if (tab == "dock" && elapsed.ElapsedMilliseconds >= nextDock) PushDock(false);
    }

    void Send(string line)
    {
        try { session?.StandardInput.WriteLine(line); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) {
            if (!stopping) Log("Error", "Command channel closed. Checking final setting.");
            stopping = true;
            UpdateButtons();
        }
    }

    void RequestStop()
    {
        if (!Busy || stopping || resetting) return;
        stopping = true;
        Send("stop");
        UpdateButtons();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!Busy && !changing) return;
        closing = true;
        e.Cancel = true;
        RequestStop();
    }

    void Stop(object sender, RoutedEventArgs e) => RequestStop();
    void Begin(object sender, RoutedEventArgs e) => Run(tab == "manual" ? mode : tab);
    void RestoreAuto(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Set the headset to Automatic and keep it there after exit?",
            "Reset system policy", MessageBoxButton.OKCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel) == MessageBoxResult.OK) Run("reset");
    }

    void HandleOutput(string line)
    {
        var text = Regex.Replace(line, @"^\d{4}-\d\d-\d\dT\S+Z ", "");
        if (text.StartsWith("original ")) {
            original = text.Split(' ', ',')[1];
            ready = true;
            elapsed.Restart();
            UpdateButtons();
            Log("Session", $"Started   ·   Original policy   {Policy(original)}   ·   Limit   {duration} s");
            if (tab == "dock" && !stopping) PushDock(true);
            if (tab is "touch" or "touch-replay") Contact.Text = "Listening for contact";
        } else if (text.StartsWith("contact ")) {
            Contact.Text = text[8..] == "released" ? "Released" : text[8..];
            Log("Contact", Contact.Text);
        } else if (text.StartsWith("confirmed setting ")) {
            Log("Confirmed", Policy(text[18..]));
        } else if (text.StartsWith("final setting ")) {
            stopping = true;
            UpdateButtons();
            Log("Final", Policy(text[14..]));
        } else if (!text.StartsWith("Waiting for left/right")) Log("Session", text);
    }

    async void Run(string command)
    {
        if (Busy || changing || current == null || current.SessionFile || problem != "" || closing) return;
        resetting = command == "reset";
        if (!resetting && !Valid) return;
        duration = resetting ? 1 : int.Parse(Seconds.Text);
        serial = current.Serial;
        original = null;
        ready = stopping = false;
        if (tab is "touch" or "touch-replay") Contact.Text = "Waiting for test";
        Log("Request", resetting ? "Reset to automatic" :
            tab == "manual" ? Policy(mode) : tab == "dock" ? "Dock simulator" :
            tab == "touch" ? "Live touch test" : "Recorded touch replay");
        try {
            session = Bridge.Launch(serial, command, duration);
            UpdateButtons();
            var stderr = session.StandardError.ReadToEndAsync();
            while (await session.StandardOutput.ReadLineAsync() is string line) HandleOutput(line);
            await session.WaitForExitAsync();
            string errors = await stderr;
            uncertain = session.ExitCode != 0;
            if (uncertain) {
                var lines = errors.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                foreach (var message in lines.Where(x => !x.StartsWith("at ") && !x.StartsWith("file:") &&
                    !x.StartsWith("Node.js") && !x.StartsWith("throw ") && !x.StartsWith('^')).Take(4))
                    Log("Error", message);
                Log("Error", "Test failed. Check the system policy and connection.");
            } else if (!resetting) Log("Session", $"Restored {Policy(original ?? "")}");
        } catch (Exception ex) {
            uncertain = true;
            Log("Error", ex is Win32Exception ? "Cannot launch Node.js. Check PATH." : ex.Message);
            if (session != null && !session.HasExited) {
                RequestStop();
                await session.WaitForExitAsync();
            }
        } finally {
            session?.Dispose();
            session = null;
            serial = null;
            elapsed.Stop();
            resetting = stopping = ready = false;
            UpdateButtons();
            if (closing) {
                if (uncertain) MessageBox.Show(this, "Restoration could not be confirmed. Reconnect and check the system policy.",
                    "Input Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            } else Refresh(this, EventArgs.Empty);
        }
    }
}
