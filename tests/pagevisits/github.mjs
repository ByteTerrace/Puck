// Has the worker of the workshop that works with GitHub do so in Node, with the files of two browsers in memory: what
// `git_worker.js` and the WebAssembly of `site_git` come to, and where the key goes. `README.md` says how to run it.

import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [site, stand] = process.argv.slice(2), key = 'github_pat_made-up-writes';
if (!stand) { console.error('node --experimental-wasm-jspi github.mjs <folder of the site> <address of the stand-in>'); process.exit(2); }

// What a worker has and Node has not. All that is asked is noted with the key that went along.
const asked = [], waits = new Map(), real = fetch;
Object.assign(globalThis, {
  onmessage: null, WorkerGlobalScope: class {}, location: { hostname: 'localhost', protocol: 'http:', href: 'http://localhost/' },
  fetch: async (to, how) => {
    if (!/^https?:/.test(to)) return new Response(await readFile(resolve(site, to)), { headers: { 'content-type': 'application/wasm' } });
    const headers = new Headers(how?.headers);
    asked.push({ origin: new URL(to).origin, address: String(to), key: headers.get('authorization') });
    headers.set('Sec-Fetch-Site', 'cross-site');
    if (!String(to).startsWith(stand)) throw new TypeError('nobody is asked but the stand-in');
    return real(to, { method: how?.method, body: how?.body, signal: how?.signal, headers });
  },
  postMessage: data => {
    const own = waits.get(data.number);
    if (own && 'text' in data) own.said += data.text; else own?.done({ said: own.said, ...data });
  },
});
await import(pathToFileURL(resolve(site, 'git_worker.js')));

let number = 0, wrong = 0;
const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes ?? new Uint8Array());
const hold = (what, is, why = '') => { console.log(`${is ? 'ok  ' : 'FAIL'} ${what}`); if (!is) { wrong += 1; console.log(why); } };
const tell = data => onmessage({ data });
class Browser {
  files = new Map();
  put(path, text) { this.files.set(path, encode(text)); }
  text(path) { return decode(this.files.get(path)); }
  async does(words, host = stand) {
    number += 1;
    const front = [`/worlds/${words[1]}/`, `/repos/${words[1]}/`];
    const given = [...this.files].filter(([path]) => front.some(one => path.startsWith(one)));
    const came = await new Promise(done => { waits.set(number, { said: '', done }); tell({ number, words, given, host }); });
    for (const [path, bytes] of came.changed) if (bytes) this.files.set(path, bytes); else this.files.delete(path);
    return came;
  }
}
const line = (came, front) => came.said.split('\n').some(one => one.startsWith(front));
const goes = (what, came, ...fronts) => hold(what, came.ended === 0 && fronts.every(one => line(came, one)), `${came.ended} ${came.why}\n${came.said}`);

const name = `visit${Date.now()}`, repository = `somebody/${name}`, one = new Browser(), other = new Browser();
await real(`${stand}/api/v3/user/repos`, {
  method: 'POST', body: JSON.stringify({ name }),
  headers: { 'Sec-Fetch-Site': 'cross-site', 'Content-Type': 'application/json', Authorization: 'Bearer github_pat_made-up-makes' },
});
goes('a public repository without a key', await one.does(['look', repository]), `r\t${repository}\tpublic empty\t`);
hold('nothing said who asks', asked.length > 0 && asked.every(({ key }) => !key));
tell({ key });
goes('and with one', await one.does(['look', repository]), 'u\tsomebody\t', `r\t${repository}\tpublic writes empty\t`);
one.put('/worlds/pond/pond.puck', 'module Pond\nlet a = 1\n');
goes('a world goes up', await one.does(['begin', 'pond', repository, 'main', '', 'Publish Pond']), 's\t', 'c\t');
goes('and comes down', await other.does(['open', 'pool', repository, 'main', 'worlds/pond/']), 'c\t');
hold('as it was', other.text('/worlds/pool/pond.puck') === one.text('/worlds/pond/pond.puck'));
one.put('/worlds/pond/pond.puck', 'module Pond\nlet a = 2\n');
goes('one side changes a line', await one.does(['publish', 'pond', 'Two']), 's\t');
other.put('/worlds/pool/pond.puck', 'module Pond\nlet a = 3\n');
goes('and the other side too', await other.does(['publish', 'pool', 'Three']), 'x\tpond.puck\tthere\tthere\t');
goes('both are shown', await other.does(['settle', 'pool', 'pond.puck', 'both']), 'x\tpond.puck\tthere\tthere\tboth');
hold('one below the other', /let a = 3\n=+\nlet a = 2\n/.test(other.text('/worlds/pool/pond.puck')));
other.put('/worlds/pool/pond.puck', 'module Pond\nlet a = 23\n');
goes('somebody puts it right', await other.does(['finish', 'pool']), 'a\t2\t');
goes('it goes up', await other.does(['publish', 'pool', '']), 's\t');
goes('and comes to the first', await one.does(['bring', 'pond']), 'j\t1\t');
hold('as it was put right', one.text('/worlds/pond/pond.puck') === 'module Pond\nlet a = 23\n');
hold('the key went along to GitHub alone', asked.every(one => one.origin === new URL(stand).origin) && asked.some(one => one.key === `Bearer ${key}`));
hold('and is in no address', !asked.some(({ address }) => address.includes('made-up')));
hold('and in no file', ![...one.files, ...other.files].some(([path, bytes]) => (path + decode(bytes)).includes('made-up')));
tell({ key: '' });
const before = asked.length, gone = await one.does(['publish', 'pond', '']);
hold('a key that was forgotten is gone', gone.ended === 1 && line(gone, 'f\tk\t') && asked.slice(before).every(one => !one.key), gone.said);
// On a website the page cannot have the key go to somebody else. Nothing leaves this machine here either.
location.hostname = 'puck.example';
await import(pathToFileURL(resolve(site, 'git_worker.js')) + '?website');
tell({ key });
const from = asked.length;
await one.does(['look', repository]);
hold('a website asks the real GitHub alone', asked.length > from && asked.slice(from).every(one => one.origin === 'https://api.github.com'), JSON.stringify(asked.slice(from)));
console.log(wrong ? `${wrong} did not hold` : 'all held');
process.exit(wrong ? 1 : 0);
