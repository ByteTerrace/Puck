// Plays Doom in a page, in a Chrome that nobody sees, and has the page's compiler rebuild it while it plays. The README
// beside it has the commands and says what it holds. It takes nothing but node:
//
//     node tests/pagevisits/doom.mjs <puckc> <folder of the page> <data file> [<chrome>] [--wide] [<options of puckc> ...]
//
// The data file is one of Doom, such as `freedoom1.wad`, which is not in the repository. Without one nothing is compared,
// and it ends with 2. `--wide` starts Chrome with the wide arithmetic of 128 bits, which gives the other form of the code.

import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { browse } from './chrome.mjs';

const [,, puckc, folder, data, ...options] = process.argv;
if (!data || data.startsWith('--') || !existsSync(data)) {
  console.log(`not run: ${data ? `there is no data file ${data}` : 'no data file is given'}, so nothing of Doom was played or compared`);
  process.exit(2);
}
const given = options.length !== 0 && !options[0].startsWith('--') ? options.shift() : undefined;
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
const is_wide = options[0] === '--wide' && Boolean(options.shift());
const sleep = time => new Promise(done => setTimeout(done, time));

let failed = 0;
const holds = (what, is_so) => {
  console.log(`${is_so ? 'held' : 'FAIL'}  ${what}`);
  if (!is_so) failed++;
};

// The demo of the data file. A timed demo plays 16 tics in a tick. With `-states` it writes a digest of each tic and draws
// no picture, and without it draws each tic and shows at its end what the game and all pictures came to.
const states_words = '-timedemo demo1 -states', pictures_words = '-timedemo demo1', tics_of_a_tick = 16;
// A level that stands still while nobody moves.
const level_words = '-warp 1 1 -nomonsters';
// What the page and the native run come to lies where no checkout is, for both keep the data file.
const scratch = mkdtempSync(join(tmpdir(), 'doom-visit-'));
const pictures = join(dirname(resolve(folder)), 'doom-pictures');
mkdirSync(pictures, { recursive: true });

// ---- The native run

const source = fileURLToPath(new URL('../../src/temp/pc/000', import.meta.url));
// Plays [words] for [ticks], and returns the lines of `states`, the whole state as text, and what the ticks took.
const run_natively = (name, words, ticks) => {
  const states = join(scratch, `${name}.txt`), out = join(scratch, name);
  const all = ['run', source, '--headless', '--fresh', '--data', `wad=${resolve(data)}`, '--text', `words=${words}`,
    '--ticks', `${ticks}`, '--export', `states=${states}`, '--out', out, ...options];
  const { status, stderr } = spawnSync(puckc, all, { encoding: 'utf8', maxBuffer: 1 << 30, timeout: 600000 });
  if (status !== 0) throw new Error(`\`puckc run\` ends with ${status}: ${stderr?.slice(-2000)}`);
  const root = join(out, 'run', 'doom');
  return {
    lines: existsSync(states) ? readFileSync(states, 'utf8').split('\n').filter(Boolean) : [],
    state: () => readFileSync(join(root, 'state.txt'), 'utf8'),
    took: /\d+ ticks took .*/.exec(readFileSync(join(root, 'log.txt'), 'utf8'))?.[0],
  };
};

// ---- The browser

// For how long nothing may come of a step: the compiler of the page builds the whole game.
const most = 300000;
// What the console of the page held.
const console_said = [];
const heard = (method, params) => {
  if (method === 'Runtime.consoleAPICalled' && ['error', 'warning', 'assert'].includes(params.type)) {
    console_said.push({ level: params.type === 'warning' ? 'warning' : 'error',
      text: params.args.map(one => one.value ?? one.description ?? one.type).join(' ') });
  } else if (method === 'Runtime.exceptionThrown') {
    const { exception, text } = params.exceptionDetails;
    console_said.push({ level: 'error', text: exception?.description ?? text });
  } else if (method === 'Log.entryAdded' && ['error', 'warning'].includes(params.entry.level)) {
    const { level, text, url } = params.entry;
    console_said.push({ level, text: url ? `${text} (${url})` : text });
  }
};
// Every page of `puckc page` has this one, so it is not Doom's: its server says of `panel.css` that it is bytes of no kind,
// and the browser then takes no style from it.
const of_every_page = one => /^Refused to apply style from .*\/panel\.css'.*'application\/octet-stream'/.test(one.text);

const flags = is_wide ? ['--js-flags=--wasm-wide-arithmetic'] : [];
const { home, command, connect, close, until, look } = browse({ puckc, folder, chrome, options, most, under: scratch, flags, heard });
const log = () => look(`[...document.querySelectorAll('[role=log] p')].map(one => one.textContent + '\\n').join('')`);
const question = () => look(`document.querySelector('dialog')?.textContent ?? ''`);

const open = async address => {
  await look('window.was = true');
  await command('Page.navigate', { url: new URL(address, home).href });
  await until('the page', () => look(`!window.was && document.readyState === 'complete'`));
};
const press_play = () => look(`[...document.querySelectorAll('dialog button')].find(one => one.textContent === 'Play').click()`);
// Gives the file to the field of the name `wad`, as a player who chooses it does.
const give_data = async () => {
  await until('the question for data', () => look(`Boolean(document.querySelector('dialog input[type=file][name=wad]'))`));
  const { result } = await command('Runtime.evaluate', { expression: `document.querySelector('dialog input[type=file][name=wad]')` });
  await command('DOM.setFileInputFiles', { files: [resolve(data)], objectId: result.objectId });
};

// What [code], a function of the bytes of a save, finds in the saves that the browser keeps of Doom: the longest of them.
const in_saves = code => look(`new Promise((done, fail) => {
  const ask = indexedDB.open('puck', 1);
  ask.onerror = () => fail(ask.error);
  ask.onsuccess = () => {
    const range = IDBKeyRange.bound('/out/run/doom/saves/', '/out/run/doom/saves/\\uffff');
    const all = ask.result.transaction('files').objectStore('files').getAll(range);
    all.onsuccess = () => {
      ask.result.close();
      let best = [];
      for (const bytes of all.result) {
        if (bytes.length < 100000) continue;
        const found = (${code})(bytes);
        if (found.length > best.length) best = found;
      }
      done(best);
    };
  };
})`);
// The lines of `states`, which the page has of the whole state of the world.
const states_kept = () => in_saves(`bytes => {
  const text = new TextDecoder('latin1').decode(bytes), line = /(\\d+)(?: [0-9a-f]{8}){5}\\n/y, lines = [];
  line.lastIndex = /1(?: [0-9a-f]{8}){5}\\n/.exec(text)?.index ?? text.length;
  for (let found; (found = line.exec(text)) && Number(found[1]) === lines.length + 1;) lines.push(found[0].slice(0, -1));
  return lines;
}`);
// Whether a save has these bytes.
const is_kept = async bytes => (await in_saves(`bytes => {
  const latin = new TextDecoder('latin1'), wanted = latin.decode(Uint8Array.from(atob('${bytes.toString('base64')}'), one => one.charCodeAt(0)));
  return latin.decode(bytes).includes(wanted) ? [1] : [];
}`)).length > 0;

// ---- Pictures

// Takes a picture of the canvas of the world, keeps it, and returns its points.
const picture = async name => {
  const box = await look(`(() => { const box = document.querySelector('canvas').getBoundingClientRect();
    return { x: box.left, y: box.top, width: box.width, height: box.height }; })()`);
  const { data: png } = await command('Page.captureScreenshot', { format: 'png', clip: { ...box, scale: 1 } });
  writeFileSync(join(pictures, `${name}.png`), Buffer.from(png, 'base64'));
  await look(`(async () => {
    const image = await createImageBitmap(await (await fetch('data:image/png;base64,${png}')).blob());
    const context = new OffscreenCanvas(image.width, image.height).getContext('2d');
    context.drawImage(image, 0, 0);
    (window.pictures ??= {})['${name}'] = context.getImageData(0, 0, image.width, image.height).data;
  })()`);
};
// What a picture holds: how many colors, the share of its most common one, and the mean of red, green and blue.
const content = name => look(`(() => {
  const points = window.pictures['${name}'], colors = new Map(), sums = [0, 0, 0];
  for (let k = 0; k < points.length; k += 4) {
    const color = points[k] << 16 | points[k + 1] << 8 | points[k + 2];
    colors.set(color, (colors.get(color) ?? 0) + 1);
    for (let c = 0; c < 3; c++) sums[c] += points[k + c];
  }
  let top = 0;
  for (const count of colors.values()) top = Math.max(top, count);
  return { colors: colors.size, top: top / (points.length / 4), mean: sums.map(sum => sum / (points.length / 4)) };
})()`);
// The share of the points whose red differs by more than a little. A tint that keeps the red leaves this as it is.
const apart = (one, other) => look(`(() => {
  const a = window.pictures['${one}'], b = window.pictures['${other}'];
  if (!a || !b || a.length !== b.length) return 1;
  let count = 0;
  for (let k = 0; k < a.length; k += 4) if (Math.abs(a[k] - b[k]) > 24) count++;
  return count / (a.length / 4);
})()`);
const shows_something = async (name, what) => {
  const { colors, top } = await content(name);
  holds(`the picture ${what} is neither blank nor uniform: ${colors} colors, the most common one on ${(100 * top).toFixed(1)}% of it`,
    colors > 16 && top < 0.9);
};

// ---- Keys

const codes = { ArrowUp: 38, ArrowRight: 39 };
const hold = async (code, time) => {
  await look(`document.querySelector('canvas').focus()`);
  await command('Input.dispatchKeyEvent', { type: 'keyDown', code, key: code, windowsVirtualKeyCode: codes[code] });
  await sleep(time);
  await command('Input.dispatchKeyEvent', { type: 'keyUp', code, key: code, windowsVirtualKeyCode: codes[code] });
};

// How long the thread of the page was busy, in seconds.
const busy = async () => (await command('Performance.getMetrics')).metrics.find(one => one.name === 'TaskDuration').value;

// ---- The visits

// The address that the README of Doom gives.
const by_name = async () => {
  await open('/?play=doom');
  let asked = '';
  for (let k = 0; k < 100 && !asked; k++, await sleep(100)) asked = await question();
  if (!asked) await picture('by-name');
  holds(`the address ?play=doom opens Doom${asked ? '' : `: it asks for nothing, see by-name.png`}`, asked.startsWith('doom takes'));
};

// The words of a link are offered, and the data that the browser keeps stays.
const begin = async (page, words) => {
  await open(`/?${page}=doom&words=` + encodeURIComponent(words));
  await until('the question for the words', question);
};
const went_wrong = /\berror [A-Z]|\w*Error: |\bfault|stopped after tick|ended with/;
// Has the world save until [look] says that enough is there, or nothing grew for half a minute.
const saved_until = async look_again => {
  for (let grown = performance.now(), had = 0; performance.now() - grown < 30000;) {
    await look(`dispatchEvent(new Event('pagehide'))`);
    await sleep(1000);
    const [has, enough] = await look_again();
    if (enough) return true;
    if (has > had) { had = has; grown = performance.now(); }
    if (went_wrong.test(await log())) break;
  }
  return false;
};
// The thread of the page at work over five seconds, as milliseconds for each of the 35 ticks of a second.
const busy_for_a_tick = async () => {
  const from = await busy(), at = performance.now();
  await sleep(5000);
  return ((await busy() - from) / ((performance.now() - at) / 1000) / 35 * 1000).toFixed(1);
};

// How many ticks the whole demo takes with its digests: a first run says how many tics there are.
const count_ticks = () => {
  const all = run_natively('native-all', states_words, 2000);
  return { tics: all.lines.length, needs: Math.ceil(all.lines.length / tics_of_a_tick) };
};

// The whole demo, tic for tic as `puckc run` plays it.
const plays = async ({ tics, needs }) => {
  const native = run_natively('native', states_words, needs);
  holds(`puckc run plays ${native.lines.length} tics of the demo, in ${needs} ticks`, tics > 0 && native.lines.length === tics);

  await open('/?play=doom&words=' + encodeURIComponent(states_words));
  await give_data();
  const from = performance.now();
  await press_play();
  await sleep(2000);
  console.log(`      a tick of 16 tics and their digests: natively ${native.took}; in the page its thread works ${await busy_for_a_tick()} ms for each`);
  let kept = [];
  await saved_until(async () => {
    const now = await states_kept();
    if (now.length > kept.length) kept = now;
    return [kept.length, kept.length >= native.lines.length];
  });
  const took = ((performance.now() - from) / 1000).toFixed(0);
  writeFileSync(join(pictures, 'states-page.txt'), kept.map(line => line + '\n').join(''));
  writeFileSync(join(pictures, 'states-native.txt'), native.lines.map(line => line + '\n').join(''));
  const differs = native.lines.findIndex((line, k) => line !== kept[k]);
  const same = differs < 0 && kept.length === native.lines.length;
  holds(same ? `the page has the state of puckc run at each of the ${kept.length} tics, within ${took} s of Play`
    : `the page and puckc run part at tic ${differs < 0 ? kept.length + 1 : differs + 1}: the page has ${kept.length} tics and \`${kept[differs] ?? 'none'}\`, puckc run \`${native.lines[differs] ?? 'none'}\``,
  same);
  const said = await log();
  holds(`the page says of no error${said ? `: ${said.slice(-600)}` : ''}`, !went_wrong.test(said));
};

// The same demo with its pictures, which the page shows while it plays. It has to be the first that the browser sees of
// Doom: the first wipe begins with what was on the screen before, and so does the digest of all pictures.
const draws = async ({ needs }) => {
  // A wipe holds the game up, so the report comes later than the digests did: this run has time to spare, and the one
  // beside it takes only ticks of the demo, for their mean.
  const timed = run_natively('native-timed', pictures_words, needs);
  const native = run_natively('native-pictures', pictures_words, needs + 200);
  const state = native.state(), points = Buffer.alloc(64000);
  for (const [, at, value] of state.matchAll(/^Doom\.points\[(\d+)\] = (\d+)/gm)) points[at] = Number(value);
  const came_to = Object.fromEntries([...state.matchAll(/^Doom\.program\.report\.(\w+) = (\w+)/gm)].map(([, name, value]) => [name, value]));
  const hex = name => BigInt(came_to[name] ?? 0).toString(16).padStart(16, '0');

  await open('/?play=doom&words=' + encodeURIComponent(pictures_words));
  await give_data();
  await press_play();
  await sleep(4000);
  await picture('playing');
  await shows_something('playing', 'while the demo plays');
  console.log(`      a tick of 16 tics and their pictures: natively ${timed.took}; in the page its thread works ${await busy_for_a_tick()} ms for each`);
  // The report stands still.
  let before = '';
  await until('the end of the demo', async () => {
    await sleep(2000);
    const { data: now } = await command('Page.captureScreenshot', { format: 'png' });
    const stands = now === before;
    before = now;
    return stands;
  });
  await look(`dispatchEvent(new Event('pagehide'))`);
  await sleep(2000);
  await picture('report');
  holds(`the report of the demo in the page is that of puckc run, point for point: state ${hex('state')}, pictures ${hex('pictures')}, see report.png`,
    came_to.shows === 'true' && await is_kept(points));
  const said = await log();
  holds('the page says of no error', !went_wrong.test(said));
};

// An author changes how the game is drawn, while somebody has walked into a level.
const edits = async () => {
  await begin('world', level_words);
  await press_play();
  await until('the source of Doom', () => look(`document.querySelector('[aria-label=Source]')?.value.includes('pass picture') ?? false`));
  await until('the level', async () => (await log()).includes(' accepted '));
  await sleep(4000);
  await picture('start');
  await hold('ArrowUp', 1000);
  await hold('ArrowRight', 300);
  await sleep(2000);
  await picture('walked');
  await shows_something('walked', 'of the level');
  const walked = await apart('start', 'walked');
  holds(`the keys walk the player: ${(100 * walked).toFixed(0)}% of the points change`, walked > 0.05);
  // A mark of this document, which a reload would take away.
  await look('window.same_document = true');

  const tinted = async (name, find, put) => {
    const had = (await log()).length, from = performance.now();
    const changed = await look(`(() => {
      const text = document.querySelector('[aria-label=Source]'), was = text.value;
      text.value = was.replace(${JSON.stringify(find)}, ${JSON.stringify(put)});
      if (text.value === was) return false;
      text.dispatchEvent(new Event('input', { bubbles: true }));
      return true;
    })()`);
    if (!changed) throw new Error(`doom.puck has no \`${find}\` to edit`);
    const said = await until('the rebuild', async () => /plan \w+ (accepted|refused).*|\w*error [A-Z]+\d+.*|\w*Error: .*/.exec((await log()).slice(had))?.[0]);
    const took = ((performance.now() - from) / 1000).toFixed(1);
    holds(`the page's compiler rebuilds Doom in ${took} s (${name}): ${said}`, / accepted [1-9]/.test(said));
  };

  const line = '(upper * (1 - along) + lower * along, 1)';
  const tint = green => `let tint: float32x3 = (1, ${green}, ${green})\n    (tint * (upper * (1 - along) + lower * along), 1)`;
  await tinted('the first edit, with the compiler still to come', line, tint('0.25'));
  await sleep(3000);
  await picture('tinted');
  const [before, after] = [await content('walked'), await content('tinted')];
  const green = after.mean[1] / before.mean[1];
  holds(`the change shows in the running game: ${(100 * green).toFixed(0)}% of the green is left`, green < 0.75);
  const moved = await apart('walked', 'tinted');
  holds(`the game goes on from where the player stood: the red of ${(100 * moved).toFixed(1)}% of the points changed`, moved < walked / 3);
  await tinted('a second edit', '(1, 0.25, 0.25)', '(1, 0.5, 0.5)');
  await sleep(3000);
  await hold('ArrowRight', 600);
  await sleep(2000);
  await picture('turned');
  const turned = await apart('tinted', 'turned');
  holds(`and takes keys after that: ${(100 * turned).toFixed(0)}% of the points change`, turned > 0.05);
  holds('all of that without a reload', await look('window.same_document === true'));
  const said = await log();
  holds('the page says of no error', !went_wrong.test(said));
  console.log(said.split('\n').filter(one => /plan|resumes|took|error|fault|rror:/.test(one)).map(one => `      page: ${one}`).join('\n'));
  console.log(said.split('\n').filter(one => /frames:|frame written/.test(one)).slice(-2).map(one => `      page: ${one}`).join('\n'));
  const memory = await look(`(async () => {
    const all = await performance.measureUserAgentSpecificMemory();
    return { all: all.bytes, parts: all.breakdown.filter(one => one.bytes).map(one => [one.bytes, one.attribution.map(of => of.scope).join('+') || one.types.join('+')]) };
  })()`);
  console.log(`      memory of the page at its end: ${(memory.all / 1048576).toFixed(0)} MiB (${memory.parts.map(([bytes, what]) => `${(bytes / 1048576).toFixed(0)} ${what}`).join(', ')})`);
};

let code = 1;
try {
  await connect();
  for (const part of ['Log', 'Performance', 'DOM']) await command(`${part}.enable`);
  // The module with which `system.js` asks for it.
  const wide = await look(`WebAssembly.validate(Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0, 1, 10, 1, 96, 4, 126, 126, 126, 126, 2,
    126, 126, 3, 2, 1, 0, 10, 14, 1, 12, 0, 32, 0, 32, 1, 32, 2, 32, 3, 252, 19, 11))`);
  console.log(`      ${(await command('Browser.getVersion')).product}, the ${wide ? 'wide' : 'base'} form of the code`);
  if (is_wide) holds('Chrome has the wide arithmetic that it was started with', wide);
  await by_name();
  const ticks = count_ticks();
  await draws(ticks);
  await plays(ticks);
  await edits();
  code = failed ? 1 : 0;
} catch (error) {
  console.log(`FAIL  ${error.message}`);
  try { console.log((await log()).slice(-3000)); await picture('failed'); } catch {}
} finally {
  const errors = console_said.filter(one => !of_every_page(one));
  for (const { level, text } of console_said) console.log(`      console ${level}: ${text.slice(0, 600)}`);
  holds(`the console has no error of its own (${console_said.length} entries)`, !errors.some(one => one.level === 'error'));
  await close();
  rmSync(scratch, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
process.exit(code || (failed ? 1 : 0));
