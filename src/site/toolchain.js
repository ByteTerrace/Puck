// Builds what this website is made of from its own sources: the compiler, the standard library and the workshop, this file
// too. One program makes them, here as for the whole website (`tools/site/site_maker.puck`), and of them only what an edit
// reaches. The compiler of this page does that.
//
// What was built takes the place of this workshop, below `own/`, where `own/keeper.js` gives out its files and the edited
// compiler builds what comes next. The website itself stays as it is.
import { make } from './desk.js';
import { Files, sameSource, unpack } from './system.js';

// Whether this page is one that the visitor built, and where the website is.
const is_own = /\/own\/[^/]*$/.test(location.pathname);
export const home = new URL(is_own ? '../' : './', location.href.split(/[?#]/)[0]).href;
const own = new URL('own/', home).href;
// What the build of this page was made from, beside its files.
const made_compiler = 'mine/compiler.wasm', made_drafts = 'mine/drafts';
const decode = bytes => new TextDecoder().decode(bytes);
// The lists of sources: what each is called, and where its files come from.
const names = { compiler: 'Compiler', std: 'Standard library', workshop: 'Workshop' };
const is_library = path => path.startsWith('/src/std/');
const goes_on_at = 'puck.workshop.goes_on';

// Asks the service worker that gives out what was built here.
async function keeper(does, more) {
  if (!navigator.serviceWorker) throw new Error('This browser can’t keep a workshop of your own.');
  const is_asked = does === 'state';
  const found = await navigator.serviceWorker.getRegistration(own);
  if (!found && is_asked) return { now: 0, kept: 0, builds: {} };
  const registration = found ?? await navigator.serviceWorker.register(own + 'keeper.js', { scope: own });
  const worker = registration.active ?? registration.waiting ?? registration.installing;
  if (worker.state !== 'activated') await new Promise((done, fail) => worker.addEventListener('statechange', () => {
    if (worker.state === 'activated') done();
    if (worker.state === 'redundant') fail(new Error('This browser can’t keep a workshop of your own.'));
  }));
  const { port1, port2 } = new MessageChannel();
  const said = new Promise((done, fail) => { port1.onmessage = ({ data }) => (data.error ? fail(new Error(data.error)) : done(data.said)); });
  worker.postMessage({ does, ...more }, [port2]);
  return said;
}

const pack = all => new Blob([...all].flatMap(([path, bytes]) => [`${path} ${bytes.length}\n`, bytes]));
const same_files = (a, b) => a.size === b.size && [...a].every(([path, bytes]) => b.has(path) && sameSource(bytes, b.get(path)));
const load = async path => {
  const got = await fetch(path);
  if (got.status === 404) return null;
  if (!got.ok) throw new Error(`Cannot load ${path}: ${got.status}`);
  return new Uint8Array(await got.arrayBuffer());
};

export function toolchain(at, desk) {
  const { page } = at, status = document.getElementById('source-status');
  status.setAttribute('role', 'status');
  const mount = document.getElementById('build');
  const feedback = make(mount, 'span');
  feedback.setAttribute('role', 'status');
  const trigger = make(mount, 'button', 'Build');
  // Each edit lies in this browser beside the file that it was made from, since the website can bring another one later.
  const edits_at = '/edits', from_at = '/edited_from', cache_at = '/own/cache';
  // The sources that are here, with the edits in them; all edits, also of sources that are not here yet; and what each list has.
  const sources = new Map(), drafts = new Map(), from = new Map(), lists = { compiler: new Set(), std: new Set(), workshop: new Set() };
  const log = (kind, text) => page.tell('tool_log', kind, text);
  let scope = '', base, current, active, built, cancel, message = '', transcript = '', builds, website;
  let revision = 0, failed = false, pending, dismiss, checking = false;
  // The edits with which everything that runs here was built.
  let used = new Map();
  const is_changed = () => !same_files(drafts, used);
  const uses = () => `Using your ${active.bytes ? 'compiler' : 'library'}.`;
  const buildLimit = 20 * 60 * 1000;
  const resultDuration = 4000;
  const clearBuild = () => {
    if (cancel && !pending) return;
    clearTimeout(dismiss);
    pending = undefined;
    feedback.textContent = '';
    feedback.dataset.state = '';
    draw();
  };
  const report = (state, text) => {
    clearTimeout(dismiss);
    feedback.dataset.state = state;
    feedback.textContent = text;
    if (state !== 'building') dismiss = setTimeout(clearBuild, resultDuration);
    draw();
  };
  // ---- The sources

  const once = work => { let made; return () => made ??= work().catch(error => { made = undefined; throw error; }); };
  const read_drafts = once(async () => {
    for (const [front, all] of [[edits_at, drafts], [from_at, from]]) {
      for (const [key, bytes] of await at.kept.read(front + '/')) if (!all.has(key.slice(front.length))) all.set(key.slice(front.length), bytes);
    }
  });
  const add = (list, files, has) => {
    for (const path of files.all.keys()) {
      if (!has(path)) continue;
      lists[list].add(path);
      if (sources.has(path)) continue;
      const original = files.get(path);
      at.originals.set(path, original);
      sources.set(path, drafts.get(path) ?? original);
    }
  };
  const words_of = bytes => decode(bytes).trim().split(/\s+/).map(path => '/' + path);
  const is_below = (path, roots) => roots.some(root => path === root || path.startsWith(root + '/'));
  const is_of = (files, name) => {
    if (decode(files.get(name) ?? new Uint8Array()) !== at.version) throw new Error('Sources changed. Reload this page.');
    return files;
  };
  // Each list comes once somebody wants it. What the compiler is given to read a program goes by them too.
  const bring = {
    std: once(async () => {
      [base] = await Promise.all([at.author_parts(), read_drafts()]);
      add('std', base.files, path => is_library(path) && path.endsWith('.puck'));
      return { roots: [], files: [] };
    }),
    workshop: once(async () => {
      const [bytes, of] = await Promise.all([load('workshop'), load(own + 'of'), bring.std()]);
      if (!bytes || !of) throw new Error('This site has no sources of the workshop.');
      const files = is_of(unpack(bytes), '/web/workshop-of');
      website = decode(of);
      // Beside its sources it has the lists that the compiler reads.
      add('workshop', files, path => /^\/(spec|src|tools)\//.test(path));
      return { roots: words_of(files.get('/programs/workshop/Web.sources')), files: files.list() };
    }),
    compiler: once(async () => {
      const [files] = await Promise.all([at.tree_parts(), bring.std()]);
      if (!files) throw new Error('This site has no compiler sources.');
      const roots = words_of(is_of(files, '/web/tree-of').get('/programs/compiler/Web.sources'));
      add('compiler', files, path => path.endsWith('.puck') && is_below(path, roots));
      return { roots, files: files.list() };
    }),
  };
  // What the language server reads beside the library: what the chosen list needs, and after that of the library what it had.
  const told = new Set();
  const tell_server = (name, roots) => {
    if (roots.length) at.refresh(sources, base.files.all.keys(), roots);
    else if (!told.has(name)) at.refresh(sources);
    told.add(name);
  };
  const in_scope = path => lists[scope].has(path);
  const showDrafts = () => {
    at.views.browse(scope, [...drafts.keys()].filter(in_scope).sort());
    const count = [...lists[scope]].filter(path => drafts.has(path) && from.has(path) && !sameSource(from.get(path), at.originals.get(path))).length;
    status.textContent = count ? `The website has changed ${count === 1 ? 'a file' : count + ' files'} that you edited. Your version is here. Compare it in Changes.` : '';
  };
  // Put a directory's own files after its subdirectories. The nested view consumes the list
  // once, so every subtree must be contiguous, including paths with a shared prefix.
  const ordered = files => {
    const groups = Map.groupBy(files, path => path.slice(0, path.lastIndexOf('/') + 1));
    const folders = new Set([...groups.keys()].flatMap(path => [...path.matchAll(/\//g)].map(({ index }) => path.slice(0, index + 1))));
    const below = folder => [
      ...[...folders].filter(path => path.startsWith(folder) && path.indexOf('/', folder.length) === path.length - 1).sort().flatMap(below),
      ...(groups.get(folder) ?? []).sort(),
    ];
    return below('/');
  };
  const browse = async name => {
    scope = name;
    at.views.browse(scope, null);
    if (!scope) {
      status.textContent = '';
      draw();
      at.restore_folders();
      return;
    }
    status.textContent = lists[name].size ? '' : 'Loading sources…';
    try {
      const { roots } = await bring[name]();
      if (name !== scope) return;
      const files = ordered([...lists[name]]), list = files.join('\n');
      if (!files.length || files.length > 1024 || new TextEncoder().encode(list).length > 65536) {
        throw new Error('Cannot display the complete source list.');
      }
      tell_server(name, roots);
      page.tell('catalog', name, list);
      showDrafts();
      at.restore_folders(current);
    } catch (error) { if (name === scope) status.textContent = error.message; }
    draw();
  };
  at.hear('browses', ({ text }) => browse(text));

  // ---- Building

  // Has the maker of the website make what the edits [given] reach. Resolves to what it made, by the paths of the website.
  const make_parts = async (given, wait, run) => {
    const edited = [...given.keys()], is_of_list = list => edited.some(path => lists[list].has(path));
    await wait(bring.workshop());
    // An edit of the library can reach the compiler too.
    if (edited.some(path => !lists.workshop.has(path))) await wait(bring.compiler());
    const files = [...base.files.list(), ...(await bring.workshop()).files, ...(lists.compiler.size ? (await bring.compiler()).files : []), ...given];
    // A compiler that was built from other sources may not know these.
    const compiler = is_own && active && builds.builds[builds.now]?.of === website ? active.module : base.module;
    const [maker, cached] = await wait(Promise.all([WebAssembly.compileStreaming(fetch('site_maker.wasm')), at.kept.read(cache_at + '/')]));
    const args = ['--puckc', '/web/puckc.wasm', '--out', '/out/own', '--cache-at', '/out/cache', '--only', 'workshop'];
    if (lists.compiler.size) args.push('--only', 'compiler');
    for (const path of edited) args.push('--changed', path.slice(1));
    const made = new Map(), cache = new Map(cached.map(([path, bytes]) => ['/out/cache' + path.slice(cache_at.length), bytes]));
    const code = await run(at.run_command(maker, ['site', ...args], [...files, ...cache], changed => {
      for (const [path, bytes] of changed) {
        if (path.startsWith('/out/cache/')) at.kept.write([[cache_at + path.slice(10), bytes]]);
        else if (path.startsWith('/out/own/') && !path.startsWith('/out/own/made/')) {
          if (bytes) made.set(path.slice(9), bytes); else made.delete(path.slice(9));
        }
      }
    }, (kind, text) => {
      transcript += text;
      // On its output it names one part after the other.
      const step = kind === 1 && /^([a-z_]+)\n$/.exec(text)?.[1];
      if (step) { message = `Building ${step === 'compiler' ? 'the compiler' : step}…`; draw(); }
      log(kind, step ? `Building ${step}…\n` : text);
    }, undefined, undefined, [['/web/puckc.wasm', compiler]]));
    if (code) {
      // Notes can displace the first error from the rolling console.
      const first = transcript.split('\n').find(line => /: error\b|^error\b/i.test(line));
      if (first) log(2, first + '\n');
      throw new Error('Build failed. See Console.');
    }
    return made;
  };
  // Leaves out what the website has with the same bytes, and says whether the rest is what this page is made of.
  const compared = async made => {
    const others = new Map();
    for (const [path, bytes] of made) {
      const original = await load(home + path);
      if (!original || !sameSource(bytes, original)) others.set(path, bytes);
    }
    const shown = is_own ? builds.builds[builds.now].paths.filter(path => !path.startsWith('mine/')) : [];
    let is_same = shown.length === others.size;
    for (const path of shown) is_same &&= others.has(path) && sameSource(others.get(path), await load(path) ?? new Uint8Array());
    return { others, is_same };
  };
  // Notes what somebody is at, for the workshop that comes in place of this one. An editor that fell has no line to tell, and
  // then the note stays that this workshop began with.
  const note_place = () => {
    const place = /(\d+)\D+(\d+)/.exec(at.editor.shadowRoot?.querySelector('.status-action[title="Go to a line"]')?.textContent ?? '');
    if (!place) return;
    try { sessionStorage.setItem(goes_on_at, JSON.stringify({ scope, file: at.shown(), line: +place[1], column: +place[2] })); }
    catch { /* It opens all the same. */ }
  };
  // `own/guard.js` can lead away from here at any time.
  if (is_own) addEventListener('pagehide', note_place);
  const open_own = async () => {
    await at.all_kept();
    note_place();
    return new URL(`?world=${encodeURIComponent(at.picked())}`, own).href;
  };
  const build = async () => {
    let job, timer;
    const cancelled = new Promise((_, reject) => {
      cancel = () => reject(new Error('Build cancelled.'));
      timer = setTimeout(() => reject(new Error('Build timed out.')), buildLimit);
    });
    cancelled.catch(() => {});
    const wait = task => Promise.race([task, cancelled]), run = task => { job = task; return wait(task.done); };
    failed = false;
    // Keep Build in place while checking for drafts. Offer Cancel only for a build of the website's parts.
    checking = !scope;
    report('building', 'Building…');
    try {
      await wait(read_drafts());
      checking = false;
      if (!scope && !is_changed()) return rebuild();
      message = 'Loading sources…';
      draw();
      // The editor tells of the last keys a moment later.
      await wait(new Promise(done => setTimeout(done, 300)));
      transcript = '';
      built = null;
      builds = await wait(keeper('state').catch(() => ({ now: 0, kept: 0, builds: {} })));
      const version = revision, given = new Map([...drafts].filter(([path]) => !sources.has(path) || !sameSource(sources.get(path), at.originals.get(path))));
      const made = given.size ? await make_parts(given, wait, run) : new Map();
      const { others, is_same } = await wait(compared(made));
      const compiler = others.get('puckc.wasm');
      others.delete('puckc.wasm');
      const module = compiler ? await wait(WebAssembly.compile(compiler)) : base.module;
      const library = [...given].filter(([path]) => is_library(path));
      built = { module, library, bytes: compiler, version };
      const incomplete = transcript.match(/\d+ functions? (?:was|were) not judged whole for memory/);
      if (version !== revision) {
        message = 'Sources changed while building. Build again to use the latest edits.';
        log(at.own_word, message + '\n');
        report('draft', 'Edits pending');
        return;
      }
      const is_website = !others.size && !compiler && !library.length;
      if (is_own && is_website) {
        // Nothing that runs here differs from the website any more.
        await wait(at.all_kept());
        await keeper('drop');
        location.replace(home + location.search);
        return;
      }
      used = given;
      if (!is_website) {
        const files = [...others, [made_drafts, new Uint8Array(await pack(given).arrayBuffer())]];
        if (compiler) files.push([made_compiler, compiler]);
        const next = is_own && is_same ? '' : await open_own();
        builds = await wait(keeper('make', { files, of: website }));
        if (next) {
          message = 'Opening your workshop…';
          draw();
          log(at.own_word, message + '\n');
          if (location.href.split(/[?#]/)[0] === own) { history.replaceState(null, '', next); location.reload(); } else location.assign(next);
          return;
        }
        // Only the compiler or the library is another one, and this page goes on with it.
        builds = await keeper('keep');
        active = compiler || library.length ? built : null;
      }
      message = (is_website ? 'Nothing that runs here differs.' : active ? uses() : 'This is a workshop that you built.') + (incomplete ? ' ' + incomplete[0] + '.' : '');
      log(at.own_word, message + ' Rebuilding the world.\n');
      rebuild();
    } catch (error) {
      message = error.message;
      failed = message !== 'Build cancelled.';
      report(failed ? 'failed' : '', failed ? 'Build failed' : 'Cancelled');
      log(2, message + '\n');
      if (failed) { desk.showOutput(); page.tell('console'); }
    } finally {
      clearTimeout(timer);
      job?.worker.terminate();
      checking = false;
      cancel = null;
      draw();
    }
  };
  const rebuild = async () => {
    // A later play or rebuild can supersede this one while its files are loading.
    const finish = success => {
      if (pending !== finish) return;
      pending = undefined;
      const text = success ? 'Build succeeded' : 'Build failed. See Problems or Console.';
      log(success ? at.own_word : 2, text + '\n');
      report(success ? 'ready' : 'failed', success ? 'Succeeded' : 'Build failed');
    };
    pending = finish;
    report('building', 'Building…');
    dismiss = setTimeout(() => {
      if (pending !== finish) return;
      pending = undefined;
      log(2, 'Timed out waiting for the world build.\n');
      report('failed', 'Build timed out');
    }, buildLimit);
    try { await at.rebuild(finish); }
    catch (error) {
      if (pending !== finish) return;
      at.say_error(error);
      finish(false);
    }
  };
  const edit = (path, bytes) => {
    const original = at.originals.get(path);
    const same = sameSource(bytes, original);
    const was = drafts.size;
    sources.set(path, bytes);
    if (same) drafts.delete(path); else drafts.set(path, bytes);
    const kept = [[edits_at + path, same ? null : bytes]];
    if (same) { if (from.delete(path)) kept.push([from_at + path, null]); }
    else if (from.get(path) !== original) {
      from.set(path, original);
      kept.push([from_at + path, original]);
    }
    at.keep(kept);
    // A build belongs to the inputs posted to its worker. Later edits go into the next build.
    revision++;
    if (scope && in_scope(path) && (was !== drafts.size || kept.length > 1)) showDrafts();
    at.diff.updated(path);
    if (!pending && !cancel) clearBuild(); else draw();
  };
  trigger.onclick = () => cancel ? cancel() : build();
  const files = make(document.querySelector('#settings [popover]'), 'section');
  files.className = 'compiler-tools';
  make(files, 'h3', 'Website');
  const result = make(files, 'small');
  result.setAttribute('role', 'status');
  const open = make(files, 'button', is_own ? 'Open the original workshop' : 'Open your workshop');
  open.onclick = async () => {
    if (!is_own) return location.assign(await open_own());
    await at.all_kept();
    location.assign(home + location.search);
  };
  const save = make(files, 'button', 'Save compiler (.wasm)');
  save.onclick = () => at.save_as('puckc.wasm', built.bytes);
  const saveLog = make(files, 'button', 'Save build log');
  saveLog.onclick = () => at.save_as('puckc.log', transcript);
  function draw() {
    const stale = built && built.version !== revision;
    const changed = is_changed();
    const hint = stale ? 'Sources changed. Build again to include the latest edits.' : message;
    result.textContent = hint || (is_own ? 'This is a workshop that you built.' : '');
    save.hidden = !built?.bytes;
    saveLog.hidden = !!cancel || !transcript;
    open.hidden = !is_own && !builds?.now;
    files.hidden = !result.textContent && save.hidden && saveLog.hidden && open.hidden;
    const building = feedback.dataset.state === 'building';
    const cancellable = building && cancel && !checking && !pending;
    trigger.disabled = building && !cancellable;
    open.disabled = building;
    trigger.dataset.state = feedback.dataset.state || (failed ? 'failed' : changed ? 'draft' : active ? 'custom' : '');
    trigger.textContent = cancellable ? 'Cancel' : 'Build';
    trigger.setAttribute('aria-label', trigger.textContent);
    trigger.title = cancellable ? 'Cancel the build' : building ? 'Building the current world' : 'Rebuild the current world, with your edits of the website’s own sources' +
      (hint ? '\n' + hint : '');
  }
  // The compiler and the library that this workshop was built with go on with it.
  const begins = async () => {
    builds = await keeper('state').catch(() => undefined);
    draw();
    if (!is_own) return;
    const was = await load(made_drafts);
    if (!was) return;
    await read_drafts();
    const given = new Map(unpack(was).list()), library = [...given].filter(([path]) => is_library(path));
    const compiler = await load(made_compiler);
    used = given;
    if (!compiler && !library.length) return;
    base = await at.author_parts();
    active = built = { module: compiler ? await WebAssembly.compile(compiler) : base.module, library, bytes: compiler, version: revision };
    message = uses();
    draw();
  };
  // Shows what somebody was at before this workshop took the place of another one.
  const goes_on = async () => {
    let was;
    try {
      was = JSON.parse(sessionStorage.getItem(goes_on_at));
      if (!is_own) sessionStorage.removeItem(goes_on_at);
    } catch { return; }
    if (!was || (was.scope && !names[was.scope])) return;
    if (was.scope) {
      page.tell('scope', was.scope);
      await browse(was.scope);
    }
    if (!was.file) return;
    await at.open_file(was.file);
    at.restore_folders(was.file);
    at.editor.tell('go', was.file, was.line, was.column);
  };
  draw();
  const tools = {
    sources, edit, clearBuild, goes_on, world: () => browse(''), get active() { return active; },
    changed(files) {
      if (!pending && !cancel && feedback.textContent) clearBuild();
      at.views.changed(files);
    },
    selected(path) {
      at.views.selected(path);
      current = path;
    },
  };
  tools.ready = begins().catch(at.say_error);
  return tools;
}
