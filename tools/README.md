# Build and test Input Lab

Run the commands below in PowerShell from the repository root. The
[main guide](../README.md) covers setup, behavior and troubleshooting.

## Build from source

Use Windows x64 with the .NET 9 SDK and Desktop Runtime, Node.js 24, JDK 21,
Android SDK Platform-Tools, Android platform 35, Build Tools 37.0.0 and
Zig 0.13.0. Set `ANDROID_HOME` to the SDK directory or use the default
under `%LOCALAPPDATA%\Android\Sdk`. The build accepts a Zig executable
via `-Zig`. The example uses `uv` to install Zig locally.

Connect an authorized B3110 running PICO OS 6.3.3. The ARM64 build links
against two libraries from your own device. Keep those files private.
Only the project's native reader is packaged in the APK.

~~~powershell
New-Item -ItemType Directory -Force firmware/pose
adb pull /system_ext/lib64/libtrackingclient.pxr.so firmware/pose/
adb pull /system_ext/lib64/libpxrcontrollerclient.pxr.so firmware/pose/
uv pip install --target tools/out/native-build ziglang==0.13.0
./tools/Build-Position.ps1
./tools/Build-ConfigTool.ps1
./desktop/Build.ps1
~~~

The Android build prompts for a keystore password. On first use it creates
`tools/out/position/debug.p12`. Use the same password to sign the APK.
For automation, inject `INPUTLAB_STORE_PASSWORD` into the build process
from a private secret store. Use `-KeyStore` with a dedicated single-key
PKCS12 file for distribution. Back it up outside the checkout and retain
the same signer across updates. Close the desktop app before rebuilding it.

The outputs are `InputLab.exe`, `tools/out/position/position.apk` and
`tools/out/configtool/configtool.jar`. Launch the Windows app and select
**Install / start**. Installing only the APK leaves the shell helper inactive.

## Offline tests

These tests require Node.js and a JDK. They use synthetic poses and relative
touch timings and have no device dependency.

~~~powershell
node --check tools/input-mode.mjs
node --test tools/input-policy.test.mjs
javac --release 11 -d tools/out/tests tools/Proximity.java tools/ProximityTest.java tools/position/PoseDistance.java
java -cp tools/out/tests dev.inputdock.configtool.ProximityTest
~~~

## Release checklist

1. Review the staged diff and run `node scripts/check-release.mjs`.
   It checks index contents, including files staged with force. Scan the
   full history separately with `gitleaks git --redact .`.
2. Build in a clean checkout and run the offline tests. Use a dedicated
   signing key if distributing the APK. Run `./scripts/Package.ps1` to
   write `dist/InputLab-win-x64.zip` and print its SHA-256 hash.
3. Inspect the ZIP contents and run `gitleaks dir --redact --max-archive-depth 3 dist`.
   Only the application, runtime scripts, helper JAR, signed APK, license
   and documentation should be present. Never archive the working directory.
4. Extract the ZIP in a fresh folder. On supported hardware, test install,
   Position On and Off, pickup, release and Wi-Fi reconnect. Check that
   Off restores Automatic and the original simultaneous tracking setting.
   Review [security guidance](../SECURITY.md) before publishing.

## USB command line

Use one authorized device or set `ANDROID_SERIAL`. Run one session at
a time. The PC app can also monitor a session started by the CLI.

| Command after `node tools/input-mode.mjs` | Purpose |
| --- | --- |
| `position-on 14 20 30` | Start continuous Position with three thresholds in cm. |
| `position-status` | Read the latest event, including the last result after stop. |
| `position-off` | Stop Position and confirm Automatic. |
| `position 120 14 20 30` | Monitor a timed Position session for up to 120 seconds. |
| `position-start 120 14` | Start a timed session and exit after the first reading. |
| `position-stop` | End a timed session and restore its starting policy. |
| `hands 30`, `controllers 15`, `auto 30` | Temporarily select the given policy. |
| `touch 60`, `touch-replay` | Listen for new touch edges or replay three trigger touches. |
| `dock 120` | Read two holder occupancy bits from standard input. |
| `reset` | Set Automatic when all sessions have ended. |

Timed tests restore the starting policy at timeout or normal exit. Test
sessions other than Position need a PC heartbeat. A lost connection or
forced exit can interrupt cleanup. Check the live policy on reconnect.
For a read-only monitor, run `./Inspect-PicoInput.ps1 -LiveOnly -WatchSeconds 30`
from a source checkout. Its optional inventory mode can contain private data.

### Dock and touch

Send one line per second or faster. Use two digits, left first. A 1
means occupied. Both occupied (`11`) requests Hands. Any empty holder
requests Controllers. The client debounces for 120 ms and restores the
starting policy after 2.5 seconds of silence. EOF ends the test. Flush
each line and keep the stream open.

Touch uses new controller contact log events, with a 60 ms press delay
and 350 ms release delay. It can miss held contacts and depends on firmware
logging. Replay uses relative timing only. Both affect the actual policy.

## Implementation notes

The PC uses ADB or a USB-paired TLS listener. `Headset.java` handles the
local dashboard independently through provider pipes. `ConfigTool.java`
runs the switching loop and verifies writes. `Proximity.java` owns the
two-sided policy. `PoseDistance.java` validates timestamps, hand range
and controller confidence before measuring separation.

The dashboard and PC share one session. The headset stores confirmed
continuous mode and distances in `/data/local/tmp/inputlab-position/choice`.
Timed sessions leave these preferences alone. A different boot ID marks
a previous Position session as stale. The helper records a pending restore
before enabling simultaneous tracking and clears it after cleanup.

`sys_tracking_hand_enable` values are 0 for Controllers, 1 for Automatic
and 2 for Hands. The active input codes use 1 for Hands and 2 for Controllers.
`restored 1 0` means Automatic with simultaneous tracking disabled. Inspect
the initial `start` record and the final result if restoration is uncertain.
The most recent session log stays on the device until the next session.

## Removal

Turn Position off and confirm Automatic. Disable Wi-Fi, close Input Lab
and remove `.inputlab/headset.txt` on the PC to disable future reactivation.
Reboot the headset with USB disconnected to stop the local helper. Then
use Android's uninstall UI or `adb uninstall dev.inputdock.position`.
The shell helper's local files under `/data/local/tmp/inputlab-local`,
`inputlab-position` and `inputlab-wifi` are separate from Android app data.
