import test from 'node:test';
import assert from 'node:assert/strict';
import { modes, dockMode, touchMode, triggerReplay } from './input-policy.mjs';
import { positionSession } from './position-session.mjs';

test('Position sends pickup, drop and instant drop in millimetres over USB', async () => {
  const calls = [];
  const options = {
    policy: 'position-on', seconds: 0, near: 15, drop: 23, instant: 37.5,
    remote: '/tmp/session.jar', jar: 'configtool.jar', log() {},
    adb(...args) {
      calls.push(args.join(' '));
      if (args[1].includes('versionCode')) return 'versionCode=5';
      if (args[1].includes('tail -n 1')) return 'pose 1 2 -1 -1 startup 12000 150 0 0 0 230 375';
      return '';
    }
  };
  await positionSession(options);
  assert.ok(calls.some(call => call.includes('sh session.sh 0 150 230 375 ')));
  calls.length = 0;
  for (const invalid of [{drop:15},{instant:23},{instant:37.2},{drop:61},{instant:121}])
    await assert.rejects(positionSession({...options,...invalid}), /Expected pickup/);
  assert.equal(calls.length,0);
});

test('both holders must be occupied to select hands', () => {
  assert.equal(dockMode('11'), modes.hands);
  for (const pair of ['00', '10', '01']) assert.equal(dockMode(pair), modes.controllers);
  for (const bad of ['1', '', '111', '0x', 'hands']) assert.throws(() => dockMode(bad));
});

test('a moving controller alone cannot select controllers', () => {
  const held = new Set();
  const modesSeen = [];
  for (const {line} of triggerReplay) {
    assert.equal(touchMode(held, 'activemonitor poseChanged=1'), undefined);
    modesSeen.push(touchMode(held, line));
  }
  assert.deepEqual(modesSeen, ['0','2','0','2','0','2']);
  assert.equal(held.size, 0);
});

test('release one of two simultaneous contacts, then release the other', () => {
  const held = new Set();
  const edge = (key, action) => touchMode(held, 'activemonitor touchedge key=' + key + ' action=' + action + ' mask=0x0');
  assert.equal(edge('XTouch', 'press'), modes.controllers);
  assert.equal(edge('RTriggerTouch', 'press'), modes.controllers);
  assert.equal(edge('XTouch', 'release'), modes.controllers);
  assert.equal(edge('RTriggerTouch', 'release'), modes.hands);
});
