import { titleOf } from './names.js';

// What `page.js` takes for its panel: the workshop where there is a place for the editor, and else the page that only plays.
export const { page, studio } = await import(document.getElementById('editor') ? './studio.js' : './site_game.js');

// Compress the source and game bundles even on hosts without content negotiation.
export async function loadBundle(path) {
  const response = await fetch(path + '.zlib');
  if (!response.ok) throw new Error('Cannot load ' + path + ': ' + response.status);
  const stream = response.body.pipeThrough(new DecompressionStream('deflate'));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

// These are shortcuts for the bundled worlds' byte inputs. Keep both raw input methods available
// when an author changes the world or needs a value that isn't in the list.
const deck = {
  region: ['Region', 'Automatic', 'ntsc', 'pal'],
  mapper4: ['Mapper 4 chip', 'Automatic', 'mmc6', 'mmc3-alt'],
};
const brick = {
  model: ['Model', 'Default (CGB-E)', 'dmg-0', 'dmg-b', 'dmg-c', 'mgb', 'sgb', 'sgb-2',
    'cgb-0', 'cgb-a', 'cgb-b', 'cgb-c', 'cgb-d', 'cgb-e', 'agb', 'ags'],
};
const sizes = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
const sizeOf = n => n < 1024 ? n + ' B' : n < 1024 * 1024 ? sizes.format(n / 1024) + ' KiB'
  : sizes.format(n / (1024 * 1024)) + ' MiB';

// The original file and text controls still deliver values to the panel. Keep the presentation
// and pending changes local to this one opening, including when the user dismisses it.
export function prepareData(form, world, inputs, stays) {
  if (!form) return;
  const add = (parent, tag, kind, title = '') => {
    const node = document.createElement(tag);
    node.className = kind;
    node.textContent = title;
    parent.append(node);
    return node;
  };
  const rows = [...form.querySelectorAll('.row')];
  const hardware = world === 'humblegamingdeck' ? deck : world === 'humblegamingbrick' ? brick : null;
  const doom = world === 'doom';
  const main = doom ? rows.find(row => row.querySelector('input[name=wad]')) :
    hardware && rows.find(row => row.querySelector('input[name=cartridge]'));
  const labels = doom ? { wad: 'Game data (WAD)', pwad: 'Mod (PWAD)', config: 'Configuration', words: 'Launch options' } : {};
  const actions = form.querySelector('.buttons'), apply = actions.querySelector('.first');
  const presets = new Map(), pending = new Set();
  add(form.querySelector('h2'), 'code', 'data-world', titleOf(world));
  add(actions, 'span', 'data-local', stays);
  actions.append(apply);
  const body = add(form, 'div', 'data-inputs');
  actions.before(body);
  let options, count;
  if (main && rows.length > 1) {
    body.append(main);
    options = add(body, 'details', 'data-options');
    const summary = add(options, 'summary', '', 'Optional inputs');
    count = add(summary, 'span', 'data-count');
    for (const row of rows) if (row !== main) options.append(row);
  } else body.append(...rows);

  for (const row of rows) {
    const file = row.querySelector('input[type=file]'), text = row.querySelector('input[type=text]');
    const key = file.name, saved = inputs.get(key);
    const preset = hardware && Object.hasOwn(hardware, key) ? hardware[key] : null;
    const title = Object.hasOwn(labels, key) ? labels[key] : preset?.[0] ??
      (hardware && key === 'battery' ? 'Battery save' : key[0].toUpperCase() + key.slice(1));
    const label = row.querySelector('.name');
    label.textContent = title;
    label.title = key;
    const status = add(label, 'span', 'data-status');
    status.setAttribute('aria-live', 'polite');
    const mode = add(row, 'select', 'data-mode');
    mode.setAttribute('aria-label', preset ? title : title + ' input type');
    let initial = doom && key === 'words' ? 'text' : 'file';
    if (preset) {
      mode.add(new Option(preset[1], ''));
      for (const value of preset.slice(2)) mode.add(new Option(value.toUpperCase(), value));
      initial = saved ? saved.value : '';
      if (saved && !preset.slice(2).includes(initial)) {
        initial = 'keep';
        mode.add(new Option('Keep saved value', initial));
      }
    }
    mode.add(new Option(preset ? 'Choose file…' : 'File', 'file'));
    mode.add(new Option(preset ? 'Enter text…' : 'Text', 'text'));
    mode.value = text.value ? 'text' : initial;
    if (text.value && options && row !== main) options.open = true;
    const drop = add(row, 'div', 'data-drop');
    const filename = add(drop, 'span', 'data-file');
    const detail = add(drop, 'span', 'data-detail');
    drop.append(file);
    row.append(text);
    file.setAttribute('aria-label', title + ' file');
    text.setAttribute('aria-label', title + ' text');
    text.placeholder = 'Enter ' + title.toLowerCase() + ' text';
    const undo = add(row, 'button', 'data-undo', 'Undo');
    label.after(undo);
    undo.type = 'button';
    undo.setAttribute('aria-label', 'Undo changes to ' + title);
    const refresh = () => {
      const selected = file.files[0], value = mode.value;
      drop.hidden = value !== 'file';
      text.hidden = value !== 'text';
      if (preset && value !== 'file' && value !== 'text' && value !== initial) presets.set(key, value);
      else presets.delete(key);
      const changed = !!(selected || text.value || presets.has(key));
      if (changed) pending.add(row); else pending.delete(row);
      status.textContent = changed ? 'Pending' : saved ? 'Saved' : '';
      undo.hidden = !changed;
      row.toggleAttribute('data-pending', changed);
      filename.textContent = selected ? selected.name : saved ? 'Replace saved data' : 'Drop a file here or browse';
      filename.title = selected?.name ?? '';
      detail.textContent = selected ? sizeOf(selected.size) + ' · Choose another' :
        saved ? sizeOf(saved.size) + ' saved · Leave unchanged to keep it' :
        row !== main ? '' : doom ? 'Choose your Doom or Freedoom WAD file' :
          hardware === deck ? 'iNES or NES 2.0 cartridge' : 'Game Boy or Game Boy Color cartridge';
      if (options) {
        const n = pending.size - Number(pending.has(main));
        count.textContent = n ? n + ' pending' :
          doom ? 'Mod, configuration, launch options' :
          hardware === deck ? 'Battery save, mapper, region' : 'Battery save, firmware, model';
        count.toggleAttribute('data-pending', n > 0);
      }
      apply.disabled = !pending.size || (doom && main && !inputs.get('wad') && !pending.has(main));
    };
    const reset = () => {
      for (const input of [file, text]) if (input.value) {
        input.value = '';
        input.dispatchEvent(new Event(input === file ? 'change' : 'input', { bubbles: true }));
      }
      refresh();
    };
    undo.onclick = () => { mode.value = initial; reset(); mode.focus(); };
    mode.onchange = () => { reset(); if (!text.hidden) text.focus(); };
    file.onchange = () => { if (file.files.length) mode.value = 'file'; refresh(); };
    text.oninput = () => { if (text.value) mode.value = 'text'; refresh(); };
    drop.ondragover = () => drop.classList.add('over');
    drop.ondragleave = drop.ondrop = () => drop.classList.remove('over');
    refresh();
  }
  return presets;
}
