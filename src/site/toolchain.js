// Keep drafts apart from the world's edits. Only an explicit choice installs a snapshot, and only in
// this tab. In particular the worker that builds the compiler always runs the bundled compiler.
import { make, popover } from './desk.js';

export function toolchain(at, desk) {
  const { page } = at, status = document.getElementById('source-status');
  status.setAttribute('role', 'status');
  const { menu, trigger } = popover(document.getElementById('build'), 'Build', 'Build world or compiler');
  const prefix = '/draft/' + at.version, sources = new Map(), drafts = new Map();
  const decode = bytes => new TextDecoder().decode(bytes);
  const library = path => path.startsWith('/src/std/');
  const log = (kind, text) => page.tell('tool_log', kind, text);
  let scope = '', loading, ready, tree, base, inputs, current, active, built, cancel, message = '', transcript = '';
  const load = async () => {
    const [parts, extra, saved] = await Promise.all([at.author_parts(), at.tree_parts(), at.kept.read(prefix + '/')]);
    if (!extra) throw new Error('This site has no compiler sources.');
    if (decode(extra.get('/web/tree-of')) !== at.version) throw new Error('Sources changed. Reload this page.');
    base = parts;
    tree = extra;
    inputs = decode(tree.get('/programs/compiler/Web.sources')).trim().split(/\s+/).map(path => '/' + path);
    for (const path of [...base.files.all.keys(), ...tree.all.keys()]) {
      if (path.endsWith('.puck') && (library(path) || inputs.some(root => path === root || path.startsWith(root + '/')))) {
        sources.set(path, tree.get(path) ?? base.files.get(path));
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
  const browse = async name => {
    scope = name;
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
      const files = scope === 'drafts' ? [...drafts.keys()].sort()
        : [...sources.keys()].filter(path => library(path) === (scope === 'std')).sort();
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
      if ((!files.length && scope !== 'drafts') || files.length > 1024 || new TextEncoder().encode(list).length > 65536) {
        throw new Error('Cannot display the complete source list.');
      }
      status.textContent = files.length ? '' : 'No source drafts';
      page.tell('catalog', name, list);
      at.restore_folders(current);
    } catch (error) { if (name === scope) status.textContent = error.message; }
    draw();
  };
  at.hear('browses', ({ text }) => browse(text));
  const build = async () => {
    if (!ready) {
      compile.disabled = true;
      message = 'Loading sources…';
      draw();
      try { await ensureSources(); }
      catch (error) { message = error.message; return; }
      finally { compile.disabled = false; draw(); }
    }
    const output = '/out/puckc.wasm';
    const args = ['link', ...inputs, '--platform', 'web', '--out-file', output, '--cache-read-only'];
    const libraryEdits = [...drafts].filter(([path]) => library(path));
    let bytes, job, timer;
    const cancelled = new Promise((_, reject) => {
      cancel = () => reject(new Error('Build cancelled.'));
      timer = setTimeout(() => reject(new Error('Build timed out.')), 10 * 60 * 1000);
    });
    transcript = '';
    built = null;
    message = 'Building compiler…';
    draw();
    desk.showOutput();
    page.tell('console');
    log(at.own_word, 'Building puckc.wasm with the bundled compiler…\n');
    try {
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
      built = { module, library: libraryEdits, bytes };
      const incomplete = transcript.match(/\d+ functions? (?:was|were) not judged whole for memory/);
      message = incomplete ? 'Built. ' + incomplete[0] + '.' : 'Build ready.';
      log(at.own_word, 'Built puckc.wasm. Choose Build → Use build to run this world with it.\n');
    } catch (error) {
      message = error.message;
      log(2, message + '\n');
    } finally {
      clearTimeout(timer);
      job?.worker.terminate();
      cancel = null;
      draw();
    }
  };
  const rebuild = () => {
    menu.hidePopover();
    at.rebuild().catch(at.say_error);
  };
  const use = next => {
    active = next;
    draw();
    rebuild();
  };
  const edit = (path, bytes) => {
    const original = tree.get(path) ?? base.files.get(path);
    const same = bytes.length === original.length && bytes.every((b, i) => b === original[i]);
    const was = drafts.size;
    sources.set(path, bytes);
    if (same) drafts.delete(path); else drafts.set(path, bytes);
    at.keep([[prefix + path, same ? null : bytes]]);
    if (cancel) cancel();
    built = null;
    transcript = '';
    message = '';
    if (scope === 'drafts' && was !== drafts.size) browse(scope);
    else draw();
  };
  const section = (kind, label) => {
    const group = make(menu, 'section');
    group.className = kind;
    const heading = make(group, 'div');
    const title = make(heading, 'strong', label);
    const badge = make(heading, 'span');
    const hint = make(group, 'p');
    const actions = make(group, 'div');
    const action = (name, run) => {
      const button = make(actions, 'button', name);
      button.onclick = run;
      return button;
    };
    return { group, title, badge, hint, action };
  };
  const world = section('world-build', 'World');
  world.badge.textContent = 'Automatic';
  world.hint.textContent = 'Changes build as you type.';
  world.action('Rebuild world', rebuild);

  const compiler = section('compiler-build', 'Compiler & library');
  const compile = compiler.action('Build from source', build);
  const stop = compiler.action('Cancel build', () => cancel());
  const activate = compiler.action('Use build', () => use(built));
  activate.className = 'activate';
  const reset = compiler.action('Use bundled', () => use(null));
  const result = make(compiler.group, 'p');
  result.setAttribute('role', 'status');
  const files = make(menu, 'footer');
  const save = make(files, 'button', 'Save .wasm');
  save.onclick = () => at.save_as('puckc.wasm', built.bytes);
  const saveLog = make(files, 'button', 'Save build log');
  saveLog.onclick = () => at.save_as('puckc.log', transcript);
  const revert = make(files, 'button');
  revert.onclick = () => {
    const bytes = tree.get(current) ?? base.files.get(current);
    edit(current, bytes);
    at.refresh(new Map([[current, bytes]]));
  };
  function draw() {
    world.title.textContent = at.picked() || 'World';
    compiler.badge.textContent = active ? 'Custom' : 'Bundled';
    const count = drafts.size;
    compiler.hint.textContent = cancel ? 'See Console for progress.'
      : built && built !== active ? 'Use this build to recompile the world in this tab.'
      : active && active === built ? 'This tab is using your build.'
      : count ? 'The next build will include ' + count + (count === 1 ? ' edited file.' : ' edited files.')
      : 'Build your drafts together, then choose when to switch compilers.';
    result.textContent = message;
    compile.hidden = !!cancel;
    stop.hidden = !cancel;
    activate.hidden = !built || built === active;
    reset.hidden = !active;
    save.hidden = !built;
    saveLog.hidden = !!cancel || !transcript;
    revert.hidden = !!cancel || !drafts.has(current);
    revert.textContent = revert.hidden ? '' : 'Revert ' + current.split('/').pop();
    files.hidden = save.hidden && saveLog.hidden && revert.hidden;
    trigger.dataset.state = cancel || compile.disabled ? 'building' : built && built !== active ? 'ready'
      : count && !built ? 'draft' : active ? 'custom' : '';
    trigger.title = message || compiler.badge.textContent + ' compiler' + (count ? ' · ' + count + ' edited' : '');
  }
  draw();
  return {
    sources, edit, world: () => browse(''), get active() { return active; },
    selected(path) {
      if (current === path) return;
      current = path;
      draw();
    },
  };
}
