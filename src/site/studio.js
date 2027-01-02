// What the workshop does beside writing and playing: worlds and files of one's own, pausing, and taking a world out. The
// decisions are those of `site_workshop.puck`, and what happens to the files is in `site_files.puck`.

import { Files, sameSource, unpack } from './system.js';
import { make, menuKeys, popover, settings } from './desk.js';
import { layout } from './workshop.js';
import { toolchain } from './toolchain.js';
import { comparison } from './diff.js';
import { github } from './github.js';
import { titleOf } from './names.js';
export { page } from './site_workshop.js';

const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);
// What a page needs that only plays. The program of it is `site_game.puck`.
const game_parts = [
  'page.js', 'system.js', 'card.js', 'interface.js', 'host.wasm', 'panel.js', 'names.js', 'site_game.js', 'site_game.css',
  'site_game.wasm', 'puck-32.png',
];

const is_new = new URLSearchParams(location.search).has('new');
const shows_all = new URLSearchParams(location.search).has('worlds');
// A world in the address: `#world=<name>.<its sources as a ZIP, in base64url>`. It is read before the address changes.
const brought = /^#world=([a-z][a-z0-9_]*)\.([\w-]+)$/.exec(location.hash);
const to_text = bytes => {
  let text = '';
  for (let at = 0; at < bytes.length; at += 8192) text += String.fromCharCode(...bytes.subarray(at, at + 8192));
  return btoa(text).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
};
const from_text = text => Uint8Array.from(atob(text.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
// Messengers cut a link that is much longer.
const long_link = 8000;

// What the dialog tells whoever asked. Anything else that goes wrong is a mistake of the page, for its console.
class Failed extends Error {}

// Browsers can reuse a disclosure at the same position for a different directory.
// Remember the path within its source list. Filtering only expands it temporarily.
function folders(hear, worldMenu) {
  const tree = document.querySelector('.desk .files'), filter = document.querySelector('.desk .filter');
  const scope = document.querySelector('.desk .scope'), opened = new Map();
  // A sibling remains available even when the disclosure is closed.
  const more = make(tree, 'button');
  more.className = 'world-actions';
  more.onclick = () => worldMenu(more);
  // The native picker puts :focus-visible on its selected option even on a mouse press.
  scope.addEventListener('pointerdown', () => scope.setAttribute('data-pointer', ''));
  scope.addEventListener('keydown', () => scope.removeAttribute('data-pointer'));
  const restore = file => {
    const chosen = file?.replace(/^\/(worlds\/)?/, '');
    const searching = !!filter.value.trim();
    more.hidden = true;
    for (const folder of tree.querySelectorAll('details')) {
      const summary = folder.firstElementChild, parent = folder.parentElement;
      const path = (parent === tree ? '' : parent.dataset.path) + summary.textContent + '/';
      folder.dataset.path = path;
      const key = scope.value + '/' + path;
      const count = folder.querySelectorAll('.file-row').length;
      summary.title = path + ' · ' + count + (count === 1 ? ' file' : ' files');
      summary.dataset.count = String(count);
      if (scope.value === 'world' && parent === tree && count) {
        more.hidden = false;
        more.setAttribute('aria-label', 'Actions for ' + summary.textContent);
      }
      if (chosen?.startsWith(path)) opened.set(key, true);
      folder.open = searching || (opened.get(key) ?? parent === tree);
    }
    if (file) tree.querySelector('button[aria-pressed=true]')?.scrollIntoView({ block: 'nearest' });
  };
  tree.addEventListener('toggle', ({ target }) => {
    if (filter.value.trim() || target.tagName !== 'DETAILS' || !target.dataset.path) return;
    opened.set(scope.value + '/' + target.dataset.path, target.open);
  }, true);
  tree.addEventListener('keydown', event => {
    const row = event.target;
    if (event.altKey || event.ctrlKey || event.metaKey || !row.matches('.source, .source-wrong, summary')) return;
    const folder = row.closest('details');
    if (!folder) return;
    if (!['ArrowRight', 'ArrowLeft', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key)) return;
    const isFolder = row.tagName === 'SUMMARY';
    // Closed details can still give their children layout boxes. Only the summary is reachable.
    const rows = document.createTreeWalker(tree, NodeFilter.SHOW_ELEMENT, node => {
      if (node.tagName === 'SUMMARY') return NodeFilter.FILTER_ACCEPT;
      if (node.parentElement.tagName === 'DETAILS' && !node.parentElement.open) return NodeFilter.FILTER_REJECT;
      if (node.classList.contains('file-row')) return NodeFilter.FILTER_SKIP;
      if (node.tagName === 'DETAILS') return node.querySelector('button') ? NodeFilter.FILTER_SKIP : NodeFilter.FILTER_REJECT;
      return node.matches('.source, .source-wrong') ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
    });
    rows.currentNode = row;
    let next;
    switch (event.key) {
      case 'ArrowRight':
        if (isFolder && !folder.open) folder.open = true;
        else if (isFolder) next = rows.nextNode();
        break;
      case 'ArrowLeft':
        if (isFolder && folder.open) folder.open = false;
        else next = (isFolder ? folder.parentElement.closest('details') : folder)?.firstElementChild;
        break;
      case 'ArrowUp': next = rows.previousNode(); break;
      case 'ArrowDown': next = rows.nextNode(); break;
      case 'Home': rows.currentNode = tree; next = rows.firstChild(); break;
      case 'End': rows.currentNode = tree; next = rows.lastChild(); break;
      default: return;
    }
    event.preventDefault();
    next?.focus();
  });
  filter.addEventListener('input', () => queueMicrotask(() => restore()));
  // World files also change on initial load, rename, import and deletion.
  new MutationObserver(() => restore()).observe(tree, { childList: true, subtree: true, characterData: true });
  hear('shows', ({ file }) => restore(file));
  hear('browses', () => restore());
  return restore;
}

// Keep native selection, scrolling and copying when a tap is just for reading.
// Only the source field is gated. Find, Rename and other inputs keep their keyboards.
function touchEditing({ editor, editable }) {
  const root = editor.shadowRoot, mount = document.getElementById('editing');
  const button = make(mount, 'button', 'Edit');
  const coarse = matchMedia('(pointer: coarse)');
  const source = 'textarea.area[name=source]';
  let touch = coarse.matches, editing = false, path;
  const syncField = () => {
    const field = root.querySelector(source);
    if (!field) return;
    const reading = touch && !editing;
    if (field.readOnly !== reading) field.readOnly = reading;
    if (reading && field.inputMode !== 'none') field.inputMode = 'none';
    if (!reading && field.inputMode === 'none') field.removeAttribute('inputmode');
  };
  // Folding and file navigation can replace the area or its attributes.
  const observer = new MutationObserver(syncField);
  // Some phones shrink only the visual viewport when their keyboard opens.
  // Leave pinch zoom alone, and keep Done and the shortcut row within reach.
  const viewport = window.visualViewport;
  const fit = () => {
    if (touch && viewport?.scale === 1) document.body.style.maxHeight = viewport.height + 'px';
    else document.body.style.removeProperty('max-height');
  };
  const setMode = active => {
    editing = active;
    mount.hidden = !touch || !path || !editable(path);
    button.textContent = editing ? 'Done' : 'Edit';
    button.title = editing ? 'Hide keyboard and browse code' : 'Edit code at the cursor';
    button.classList.toggle('editing', editing);
    editor.toggleAttribute('data-browsing', touch && !editing);
    observer.disconnect();
    syncField();
    if (touch && !editing) observer.observe(root, {
      subtree: true, childList: true, attributeFilter: ['readonly', 'inputmode'],
    });
  };
  button.onclick = () => {
    const field = root.querySelector(source);
    if (!field) return;
    // A phone may already have focused the read-only area. Refocus during
    // this tap so it can open the keyboard without losing the selection.
    field.blur();
    setMode(!editing);
    if (editing) field.focus({ preventScroll: true });
  };
  coarse.onchange = () => { touch = coarse.matches; setMode(false); fit(); };
  root.addEventListener('pointerdown', event => {
    if (!touch && event.pointerType === 'touch') { touch = true; setMode(false); fit(); }
    else if (touch && !coarse.matches && event.pointerType === 'mouse') { touch = false; setMode(false); fit(); }
  }, true);
  root.addEventListener('focus', event => {
    if (touch && !editing && event.target.matches(source)) syncField();
  }, true);
  document.querySelector('.switches').addEventListener('click', event => {
    if (editing && event.target.closest('button[aria-pressed=false]')) setMode(false);
  }, true);
  viewport?.addEventListener('resize', fit);
  fit();
  setMode(false);
  return file => {
    if (file === path) return;
    path = file;
    setMode(false);
  };
}

// Autosave is independent of the comparison. A file leaves Changes when it has
// its original bytes again, even if the browser still has an edit for it.
function fileViews(at, fileMenu, diff) {
  const selectSource = touchEditing(at);
  const tree = document.querySelector('.desk .files'), sidebar = tree.parentElement;
  const filter = sidebar.querySelector('.filter'), originals = at.originals;
  const panel = make(sidebar, 'div'), tabs = make(sidebar, 'div');
  panel.className = 'changes';
  tabs.className = 'file-tabs';
  tabs.setAttribute('role', 'tablist');
  tabs.setAttribute('aria-label', 'File browser');
  const files = make(tabs, 'button', 'Files'), changes = make(tabs, 'button', 'Changes');
  const badge = make(changes, 'span');
  badge.setAttribute('aria-hidden', 'true');
  for (const [tab, view, id] of [[files, tree, 'files'], [changes, panel, 'changes']]) {
    tab.id = id + '-tab';
    view.id = id + '-panel';
    tab.setAttribute('role', 'tab');
    tab.setAttribute('aria-controls', view.id);
    view.setAttribute('role', 'tabpanel');
    view.setAttribute('aria-labelledby', tab.id);
    tab.onclick = () => select(tab);
  }
  const worldChanges = new Map();
  let scope = '', drafts, current, shownFilter;
  const highlight = () => {
    for (const button of panel.querySelectorAll('button.source')) {
      button.setAttribute('aria-pressed', String(button.title === (diff.path ?? current)));
    }
  };
  const draw = () => {
    const world = at.worlds.get(at.picked());
    if (!world) return;
    const prefix = '/worlds/' + world.folder + '/';
    const paths = scope ? drafts : [...worldChanges.keys()].filter(path => path.startsWith(prefix)).sort();
    const count = paths?.length ?? 0;
    badge.hidden = !count;
    badge.textContent = String(count);
    changes.setAttribute('aria-label', count ? 'Changes (' + count + ')' : 'Changes');
    if (panel.hidden) return;
    panel.replaceChildren();
    if (!paths) return; // The source picker reports loading and errors.
    shownFilter = filter.value;
    const query = shownFilter.trim().toLowerCase();
    const visible = query ? paths.filter(path => (scope ? path : path.slice(prefix.length)).toLowerCase().includes(query)) : paths;
    const note = make(panel, 'p', scope ? 'Compared with bundled sources' : world.own
      ? 'Changes made in this tab' : 'Compared with the built-in world');
    note.className = 'comparison';
    if (!visible.length) {
      const empty = make(panel, 'div');
      empty.className = 'changes-empty';
      empty.setAttribute('role', 'status');
      make(empty, 'strong', count ? 'No matching changes' : 'No changes');
      make(empty, 'span', count ? 'Try a different file name.' : 'Edited files will appear here.');
      return;
    }
    for (const path of visible) {
      const state = scope ? 'Modified' : worldChanges.get(path);
      const row = make(panel, 'div'), name = path.split('/').pop();
      row.className = 'file-row';
      row.dataset.change = state;
      const button = make(row, 'button');
      button.className = 'source';
      button.title = path;
      button.setAttribute('aria-description', state);
      make(button, 'span', name);
      if (scope) make(button, 'small', path.slice(1, path.lastIndexOf('/')));
      const mark = make(row, 'abbr', state[0]);
      mark.title = state;
      button.onclick = () => diff.show(path);
      const more = make(row, 'button', '⋯');
      more.className = 'more';
      more.setAttribute('aria-label', 'Actions for ' + name);
      more.onclick = () => fileMenu(path, more, button);
    }
    highlight();
  };
  const select = tab => {
    if (tab === files) diff.close();
    for (const [button, view] of [[files, tree], [changes, panel]]) {
      button.setAttribute('aria-selected', String(tab === button));
      button.tabIndex = tab === button ? 0 : -1;
      view.hidden = tab !== button;
    }
    draw();
  };
  tabs.onkeydown = event => {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
    event.preventDefault();
    const next = event.key === 'Home' ? files : event.key === 'End' ? changes : event.target === files ? changes : files;
    select(next);
    next.focus();
  };
  panel.onkeydown = event => {
    if (event.altKey || event.ctrlKey || event.metaKey || !event.target.matches('.source')) return;
    const rows = [...panel.querySelectorAll('.source:enabled')], index = rows.indexOf(event.target);
    const next = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: rows.length - 1 }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    rows[next]?.focus();
  };
  filter.addEventListener('input', () => { if (!panel.hidden) draw(); });
  const changed = all => {
    let dirty = false;
    for (const [path, bytes] of all) {
      if (!path.endsWith('.puck')) continue;
      diff.updated(path);
      const old = originals.get(path);
      let state;
      if (old && !bytes) state = 'Deleted';
      else if (!old && bytes) state = 'Added';
      else if (old && !sameSource(bytes, old)) state = 'Modified';
      if (worldChanges.get(path) === state) continue;
      if (state) worldChanges.set(path, state); else worldChanges.delete(path);
      dirty = true;
    }
    if (dirty && !scope) draw();
  };
  select(files);
  changed(at.edits);
  diff.onchange = highlight;
  return {
    changed,
    selected(path) {
      selectSource(path);
      diff.close();
      current = path;
      if (panel.hidden) return;
      // Opening a file clears the filter in the page model without an input event.
      if (shownFilter !== filter.value) draw();
      else highlight();
    },
    browse(name, paths) {
      if (name !== scope || !name) diff.close();
      scope = name;
      drafts = paths;
      draw();
    },
    // New and imported worlds start clean. A move carries the original snapshot with it.
    begin(name, sources) {
      const prefix = '/worlds/' + name + '/';
      for (const path of originals.keys()) if (path.startsWith(prefix)) originals.delete(path);
      for (const path of worldChanges.keys()) if (path.startsWith(prefix)) worldChanges.delete(path);
      for (const [path, bytes] of sources) originals.set(path, bytes);
    },
  };
}

// The editor ranks the commands and runs the chosen one. Keep keyboard focus in the
// header while a screen reader follows the active option in the list below it.
function commandPalette(at, diff) {
  const { editor, page } = at;
  const host = document.getElementById('commands');
  const field = make(host, 'input');
  field.name = 'command';
  field.placeholder = 'Commands';
  field.autocomplete = 'off';
  field.spellcheck = false;
  field.setAttribute('role', 'combobox');
  field.setAttribute('aria-label', 'Command palette');
  field.setAttribute('aria-autocomplete', 'list');
  field.setAttribute('aria-expanded', 'false');
  field.title = 'Command palette (F1 or Ctrl+Shift+P)';
  const key = make(host, 'kbd', 'F1');
  const list = make(document.body, 'div');
  list.id = 'command-results';
  list.popover = 'manual';
  list.setAttribute('role', 'listbox');
  list.setAttribute('aria-label', 'Commands');
  field.setAttribute('aria-controls', list.id);
  let selected, waiting = false;
  const opened = () => list.matches(':popover-open');
  const place = () => {
    if (!opened()) return;
    const box = host.getBoundingClientRect();
    list.style.setProperty('--width', Math.max(box.width, 360) + 'px');
    list.style.left = Math.max(8, Math.min(box.left + (box.width - list.offsetWidth) / 2,
      innerWidth - list.offsetWidth - 8)) + 'px';
    list.style.top = box.bottom + 5 + 'px';
  };
  const open = () => {
    if (opened()) return;
    diff.close();
    page.tell('code');
    key.textContent = 'Esc';
    field.placeholder = 'Search commands…';
    field.setAttribute('aria-expanded', 'true');
    list.showPopover({ source: field });
    place();
  };
  const close = () => {
    if (!opened()) return;
    list.hidePopover();
    list.replaceChildren();
    selected = undefined;
    field.removeAttribute('aria-activedescendant');
    field.setAttribute('aria-expanded', 'false');
    field.placeholder = 'Commands';
    field.value = '';
    key.textContent = 'F1';
  };
  const select = row => {
    selected?.setAttribute('aria-selected', 'false');
    selected = row;
    if (!row) { field.removeAttribute('aria-activedescendant'); return; }
    row.setAttribute('aria-selected', 'true');
    field.setAttribute('aria-activedescendant', row.id);
    row.scrollIntoView({ block: 'nearest' });
  };
  const take = row => {
    if (waiting || !row) return;
    close();
    field.blur();
    editor.tell('command', 'take', row.dataset.index);
  };
  editor.addEventListener('commands', event => {
    event.stopPropagation();
    open();
    field.focus({ preventScroll: true });
    waiting = false;
    list.replaceChildren();
    const text = event.detail.text;
    if (!text.includes('\t')) {
      make(list, 'div', text || 'No matching commands').setAttribute('role', 'status');
    } else {
      for (const line of text.trimEnd().split('\n')) {
        const [title, shortcut] = line.split('\t');
        const index = list.childElementCount;
        const row = make(list, 'div', title);
        row.id = 'command-' + index;
        row.dataset.index = index;
        row.setAttribute('role', 'option');
        if (shortcut) make(row, 'kbd', shortcut);
        row.onclick = () => take(row);
      }
    }
    list.scrollTop = 0;
    select(list.querySelector('[role=option]'));
  });
  editor.tell('picker', 'header');
  field.onfocus = () => {
    if (opened()) return;
    open();
    waiting = true;
    editor.tell('picker', 'commands');
  };
  field.oninput = () => {
    waiting = true;
    editor.tell('command', 'filter', field.value);
  };
  field.onblur = () => {
    if (!opened()) return;
    close();
    editor.tell('picker', 'dismiss');
  };
  list.onmousedown = event => event.preventDefault();
  field.onkeydown = event => {
    if (event.isComposing) return;
    if (event.key === 'Escape') {
      field.blur();
      editor.tell('focus');
    } else if (event.key === 'Enter') take(selected);
    else if (event.key === 'ArrowUp' || event.key === 'ArrowDown') {
      if (!waiting && selected) select(event.key === 'ArrowUp'
        ? selected.previousElementSibling ?? list.lastElementChild
        : selected.nextElementSibling ?? list.firstElementChild);
    } else return;
    event.preventDefault();
  };
  window.addEventListener('resize', place);
  new ResizeObserver(place).observe(host);
  return () => field.focus({ preventScroll: true });
}

// One transient menu for the two switchers and the file tree. A context click never
// opens a different document just to set the target of a destructive operation.
function menus(at, browserMenu, save_as, manageWorlds, diff, hub) {
  const { page, editor, hear, worlds } = at;
  const tree = document.querySelector('.desk .files');
  // Puck draws the contents. The browser pairs each trigger with its own top-layer panel.
  for (const [id, label, title] of [
    ['export', 'Export', 'Build a game, copy a link or save source files'],
    ['help', 'Help', 'Keyboard shortcuts and language help'],
  ]) {
    const host = document.getElementById(id);
    const { menu } = popover(host, label, title, host.nextElementSibling);
    menu.addEventListener('beforetoggle', event => {
      const opening = event.newState === 'open';
      page.tell('sheet', id, opening);
      if (id !== 'export' || !opening) return;
      const name = at.picked();
      hub.has(worlds.get(name).folder).then(connected => {
        if (name === at.picked()) page.tell('connected', connected);
      }).catch(at.say_error);
    });
  }
  const commands = commandPalette(at, diff);
  document.addEventListener('keydown', event => {
    if (event.defaultPrevented || event.target === editor || at.is_played() || document.querySelector('dialog[open]')) return;
    if (event.key === 'F1' || ((event.ctrlKey || event.metaKey) && event.shiftKey && event.key.toLowerCase() === 'p')) {
      event.preventDefault();
      commands();
    }
  });

  const menu = make(document.body, 'div');
  menu.className = 'switch-menu';
  menu.tabIndex = -1;
  menu.popover = 'auto';
  menu.id = 'workshop-menu';
  let anchor, closing;
  const close = () => { if (menu.matches(':popover-open')) menu.hidePopover(); };
  menu.addEventListener('beforetoggle', event => {
    if (event.newState === 'closed') {
      anchor?.setAttribute('aria-expanded', 'false');
      anchor?.removeAttribute('aria-controls');
      anchor = null;
    }
  });
  // Light dismissal runs before the triggering click.
  document.addEventListener('pointerdown', event => {
    closing = anchor?.contains(event.target) ? anchor : null;
  }, true);
  let width = innerWidth;
  window.addEventListener('resize', () => {
    // The on-screen keyboard changes the height while filtering.
    if (width !== innerWidth) close();
    width = innerWidth;
  });
  tree.parentElement.addEventListener('scroll', close, true);
  const item = (label, run, chosen = false) => {
    const button = make(menu, 'button', label);
    if (menu.getAttribute('role') === 'menu') button.setAttribute('role', 'menuitem');
    if (chosen) button.setAttribute('aria-current', 'true');
    button.onclick = () => { close(); run(); };
    return button;
  };
  const section = text => make(menu, 'strong', text);
  const open = (source, name, kind, point) => {
    close();
    menu.replaceChildren();
    if (!source || (source === closing && !point)) { closing = null; return false; }
    anchor = source;
    anchor.setAttribute('aria-expanded', 'true');
    anchor.setAttribute('aria-controls', menu.id);
    menu.dataset.kind = kind;
    menu.toggleAttribute('data-pointer', !anchor.matches(':focus-visible'));
    menu.setAttribute('role', kind === 'worlds' ? 'dialog' : 'menu');
    menu.setAttribute('aria-label', name);
    return true;
  };
  const show = point => {
    const box = anchor.getBoundingClientRect(), gap = 6;
    menu.showPopover({ source: anchor });
    const x = point?.clientX ?? box.left, y = point?.clientY ?? box.bottom + gap;
    const above = (point?.clientY ?? box.top) - menu.offsetHeight - gap;
    menu.style.left = Math.max(gap, Math.min(x, innerWidth - menu.offsetWidth - gap)) + 'px';
    menu.style.top = Math.max(gap, y + menu.offsetHeight > innerHeight && above >= gap
      ? above : Math.min(y, innerHeight - menu.offsetHeight - gap)) + 'px';
    const search = menu.querySelector('input');
    // A right-click can leave keyboard focus in the editor. Don't outline an arbitrary first action.
    const focus = search ? (matchMedia('(pointer: fine)').matches ? search : menu)
      : !point && anchor.matches(':focus-visible') ? menu.querySelector('button:enabled') : menu;
    focus.focus({ preventScroll: true });
    menu.scrollTop = 0;
  };
  menu.addEventListener('keydown', event => {
    menu.removeAttribute('data-pointer');
    if (event.key === 'Escape') { event.preventDefault(); const source = anchor; close(); source?.focus(); return; }
    if (event.key === 'Tab') {
      if (menu.getAttribute('role') === 'dialog') return;
      const source = anchor;
      close();
      source?.focus();
      return;
    }
    if (event.target.type === 'search' && event.key === 'Enter' && !event.isComposing) {
      // Hiding the popover restores focus to its trigger. Do not activate that button as well.
      event.preventDefault();
      menu.querySelector('button.world:not([hidden])')?.click();
      return;
    }
    menuKeys(menu, event);
  });
  menu.addEventListener('focusout', event => {
    if (event.relatedTarget && !menu.contains(event.relatedTarget)) close();
  });
  const manage = (action, path = '') => {
    if (action === 'import') page.files.clear();
    page.tell('manage', action, path);
  };
  const switchWorld = () => {
    if (!open(document.querySelector('.world-button'), 'Switch world', 'worlds')) return;
    const current = at.picked();
    const search = make(menu, 'input');
    search.name = 'world-search';
    search.type = 'search';
    search.onpointerdown = () => menu.setAttribute('data-pointer', '');
    search.placeholder = 'Find a world';
    search.setAttribute('aria-label', search.placeholder);
    item('New world…', () => page.tell('new'));
    item('Import…', () => manage('import'));
    item('Open from GitHub…', hub.open);
    item('Publish or sync with GitHub…', hub.publish);
    item('Copy world…', () => manage('copy'));
    item('Manage worlds…', manageWorlds);
    const alphabet = new Intl.Collator('en', { numeric: true });
    for (const own of [true, false]) {
      const names = [...worlds.keys()].filter(name => !!worlds.get(name).own === own);
      if (!names.length) continue;
      names.sort((a, b) => alphabet.compare(titleOf(a), titleOf(b)));
      section(own ? 'Your worlds' : 'Built-in worlds');
      for (const name of names) item(titleOf(name), () => {
        if (name !== current) at.go(name);
      }, name === current).className = 'world';
    }
    const empty = make(menu, 'small', 'No matching worlds');
    empty.hidden = true;
    search.oninput = () => {
      const query = search.value.trim().toLowerCase();
      let count = 0;
      for (const row of menu.querySelectorAll('button, strong')) {
        const world = row.classList.contains('world');
        row.hidden = !!query && (!world || !row.textContent.toLowerCase().includes(query));
        if (world && !row.hidden) count++;
      }
      empty.hidden = count > 0;
      menu.scrollTop = 0;
    };
    show();
  };
  const worldMenu = (source, point) => {
    if (!open(source, 'World actions for ' + titleOf(at.picked()), 'actions', point)) return;
    item('Rename…', () => manage('rename-world'));
    item('Copy world…', () => manage('copy'));
    make(menu, 'hr');
    item('Manage worlds…', manageWorlds);
    show(point);
  };
  const fileMenu = (path, source, row, point) => {
    const name = path.split('/').pop();
    if (!open(source, 'File actions for ' + name, row ? 'actions' : 'files', point)) return;
    const files = at.sources(), here = files.includes(path);
    const state = row?.closest('[data-change]')?.dataset.change;
    if (state) {
      item('Show changes', () => diff.show(path));
      if (state !== 'Deleted') item('Open file', () => {
        diff.close();
        page.tell('code');
        editor.tell('go', path, 1, 1);
      });
      item('Revert changes…', () => diff.ask(path)).className = 'remove';
    } else if (row) {
      item('Open', () => row.click());
    } else {
      const go = item('Go to file…', () => editor.tell('picker', 'files'));
      make(go, 'kbd', 'Ctrl+P');
      if (here) {
        make(menu, 'hr');
        for (const file of files) item(file.split('/').pop(), () => {
          if (file !== path) at.show(file);
          editor.tell('focus');
        }, file === path);
      }
    }
    make(menu, 'hr');
    item('Copy path', async () => {
      try { await navigator.clipboard.writeText(path); page.tell('notice', 'Copied ' + path, false, false); }
      catch { page.tell('notice', 'The browser blocked clipboard access.', false, false); }
    });
    if (state !== 'Deleted') item('Download file', async () => {
      try {
        const bytes = await at.bytes_of(path);
        if (!bytes) throw new Failed('This file is no longer available.');
        save_as(name, bytes);
      } catch (error) { page.tell('notice', error.message, false, false); }
    });
    if (here) {
      make(menu, 'hr');
      item('Rename…', () => manage('rename', path));
    }
    if (here && worlds.get(at.picked()).own) {
      const remove = item('Delete…', () => manage('delete', path));
      remove.className = 'remove';
      if (files.length === 1) {
        remove.disabled = true;
        remove.title = 'A world needs at least one file.';
        remove.setAttribute('aria-description', remove.title);
      }
    }
    show(point);
  };
  hear('menu', ({ text, file }) => {
    if (text === 'close') return document.querySelector('.bar > :popover-open')?.hidePopover();
    if (text === 'worlds') return switchWorld();
    if (text === 'files') return fileMenu(file, document.querySelector('.desk .current'));
    const row = tree.querySelector('button[title="' + CSS.escape(file) + '"]');
    if (row) fileMenu(file, row.nextElementSibling, row);
  });
  tree.parentElement.addEventListener('contextmenu', event => {
    if (browserMenu.checked || event.shiftKey) return;
    const point = event.clientX || event.clientY ? event : undefined;
    const folder = event.target.closest('.files:has(> .world-actions:not([hidden])) > details > summary.folder');
    if (folder) {
      event.preventDefault();
      return worldMenu(tree.querySelector('.world-actions'), point);
    }
    const row = event.target.closest('.source, .source-wrong');
    if (!row || row.disabled || !row.title) return;
    event.preventDefault();
    fileMenu(row.title, row, row, point);
  });

  // The browser may leave the caret at either end of a selection. Capture the same cell as
  // Ctrl+click before the menu takes focus, and let the editor map it through any folds.
  editor.shadowRoot.addEventListener('contextmenu', event => {
    const field = event.target;
    if (event.defaultPrevented || event.shiftKey || browserMenu.checked || !field.matches('textarea.area')) return;
    const point = event.button === 2 && (event.clientX || event.clientY) ? event : undefined;
    const cell = point ? editor.program.cell_at(field, point) : '';
    if (!open(field, 'Symbol actions', 'symbol', point)) return;
    event.preventDefault();
    const action = (label, shortcut, name) => {
      const button = item(label, () => {
        if (!field.isConnected) return;
        field.focus({ preventScroll: true });
        editor.tell('symbol', name, cell);
      });
      make(button, 'kbd', shortcut);
    };
    action('Go to definition', 'F12', 'definition');
    action('Find all references', 'Shift+F12', 'references');
    make(menu, 'hr');
    action('Rename symbol…', 'F2', 'rename');
    make(menu, 'hr');
    make(item('Command palette…', commands), 'kbd', 'F1');
    show(point);
  });
  return { fileMenu, worldMenu, exportButton: document.querySelector('#export > button') };
}

const sha256 = async bytes => new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
// Whether [bytes] is a PE program for x86-64. The firmware starts only one whose subsystem is that of an EFI application.
const is_pe = (bytes, subsystem) => {
  const header = new DataView(bytes.buffer, bytes.byteOffset, bytes.length);
  const at = bytes.length >= 64 && header.getUint16(0) === 0x4d5a ? header.getUint32(60, true) : bytes.length;
  return at + 94 <= bytes.length && header.getUint32(at, true) === 0x4550 && header.getUint16(at + 4, true) === 0x8664 &&
    (!subsystem || header.getUint16(at + 92, true) === subsystem);
};
const efi_application = 10;
// Files of a store that are of the machine that runs it.
const of_machine = ['running', 'open', 'lock'];
const is_store = store => store.get('install-a')?.length && [...store.keys()].some(path => path.startsWith('objects/')) &&
  [...store.keys()].some(path => path.startsWith('code/x86-64/'));

// The files of the boot folder, as they lie at the top of the medium. The firmware starts the host itself, and the host
// plays only the store whose install record names it.
async function boot_files(files) {
  const program = '/EFI/BOOT/BOOTx64.EFI';
  const root = files.find(([path]) => path.endsWith(program))?.[0].slice(0, -program.length);
  if (!root) throw new Failed('The compiler did not produce a boot program.');
  const medium = files.filter(([path]) => path.startsWith(root + '/EFI/') || path.startsWith(root + '/puck/'))
    .map(([path, bytes]) => [path.slice(root.length + 1), bytes]);
  const store = new Map(medium.filter(([path]) => path.startsWith('puck/')).map(([path, bytes]) => [path.slice(5), bytes]));
  const all = new Map(medium), host = all.get(program.slice(1)), words = all.get('EFI/BOOT/arguments.txt');
  if (!is_store(store) || !words || decode(words).split(' ').slice(0, 2).join(' ') !== 'run /puck') {
    throw new Failed('The game store is incomplete.');
  }
  if (!is_pe(host, efi_application)) throw new Failed('Unexpected executable format for ' + program + '.');
  const digest = await sha256(host), record = store.get('install-a');
  if (!record.some((_, at) => digest.every((byte, n) => record[at + n] === byte))) {
    throw new Failed('The host does not match the build.');
  }
  return medium.filter(([path]) => !of_machine.includes(path.replace(/^puck\//, ''))).map(([path, bytes]) => ['/pack/' + path, bytes]);
}

// A portable store is rooted at the launcher. Keep the install records and their relative
// paths together. A compiler that stopped after writing only some of them has no game to ship.
async function desktop_files(name, platform, files) {
  const windows = platform === 'windows', suffix = windows ? '.exe' : '';
  const root = files.find(([path]) => path.endsWith('/launcher' + suffix))?.[0].split('/').slice(0, -1).join('/');
  if (!root) throw new Failed('The compiler did not produce a launcher.');
  const store = new Map(files.filter(([path]) => path.startsWith(root + '/'))
    .map(([path, bytes]) => [path.slice(root.length + 1), bytes]));
  const paths = [...store.keys()];
  const host = paths.find(path => path.startsWith('hosts/') && path.endsWith('/puck' + suffix));
  if (!host || !is_store(store)) throw new Failed('The game store is incomplete.');
  for (const path of [host, 'launcher' + suffix]) {
    const bytes = store.get(path);
    const header = new DataView(bytes.buffer, bytes.byteOffset, bytes.length);
    const valid = windows ? is_pe(bytes) : bytes.length >= 20 && header.getUint32(0) === 0x7f454c46 &&
      bytes[4] === 2 && bytes[5] === 1 && header.getUint16(18, true) === 62;
    if (!valid) throw new Failed('Unexpected executable format for ' + path + '.');
  }
  if (Array.from(await sha256(store.get(host)), n => n.toString(16).padStart(2, '0')).join('') !== host.split('/')[1]) {
    throw new Failed('The host does not match the build.');
  }
  return [...store].filter(([path]) => !of_machine.includes(path))
    .map(([path, bytes]) => [`/pack/${name}/${path}`, bytes]);
}

export async function studio(at) {
  const { page, hear, say, worlds, kept } = at;
  const native = settings(at);
  // One that did not come is asked for again.
  const code = () => studio.code ??= WebAssembly.compileStreaming(fetch('site_files.wasm')).catch(error => { studio.code = undefined; throw error; });

  // Keep compression off the UI thread, including source backups and shared links.
  const work = async (words, given, task) => {
    const written = [], said = [], wrong = [];
    const module = await (task ? task.wait(code()) : code());
    const worker = at.run_command(module, ['site_files', ...words], given,
      all => written.push(...all), (kind, text) => (kind === 1 ? said : wrong).push(text));
    const ended = await (task ? task.run(worker) : worker.done);
    if (ended !== 0) throw new Failed(wrong.join('').trim() || 'The file operation failed.');
    return { written, said: said.join('') };
  };
  const sources_of = name => at.list().filter(([path]) => path.startsWith(`/worlds/${worlds.get(name).folder}/`) && path.endsWith('.puck'));
  const save_as = (name, bytes) => {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([bytes]));
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 60000);
  };
  // One thing after the other, and each says when it is over.
  let before = Promise.resolve();
  const leaves = ['packs', 'links'];
  const does = (name, act) => hear(name, detail => {
    before = before.then(async () => {
      // What a later step made is not for an earlier undo.
      if (!leaves.includes(name)) tells('');
      await act(detail);
      if (name === 'links' || name === 'packs') document.querySelector('.export-sheet:popover-open')?.hidePopover();
    }).catch(error => {
      page.tell('failed', error instanceof Failed ? error.message : 'The Workshop couldn’t finish this action. See Console for details.');
      if (!(error instanceof Failed)) at.say_error(error);
    }).finally(() => page.tell('done', name));
  });
  const take = (name, made, preferred) => {
    at.add_own(name);
    views.begin(name, made.written);
    at.change(made.written, true);
    at.tell_worlds();
    at.go(name, false, preferred);
  };
  const hub = github(at, take);

  // What the last step can be taken back with. A later step takes its place, and so does an edit unless [stays].
  let back = null;
  const tells = (text, undo = null, stays = false) => { back = undo; page.tell('notice', text, !!undo, stays); };
  // How the sources of the world are now, to have them like that again.
  const stand = (begins = false) => {
    const name = at.picked(), { own } = worlds.get(name), all = sources_of(name);
    return () => {
      if (own) at.add_own(name);
      at.change([...sources_of(name).filter(([path]) => !all.some(([other]) => other === path)).map(([path]) => [path, null]), ...all], begins);
      at.tell_worlds();
      return name;
    };
  };
  const last = path => path.split('/').pop();
  // The editor shows files of other worlds and of the library too, and those are not for renaming or deleting.
  const only_own = path => {
    const { folder, own } = worlds.get(at.picked());
    if (!own || !path.startsWith(`/worlds/${folder}/`)) throw new Failed('Choose a file in a world you own.');
  };
  hear('undoes', () => {
    const undo = back;
    back = null;
    if (undo) before = before.then(undo).catch(at.say_error);
  });

  // ---- Worlds

  does('makes', async ({ file, text, was }) => {
    if (text) await at.prepare(worlds.get(text).folder);
    if (text) take(file, await work(['copy', worlds.get(text).folder, file], sources_of(text)), was);
    else take(file, await work(['new', file], [['/starter.puck', await at.load('starter.puck')]]));
  });
  // The world moves with its save. Its sources stay as they are.
  does('names', async ({ file, text }) => {
    const name = at.picked(), from = `/worlds/${name}/`, root = at.own_root(name);
    await at.stop();
    const own = sources_of(name), saves = await kept.read(root);
    at.drop_own(name);
    at.add_own(text);
    views.begin(text, [...at.originals].filter(([path]) => path.startsWith(from))
      .map(([path, bytes]) => [`/worlds/${text}/${path.slice(from.length)}`, bytes]));
    at.change([...own.map(([path]) => [path, null]), ...own.map(([path, bytes]) => [`/worlds/${text}/${path.slice(from.length)}`, bytes])], true);
    kept.write([...saves.map(([path]) => [path, null]), ...saves.map(([path, bytes]) => [at.own_root(text) + path.slice(root.length), bytes])]);
    await hub.moves(name, text);
    at.tell_worlds();
    at.go(text);
  });
  does('deletes', async () => {
    const name = at.picked(), undo = stand(true);
    await at.stop();
    const saves = [...await kept.read(`/out/own/${name}/`), ...await hub.files_of(name)];
    at.change(sources_of(name).map(([path]) => [path, null]), true);
    kept.clear(`/out/own/${name}/`);
    hub.drops(name);
    at.drop_own(name);
    at.tell_worlds();
    at.go([...worlds.keys()][0]);
    tells(`Deleted the world ${name}.`, () => { kept.write(saves); at.go(undo()); }, true);
  });
  // The sources as the page has them take the place of the edits.
  does('restores', async () => {
    const front = `/worlds/${worlds.get(at.picked()).folder}/`;
    const first = [...at.originals].filter(([path]) => path.startsWith(front));
    const gone = sources_of(at.picked()).filter(([path]) => !first.some(([other]) => other === path)).map(([path]) => [path, null]);
    const undo = stand(true);
    at.restore([...gone, ...first]);
    // What was built of the edits is in the browser still.
    at.go(at.picked(), true);
    tells(`Restored the built-in version of ${titleOf(at.picked())}.`, () => at.go(undo()));
  });

  // ---- Files

  does('adds', async ({ file }) => {
    const made = await work(['file', file], []);
    at.change(made.written);
    at.show(file);
  });
  // The module goes by the new name too, in all sources of the world, if it had the name of the file. The compiler then
  // also moves the file, to a name that follows from the module, and here it goes where the author wants it.
  does('moves', async ({ file, text, was, name }) => {
    only_own(file);
    const all = () => sources_of(at.picked()), before = all();
    const told = await work(['module', file], before), undo = stand();
    if (told.said === was && was !== name) await at.command(`rename ${was} ${name} /worlds/${worlds.get(at.picked()).folder}`);
    const moved = all().find(([path]) => !before.some(([other]) => other === path));
    const bytes = (moved ?? all().find(([path]) => path === file))?.[1];
    if (!bytes) throw new Failed('The file is no longer available.');
    at.change([...(moved ? [[moved[0], null]] : []), [file, null], [text, bytes]]);
    at.removed(file, text);
    const others = all().filter(([path, bytes]) => path !== text && before.some(([other, were]) => other === path && decode(were) !== decode(bytes)));
    const too = others.length ? `. Updated references in ${others.length} other file${others.length > 1 ? 's' : ''}` : '';
    tells(`Renamed ${last(file)} to ${last(text)}${too}.`, () => { undo(); at.show(file); });
  });
  does('drops', async ({ file }) => {
    only_own(file);
    const name = at.picked(), left = at.sources().filter(path => path !== file);
    if (!left.length) throw new Failed('A world needs at least one file.');
    const bytes = await at.bytes_of(file);
    if (!bytes) throw new Failed('The file is no longer available.');
    at.change([[file, null]]);
    at.removed(file, left[0]);
    // The file alone comes back, and the edits of others since then stay.
    tells(`Deleted ${last(file)}.`, () => {
      at.change([[file, bytes]]);
      if (at.picked() !== name) at.go(name);
      at.show(file);
    }, true);
  });

  // ---- Out and in

  const packed = async (all, task) => {
    const { written } = await work(['pack'], all, task);
    const bytes = written.find(([path]) => path === '/out/packed.zip')?.[1];
    if (!bytes?.length) throw new Failed('Could not pack the game files.');
    return bytes;
  };
  const packed_sources = name => packed(sources_of(name).map(([path, bytes]) => [`/pack/${name}/${last(path)}`, bytes]));
  does('packs', async () => save_as(`${at.picked()}.zip`, await packed_sources(at.picked())));
  does('links', async () => {
    const name = at.picked(), front = location.origin + location.pathname, is_edited = sources_of(name).some(([path]) => at.is_edited(path));
    // A sample as the page has it needs no more than its name.
    const link = is_edited ? `${front}#world=${name}.${to_text(await packed_sources(name))}` : `${front}?world=${name}`;
    try { await navigator.clipboard.writeText(link); } catch { throw new Failed('The browser blocked clipboard access.'); }
    const many = link.length > long_link ? ` Some messaging apps cut off links this long (${link.length.toLocaleString('en')} characters). Send the source ZIP instead.` : '';
    tells(`Copied a link to this version of ${titleOf(name)}.${many}`);
  });
  let cancel_export, download;
  const mark = (state, title) => {
    exportButton.dataset.state = state;
    exportButton.querySelector('span').textContent = state === 'building' ? 'Building' : state === 'ready' ? 'Ready' : 'Export';
    exportButton.title = title;
    exportButton.setAttribute('aria-label', state ? 'Export · ' + title : 'Export');
  };
  const ready = (name, bytes) => {
    download = { name, bytes };
    mark('ready', 'Download ' + name);
    page.tell('download', name);
  };
  hear('downloads', () => { if (download) save_as(download.name, download.bytes); });
  hear('forgets_export', () => { download = null; mark('', hint); });
  hear('cancels_export', () => cancel_export?.());
  // Independent of the file-operation queue. Every stage uses the same snapshot, even after a world switch.
  hear('exports', async ({ text: platform }) => {
    const name = at.picked(), folder = '/worlds/' + worlds.get(name).folder;
    const sources = at.list().filter(([path]) => path.startsWith(folder + '/'));
    const build = tools.active;
    const sheet = exportButton.popoverTargetElement;
    sheet.hidePopover();
    const started = performance.now();
    let stage;
    const elapsed = () => {
      if (!sheet.matches(':popover-open')) return;
      const seconds = Math.floor((performance.now() - started) / 1000);
      page.tell('exporting', stage + ' · ' + Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0'));
    };
    const status = step => {
      stage = step;
      mark('building', name + ' · ' + step);
      elapsed();
    };
    sheet.addEventListener('toggle', elapsed);
    const clock = setInterval(elapsed, 1000);
    let job, timer, transcript = '';
    const cancelled = new Failed('Build cancelled.');
    const stopped = new Promise((_, reject) => {
      cancel_export = () => reject(cancelled);
      timer = setTimeout(() => reject(new Failed('The build timed out.')), 10 * 60 * 1000);
    });
    const wait = task => Promise.race([task, stopped]);
    const run = task => { job = task; return wait(job.done); };
    const task = { wait, run };
    const pack = files => {
      status('Packing the ZIP…');
      return packed(files, task);
    };
    try {
      if (!platform) {
        status('Building the web game…');
        const store = await at.store_of(folder, sources, build, task);
        if (!store) throw new Failed('The web build failed. See Console for details.');
        const { written: made } = await work(['game', name, last(store.path)],
          store.files.map(([path, bytes]) => ['/store' + path.slice(store.path.length), bytes]), task);
        const parts = await wait(Promise.all(game_parts.map(async path => [`/pack/${path}`, await at.load(path)])));
        // Another export is another release, for whoever played the one before.
        const digest = await wait(sha256(made.find(([path]) => path === `/pack/play/${name}`)[1]));
        const release = [['/pack/version', encode([...digest].map(one => one.toString(16).padStart(2, '0')).join(''))]];
        const title = decode(await wait(at.load('play.html'))).replace(/<title>[^<]*/, () => `<title>${name}`).replace('<body', '<body data-alone');
        ready(`${name}_web.zip`, await pack([...made, ...parts, ...release, ['/pack/index.html', encode(title)]]));
        return;
      }
      status('Loading runtime sources…');
      const [base, extra] = await wait(Promise.all([at.author_parts(), at.load('desktop').then(bytes => unpack(bytes))]))
        .catch(error => { throw error instanceof Failed ? error : new Failed('Could not load the runtime sources. Retry or reload the page.'); });
      if (decode(extra.get('/web/desktop-of')) !== at.version) throw new Failed('Sources changed. Reload this page.');
      const library = base.files.list().filter(([path]) => path.startsWith('/src/'));
      const output = new Files(), out = '/out/package';
      const args = ['package', folder, '--platform', platform, '--out', out, '--cache-read-only'];
      status('Starting the compiler…');
      job = at.compile(build ?? base, args, [...library, ...extra.list(), ...sources], changes => {
        output.take(changes.filter(([path]) => path.startsWith(out + '/run/')));
      }, (kind, text) => {
        transcript += text;
        if (/^Building the (game|runtime node|native host|launcher)$/.test(text.trim())) status(text.trim() + '…');
      });
      const result = await wait(job.done);
      if (result) {
        const lines = transcript.trim().split('\n');
        const first = lines.find(line => /: error\b|^error\b|^refused|^RuntimeError|memory/i.test(line)) ?? lines.at(-1);
        page.tell('tool_log', 2, transcript.slice(-4096) || 'Build failed.\n');
        if (/could not allocate memory|too little memory/i.test(transcript)) {
          throw new Failed('The browser ran out of memory. Close unused tabs and reopen the workshop.');
        }
        throw new Failed(first || 'Build failed. See Console.');
      }
      for (const line of new Set(transcript.split('\n').filter(line => line.includes('not judged whole')))) {
        page.tell('tool_log', 2, line + '\n');
      }
      status('Checking the game files…');
      const made = output.list();
      const all = await wait(platform === 'uefi' ? boot_files(made) : desktop_files(name, platform, made));
      const bytes = await pack(all);
      ready(`${name}_${platform}_x86-64.zip`, bytes);
      page.tell('tool_log', at.own_word, `Packed ${all.length} files for ${platform} (${bytes.length} bytes).\n`);
    } catch (error) {
      const why = error instanceof Failed ? error.message : 'Export failed. See Console for details.';
      if (!(error instanceof Failed)) at.say_error(error);
      mark(error === cancelled ? '' : 'failed', name + ' · ' + why);
      page.tell('export_error', name + ' · ' + why);
    } finally {
      clearInterval(clock);
      sheet.removeEventListener('toggle', elapsed);
      clearTimeout(timer);
      job?.worker.terminate();
      cancel_export = null;
    }
  });
  // A ZIP of sources, or one source.
  does('takes', async ({ file }) => {
    const given = page.files.get('source');
    if (!given) throw new Failed('Choose a file first.');
    const bytes = new Uint8Array(await given.arrayBuffer());
    take(file, await (/\.puck$/i.test(given.name) ? work(['single', file], [['/given.puck', bytes]]) : work(['unpack', file], [['/given.zip', bytes]])));
    page.files.clear();
  });

  does('brings', async ({ file }) => {
    let bytes;
    try { bytes = from_text(brought[2]); } catch { throw new Failed('The world link is invalid or incomplete.'); }
    take(file, await work(['unpack', file], [['/given.zip', bytes]]));
  });
  // What each world is, in the first sentence of its source.
  let are_told = false;
  const describe = () => {
    if (are_told) return;
    are_told = true;
    const builtins = [...worlds].filter(([, { own }]) => !own);
    Promise.all([...new Set(builtins.map(([, world]) => world.folder))].map(at.prepare))
      .then(() => work(['tell', ...builtins.map(([name]) => name)], at.list().filter(([path]) => path.startsWith('/worlds/'))))
      .then(({ said }) => page.tell('about', said)).catch(error => { are_told = false; at.say_error(error); });
  };
  hear('lists', describe);
  const manageWorlds = () => { page.tell('all'); describe(); };
  const diff = comparison(at, path => {
    const world = worlds.get(at.picked()), source = tools.sources.has(path);
    if (!source && !path.startsWith('/worlds/' + world.folder + '/')) return;
    const before = at.originals.get(path);
    const after = source ? tools.sources.get(path) : at.edits.get(path);
    if (!after && (!before || at.sources().includes(path))) return;
    if (before && after && sameSource(before, after)) return;
    return { before, after, label: source ? 'Bundled' : world.own ? 'Original' : 'Built-in' };
  }, (path, original) => {
    if (tools.sources.has(path)) {
      tools.edit(path, original);
      at.refresh(new Map([[path, original]]));
    } else if (!at.revert_world_file(path, original)) {
      tells('A world needs at least one file. Restore another file first.');
      return;
    }
    tells('Reverted ' + last(path) + '.');
  });
  const { fileMenu, worldMenu, exportButton } = menus(at, native, save_as, manageWorlds, diff, hub);
  const hint = exportButton.title;
  const restore_folders = folders(hear, worldMenu);
  const views = fileViews(at, fileMenu, diff);
  hear('forgets', () => page.files.clear());
  at.picture_fault.then(fault => {
    if (fault) tells(`${fault}. The game is running without graphics.`);
  });
  // A link can start a new world or bring its sources.
  if (brought) page.tell('brought', brought[1]);
  else if (is_new) page.tell('new');
  else if (shows_all) manageWorlds();
  for (const name of ['focusin', 'focusout']) document.addEventListener(name, () => setTimeout(() => page.tell('played', at.is_played())));
  page.tell('played', at.is_played());

  // ---- The world that plays

  hear('holds', ({ is_yes }) => at.hold(is_yes));
  hear('focuses', () => at.focus());
  // The game and the editor keep their keys from the panel, and F6 is for it also there.
  document.addEventListener('keydown', event => {
    if (event.key !== 'F6' || (!at.is_played() && event.target !== at.editor)) return;
    event.preventDefault();
    event.stopPropagation();
    at.hold(!at.held());
    // The way out of a game that has all keys.
    if (at.held() && at.is_played()) at.editor.tell('focus');
    page.tell('held', at.held());
  }, true);
  hear('steps', at.step);
  playback(at);
  hear('fills', () => at.canvas.parentElement.requestFullscreen?.().then(() => at.canvas.focus()).catch(at.say_error));
  hear('goes', ({ file, line }) => { diff.close(); at.editor.tell('go', file, line, 1); });
  const tools = toolchain({ ...at, save_as, restore_folders, views, diff }, layout);
  return tools;
}

function playback(at) {
  const { menu, trigger } = popover(document.getElementById('speed'), '1×', 'Preview speed');
  menu.setAttribute('role', 'group');
  menu.setAttribute('aria-label', 'Preview speed');
  make(menu, 'strong', 'Preview speed');
  const presets = [0.25, 0.5, 1, 1.5, 2, 4].map(rate => {
    const button = make(menu, 'button', rate === 1 ? '1×  ·  Normal' : rate + '×');
    button.onclick = () => choose(rate);
    return { button, rate };
  });
  make(menu, 'hr');
  const form = make(menu, 'form');
  const label = make(form, 'label', 'Custom speed (0.1–4×)');
  const input = make(form, 'input');
  Object.assign(input, { id: 'custom-rate', type: 'number', min: '0.1', max: '4', step: '0.01', required: true });
  label.htmlFor = input.id;
  make(form, 'button', 'Apply');
  form.onsubmit = event => { event.preventDefault(); choose(input.valueAsNumber); };
  let current = 1;
  menu.addEventListener('beforetoggle', () => { input.value = current; });
  function choose(rate) {
    current = rate;
    at.speed(rate);
    trigger.firstElementChild.textContent = rate + '×';
    trigger.setAttribute('aria-label', 'Preview speed ' + rate + '×');
    for (const preset of presets) preset.button.setAttribute('aria-pressed', preset.rate === rate);
    if (menu.matches(':popover-open')) menu.hidePopover();
  }
  choose(current);
}
