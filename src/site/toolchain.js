// Keep drafts apart from the world's edits. Only an explicit choice installs a snapshot, and only in
// this tab. In particular the worker that builds the compiler always runs the bundled compiler.
export function toolchain(at, desk) {
  const { page } = at, box = document.getElementById('build');
  const prefix = '/draft/' + at.version, sources = new Map(), drafts = new Map();
  const decode = bytes => new TextDecoder().decode(bytes);
  const library = path => path.startsWith('/src/std/');
  const log = (kind, text) => page.tell('tool_log', kind, text);
  let scope = '', loading, ready, tree, base, inputs, current, active, built, cancel, message = '', transcript = '';
  const load = async () => {
    const [parts, extra, saved] = await Promise.all([at.author_parts(), at.tree_parts(), at.kept.read(prefix + '/')]);
    if (!extra) throw new Error('This site has no compiler sources.');
    if (decode(extra.get('/web/tree-of')) !== at.version) throw new Error('Sources changed. Reload this page.');
    base = parts.files;
    tree = extra;
    inputs = decode(tree.get('/programs/compiler/Web.sources')).trim().split(/\s+/).map(path => '/' + path);
    for (const path of [...base.all.keys(), ...tree.all.keys()]) {
      if (path.endsWith('.puck') && (library(path) || inputs.some(root => path === root || path.startsWith(root + '/')))) {
        sources.set(path, tree.get(path) ?? base.get(path));
      }
    }
    for (const [key, bytes] of saved) {
      const path = key.slice(prefix.length);
      if (sources.has(path)) { drafts.set(path, bytes); sources.set(path, bytes); }
    }
    at.refresh(sources, base.all.keys(), inputs);
    ready = true;
  };
  const browse = async name => {
    scope = name;
    if (!scope) {
      if (!ready) message = '';
      draw();
      at.restore_folders();
      return;
    }
    if (!ready) message = 'Loading sources…';
    draw();
    try {
      await (loading ??= load().catch(error => { loading = null; throw error; }));
      if (name !== scope) return;
      const files = scope === 'drafts' ? [...drafts.keys()].sort()
        : [...sources.keys()].filter(path => library(path) === (scope === 'std')).sort();
      // Sorting full paths interleaves a folder's files with its subfolders. Give each directory
      // a single disclosure, keeping the sorted order inside it.
      const groups = Map.groupBy(files, path => path.slice(0, path.lastIndexOf('/') + 1));
      const list = [...groups.keys()].sort().flatMap(folder => groups.get(folder)).join('\n');
      if ((!files.length && scope !== 'drafts') || files.length > 1024 || new TextEncoder().encode(list).length > 65536) {
        throw new Error('Cannot display the complete source list.');
      }
      if (message === 'Loading sources…') message = '';
      page.tell('catalog', name, list);
      at.restore_folders();
    } catch (error) { if (name === scope) message = error.message; }
    draw();
  };
  at.hear('browses', ({ text }) => browse(text));
  const build = async () => {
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
      job = await at.compile(args, [...base.list(), ...tree.list(), ...drafts], changed => {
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
      log(at.own_word, 'Built puckc.wasm. Choose Use build to run this world with it.\n');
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
  const use = next => {
    active = next;
    message = '';
    draw();
    at.rebuild().catch(at.say_error);
  };
  const edit = (path, bytes) => {
    const original = tree.get(path) ?? base.get(path);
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
  function draw() {
    box.replaceChildren();
    if (!scope && !active && !cancel && !built && !message) return;
    const add = (tag, label, action) => {
      const node = document.createElement(tag);
      node.textContent = label;
      if (action) node.onclick = action;
      box.append(node);
    };
    const count = drafts.size;
    add('p', (active ? 'Custom compiler' : 'Bundled compiler') + (count ? ' · ' + count + ' edited' : ''));
    if (scope && ready) {
      if (scope === 'drafts' && !count) add('p', 'No compiler or library edits.');
      else if (active && active !== built) add('p', 'Changes need a new build.');
      else if (!active && !built && !cancel) add('p', 'Build includes library edits.');
    }
    if (message) add('p', message);
    if (cancel) add('button', 'Cancel build', cancel);
    else if (ready && scope) add('button', 'Build compiler', build);
    if (built && built !== active) add('button', 'Use build', () => use(built));
    if (active) add('button', 'Use bundled', () => use(null));
    if (built) add('button', 'Save .wasm', () => at.save_as('puckc.wasm', built.bytes));
    if (!cancel && transcript) add('button', 'Save build log', () => at.save_as('puckc.log', transcript));
    if (scope && drafts.has(current) && !cancel) add('button', 'Revert file', () => {
      const bytes = tree.get(current) ?? base.get(current);
      edit(current, bytes);
      at.refresh(new Map([[current, bytes]]));
    });
  }
  return {
    sources, edit, world: () => browse(''), get active() { return active; },
    selected(path) {
      if (current === path) return;
      current = path;
      draw();
    },
  };
}
