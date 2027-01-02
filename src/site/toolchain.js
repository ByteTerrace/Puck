// Only an explicit build activates compiler edits, and only in this tab.
// The worker that builds the compiler always runs the bundled compiler.
import { make } from './desk.js';

export const sameSource = (bytes, original) => bytes === original ||
  (bytes.length === original.length && bytes.every((b, i) => b === original[i]));

export function toolchain(at, desk) {
  const { page } = at, status = document.getElementById('source-status');
  status.setAttribute('role', 'status');
  const trigger = make(document.getElementById('build'), 'button', 'Build');
  const prefix = '/draft/' + at.version, sources = new Map(), drafts = new Map();
  const decode = bytes => new TextDecoder().decode(bytes);
  const library = path => path.startsWith('/src/std/');
  const log = (kind, text) => page.tell('tool_log', kind, text);
  let scope = '', loading, ready, tree, base, inputs, current, active, built, cancel, message = '', transcript = '';
  let revision = 0, failed = false;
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
      timer = setTimeout(() => reject(new Error('Build timed out.')), 10 * 60 * 1000);
    });
    failed = false;
    try {
      // World authors do not need to download the source tree. Check for edits saved
      // in a previous session before taking that shortcut.
      const fromSource = !!scope;
      if (!ready && !fromSource) {
        const saved = await Promise.race([at.kept.read(prefix + '/'), cancelled]);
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
        return;
      }
      active = built;
      message = 'Using the custom compiler.' + (incomplete ? ' ' + incomplete[0] + '.' : '');
      log(at.own_word, message + ' Rebuilding the world.\n');
      rebuild();
    } catch (error) {
      message = error.message;
      failed = message !== 'Build cancelled.';
      log(2, message + '\n');
      if (failed) { desk.showOutput(); page.tell('console'); }
    } finally {
      clearTimeout(timer);
      job?.worker.terminate();
      cancel = null;
      draw();
    }
  };
  const rebuild = () => at.rebuild().catch(at.say_error);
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
    draw();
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
    trigger.dataset.state = cancel ? 'building' : failed ? 'failed' : changed ? 'draft' : active ? 'custom' : '';
    trigger.textContent = cancel ? 'Cancel' : 'Build';
    trigger.title = cancel ? 'Cancel compiler build' : 'Build world and include compiler and library edits' +
      (hint ? '\n' + hint : '');
  }
  draw();
  return {
    sources, edit, changed: at.views.changed, world: () => browse(''), get active() { return active; },
    selected(path) {
      at.views.selected(path);
      current = path;
    },
  };
}
