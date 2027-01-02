// What somebody does in the editor of a page, step by step, with what has to come of it. It runs in the page itself, so
// that a browser that no program drives can be held against it too ([editor.mjs] says how each is done).
//
// [writes] takes a `<puck-editor>` beside which a language server runs, the folder of a file that it may open there, and
// returns what it held: `{ what, is_so, got }` for each step. It changes nothing but that file. The text has 18 lines, and
// the editor has to be high enough to show them, with its field to find: the marks beside a line are there only near
// what is in sight.

const text = `module Trial

/// Adds.
export positional fn add(a: u32, b: u32) -> u64 {
  return u64(a) + b
}

example {
  add(1, 2) == 3
}

example {
  add(1, 2) == 4
}

positional fn other() -> u64 {
  return add(1, 3)
}
`;

export async function writes(editor, { most = 20000, tell = () => {}, ...more } = {}) {
  // What was held before a step that could not go on says most of why, so it is kept.
  const all = [], hold = one => { all.push(one); tell(one); };
  try { await steps(editor, hold, { most, ...more }); } catch (error) {
    hold({ what: 'the steps came to their end', is_so: false, got: String(error?.stack ?? error) });
  }
  return all;
}

// How many lines of the text [editor] shows, and the room that it has for that.
export function sight(editor) {
  const box = editor.shadowRoot.querySelector('.scroller'), high = parseFloat(getComputedStyle(box).lineHeight);
  return { lines: Math.floor(box.clientHeight / high), box: box.clientHeight, editor: editor.clientHeight, window: innerHeight };
}

async function steps(editor, hold, { path = '/worlds/trial/trial.puck', most }) {
  const root = editor.shadowRoot, said = [];
  const one = selector => root.querySelector(selector), every = selector => [...root.querySelectorAll(selector)];
  const sleep = time => new Promise(done => setTimeout(done, time));
  const area = () => one('textarea'), now = () => area().value, chosen = () => now().slice(area().selectionStart, area().selectionEnd);
  const news = () => one('.news').textContent;
  const holds = (what, got, wanted) => {
    const is_so = typeof wanted === 'function' ? Boolean(wanted(got)) : JSON.stringify(got) === JSON.stringify(wanted);
    hold({ what, is_so, got: is_so ? undefined : got });
    return is_so;
  };
  // Waits until [look] finds something, and holds that it did.
  const comes = async (what, look) => {
    for (const end = performance.now() + most; performance.now() < end; await sleep(10)) if (look()) return holds(what, true, true);
    return holds(what, { news: news(), sight: sight(editor), text: now().slice(0, 400) }, () => false);
  };
  const key = (name, held = {}, at = area()) =>
    !at.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true, composed: true, cancelable: true, ...held }));
  const is_mac = /^(Mac|iP)/.test(navigator.platform), command = is_mac ? { metaKey: true } : { ctrlKey: true };
  const put = (field, value) => {
    field.value = value;
    field.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true }));
  };
  const choose = async (from, to = from) => {
    area().focus();
    area().setSelectionRange(from, to);
    document.dispatchEvent(new Event('selectionchange'));
    await sleep(20);
  };
  const write = letters => {
    for (const letter of letters) {
      const field = area(), at = field.selectionStart;
      field.setRangeText(letter, at, field.selectionEnd, 'end');
      field.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true, inputType: 'insertText', data: letter }));
    }
  };
  const undo = what => {
    for (let k = 0; k < 9 && now() !== text; k++) key('z', command);
    holds(what, now(), text);
  };
  const press = button => button.click();
  const rename = () => one('.rename-panel input');
  const send = () => one('.rename-panel form').requestSubmit();

  for (const name of ['edited', 'saved', 'shows', 'wants']) editor.addEventListener(name, event => said.push({ name, ...event.detail }));
  editor.tell('show', path, text, false);
  await comes('a file that the page shows is there', () => area() && now() === text);
  holds('there is room for the steps', sight(editor), ({ lines }) => lines >= text.split('\n').length);
  await choose(0);
  await comes('the language server answers, and both tests have their mark', () => every('.run').length === 2);
  holds('each example has a play button', every('.gutter .run').map(button => button.textContent), ['▶', '▶']);
  await comes('the names have the colors of what they are', () => every('.parameter').length > 0);

  // ---- What the server offers
  let at = text.indexOf('return add(1, 3)') + 7;
  await choose(at, at + 9);
  write('o');
  await comes('a letter brings offers', () => one('[role=listbox]'));
  write('th');
  // The server may have read only a part of the program yet, and then knows better ones a moment later.
  await comes('the best offer stands first', () => one('.offer')?.textContent.startsWith('other'));
  holds('Tab takes it', key('Tab'), true);
  holds('with what belongs to a call', now().slice(at, at + 7), 'other()');
  holds('and the list is gone', one('[role=listbox]'), null);
  undo('all of it is undone');
  await choose(at, at + 9);
  write('oth');
  await comes('who types on before the answer gets the offers too', () => one('.offer')?.textContent.startsWith('other'));
  key('Escape');
  undo('that is undone as well');

  // ---- Saving and trying
  await choose(0);
  key('s', command);
  await comes('the page hears that the file is saved', () => said.some(event => event.name === 'saved' && event.file === path));
  await comes('saving runs the tests', () => one('.failed') && one('.passed'));
  for (const [state, sign] of [['passed', '✔'], ['failed', '✖']]) {
    const mark = one('.gutter .' + state);
    holds(state + ' has its own symbol', mark.textContent, sign);
    holds(state + ' stands out against the gutter', getComputedStyle(mark).backgroundColor,
      fill => fill !== 'rgba(0, 0, 0, 0)' && fill !== getComputedStyle(one('.gutter')).backgroundColor);
  }
  holds('and says what came of them', news(), '1 test passed, 1 failed');
  holds('a test that failed has a wave where it did', every('.wrong').length, count => count > 0);

  // ---- A new name
  at = text.indexOf('other');
  await choose(at + 2);
  const walk = document.createTreeWalker(every('.row').find(row => row.textContent.includes('Trial')), NodeFilter.SHOW_TEXT), range = new Range();
  while (walk.nextNode() && !walk.currentNode.data.includes('Trial')) { /* the name in `module Trial` comes first */ }
  range.setStart(walk.currentNode, walk.currentNode.data.indexOf('Trial'));
  range.setEnd(walk.currentNode, walk.currentNode.data.indexOf('Trial') + 5);
  const title = range.getBoundingClientRect();
  area().dispatchEvent(new MouseEvent('contextmenu', {
    bubbles: true, composed: true, cancelable: true, button: 2, clientX: title.left + 4, clientY: title.top + title.height / 2,
  }));
  await comes('a right click brings what can be done with a name', () => one('.menu'));
  press(every('.menu button').find(button => button.textContent.startsWith('Rename')));
  if (await comes('the menu can rename a module away from the caret', rename)) {
    holds('the pointer chooses the module', rename().value, 'Trial');
    holds('Rename leaves the page accessible', !one('dialog[open]') && rename().matches(':focus'), true);
    holds('an unchanged name cannot be submitted', one('.rename-panel .submit').disabled, true);
    key('Escape', {}, rename());
    holds('cancelling keeps the caret on the function', area().selectionStart, at + 2);
  }
  key('F2');
  if (await comes('a name can be changed', rename)) {
    holds('from what it is', rename().value, 'other');
    put(rename(), 'third');
    send();
    await comes('and is another everywhere', () => now().includes('fn third()'));
    undo('which is undone');
  }
  await choose(text.indexOf('Adds.') + 5);
  write(' [add]');
  await choose(now().indexOf('[add]') + 2);
  key('F2');
  if (await comes('Rename resolves a link in a comment', rename)) {
    holds('only the linked name is selected', rename().value, 'add');
    put(rename(), 'add_pair');
    send();
    await comes('renaming a link changes the declaration, calls and link', () =>
      now().includes('fn add_pair(') && now().includes('return add_pair(') && now().includes('[add_pair]'));
  }
  undo('the link and its rename can be undone');

  // ---- Form, lines and brackets
  await choose(text.indexOf('  return u64'));
  write('     ');
  key('F', { altKey: true, shiftKey: true });
  await comes('the text comes into form', () => now() === text);
  at = text.indexOf('return u64');
  await choose(at);
  key('ArrowUp', { altKey: true });
  holds('a line moves up', now().indexOf('return u64') < now().indexOf('export'), true);
  undo('and back');
  await choose(at);
  key('/', command);
  holds('a line becomes a comment', now().includes('  // return u64(a) + b'), true);
  key('/', command);
  holds('and a line again', now(), text);
  await choose(text.indexOf(' + b') + 4);
  write('\n');
  holds('a new line begins under the one before', now().includes(' + b\n  \n}'), true);
  undo('which is undone');
  await choose(text.indexOf('\n'));
  write('(');
  holds('a bracket brings its partner', now().split('\n')[0], 'module Trial()');
  write(')');
  holds('which is typed over', [now().split('\n')[0], area().selectionStart], ['module Trial()', 14]);
  undo('and undone');

  // ---- Several carets
  // What the field shows with a `|` at each caret, in the lines of [text] that differ.
  const carets = () => one('.foot button').textContent.split(', ')[2] ?? '1 caret';
  const clip = name => {
    let got = null;
    const event = Object.assign(new Event(name, { bubbles: true, composed: true, cancelable: true }), { clipboardData: { setData: (_, text) => { got = text; } } });
    return area().dispatchEvent(event) ? null : got;
  };
  at = text.indexOf('example');
  await choose(at);
  for (let k = 0; k < 3; k++) key('d', command);
  holds('a key selects the word at the caret and then the next one too', [chosen(), carets(), every('.picked').length], ['example', '2 carets', 1]);
  holds('copying takes what both have', clip('copy'), 'example\nexample');
  write('sample');
  holds('both are written at once', [now(), every('.caret').length], [text.replaceAll('example', 'sample'), 1]);
  key('ArrowLeft', { shiftKey: true });
  key('ArrowRight');
  write('(');
  holds('with what belongs to it', now(), text.replaceAll('example', 'sample()'));
  key('End');
  key('Home');
  holds('keys move both', [area().selectionStart === now().lastIndexOf('sample') || area().selectionStart === at, carets()], [true, '2 carets']);
  undo('and it is undone at once for both');
  key('Escape');
  holds('Escape leaves one', [carets(), every('.caret').length], ['1 caret', 0]);
  await choose(text.indexOf('module') + 2);
  holds('with nothing selected copying takes the line', clip('copy'), 'module Trial\n');
  write(['module Trial\n']);
  holds('which goes in above', now(), 'module Trial\n' + text);
  undo('and that is undone');
  await choose(at + 2);
  key('ArrowDown', { ...command, altKey: true });
  holds('cutting takes the lines of both away', [clip('cut'), now()], ['example {\n  add(1, 2) == 3\n', text.replace('example {\n  add(1, 2) == 3\n', '')]);
  undo('which is undone for both');
  key('Escape');
  await choose(text.indexOf('add(1') + 1);
  key('d', command);
  key('d', command);
  write('oth');
  await comes('offers come for several carets too', () => one('.offer')?.textContent.startsWith('other'));
  key('Tab');
  holds('and go to each', [now().split('other(1, 2)').length - 1, carets()], [2, '2 carets']);
  undo('which is undone for both as well');
  key('Escape');
  await choose(0);
  const { left, top } = area().getBoundingClientRect(), cell = name => parseFloat(one('.scroller').style.getPropertyValue(`--cell-${name}`));
  area().dispatchEvent(new MouseEvent('mousedown', { altKey: true, clientX: left + 5.6 * cell('wide'), clientY: top + 3.5 * cell('high'), bubbles: true, composed: true, cancelable: true }));
  holds('a click with Alt held puts one more there', carets(), '2 carets');
  write('x');
  holds('between the two letters that are next to it', now().split('\n').slice(0, 4), ['xmodule Trial', '', '/// Adds.', 'exportx positional fn add(a: u32, b: u32) -> u64 {']);
  undo('which is undone too');
  key('Escape');

  // ---- Finding
  await choose(0);
  key('g', command);
  put(one('.jump-panel input'), '5');
  key('f', command, one('.jump-panel input'));
  await sleep(20);
  const field = one('input[aria-label=Find]');
  holds('opening Find keeps the line number', one('.jump-panel input')?.value, '5');
  holds('Find floats at the top of the code', one('.tools').getBoundingClientRect().top,
    one('.workspace').getBoundingClientRect().top);
  holds('the field to find has the focus', root.activeElement === field, true);
  key('g', command, field);
  holds('Go to line takes focus from Find', root.activeElement === one('.jump-panel input'), true);
  holds('Go to line is below Find', one('.jump-panel').getBoundingClientRect().top,
    top => top > one('.bar').getBoundingClientRect().bottom);
  key('Escape', {}, one('.jump-panel input'));
  holds('Escape returns to Find', root.activeElement === field && !one('.jump-panel'), true);
  put(field, 'ADD');
  holds('it finds all, whatever their case', one('.bar .note').textContent, '1 of 5');
  holds('and selects the first', chosen(), 'Add');
  key('Enter', {}, field);
  holds('Enter goes to the next', [chosen(), one('.bar .note').textContent], ['add', '2 of 5']);
  press(one('[aria-label="Match case"]'));
  key('h', command, field);
  put(one('input[aria-label="Replace with"]'), 'plus');
  press(every('.bar button').find(button => button.textContent === 'All'));
  holds('all are replaced at once', now().split('plus').length, 5);
  area().focus();
  undo('and come back at once');
  key('Escape');
  holds('Escape closes the field', one('.bar'), null);

  key('f', command);
  press(one('[aria-label="Match case"]'));
  press(one('[aria-label=Pattern]'));
  put(one('input[aria-label=Find]'), '\\(1, [23]\\)|^EX\\w+');
  holds('a pattern finds more than one thing', one('.bar .note').textContent, got => got.endsWith(' of 6'));
  put(one('input[aria-label=Find]'), '(1');
  holds('and what is none says why', one('.bar .note').textContent, got => got.startsWith('byte '));
  press(one('[aria-label=Pattern]'));
  key('Escape');

  // ---- Finding in all files
  await choose(text.indexOf('add(a') + 1);
  key('F', { ...command, shiftKey: true });
  await sleep(20);
  put(one('.palette input'), 'example {');
  await comes('files come, this one among them', () => every('.palette [role=option]').some(row => row.textContent.endsWith('trial.puck:8')));
  await comes('and the library too', () => /^\d+ places in \d\d+ files$/.test(one('.palette .note').textContent));
  put(one('.palette input'), 'positional fn other() -> u64');
  await comes('a longer query finds less', () => one('.palette .note').textContent === '1 place in 1 file');
  holds('each row shows what it found', one('.palette [role=option] strong').textContent, 'positional fn other() -> u64');
  key('Enter', {}, one('.palette input'));
  await comes('and leads there', () => chosen() === 'positional fn other() -> u64');
  key('F', { ...command, shiftKey: true });
  put(one('.palette input'), 'fn other() -> u64');
  put(one('.palette input[aria-label="Replace with"]'), 'fn another() -> u64');
  await comes('something else can go there', () => every('.palette button').find(button => button.textContent === 'Replace 1 in 1 file')?.disabled === false);
  press(every('.palette button').find(button => button.textContent === 'Replace 1 in 1 file'));
  await comes('in each file', () => now().includes('positional fn another()'));
  undo('which is undone');

  // ---- Folding
  // The marks go along with an edit as well as they can, until the server says where they are.
  await comes('what can be folded has its mark', () => one('.fold')?.getAttribute('aria-label') === 'Fold line 4');
  press(one('.fold'));
  holds('a fold hides its lines', [now().includes('return u64'), every('.dots').length], [false, 1]);
  await choose(now().indexOf('example'));
  write('x');
  holds('what is typed under it stays in its place', now().includes('xexample'), true);
  await sleep(400);
  holds('and the page gets the whole text', said.filter(event => event.name === 'edited').at(-1)?.text, text.replace('example', 'xexample'));
  key('z', command);
  press(one('.fold'));
  holds('the lines come back', now(), text);

  // ---- Going somewhere
  await choose(0);
  key('F1');
  holds('a key shows all commands', every('.palette [role=option]').length, count => count > 35);
  holds('the first command opens files', one('.palette [aria-selected=true]').textContent, 'Go to fileCtrl+P');
  key('Enter', {}, one('.palette input'));
  holds('Go to file takes focus from the command palette', one('.palette input')?.matches(':focus'), true);
  key('Escape', {}, one('.palette input'));
  key('F1');
  put(one('.palette input'), 'minimap');
  holds('the minimap is searchable', every('.palette [role=option]').map(row => row.textContent), ['Toggle minimap']);
  put(one('.palette input'), 'go to line');
  key('Enter', {}, one('.palette input'));
  holds('one of them asks for a line', one('.jump-panel .title')?.textContent, 'Go to line');
  put(one('.jump-panel input'), '5');
  one('.jump-panel form').requestSubmit();
  holds('and goes there', area().selectionStart, text.indexOf('  return u64'));
  await choose(text.indexOf('add(1, 3)') + 1);
  key('F12');
  await comes('a name leads to where it is declared', () => area().selectionStart === text.indexOf('add(a'));
  key('k', command);
  await comes('and says what it is', () => one('.card, .small-card')?.textContent.includes('Adds.'));
  key('j', command);
  await comes('names of all files are listed', () => one('.palette [role=option]'));
  put(one('.palette input'), 'write_number');
  await comes('and found', () => one('.palette [role=option]')?.textContent.startsWith('write_number'));
  await sleep(200);
  key('Enter', {}, one('.palette input'));
  await comes('a file of the library opens', () => area().getAttribute('aria-label').endsWith('can only be read'));
  const library = now();
  write('x');
  holds('and nobody writes in it', now(), library);
  editor.tell('show', path, text, false);
  await comes('the first file is as it was', () => now() === text);

  // ---- Another name for the file
  const name = path.replace('trial.puck', 'another.puck');
  await choose(0);
  write('x');
  editor.tell('renamed', path, name);
  await comes('a file that gets another name stays there', () => area().getAttribute('aria-label') === 'Text of another.puck');
  said.length = 0;
  key('z', command);
  holds('with the way back', now(), text);
  await comes('which the page hears for the new name alone', () => said.some(event => event.name === 'edited'));
  holds('and for no other', said.filter(event => event.name === 'edited').map(event => event.file), [name]);
  editor.tell('gone', name);
  await comes('a file that is gone shows no more', () => area()?.getAttribute('aria-label') !== 'Text of another.puck');
  editor.tell('show', path, text, false);
  await comes('and another one can', () => area() && now() === text);

  // ---- The picture of the whole text
  const long = text + '// more\n'.repeat(300), scroller = one('.scroller');
  if (one('.map')?.clientHeight) {
    editor.tell('show', path, long, false);
    await comes('each line has its bars in the picture beside the text', () => (one('.map .bar-comment')?.dataset.shape ?? '').split(' ').length > 1200);
    const sheet = one('.map-sheet'), box = sheet.getBoundingClientRect(), high = parseFloat(one('.map').style.getPropertyValue('--cell-high'));
    const at_row = (name, row) => sheet.dispatchEvent(new MouseEvent(name, { clientX: box.left + 4, clientY: box.top + (row + 0.5) / 8 * high, bubbles: true, composed: true, cancelable: true }));
    at_row('pointerdown', 200);
    await comes('pressing there shows that place', () => Math.abs(scroller.scrollTop / parseFloat(scroller.style.getPropertyValue('--cell-high')) + sight(editor).lines / 2 - 200) < 3);
    at_row('pointermove', 0);
    await comes('and dragging goes along', () => scroller.scrollTop === 0);
    at_row('pointerup', 0);
    editor.tell('show', path, text, false);
    await comes('the text is the short one again', () => now() === text);
  }

  // ---- An input method
  await choose(0);
  area().dispatchEvent(new CompositionEvent('compositionstart', { bubbles: true, composed: true }));
  write('に');
  area().dispatchEvent(new CompositionEvent('compositionend', { bubbles: true, composed: true }));
  await sleep(50);
  holds('what an input method writes is there once', now(), 'に' + text);
  undo('and is undone');
}

// How long the editor takes for what somebody does in the text [long], in milliseconds: until the program has changed the
// page, and until the browser has drawn it. The middle one and the slowest of each.
export async function paces(editor, long, { path = '/worlds/trial/long.puck', times = 30 } = {}) {
  const root = editor.shadowRoot, area = () => root.querySelector('textarea');
  const drawn = () => new Promise(done => requestAnimationFrame(() => { const port = new MessageChannel(); port.port1.onmessage = () => done(); port.port2.postMessage(0); }));
  const of = async (work, count = times) => {
    const own = [], whole = [];
    for (let k = 0; k < count; k++) {
      await drawn();
      const from = performance.now();
      work(k);
      own.push(performance.now() - from);
      await drawn();
      whole.push(performance.now() - from);
    }
    const sorted = list => list.sort((a, b) => a - b), middle = list => list[list.length >> 1];
    return { own: [middle(sorted(own)), own.at(-1)], drawn: [middle(sorted(whole)), whole.at(-1)] };
  };
  const choose = at => {
    area().focus();
    area().setSelectionRange(at, at);
    document.dispatchEvent(new Event('selectionchange'));
  };
  const write = letter => {
    const at = area().selectionStart;
    area().setRangeText(letter, at, area().selectionEnd, 'end');
    area().dispatchEvent(new InputEvent('input', { bubbles: true, composed: true, inputType: 'insertText', data: letter }));
  };
  const is_mac = /^(Mac|iP)/.test(navigator.platform);
  const back = () => area().dispatchEvent(new KeyboardEvent('keydown', { key: 'z', ctrlKey: !is_mac, metaKey: is_mac, bubbles: true, composed: true, cancelable: true }));
  const result = {}, lines = long.split('\n').length;
  result.open = await of(k => editor.tell('show', path + k % 2, long, false), 4);
  await drawn();
  const middle = long.indexOf('\n', long.length >> 1);
  choose(middle);
  result.letter = await of(() => write('a'));
  result.line = await of(() => write('\n'), 10);
  result.undo = await of(back, 10);
  result.caret = await of(k => choose(middle - k));
  const scroller = root.querySelector('.scroller'), high = scroller.scrollHeight / lines;
  result.step = await of(k => { scroller.scrollTop = 200 * high + 3 * k * high; });
  result.jump = await of(k => { scroller.scrollTop = ((k * 7919) % lines) * high; });
  return { lines, bytes: new TextEncoder().encode(long).length, ...result };
}

// Whether the letters that are colored lie where those of the field do, so that the caret stands where it seems to: the
// field needs no room to scroll in itself, and a line of it is as high and as wide as one of the picture.
export function lies_right(editor) {
  const root = editor.shadowRoot, area = root.querySelector('textarea'), rows = [...root.querySelectorAll('.row')];
  const style = getComputedStyle(area), wanted = ['fontFamily', 'fontSize', 'lineHeight', 'letterSpacing', 'tabSize', 'fontKerning', 'fontVariantLigatures'];
  const other = rows.length ? getComputedStyle(rows[0]) : style;
  return {
    scrolls: [area.scrollWidth - area.clientWidth, area.scrollHeight - area.clientHeight],
    differs: wanted.filter(name => style[name] !== other[name]),
    edges: [style.paddingLeft, style.paddingTop, style.borderLeftWidth, style.borderTopWidth],
    lines: (() => {
      const box = area.getBoundingClientRect(), count = area.value.split('\n').length;
      return rows.slice(0, 40).filter(row => {
        const top = (row.getBoundingClientRect().top - box.top) / (box.height / count);
        return Math.abs(top - Math.round(top)) > 0.1;
      }).length;
    })(),
  };
}
