// What `PageSide` calls: `fetch`, the ciphers of the browser, and the ways to a sign-in and back. A page gives it to a
// program like this, and `back.html` stands where its sign-ins come back to:
//
//     import { Files, Program } from './system.js';
//     import { net } from './net.js';
//     const program = new Program(new Files(), [], { say, imports: { net: net(() => program) } });

const pause = time => new Promise(done => setTimeout(done, time));

export function net(program) {
  const waits = work => new WebAssembly.Suspending(work);
  const copy = (at, count) => program().view(at, count).slice();
  const text = (at, count) => new TextDecoder().decode(copy(at, count));
  const asked = new Map();
  let last = 0n;

  // Ends a request that has been silent for as long as it may.
  const watch = own => { clearTimeout(own.timer); own.timer = setTimeout(() => own.stop.abort(), own.patience); };

  // Waits until [is_over] gives an address that begins with [back]. The page there says its address on a channel, for
  // a sign-in page can cut the tie between a window and who opened it. Where it did not, the window tells it itself.
  const comes_back = async (back, look, is_over) => {
    let said = '';
    const channel = new BroadcastChannel('sign-in');
    channel.onmessage = ({ data }) => { if (typeof data === 'string' && data.startsWith(back)) said = data; };
    try {
      while (!said && !is_over()) {
        try { const here = look(); if (here?.startsWith(back)) said = here; } catch { /* It is at another origin. */ }
        if (!said) await pause(100);
      }
      return said;
    } finally { channel.close(); }
  };

  // A key of P-256 as WebCrypto takes it. The private number needs its point beside it there.
  const letters = bytes => btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
  const point = (name, at, uses) => crypto.subtle.importKey('raw', copy(at, 65), { name, namedCurve: 'P-256' }, false, uses);
  const number = (name, at, point_at, uses) => {
    const own = copy(point_at, 65);
    return crypto.subtle.importKey('jwk', { kty: 'EC', crv: 'P-256', d: letters(copy(at, 32)), x: letters(own.subarray(1, 33)), y: letters(own.subarray(33)) }, { name, namedCurve: 'P-256' }, false, uses);
  };
  // PKCS #8 for a private number without its point, which the browser works out (RFC 5915, RFC 5958).
  const front = Uint8Array.from('3041020100301306072a8648ce3d020106082a8648ce3d030107042730250201010420'.match(/../g), pair => parseInt(pair, 16));
  const signs = { name: 'ECDSA', hash: 'SHA-256' };

  // The key that seals what this browser keeps. It cannot be taken out of the browser, only used.
  // To open something no new one is made: that could open nothing, and the old one may be back tomorrow.
  const own_key = async makes => {
    const asks = (request, then) => new Promise((done, fails) => { request.onsuccess = () => done(request.result); request.onerror = () => fails(request.error); if (then) request.onupgradeneeded = () => then(request.result); });
    const base = await asks(indexedDB.open('puck.keys', 1), made => made.createObjectStore('keys'));
    const found = await asks(base.transaction('keys').objectStore('keys').get('own'));
    if (found) { base.close(); return found; }
    if (!makes) { base.close(); throw new Error('the browser has no key any more'); }
    const made = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
    // Another window can have been faster: then its key counts.
    const place = base.transaction('keys', 'readwrite').objectStore('keys');
    const other = await asks(place.get('own'));
    if (!other) await asks(place.put(made, 'own'));
    base.close();
    return other ?? made;
  };

  // Connections of a page are web sockets. What comes lies here until somebody takes it.
  const most_waiting = 1 << 24;
  const links = new Map();
  let last_link = 0n;
  const wake = own => { const all = own.waiting; own.waiting = []; for (const go of all) go(); };
  const until_ms = until => Math.max(0, Number(until - BigInt(Math.round(performance.now() * 1e6))) / 1e6);
  const news = (own, until) => new Promise(done => { const timer = setTimeout(done, Math.min(until_ms(until), 2 ** 31 - 1)); own.waiting.push(() => { clearTimeout(timer); done(); }); });

  return {
    link_open: waits(async (host_at, count, port, until, why) => {
      const own = { came: [], first: 0, held: 0, waiting: [], is_open: false, is_over: false };
      const host = text(host_at, count), way = location.protocol === 'https:' ? 'wss' : 'ws';
      const told = code => { new DataView(program().view(why, 4).buffer, program().view(why, 4).byteOffset, 4).setUint32(0, code, true); };
      try { own.socket = new WebSocket(`${way}://${host.includes(':') ? `[${host}]` : host}:${port}/puck`, 'puck.voice.v1'); } catch { told(1); return 0n; }
      own.socket.binaryType = 'arraybuffer';
      own.socket.onopen = () => { own.is_open = true; wake(own); };
      own.socket.onclose = () => { own.is_over = true; wake(own); };
      own.socket.onmessage = ({ data }) => {
        if (typeof data === 'string' || own.held + data.byteLength > most_waiting) { own.socket.close(); return; }
        own.came.push(new Uint8Array(data)); own.held += data.byteLength; wake(own);
      };
      while (!own.is_open && !own.is_over && until_ms(until) > 0) await news(own, until);
      if (!own.is_open || own.is_over) { own.socket.close(); told(2); return 0n; }
      told(0);
      links.set(++last_link, own);
      return last_link;
    }),
    link_send: (link, bytes, count) => {
      const own = links.get(link);
      if (!own || own.is_over || own.socket.bufferedAmount > most_waiting) return 0;
      own.socket.send(copy(bytes, count));
      return 1;
    },
    link_take: waits(async (link, to, room, until) => {
      const own = links.get(link);
      if (!own) return -1n;
      while (own.held === 0 && !own.is_over && until_ms(until) > 0) await news(own, until);
      if (own.held === 0) return own.is_over ? 0n : -1n;
      let done = 0;
      const all = Number(room);
      while (done < all && own.held > 0) {
        const one = own.came[0], some = one.subarray(own.first, own.first + all - done);
        program().view(BigInt(to) + BigInt(done), some.length).set(some);
        done += some.length; own.held -= some.length; own.first += some.length;
        if (own.first === one.length) { own.came.shift(); own.first = 0; }
      }
      return BigInt(done);
    }),
    link_held: link => links.get(link)?.held ?? 0,
    link_wait: waits(async (list, count, until) => {
      const bytes = copy(list, 8 * count), view = new DataView(bytes.buffer), all = Array.from({ length: count }, (_, i) => links.get(view.getBigUint64(8 * i, true))).filter(own => own);
      if (all.some(own => own.held > 0 || own.is_over) || until_ms(until) <= 0) { await pause(0); return; }
      await Promise.race(all.length ? all.map(own => news(own, until)) : [pause(until_ms(until))]);
    }),
    link_end: link => { const own = links.get(link); if (own) { links.delete(link); own.socket.close(); } },

    aes_gcm: waits(async (opens, key, key_count, nonce, more, more_count, bytes, count, to) => {
      try {
        const how = { name: 'AES-GCM', iv: copy(nonce, 12), additionalData: copy(more, more_count) };
        const own = await crypto.subtle.importKey('raw', copy(key, key_count), 'AES-GCM', false, [opens ? 'decrypt' : 'encrypt']);
        const made = new Uint8Array(await crypto.subtle[opens ? 'decrypt' : 'encrypt'](how, own, copy(bytes, count)));
        program().view(to, made.length).set(made);
        return BigInt(made.length);
      } catch { return -1n; }
    }),
    p256_public: waits(async (private_at, to) => {
      try {
        const all = new Uint8Array(front.length + 32); all.set(front); all.set(copy(private_at, 32), front.length);
        const own = await crypto.subtle.importKey('pkcs8', all, { name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
        const { x, y } = await crypto.subtle.exportKey('jwk', own);
        const bytes = part => Uint8Array.from(atob(part.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
        program().view(to, 65).set([4, ...bytes(x), ...bytes(y)]);
        return 1;
      } catch { return 0; }
    }),
    p256_agree: waits(async (private_at, public_at, other, to) => {
      try {
        const made = await crypto.subtle.deriveBits({ name: 'ECDH', public: await point('ECDH', other, []) }, await number('ECDH', private_at, public_at, ['deriveBits']), 256);
        program().view(to, 32).set(new Uint8Array(made));
        return 1;
      } catch { return 0; }
    }),
    p256_sign: waits(async (private_at, public_at, message, count, to) => {
      try {
        program().view(to, 64).set(new Uint8Array(await crypto.subtle.sign(signs, await number('ECDSA', private_at, public_at, ['sign']), copy(message, count))));
        return 1;
      } catch { return 0; }
    }),
    p256_check: waits(async (public_at, message, count, signature) => {
      try { return await crypto.subtle.verify(signs, await point('ECDSA', public_at, ['verify']), copy(signature, 64), copy(message, count)) ? 1 : 0; } catch { return 0; }
    }),
    keep_sealed: waits(async (opens, bytes, count, to, room) => {
      try {
        const own = await own_key(!opens), given = copy(bytes, count);
        let made;
        if (opens) made = new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: given.subarray(0, 12) }, own, given.subarray(12)));
        else {
          const iv = crypto.getRandomValues(new Uint8Array(12)), body = new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, own, given));
          made = new Uint8Array(12 + body.length); made.set(iv); made.set(body, 12);
        }
        if (made.length > Number(room)) return -1n;
        program().view(to, made.length).set(made);
        return BigInt(made.length);
      } catch { return -1n; }
    }),

    begin_fetch: (head, count, body, body_count, patience) => {
      const lines = text(head, count).split('\n'), [method, url] = lines[0].split(' '), headers = new Headers();
      for (const line of lines.slice(1)) { const at = line.indexOf(':'); headers.append(line.slice(0, at), line.slice(at + 1).trim()); }
      const own = { stop: new AbortController(), patience: Math.min(patience, 2 ** 31 - 1) };
      const sent = method === 'GET' || method === 'HEAD' ? undefined : copy(body, body_count);
      // No cookie goes along, nothing is kept, no other address is followed to, and nobody is told where it came from.
      own.answer = fetch(url, { method, headers, body: sent, signal: own.stop.signal, redirect: 'error', credentials: 'omit', cache: 'no-store', referrerPolicy: 'no-referrer' });
      own.answer.catch(() => {});
      watch(own);
      asked.set(++last, own);
      return last;
    },
    answer_of: waits(async (number, to, room) => {
      const own = asked.get(number);
      try {
        const answer = await own.answer;
        watch(own);
        own.reader = answer.body?.getReader();
        return program().put(to, room, [`${answer.status}`, ...[...answer.headers].map(([name, value]) => `${name}: ${value}`)].join('\n') + '\n');
      } catch { clearTimeout(own.timer); return -1n; }
    }),
    more_of: waits(async (number, to, room) => {
      const own = asked.get(number);
      try {
        while (!own.rest?.length) {
          const { done, value } = own.reader ? await own.reader.read() : { done: true };
          if (done) { clearTimeout(own.timer); return 0n; }
          own.rest = value; watch(own);
        }
        const some = own.rest.subarray(0, Number(room));
        program().view(to, some.length).set(some);
        own.rest = own.rest.subarray(some.length);
        return BigInt(some.length);
      } catch { clearTimeout(own.timer); return -1n; }
    }),
    end_fetch: number => { const own = asked.get(number); if (!own) return; clearTimeout(own.timer); own.stop.abort(); asked.delete(number); },

    hmac_sha256: waits(async (key, key_count, data, count, to) => {
      try {
        // A browser takes no empty key. HMAC fills keys up with zeros, so one zero is the same key.
        const given = key_count ? copy(key, key_count) : new Uint8Array(1);
        const own = await crypto.subtle.importKey('raw', given, { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
        const made = new Uint8Array(await crypto.subtle.sign('HMAC', own, copy(data, count)));
        // The memory can have grown meanwhile, so nothing looks into it before.
        program().view(to, 32).set(made);
        return 1;
      } catch { return 0; }
    }),

    go: waits(async (how, url_at, count, back_at, back_count, to, room) => {
      const url = text(url_at, count), back = text(back_at, back_count);
      let said = '';
      if (how === 1) {
        const other = window.open(url, '', 'popup,width=480,height=640');
        if (!other) return -1n;
        // A tie that was cut looks like a closed window. It is closed if the visitor is back here as well.
        let gone = 0;
        said = await comes_back(back, () => other.location.href, () => { gone = other.closed && document.hasFocus() ? gone + 1 : 0; return gone > 20; });
        try { other.close(); } catch { /* It is not ours any more. */ }
      } else if (how === 2) {
        const frame = document.createElement('iframe'), end = performance.now() + 10000;
        frame.hidden = true; frame.src = url;
        document.body.append(frame);
        said = await comes_back(back, () => frame.contentWindow.location.href, () => performance.now() > end);
        frame.remove();
      } else if (how === 3) {
        location.assign(url);
        await pause(2 ** 31 - 1);
      } else if (how === 4) {
        said = location.href;
        if (location.hash) history.replaceState(null, '', location.pathname + location.search);
      }
      return said ? program().put(to, room, said) : -1n;
    }),
    kept: (how, name_at, from, count, to, room) => {
      const name = `net:${program().string(name_at)}`;
      try {
        if (how === 0) { const value = sessionStorage.getItem(name); return value === null ? -1n : program().put(to, room, value); }
        if (count === 0n) sessionStorage.removeItem(name); else sessionStorage.setItem(name, text(from, count));
        return 0n;
      } catch { return -1n; }
    },
  };
}
