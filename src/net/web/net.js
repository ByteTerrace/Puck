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

  // Has [does] happen in [time] ms, which WebAssembly hands over with a sign. A timer takes no more than 31 bits.
  const later = (does, time) => setTimeout(does, Math.min(time >>> 0, 2 ** 31 - 1));
  // Ends a request that has been silent for as long as it may. That it may take [all] ms holds beside that.
  const watch = own => { clearTimeout(own.timer); own.timer = later(() => own.stop.abort(), own.patience); };
  const leave = own => { clearTimeout(own.timer); clearTimeout(own.end); };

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

  return {
    begin_fetch: (head, count, body, body_count, patience, all) => {
      const lines = text(head, count).split('\n'), [method, url] = lines[0].split(' '), headers = new Headers();
      for (const line of lines.slice(1)) { const at = line.indexOf(':'); headers.append(line.slice(0, at), line.slice(at + 1).trim()); }
      const own = { stop: new AbortController(), patience };
      if (all) own.end = later(() => own.stop.abort(), all);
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
      } catch { leave(own); return -1n; }
    }),
    more_of: waits(async (number, to, room) => {
      const own = asked.get(number);
      try {
        while (!own.rest?.length) {
          const { done, value } = own.reader ? await own.reader.read() : { done: true };
          if (done) { leave(own); return 0n; }
          own.rest = value; watch(own);
        }
        const some = own.rest.subarray(0, Number(room));
        program().view(to, some.length).set(some);
        own.rest = own.rest.subarray(some.length);
        return BigInt(some.length);
      } catch { leave(own); return -1n; }
    }),
    end_fetch: number => { const own = asked.get(number); if (!own) return; leave(own); own.stop.abort(); asked.delete(number); },

    hmac_sha256: waits(async (key, key_count, data, count, to) => {
      try {
        const own = await crypto.subtle.importKey('raw', copy(key, key_count), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
        const made = new Uint8Array(await crypto.subtle.sign('HMAC', own, copy(data, count)));
        // The memory can have grown meanwhile, so nothing looks into it before.
        program().view(to, 32).set(made);
        return 1;
      } catch { return 0; }
    }),

    go: waits(async (how, url_at, count, back_at, back_count, to, room, patience) => {
      const url = text(url_at, count), back = text(back_at, back_count), end = performance.now() + (patience >>> 0);
      let said = '';
      if (how === 1) {
        const other = window.open(url, '', 'popup,width=480,height=640');
        if (!other) return -1n;
        // A tie that was cut looks like a closed window. It is closed if the visitor is back here as well.
        let gone = 0;
        said = await comes_back(back, () => other.location.href, () => { gone = other.closed && document.hasFocus() ? gone + 1 : 0; return gone > 20 || performance.now() > end; });
        try { other.close(); } catch { /* It is not ours any more. */ }
      } else if (how === 2) {
        const frame = document.createElement('iframe');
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
