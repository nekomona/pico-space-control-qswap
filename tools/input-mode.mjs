// Run with Node.js on the PC. Only position tests require the companion APK.
import { execFileSync, spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';
import { once } from 'node:events';
import { connect } from 'node:tls';
import { modes, dockMode, touchMode, triggerReplay } from './input-policy.mjs';
import { positionSession } from './position-session.mjs';

const [policy, duration = '60', ...extra] = process.argv.slice(2);
const continuous = policy === 'position-on';
const seconds = continuous ? 0 : Number(duration);
const near = continuous ? Number(process.argv[3] ?? '14') :
  ['position','position-start'].includes(policy) ? Number(extra.shift() ?? '14') : undefined;
const drop = near === undefined ? undefined : Number(extra.shift() ?? near + 6);
const instant = drop === undefined ? undefined : Number(extra.shift() ?? drop * 1.5);
const supervised = process.env.INPUT_LAB_CONTROL === '1';
if (![...Object.keys(modes), 'touch', 'touch-replay', 'dock', 'reset', 'position', 'position-start', 'position-stop', 'position-status', 'position-on', 'position-off'].includes(policy) ||
    !Number.isInteger(seconds) || (!continuous && seconds < 1) || seconds > 86400 || extra.length) {
  console.error('Usage: node tools/input-mode.mjs hands|controllers|auto|touch|touch-replay|dock|reset|position|position-start|position-stop|position-status [seconds] [pickup cm] [drop cm] [instant cm] or position-on [pickup cm] [drop cm] [instant cm] or position-off');
  process.exit(2);
}

const options = { windowsHide: true, timeout: 10000, encoding: 'utf8' };
const wifi = supervised && process.env.INPUT_LAB_WIFI ? JSON.parse(process.env.INPUT_LAB_WIFI) : null;
delete process.env.INPUT_LAB_WIFI;
const serial = wifi ? wifi.Serial : execFileSync('adb', ['get-serialno'], options).trim();
const adb = (...args) => execFileSync('adb', ['-s', serial, ...args], options).trim();
const start = (...args) => spawn('adb', ['-s', serial, ...args], { windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] });
const jar = fileURLToPath(new URL('./out/configtool/configtool.jar', import.meta.url));
const remote = policy === 'reset' ? '/data/local/tmp/inputdock-reset.jar' : '/data/local/tmp/inputdock-session.jar';
const client = 'CLASSPATH=' + remote + ' app_process /system/bin dev.inputdock.configtool.ConfigTool ';
const name = code => Object.keys(modes).find(k => modes[k] === code);
const log = text => console.log(new Date().toISOString(), text);
if (!wifi) {
  const model = adb('shell', 'getprop', 'ro.product.model');
  const version = adb('shell', 'getprop', 'ro.build.display.id');
  if (model !== 'B3110' || version !== '6.3.3') throw new Error('Tested only on B3110 6.3.3');
  if (!['position-status','position-stop','position-off'].includes(policy) && adb('shell', 'if [ -e /data/local/tmp/inputdock-session.jar ] || [ -e ' + remote + ' ]; then echo busy; fi') === 'busy') {
    throw new Error('Session file already present. Check for another session before removing ' + remote);
  }
}

async function wireless(command) {
  // The self-signed certificate is pinned via USB. Check it before sending
  // credentials or allowing application data into the test loop.
  const socket = connect({host:wifi.Host, port:wifi.Port, rejectUnauthorized:false});
  socket.setTimeout(7500, () => socket.destroy(new Error('Wi-Fi timed out')));
  await once(socket,'secureConnect');
  if (socket.getPeerCertificate().fingerprint256?.replaceAll(':','') !== wifi.Pin) {
    socket.destroy();
    throw new Error('Wi-Fi identity changed. Pair over USB again.');
  }
  socket.write(wifi.Token+'\n'+command+'\n');
  return socket;
}

async function run() {
  const child = wifi ? null : start('shell', '-T', client + 'input-session');
  const socket = wifi ? await wireless(policy === 'touch' ? 'touch' : 'test') : null;
  const input = socket ?? child.stdin;
  const closed = socket ? new Promise(resolve => socket.once('close',failed => resolve([failed ? 1 : 0]))) : once(child,'close');
  const held = new Set();
  const replayTimers = [];
  let logs, lines, controls, heartbeat, deadline, change, stale, last, initial, final, stopping;
  let desired = modes[policy];
  let lastAck = Date.now();
  function stop(error) {
    if (error) {
      console.error(error.message);
      process.exitCode = 1;
    }
    if (stopping) return;
    stopping = true;
    clearInterval(heartbeat);
    for (const timer of [deadline, change, stale, ...replayTimers]) clearTimeout(timer);
    lines?.close();
    controls?.close();
    if (supervised && controls) process.stdin.destroy();
    logs?.kill();
    if (!input.destroyed) {
      if (socket) socket.write('stop\n');
      else input.end('stop\n');
    }
    setTimeout(() => socket ? socket.destroy() : child.kill(), 8000).unref();
  }
  function send() {
    if (stopping || !initial) return;
    if (Date.now() - lastAck > 4500) return stop(new Error('Session stopped acknowledging commands'));
    input.write((desired ?? initial) + '\n');
  }
  function schedule(next, delay) {
    if (stopping) return;
    clearTimeout(change);
    change = setTimeout(() => {
      if (next === desired) return;
      desired = next;
      send();
    }, delay);
  }
  function contact(line) {
    const mode = touchMode(held, line);
    if (mode === undefined) return;
    log('contact ' + ([...held].join('+') || 'released'));
    schedule(mode, held.size ? 60 : 350);
  }
  function listen() {
    if (policy === 'touch-replay') {
      desired = modes.hands;
      for (const {offset, line} of triggerReplay) replayTimers.push(setTimeout(contact, 1000 + offset, line));
      replayTimers.push(setTimeout(stop, 2500 + triggerReplay.at(-1).offset));
    }
    if (policy === 'touch') desired = modes.hands;
    if (policy === 'touch' && !wifi) {
      const since = adb('shell', 'date', '+%s.%3N');
      logs = start('logcat', '-v', 'epoch', '-T', since, '-s', 'InputDeviceManager:I');
      logs.once('close', () => { if (!stopping) stop(new Error('Touch event stream ended')); });
      lines = createInterface({ input: logs.stdout });
      lines.on('line', contact);
    }
    if (policy === 'dock' || supervised) {
      if (policy === 'dock') log('Waiting for left/right dock bits. Send a line every second. 11 means both docked.');
      controls = createInterface({ input: process.stdin });
      let pending;
      controls.on('line', line => {
        if (stopping) return;
        const command = line.trim();
        if (supervised && command === 'stop') return stop();
        if (policy !== 'dock') {
          if (!Object.hasOwn(modes, policy) || !Object.hasOwn(modes, command))
            return stop(new Error('Unexpected session command'));
          desired = modes[command];
          return send();
        }
        try {
          const next = dockMode(command);
          if (pending !== next) schedule(next, 120);
          pending = next;
          clearTimeout(stale);
          stale = setTimeout(() => {
            pending = undefined;
            schedule(initial, 0);
            log('No sensor heartbeat. Returning to original mode.');
          }, 2500);
        } catch (error) { stop(error); }
      });
      controls.on('close', () => stop());
    }
  }
  process.once('SIGINT', () => stop());
  process.once('SIGTERM', () => stop());
  input.on('error', error => { if (!stopping) stop(error); });
  deadline = setTimeout(() => stop(new Error('No response from headset')), 10000);
  createInterface({ input: socket ?? child.stdout }).on('error', stop).on('line', line => {
    if (wifi && policy === 'touch' && line.startsWith('activemonitor ')) return contact(line);
    const [kind, code] = line.split(' ');
    if (kind === 'error') return stop(new Error(line));
    if (!name(code)) return;
    if (kind === 'ready' && !stopping) {
      initial = code;
      log('original ' + name(initial) + ', ' + policy + ' for up to ' + seconds + 's');
      clearTimeout(deadline);
      deadline = setTimeout(() => stop(), seconds * 1000);
      try { listen(); } catch (error) { return stop(error); }
      lastAck = Date.now();
      heartbeat = setInterval(send, 1000);
      send();
    } else if (kind === 'mode') {
      lastAck = Date.now();
      if (last !== code) log('confirmed setting ' + name(code));
      last = code;
    } else if (kind === 'final') {
      final = code;
      log('final setting ' + name(code));
    }
  });
  const [exitCode] = await closed;
  stop();
  if (exitCode !== 0 || !initial || initial !== final) throw new Error('Restore unconfirmed. Check the headset setting.');
}

if (wifi && policy === 'reset') {
  const socket = await wireless('reset');
  let result = '';
  for await (const chunk of socket) result += chunk;
  if (result.trim() !== 'ok') throw new Error(result || 'Reset unconfirmed');
  log('Automatic mode restored');
} else if (wifi) {
  await run();
} else if (policy.startsWith('position')) {
  await positionSession({adb, jar, remote, seconds, near, drop, instant, policy, name, log, supervised});
} else {
  adb('push', jar, remote);
  try {
    if (policy === 'reset') {
      const result = adb('shell', client + 'set sys_tracking_hand_enable 1 system');
      if (!result.includes('result=true') || !result.endsWith('after=1')) throw new Error(result);
      log('Automatic mode restored');
    } else {
      await run();
    }
  } finally {
    adb('shell', 'rm', '-f', remote);
  }
}
