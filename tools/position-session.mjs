import { createInterface } from 'node:readline';
import { setTimeout as wait } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const dir = '/data/local/tmp/inputlab-position';
const script = fileURLToPath(new URL('./position/session.sh',import.meta.url));
const apk = fileURLToPath(new URL('./out/position/position.apk',import.meta.url));

export async function positionSession({adb, jar, remote, seconds, near, drop, instant, policy, name, log, supervised}) {
  const shell = command => adb('shell', command);
  // app_process reports restoration just before it exits. Wait for the shell's
  // cleanup trap too, so the next test can acquire the shared session file.
  const status = () => shell('cd ' + dir + ' && row=$(tail -n 1 events) && ' +
    'case "$row" in restored*) if [ -e ' + remote + ' ]; then echo cleanup; else echo "$row"; fi;; ' +
    '*) echo "$row";; esac');
  const stop = () => shell('touch ' + dir + '/stop');
  if (policy === 'position-status') return log(status());
  if (policy === 'position-stop' || policy === 'position-off') {
    if (!status().startsWith('pose ') || shell('if [ -e ' + remote + ' ]; then echo busy; fi') !== 'busy')
      throw new Error('No running position session');
    // Publish the complete marker at once. An empty marker means timed restore.
    if (policy === 'position-off') shell('cd ' + dir + ' && echo auto > stop.tmp && mv stop.tmp stop');
    else stop();
    for (let i=0; i<20; i++) {
      await wait(200);
      const row = status();
      if (row.startsWith('error')) throw new Error(row);
      if (row.startsWith('restored ')) {
        if (policy === 'position-off' && !row.startsWith('restored 1 '))
          throw new Error('Automatic mode was not confirmed. Check the system policy.');
        return log(row);
      }
    }
    throw new Error('Restore unconfirmed. Check position-status.');
  }
  if (!Number.isInteger(near) || near < 5 || near > 30) throw new Error('Enter 5–30 cm');
  if (!Number.isInteger(drop) || drop <= near || drop > 60 || !Number.isInteger(instant*2) ||
      instant <= drop || instant > 120) throw new Error('Expected pickup < drop (up to 60 cm) < instant drop (up to 120 cm)');
  const version = shell('dumpsys package dev.inputdock.position | grep versionCode || true');
  if (!/versionCode=5\b/.test(version)) {
    log('Installing Input Lab Position v5 with Hand Tracking permission');
    if (!adb('install','--no-incremental','-r','-g',apk).includes('Success')) throw new Error('Install failed');
  }
  shell('umask 077; mkdir -p ' + dir + ' && cd ' + dir + ' && rm -f stop && : > events');
  adb('push',script,dir+'/session.sh');
  adb('push',jar,remote);
  // The headset owns cleanup after launch. USB loss must not end this process.
  shell('cd ' + dir + ' && (nohup setsid sh session.sh ' + seconds + ' ' + (near*10) + ' ' + (drop*10) + ' ' + (instant*10) +
    ' </dev/null >> events 2>&1 &)');
  let controls, stopRequested = false, stopSent = false, initial, last, offline = false;
  const requestStop = () => { stopRequested = true; };
  process.on('SIGINT',requestStop);
  process.on('SIGTERM',requestStop);
  if (supervised) {
    controls = createInterface({input:process.stdin});
    controls.on('line',line => { if (line.trim() === 'stop') requestStop(); });
    controls.on('close',requestStop);
  }
  const started = Date.now();
  let deadline = started + 12000;
  try {
    while (Date.now() < deadline) {
      let row;
      try {
        if (stopRequested && !stopSent) { stop(); stopSent = true; }
        row = status();
        if (offline) log('Headset reconnected');
        offline = false;
      } catch {
        if (!offline) log('ADB disconnected. Reconnect to check Position status.');
        offline = true;
        if (stopRequested) break;
        await wait(900);
        continue;
      }
      const [kind, original, setting, left, right, reason] = row.split(' ');
      if (kind === 'error') throw new Error(row);
      if (kind === 'restored') {
        if (initial && initial !== original) {
          // Home can explicitly turn a monitored timed session off.
          if (original !== '1') throw new Error('Unexpected final policy');
          log('Position turned off. PICO OS Automatic confirmed.');
        }
        log('final setting ' + name(original));
        log('Simultaneous tracking restored to ' + setting);
        return;
      }
      if (kind === 'pose') {
        if (!initial) {
          initial = original;
          if (policy === 'position-on') {
            log('Position enabled on headset. Pickup ' + near + ' cm, drop ' + drop + ' cm, instant above ' + instant + ' cm');
            return;
          }
          deadline = Date.now() + seconds*1000 + 5000;
          log('original ' + name(initial) + ', position for up to ' + seconds + 's');
          log('Running on headset. USB can be disconnected now.');
          if (policy === 'position-start') return;
        }
        if (setting !== last) {
          if (reason && reason !== 'startup') log('Position switch   ·   ' + reason.replace('-', ' '));
          log('confirmed setting ' + name(setting));
        }
        last = setting;
        log('distance ' + left + ' ' + right);
      }
      await wait(220);
    }
    if (offline) {
      log('Disconnected. Reconnect and run position-status to verify the final settings.');
      process.exitCode = 3;
      return;
    }
    stop();
    throw new Error('Position reader timed out. Check the installed APK and position-status.');
  } finally {
    controls?.close();
    if (supervised) process.stdin.destroy();
    process.off('SIGINT',requestStop);
    process.off('SIGTERM',requestStop);
  }
}
