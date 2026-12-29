// Values of sys_tracking_hand_enable, distinct from the active device codes.
export const modes = { controllers: '0', auto: '1', hands: '2' };

// Relative milliseconds from the first touch. No device log is needed.
export const triggerReplay = [0, 623, 6734, 7967, 9111, 10534].map((offset, index) => ({
  offset,
  line: 'activemonitor touchedge key=LTriggerTouch action=' + (index % 2 ? 'release' : 'press')
}));

export function dockMode(line) {
  if (!/^[01]{2}$/.test(line)) throw new Error('Expected two dock bits, left then right');
  return line === '11' ? modes.hands : modes.controllers;
}

// Use named press/release events even when the OS ignores touches for activation.
// A change in the reported bit mask can involve more than one control.
export function touchMode(held, line) {
  const edge = /activemonitor touchedge key=(\w+Touch) action=(press|release)\b/.exec(line);
  if (!edge) return;
  if (edge[2] === 'press') held.add(edge[1]);
  else held.delete(edge[1]);
  return held.size ? modes.controllers : modes.hands;
}
