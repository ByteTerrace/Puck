// Run with node src/host/web/inputtrials.mjs. Exercise the actual page listeners without a window or devices.
import { readFileSync } from 'node:fs';
const page = readFileSync(new URL('./page.js', import.meta.url), 'utf8');
const between = (start, end) => {
  const at = page.indexOf(start), past = page.indexOf(end, at);
  if (at < 0 || past < 0) throw Error('missing page code ' + start);
  return page.slice(at, past);
};

// A browser can reuse an index while the old pad's four-second renewal is pending.
{
  const pads = [], timers = new Set(), events = new Map();
  const code = between('const gamepads =', '// ---- What the player hears');
  const shake = Function('navigator', 'setTimeout', 'clearTimeout', 'addEventListener', 'tell', 'sorts', 'ends',
    code + '\nreturn shake;')(
    { getGamepads: () => pads },
    (fn, ms, ...args) => {
      const timer = () => fn(...args);
      timers.add(timer);
      return timer;
    },
    timer => timers.delete(timer), (name, fn) => events.set(name, fn), () => {}, {}, 2);
  let pulses = 0;
  const pad = () => ({ index: 0, connected: true, vibrationActuator: { playEffect() { pulses++; } } });
  pads[0] = pad();
  shake(0, 255, 0, 0, 0);
  if (pulses !== 1 || timers.size !== 1) throw Error('no initial pulse or renewal');
  events.get('gamepaddisconnected')({ gamepad: pads[0] });
  pads[0] = pad();
  for (const fire of [...timers]) fire();
  if (pulses !== 1) throw Error('renewed a pulse on a different pad');
}
