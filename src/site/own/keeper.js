// Serves the workshop that a visitor built in this browser, at the addresses below `own/` and nowhere else: the website
// itself is never answered from here. Nobody can edit this file, `guard.js` or `index.html` in the workshop, so there is
// always a way back.
//
// What was built lies in the store of this browser, each time below a number of its own. What a build did not make comes
// from the website.

const here = new URL('./', location.href), site = new URL('../', here);
const own_files = ['guard.js', 'keeper.js', 'of'];
const shelf = 'puck-own', state_at = new URL('state', here).href;
// What a visitor can edit, in the database of the page (`Kept` of `page.js`).
const edited = ['/worlds/', '/edits/', '/edited_from/', '/settings/'];

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));

// `now` is the number of the build that shows and `kept` of the last one that somebody kept, or 0 for none. `of` names the
// website that it was built from, as the file `of` here does, and `paths` what it has.
const nothing = { last: 0, now: 0, kept: 0, builds: {} };
async function read_state(all) {
  const answer = await all.match(state_at);
  return answer ? answer.json() : structuredClone(nothing);
}
const write_state = (all, state) => all.put(state_at, new Response(JSON.stringify(state)));
const place = (number, path) => new URL(`${number}/${path}`, here).href;

self.addEventListener('fetch', event => {
  const at = new URL(event.request.url);
  if (event.request.method !== 'GET' || !at.href.startsWith(here.href)) return;
  event.respondWith(answer(event.request, at));
});

async function answer(request, at) {
  const path = at.pathname.slice(here.pathname.length), is_page = request.mode === 'navigate';
  if (own_files.includes(path)) return fetch(request);
  const all = await caches.open(shelf), { now } = await read_state(all);
  const plain = path || 'index.html';
  const made = now ? await all.match(place(now, plain)) : undefined;
  if (made) return is_page ? guarded(made) : made;
  if (is_page && !now) return fetch(here.href + 'index.html');
  const given = await fetch(new URL(plain + at.search, site), { credentials: 'same-origin' });
  if (is_page) return guarded(given);
  // A script or a style sheet goes by the address that it was asked for, so this is an answer without one of its own.
  return new Response([204, 304].includes(given.status) ? null : given.body, { status: given.status, statusText: given.statusText, headers: given.headers });
}

// A page of a build begins with the script that leads back.
async function guarded(answer) {
  const text = await answer.text(), script = '<script src="guard.js"></script>';
  const head = /<head[^>]*>/i.exec(text), headers = new Headers(answer.headers);
  headers.delete('content-length');
  headers.delete('content-encoding');
  const at = head ? head.index + head[0].length : 0;
  return new Response(text.slice(0, at) + script + text.slice(at), { status: answer.status, headers });
}

// ---- What the pages ask for

const types = { html: 'text/html; charset=utf-8', css: 'text/css; charset=utf-8', js: 'text/javascript; charset=utf-8', wasm: 'application/wasm' };

// The headers with which the website sends this file, so that a build goes by the same policy.
async function headers_of(path) {
  let given = await fetch(new URL(path, site));
  if (!given.ok) given = await fetch(new URL('index.html', site));
  given.body?.cancel();
  const headers = new Headers(given.headers), type = types[path.split('.').pop()];
  for (const name of ['content-length', 'content-encoding', 'etag', 'last-modified', 'age', 'date', 'vary']) headers.delete(name);
  headers.set('content-type', type ?? 'application/octet-stream');
  headers.set('cache-control', 'no-cache');
  return headers;
}

async function drop_others(all, state) {
  const stays = [state.now, state.kept].map(number => place(number, ''));
  for (const number of Object.keys(state.builds)) if (+number !== state.now && +number !== state.kept) delete state.builds[number];
  for (const { url } of await all.keys()) if (url !== state_at && !stays.some(front => url.startsWith(front))) await all.delete(url);
}

const does = {
  state: (all, state) => state,
  // Puts what was built beside what is there, and shows it from now on.
  async make(all, state, { files, of }) {
    const number = ++state.last;
    await all.put(place(number, 'edited'), new Response(pack(await edits())));
    await Promise.all(files.map(async ([path, bytes]) => all.put(place(number, path), new Response(bytes, { headers: await headers_of(path) }))));
    state.now = number;
    state.builds[number] = { of, paths: files.map(([path]) => path) };
  },
  keep(all, state) { state.kept = state.now; },
  // Goes back to the one that somebody kept, or else to the website, and with [restores] has the edits as they were before
  // this one began.
  async back(all, state, { restores }) {
    if (restores) {
      const was = await all.match(place(state.now, 'edited'));
      if (was) await put_edits(unpack(new Uint8Array(await was.arrayBuffer())));
    }
    state.now = state.now === state.kept ? 0 : state.kept;
    if (!state.now) state.kept = 0;
  },
  // Whether anything was edited since this one began.
  async edited(all, state) {
    const was = await all.match(place(state.now, 'edited'));
    if (!was) return false;
    // Which world somebody looks at is no edit.
    const of_sources = all => pack(all.filter(([path]) => !path.startsWith('/settings/'))).arrayBuffer();
    const [before, after] = await Promise.all([of_sources(unpack(new Uint8Array(await was.arrayBuffer()))), of_sources(await edits())]);
    return !same(new Uint8Array(before), new Uint8Array(after));
  },
  drop(all, state) { Object.assign(state, { now: 0, kept: 0 }); },
};

let before = Promise.resolve();
self.addEventListener('message', event => {
  const { data, ports: [port] } = event;
  if (!port || !Object.hasOwn(does, data?.does)) return;
  // One after the other, since each writes the state.
  before = before.then(async () => {
    try {
      const all = await caches.open(shelf), state = await read_state(all), said = await does[data.does](all, state, data);
      if (!['state', 'edited'].includes(data.does)) {
        await write_state(all, state);
        await drop_others(all, state);
      }
      port.postMessage({ said: said ?? state });
    } catch (error) { port.postMessage({ error: String(error?.message ?? error) }); }
  });
  event.waitUntil(before);
});

// ---- The edits

const done_of = ask => new Promise((done, fail) => { ask.onsuccess = () => done(ask.result); ask.onerror = () => fail(ask.error); });
const range_of = front => IDBKeyRange.bound(front, front + '\uffff');
async function open_edits() {
  const ask = indexedDB.open('puck', 1);
  ask.onupgradeneeded = () => ask.result.createObjectStore('files');
  return done_of(ask);
}

async function edits() {
  const base = await open_edits();
  try {
    const files = base.transaction('files').objectStore('files');
    const parts = await Promise.all(edited.map(front => Promise.all([done_of(files.getAllKeys(range_of(front))), done_of(files.getAll(range_of(front)))])));
    return parts.flatMap(([names, all]) => names.map((name, k) => [name, all[k]]));
  } finally { base.close(); }
}

async function put_edits(all) {
  const base = await open_edits();
  try {
    const change = base.transaction('files', 'readwrite'), files = change.objectStore('files');
    for (const front of edited) files.delete(range_of(front));
    for (const [path, bytes] of all) files.put(bytes, path);
    await new Promise((done, fail) => { change.oncomplete = done; change.onabort = () => fail(change.error); });
  } finally { base.close(); }
}

// A line with the path and the bytes of each file, and then these, as in the bundles of the website.
const pack = all => new Blob(all.flatMap(([path, bytes]) => [`${path} ${bytes.length}\n`, bytes]));
function unpack(all) {
  const files = [];
  for (let at = 0; at < all.length;) {
    const end = all.indexOf(10, at), line = new TextDecoder().decode(all.subarray(at, end)), space = line.lastIndexOf(' ');
    at = end + 1 + Number(line.slice(space + 1));
    files.push([line.slice(0, space), all.slice(end + 1, at)]);
  }
  return files;
}
const same = (a, b) => a.length === b.length && a.every((byte, k) => byte === b[k]);
