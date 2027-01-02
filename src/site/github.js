// Puts `<puck-github>` (`site_hub.puck`) into the workshop. What it asks for a program does in `git_worker.js`, over
// the sources of a world and its repository of Git, which this browser keeps below `/repos/<world>/`.

import './site_hub.js';

const repos = folder => `/repos/${folder}/`, sources = folder => `/worlds/${folder}/`;
const lost = 'The Workshop needs local storage to sync with GitHub. Check your browser’s storage settings, close other Puck tabs and reload this one.';
const no_key = 'Paste your GitHub personal access token to continue.';
const broken = 'The GitHub operation failed. Try again or reload the page.';

// [take] makes a world of sources that came. Returns what the menus and the steps with worlds use.
export function github(at, take) {
  const { kept, worlds } = at;
  const element = document.createElement('puck-github');
  element.style.display = 'contents';
  document.body.append(element);
  for (const name of ['keydown', 'keyup', 'paste', 'copy', 'cut']) element.addEventListener(name, event => event.stopPropagation());

  // The field for the key is one of the page and not of the program, which so never has the key in its memory. It is
  // empty again as soon as the worker has it. A password manager can keep the key, if the user has it do that.
  const field = document.createElement('input');
  Object.assign(field, { type: 'password', name: 'github-key', className: 'field', autocomplete: 'current-password', placeholder: 'github_pat_…' });
  field.setAttribute('aria-label', 'Personal access token');
  const places = new MutationObserver(() => {
    const place = element.shadowRoot.getElementById('key');
    if (place && !place.contains(field)) place.append(field);
  });
  places.observe(element.shadowRoot, { childList: true, subtree: true });
  // The workshop stays open beside a page of GitHub.
  element.shadowRoot.addEventListener('click', event => {
    const link = event.composedPath().find(one => one.tagName === 'A');
    if (link) Object.assign(link, { target: '_blank', rel: 'noopener noreferrer' });
  }, true);

  // ---- The worker

  let has_key = false;
  let worker, last = 0, folder = '', is_opening = false, is_at_work = false;
  const asked = new Map();
  const fails = () => {
    for (const { done } of asked.values()) done({ ended: null, why: 'The Git client failed to start in this browser.', changed: [] });
    asked.clear();
    // It had the key, and the next one has none.
    worker?.terminate();
    worker = undefined;
    element.tell('key', has_key = false);
  };
  const begins = () => {
    if (worker) return;
    worker = new Worker(new URL('git_worker.js', import.meta.url), { type: 'module' });
    worker.onerror = fails;
    worker.onmessage = ({ data }) => {
      const own = asked.get(data.number);
      if (!own) return;
      if ('text' in data) { own.hears(data.text); return; }
      asked.delete(data.number);
      own.done(data);
    };
  };
  const hands_over = () => {
    const key = field.value.trim();
    field.value = '';
    if (!key) return;
    begins();
    worker.postMessage({ key });
    element.tell('key', has_key = true);
  };
  const forgets = () => {
    worker?.postMessage({ key: '' });
    element.tell('key', has_key = false);
  };

  // Has the program do [words] over the files of the world [own], and takes what it changed.
  async function work(words, own) {
    const needs_key = ['begin', 'publish', 'bring', 'finish'].includes(words[0]) || (words[0] === 'look' && !is_opening);
    if (is_at_work) return;
    is_at_work = true;
    let why = '', has_told = false;
    element.tell('begins');
    try {
      hands_over();
      if (!has_key && needs_key) { element.tell('line', `f\tk\t${no_key}`); return; }
      begins();
      const given = own ? [...at.list().filter(([path]) => path.startsWith(sources(own))), ...await kept.read(repos(own))] : [];
      const number = last += 1;
      const { ended, why: said, changed } = await new Promise(done => {
        asked.set(number, { done, hears: text => {
          for (const line of text.split('\n')) {
            if (!line) continue;
            if (line.startsWith('f\tk\t')) forgets();
            if (line.startsWith('f\t')) has_told = true;
            // Anything else is an error of the browser, such as a memory that it did not give.
            if (line[1] !== '\t') console.error(line);
            element.tell('line', line);
          }
        } });
        worker.postMessage({ number, words, given, host: globalThis.puck_github?.HOST });
      });
      if (said) console.error(said);
      if (ended !== 0 && !has_told) why = broken;
      await takes(own, changed, words[0] === 'open' && ended === 0);
    } catch (error) {
      at.say_error(error);
      why = broken;
    } finally {
      is_at_work = false;
      element.tell('ends', why);
    }
  }

  async function takes(own, changed, is_new) {
    if (!own) return;
    const ours = changed.filter(([path]) => path.startsWith(repos(own)));
    if (ours.length) await new Promise((done, fail) => kept.write(ours, done, fail));
    const theirs = changed.filter(([path, bytes]) => path.startsWith(sources(own)) && (bytes || at.list().some(([other]) => other === path)));
    if (is_new) {
      take(own, { written: theirs.filter(([, bytes]) => bytes) });
      element.tell('opens', own, names(), false, true);
      // Once this step is over.
      setTimeout(() => work(['state', own], own));
    } else if (theirs.length) {
      at.change(theirs);
      const left = at.sources()[0];
      for (const [path, bytes] of theirs) if (!bytes && left) at.removed(path, left);
    }
  }

  // ---- What the element asks for

  const names = () => [...new Set([...worlds.keys(), ...[...worlds.values()].map(one => one.folder)])].join('\n');
  const has = async own => (await kept.read(`${repos(own)}.git/HEAD`)).length > 0;
  const on = (name, does) => element.addEventListener(name, event => { event.stopPropagation(); does(event.detail); });
  on('look', ({ a }) => work(is_opening ? ['look', a, 'folders'] : ['look', a]));
  on('folders', ({ a, b }) => work(['folders', a, b]));
  on('begin', ({ a, b, c, d }) => work(['begin', folder, a, b, c, d], folder));
  on('import', ({ a, b, c, d }) => { folder = a; work(['open', a, b, c, d], a); });
  on('settle', ({ a, b }) => work(['settle', folder, a, b], folder));
  on('publish', ({ a }) => work(['publish', folder, a], folder));
  for (const word of ['bring', 'finish', 'leave']) on(word, () => work([word, folder], folder));
  on('disconnect', () => { kept.clear(repos(folder)); element.tell('leaves'); });
  on('forget', forgets);
  on('closes', () => { field.value = ''; });

  const opens = async is_import => {
    if (!kept.mine) { at.page.tell('notice', lost, false, false); return; }
    folder = worlds.get(at.picked()).folder;
    is_opening = is_import;
    const is_kept = await has(folder);
    element.tell('opens', folder, names(), is_import, is_kept);
    if (is_kept && !is_import) work(['state', folder], folder);
  };
  at.hear('github', () => opens(false));
  return {
    has,
    open: () => opens(true).catch(at.say_error),
    publish: () => opens(false).catch(at.say_error),
    files_of: own => kept.read(repos(own)),
    drops: own => kept.clear(repos(own)),
    // The repository goes with a world that gets another name here. Its folder there keeps its own.
    moves: async (was, now) => {
      const all = await kept.read(repos(was));
      kept.write([...all.map(([path]) => [path, null]), ...all.map(([path, bytes]) => [repos(now) + path.slice(repos(was).length), bytes])]);
    },
  };
}
