# Security and privacy

Use Input Lab on your own development headset and an authorized PC.
The local helper runs as Android shell. Its dashboard interface accepts
Position On and Off through a shell-only content provider. The companion
APK has no Internet permission. The separate optional Wi-Fi process can
read status, control Position, change distances and run tests.

## Pairing

Pair over USB on a trusted network. The PC pins the headset certificate
and stores the client credential with Windows current-user data protection.
Network ADB stays disabled. The headset Wi-Fi listener ends at reboot or
after eight hours without authenticated requests. Use **Wi-Fi off** to
end access early. If credentials may have been exposed, disable the link,
reboot the headset and pair again over USB.

## Keep private

- The PC's `.inputlab/` folder includes encrypted pairing data, the headset
  serial and saved preferences. Removing `.inputlab/headset.txt` with the
  PC app closed disables automatic USB reactivation.
- Keep keystores, signing passwords, build directories, firmware, raw
  tracking captures, screenshots and diagnostic logs out of Git and release
  packages. Keep an offline backup of any signing key used for distribution.
- Before submitting an issue, remove device identifiers, network details,
  pairing data, user paths, controller traces and account information.
  Include the model, OS version, steps and observed behavior instead.

Report a suspected vulnerability privately to the maintainer. Use GitHub's
private vulnerability reporting feature when enabled. Avoid public reports
containing secrets. If no private channel is listed, request one without
posting sensitive details.
