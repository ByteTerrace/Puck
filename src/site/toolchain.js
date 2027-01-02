// Only an explicit build activates compiler edits, and only in this tab.
// The worker that builds the compiler always runs the bundled compiler.
import { make } from './desk.js';
import { sameSource } from './system.js';

export function toolchain(at, desk) {
  const { page } = at, status = document.getElementById('source-status');
  status.setAttribute('role', 'status');
  const mount = document.getElementById('build');
  const feedback = make(mount, 'span');
  feedback.setAttribute('role', 'status');
  const trigger = make(mount, 'button', 'Build');
  const prefix = '/draft/' + at.version, sources = new Map(), drafts = new Map();
  const decode = bytes => new TextDecoder().decode(bytes);
  const library = path => path.startsWith('/src/std/');
  const log = (kind, text) => page.tell('tool_log', kind, text);
  let scope = '', loading, ready, tree, base, inputs, current, active, built, cancel, message = '', transcript = '';
  let revision = 0, failed = false, pending, dismiss, checking = false;
  const buildLimit = 10 * 60 * 1000;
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
  const load = async () => {
    const [parts, extra, saved] = await Promise.all([at.author_parts(), at.tree_parts(), at.kept.read(prefix + '/')]);
    if (!extra) throw new Error('This site has no compiler sources.');
    if (decode(extra.get('/web/tree-of')) !== at.version) throw new Error('Sources changed. Reload this page.');
    base = parts;
    tree = extra;
    inputs = decode(tree.get('/programs/compiler/Web.sources')).trim().split(/\s+/).map(path => '/' + path);
    for (const path of [...base.files.all.keys(), ...tree.all.keys()]) {
      if (path.endsWith('.puck') && (library(path) || inputs.some(root => path === root || path.startsWith(root + '/')))) {
        const original = tree.get(path) ?? base.files.get(path);
        at.originals.set(path, original);
        sources.set(path, original);
      }
    }
    for (const [key, bytes] of saved) {
      const path = key.slice(prefix.length);
      if (sources.has(path)) { drafts.set(path, bytes); sources.set(path, bytes); }
    }
    at.refresh(sources, base.files.all.keys(), inputs);
    ready = true;
  };
  const ensureSources = () => loading ??= load().catch(error => { loading = null; throw error; });
  const inScope = path => library(path) === (scope === 'std');
  const showDrafts = () => at.views.browse(scope, [...drafts.keys()].filter(inScope).sort());
  const browse = async name => {
    scope = name;
    at.views.browse(scope, null);
    if (!scope) {
      status.textContent = '';
      draw();
      at.restore_folders();
      return;
    }
    status.textContent = ready ? '' : 'Loading sources…';
    try {
      await ensureSources();
      if (name !== scope) return;
      const files = [...sources.keys()].filter(inScope).sort();
      // Put a directory's own files after its subdirectories. The nested view consumes the list
      // once, so every subtree must be contiguous, including paths with a shared prefix.
      const groups = Map.groupBy(files, path => path.slice(0, path.lastIndexOf('/') + 1));
      const folders = [...groups.keys()].sort((a, b) => {
        if (a === b) return 0;
        if (a.startsWith(b)) return -1;
        if (b.startsWith(a)) return 1;
        return a < b ? -1 : 1;
      });
      const list = folders.flatMap(folder => groups.get(folder)).join('\n');
      if (!files.length || files.length > 1024 || new TextEncoder().encode(list).length > 65536) {
        throw new Error('Cannot display the complete source list.');
      }
      status.textContent = '';
      page.tell('catalog', name, list);
      showDrafts();
      at.restore_folders(current);
    } catch (error) { if (name === scope) status.textContent = error.message; }
    draw();
  };
  at.hear('browses', ({ text }) => browse(text));
  const build = async () => {
    const output = '/out/puckc.wasm';
    let bytes, job, timer;
    const cancelled = new Promise((_, reject) => {
      cancel = () => reject(new Error('Build cancelled.'));
      timer = setTimeout(() => reject(new Error('Build timed out.')), buildLimit);
    });
    failed = false;
    // Keep Build in place while checking for drafts. Offer Cancel only for a compiler build.
    checking = !ready && !scope;
    report('building', 'Building…');
    try {
      // World authors do not need to download the source tree. Check for edits saved
      // in a previous session before taking that shortcut.
      const fromSource = !!scope;
      if (checking) {
        const saved = await Promise.race([at.kept.read(prefix + '/'), cancelled]);
        checking = false;
        if (!ready && !saved.length) return rebuild();
      }
      if (!ready) {
        message = 'Loading sources…';
        draw();
        await Promise.race([ensureSources(), cancelled]);
      }
      if (!fromSource && (!drafts.size || active?.version === revision)) {
        if (!drafts.size && active?.version !== revision) active = null;
        return rebuild();
      }
      transcript = '';
      built = null;
      const version = revision;
      const args = ['link', ...inputs, '--platform', 'web', '--out-file', output, '--cache-read-only'];
      const libraryEdits = [...drafts].filter(([path]) => library(path));
      message = 'Building compiler…';
      draw();
      log(at.own_word, 'Building puckc.wasm with the bundled compiler…\n');
      job = at.compile(base, args, [...base.files.list(), ...tree.list(), ...drafts], changed => {
        for (const [path, data] of changed) if (path === output) bytes = data;
      }, (kind, text) => {
        transcript += text;
        log(kind, text);
      });
      const code = await Promise.race([job.done, cancelled]);
      if (code || !bytes?.length) {
        // Notes can displace the first error from the rolling console.
        const first = transcript.split('\n').find(line => /: error\b|^error\b/i.test(line));
        if (first) log(2, first + '\n');
        throw new Error('Build failed. See Console.');
      }
      const module = await Promise.race([WebAssembly.compile(bytes), cancelled]);
      built = { module, library: libraryEdits, bytes, version };
      const incomplete = transcript.match(/\d+ functions? (?:was|were) not judged whole for memory/);
      if (version !== revision) {
        message = 'Sources changed while building. Build again to use the latest edits.';
        log(at.own_word, message + '\n');
        report('draft', 'Edits pending');
        return;
      }
      active = built;
      message = 'Using the custom compiler.' + (incomplete ? ' ' + incomplete[0] + '.' : '');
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
    at.keep([[prefix + path, same ? null : bytes]]);
    // A build belongs to the inputs posted to its worker. Later edits go into the next build.
    revision++;
    if (scope && was !== drafts.size && inScope(path)) showDrafts();
    at.diff.updated(path);
    if (!pending && !cancel) clearBuild(); else draw();
  };
  trigger.onclick = () => cancel ? cancel() : build();
  const files = make(document.querySelector('#settings [popover]'), 'section');
  files.className = 'compiler-tools';
  make(files, 'h3', 'Compiler');
  const result = make(files, 'small');
  result.setAttribute('role', 'status');
  const reset = make(files, 'button', 'Use bundled compiler');
  reset.onclick = () => { active = null; message = 'Using the bundled compiler.'; draw(); rebuild(); };
  const save = make(files, 'button', 'Save compiler (.wasm)');
  save.onclick = () => at.save_as('puckc.wasm', built.bytes);
  const saveLog = make(files, 'button', 'Save build log');
  saveLog.onclick = () => at.save_as('puckc.log', transcript);
  function draw() {
    const stale = built && built.version !== revision;
    const changed = active ? active.version !== revision : drafts.size > 0;
    const hint = stale ? 'Sources changed. Build again to include the latest edits.' : message;
    result.textContent = hint;
    save.hidden = !built;
    saveLog.hidden = !!cancel || !transcript;
    reset.hidden = !active || !!cancel;
    files.hidden = !hint && save.hidden && saveLog.hidden && reset.hidden;
    const building = feedback.dataset.state === 'building';
    const cancellable = building && cancel && !checking && !pending;
    trigger.disabled = building && !cancellable;
    reset.disabled = building;
    trigger.dataset.state = feedback.dataset.state || (failed ? 'failed' : changed ? 'draft' : active ? 'custom' : '');
    trigger.textContent = cancellable ? 'Cancel' : 'Build';
    trigger.setAttribute('aria-label', trigger.textContent);
    trigger.title = cancellable ? 'Cancel compiler build' : building ? 'Building the current world' : 'Rebuild the current world with your compiler and standard library edits' +
      (hint ? '\n' + hint : '');
  }
  draw();
  return {
    sources, edit, clearBuild, world: () => browse(''), get active() { return active; },
    changed(files) {
      if (!pending && !cancel && feedback.textContent) clearBuild();
      at.views.changed(files);
    },
    selected(path) {
      at.views.selected(path);
      current = path;
    },
  };
}
