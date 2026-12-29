# Input Lab for PICO Space Pro

Input Lab switches the system input between hands and controllers based on
where your hands are and which buttons you touch. A moving controller in
a pocket can stay inactive while you use your hands.

Tested on **PICO Space Pro B3110 with PICO OS 6.3.3** and **Windows x64**.
This independent, experimental tool uses firmware-specific tracking data
and changes system settings through the authorized Android debug shell.
The two controllers share one policy. An immersive app can choose its own
input or continue drawing a controller.

## Get started

1. Install the .NET 9 Desktop Runtime, Node.js 24 and Android SDK
   Platform-Tools on Windows. Make sure `node` and `adb` are on PATH.
2. For a source checkout, follow the [build guide](tools/README.md#build-from-source).
   For a Windows package, extract the entire ZIP. Keep `InputLab.exe`
   alongside the `tools` folder.
3. Connect one supported headset over USB, enable USB debugging and approve
   this PC on the headset. Run `InputLab.exe` and choose **Install / start**.
   The app installs the companion, grants hand tracking and notification
   permissions, starts the local helper and opens **Input Lab Position**.
4. Wait for **Connected** in the headset. Position defaults to **On** on
   first activation. You can now unplug USB and close the PC app.

**After a reboot**, open Input Lab on the same PC and briefly reconnect USB.
The PC automatically starts the local helper again for the provisioned headset.
If needed, click **Install / start**. The headset remembers the last confirmed
choice and applied distances. When On was saved, a boot notification reminds
you to reconnect. The app alone lacks permission to resume system-wide
switching after cold boot.

## Position mode

The headset dashboard has one switch. It shows the system policy, active input,
tracking quality, distances and last switch. **Off** restores PICO OS Automatic
and the previous simultaneous tracking setting. Closing either window leaves a
continuous session running.

| Action | Default behavior |
| --- | --- |
| Pick up | Touch or press a button within **14 cm** of the matching hand. Hover, motion and a button already held do not qualify. |
| Put down | Keep that hand tracked and in reach for **more than one second** with the controller at least **20 cm** away, lost or unreliable. |
| Move away quickly | A reliable distance **above 30 cm** releases immediately. Exactly 30 cm uses the timer. |

Distances use the hand root and controller origin. A usable hand is 10–120 cm
from the headset. Losing the hand resets the release timer. When both sides
are engaged, both must qualify before the system returns to Hands.

On the tested firmware, hidden controllers sometimes reported near positions
with confidence code 2. The dashboard labels these readings **Fallback**.
Only code 1 can trigger pickup or instant release. This heuristic can miss a
synthetic position reported with code 1.

## PC controls

- **Home** monitors the headset and lets you edit pickup, drop and instant
  drop. Use **Apply** during a session. With Position off, **Save** stores PC
  defaults for the next PC start. Instant drop follows 1.5 times normal drop
  until edited independently.
- **Pair Wi-Fi** enables remote monitoring, tuning and testing. Turn Position
  off, keep USB connected and join the same trusted network. Pair, wait for
  **Wi-Fi connected**, then turn Position back on. Re-pair after reboot, an IP
  change or eight hours of inactivity. **Wi-Fi off** closes the debug link.
- **Tests** contains Manual, Touch, Dock and Replay. Turn Position off first.
  These tests change the real input policy. Stay connected and use
  **Stop & restore** to finish early. See the [CLI and test guide](tools/README.md).

## Troubleshooting

- **Waiting for activation** means a saved choice exists without live
  control. Reconnect USB and use **Install / start**.
- **Another session is active** means a test or helper owns the settings.
  Stop it before starting another. Check `node tools/input-mode.mjs position-status`.
- **Unexpected input after interruption**. Check the headset policy. Once all
  sessions end, use **Tests → Reset to automatic** or
  `node tools/input-mode.mjs reset` to return the selector to Automatic.
- **APK signature mismatch**. Update using the original signing key.
  Uninstalling the old companion removes its Android preferences. Switch
  Position off first and see [removal](tools/README.md#removal).

## Project layout

| Path | Purpose |
| --- | --- |
| `desktop/` | Windows WPF app, USB installer and Wi-Fi client |
| `tools/position/` | Android dashboard, native tracking reader and shell scripts |
| `tools/` | Headset helper, policy, Node CLI and tests |
| `scripts/` | Source checks and Windows packaging |

Read [Security and privacy](SECURITY.md) before sharing diagnostics.
The [MIT license](LICENSE) covers this project's code. Device libraries and
third-party SDKs are supplied separately.
