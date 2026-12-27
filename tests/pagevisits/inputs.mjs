// What the page makes of input: its own listeners, without a window or a device. README.md says how to run it.
import { readFileSync } from 'node:fs';
const page = readFileSync(new URL('../../src/host/web/page.js', import.meta.url), 'utf8');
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

// The last input can follow compositionend. A fresh keystroke can then type the very same letter.
{
  const events = new Map(), letters = [];
  const writer = { value: '', addEventListener: (name, fn) => events.set(name, fn) };
  const code = between('const write_text =', 'const write_at =');
  Function('writer', 'tell', 'sorts', 'begins', 'moves', 'TextEncoder', code)(
    writer, (sort, way, id) => { if (sort === 6) letters.push(id); }, { text: 6, compose: 7 }, 0, 1, TextEncoder);
  events.get('compositionstart')();
  writer.value = 'é';
  events.get('input')({ data: 'é', isComposing: true });
  events.get('compositionend')({ data: 'é' });
  events.get('input')({ data: 'é', isComposing: false, inputType: 'insertText' });
  if (String.fromCodePoint(...letters) !== 'é') throw Error('committed the composition twice');
  writer.value = 'é';
  events.get('input')({ data: 'é', inputType: 'insertText' });
  if (String.fromCodePoint(...letters) !== 'éé') throw Error('lost a repeated letter');
}
