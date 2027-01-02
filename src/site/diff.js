// Line numbers in the comparison refer to the two unmodified texts. Keep line
// endings in the comparison, including the absence of a final newline.
import { make } from './desk.js';

const lines = bytes => bytes ? new TextDecoder('utf-8', { ignoreBOM: true }).decode(bytes).match(/[^\n]*\n|[^\n]+$/g) ?? [] : [];
const ending = line => line.endsWith('\r\n') ? 'CRLF' : line.endsWith('\n') ? 'LF' : 'No newline';
const body = line => line.replace(/\r?\n$/, '');

// Myers' shortest edit path. Trim common ends and bound the trace for a rewrite
// of a large file. If the budget runs out, show the entire middle as replaced.
function matches(a, b, first, endA, endB) {
  const n = endA - first, m = endB - first;
  if (!n || !m) return [];
  const limit = 512;
  if (Math.abs(n - m) > limit) return null;
  const trace = [], offset = limit + 1, front = new Int32Array(2 * offset + 1);
  for (let d = 0; d <= Math.min(limit, n + m); d++) {
    trace.push(front.slice());
    for (let k = -d; k <= d; k += 2) {
      const i = k + offset;
      let x = k === -d || (k !== d && front[i - 1] < front[i + 1]) ? front[i + 1] : front[i - 1] + 1;
      let y = x - k;
      while (x < n && y < m && a[first + x] === b[first + y]) { x++; y++; }
      front[i] = x;
      if (x !== n || y !== m) continue;
      const pairs = [];
      for (let step = d; step > 0; step--) {
        const was = trace[step], j = x - y + offset;
        const down = j === offset - step || (j !== offset + step && was[j - 1] < was[j + 1]);
        const previous = was[down ? j + 1 : j - 1];
        while (x > previous + (down ? 0 : 1)) pairs.push([first + --x, first + --y]);
        if (down) y--; else x--;
      }
      return pairs.reverse();
    }
  }
  return null;
}

export function compare(before, after) {
  const a = lines(before), b = lines(after), groups = [];
  let first = 0, endA = a.length, endB = b.length;
  while (first < endA && a[first] === b[first]) first++;
  while (endA > first && endB > first && a[endA - 1] === b[endB - 1]) { endA--; endB--; }
  const pairs = matches(a, b, first, endA, endB);
  let x = first, y = first, added = 0, removed = 0;
  for (const [i, j] of [...(pairs ?? []), [endA, endB]]) {
    if (i !== x || j !== y) {
      groups.push({ x, y, left: i - x, right: j - y });
      removed += i - x;
      added += j - y;
    }
    x = i + 1;
    y = j + 1;
  }
  return { a, b, groups, added, removed, coarse: pairs === null };
}

// Show just the changed span of a paired line more strongly, without splitting
// surrogate pairs. Empty spans are insertions or deletions on the opposite side.
function writeLine(cell, line, other) {
  const text = body(line);
  if (other === undefined) cell.textContent = text;
  else {
    const left = Array.from(text), right = Array.from(body(other));
    let start = 0, end = left.length, tail = right.length;
    while (start < end && left[start] === right[start]) start++;
    while (end > start && tail > start && left[end - 1] === right[tail - 1]) { end--; tail--; }
    cell.append(left.slice(0, start).join(''));
    if (start !== end) make(cell, 'mark', left.slice(start, end).join(''));
    cell.append(left.slice(end).join(''));
  }
  if ((other !== undefined && ending(line) !== ending(other)) || !line.endsWith('\n')) make(cell, 'small', ending(line));
}

function render(scroll, diff) {
  const { a, b, groups } = diff, anchors = [];
  const row = (parent, i, j, changed) => {
    const pair = make(parent, 'div');
    pair.className = changed ? 'diff-row changed' : 'diff-row';
    for (const [line, other, index, sign] of [[a[i], b[j], i, '−'], [b[j], a[i], j, '+']]) {
      const side = make(pair, 'div');
      if (index === undefined) { side.className = 'blank'; continue; }
      make(side, 'span', String(index + 1));
      make(side, 'b', changed ? sign : '');
      writeLine(make(side, 'code'), line, changed ? other : undefined);
    }
  };
  const context = (x, y, length, leading, trailing) => {
    const around = 3;
    const start = leading ? 0 : around, end = trailing ? length : length - around;
    for (let k = 0; k < length; k++) {
      if (k === start && end - start > 1) {
        const expand = make(scroll, 'button', '↕  Show ' + (end - start) + ' unchanged lines');
        expand.onclick = () => {
          const block = document.createDocumentFragment();
          for (let l = start; l < end; l++) row(block, x + l, y + l, false);
          expand.replaceWith(block);
        };
        k = end - 1;
      } else row(scroll, x + k, y + k, false);
    }
  };
  let x = 0, y = 0;
  for (const group of groups) {
    context(x, y, group.x - x, !anchors.length, false);
    const block = make(scroll, 'div');
    block.className = 'diff-block';
    anchors.push(block);
    for (let k = 0; k < Math.max(group.left, group.right); k++) {
      row(block, k < group.left ? group.x + k : undefined, k < group.right ? group.y + k : undefined, true);
    }
    x = group.x + group.left;
    y = group.y + group.right;
  }
  context(x, y, a.length - x, false, true);
  return anchors;
}

export function comparison(at, read, restore) {
  const host = document.getElementById('editor'), bar = host.previousElementSibling;
  const title = make(bar, 'strong');
  title.className = 'diff-title';
  const view = make(host, 'section');
  view.className = 'diff-view';
  title.id = 'diff-name';
  view.setAttribute('aria-labelledby', title.id);
  title.hidden = view.hidden = true;
  let active, prompt;
  const close = () => {
    if (!active) return;
    active = undefined;
    title.hidden = view.hidden = true;
    at.editor.inert = false;
    view.replaceChildren();
    controller.onchange();
  };
  const ask = path => {
    const snapshot = read(path);
    if (!snapshot || prompt) return;
    const { before, after } = snapshot;
    const dialog = prompt = make(document.body, 'dialog');
    dialog.className = 'confirm-revert';
    dialog.setAttribute('aria-labelledby', 'revert-title');
    const action = !after ? 'Restore file' : !before ? 'Remove file' : 'Revert changes';
    make(dialog, 'h2', action + '?').id = 'revert-title';
    make(dialog, 'code', path.slice(1));
    make(dialog, 'p', !after ? 'Restore the deleted file from the original version?' : !before
      ? 'This file was added. Reverting will remove it and its contents.'
      : 'Your edits to this file will be replaced with the original version. Other files will stay as they are.');
    const actions = make(dialog, 'div'), cancel = make(actions, 'button', 'Cancel');
    cancel.autofocus = true;
    cancel.onclick = () => dialog.close();
    const apply = make(actions, 'button', action);
    apply.onclick = () => {
      const now = read(path);
      if (!now || now.before !== before || now.after !== after) {
        dialog.close();
        at.page.tell('notice', 'The file changed. Review it again before reverting.', false, false);
        return;
      }
      dialog.close();
      restore(path, before);
    };
    dialog.onclose = () => { dialog.remove(); prompt = null; };
    dialog.showModal();
  };
  const show = path => {
    const snapshot = read(path);
    if (!snapshot) { close(); return; }
    const { before, after, label } = snapshot;
    const diff = compare(before, after);
    active = path;
    controller.onchange();
    at.page.tell('code');
    at.editor.inert = true;
    title.textContent = path.split('/').pop() + ' · Changes';
    title.title = path;
    title.hidden = view.hidden = false;
    view.replaceChildren();
    const tools = make(view, 'div');
    tools.className = 'diff-tools';
    make(tools, 'b', '+' + diff.added).title = 'Lines added';
    make(tools, 'b', '−' + diff.removed).title = 'Lines removed';
    const position = make(tools, 'span');
    position.setAttribute('role', 'status');
    const prev = make(tools, 'button', '↑'), next = make(tools, 'button', '↓');
    prev.setAttribute('aria-label', 'Previous change');
    next.setAttribute('aria-label', 'Next change');
    prev.title = 'Previous change (Shift+F7)';
    next.title = 'Next change (F7)';
    const split = make(tools, 'button');
    split.className = 'diff-mode';
    const mode = () => split.textContent = view.classList.contains('inline') ? 'Side by side' : 'Inline';
    view.classList.remove('inline');
    mode();
    split.onclick = () => { view.classList.toggle('inline'); mode(); };
    if (after) make(tools, 'button', 'Open file').onclick = () => {
      close();
      at.editor.tell('go', path, (diff.groups[index]?.y ?? 0) + 1, 1);
      at.editor.tell('focus');
    };
    make(tools, 'button', 'Revert…').onclick = () => ask(path);
    const exit = make(tools, 'button', '×');
    exit.setAttribute('aria-label', 'Close diff');
    exit.title = 'Close diff (Esc)';
    exit.onclick = () => { close(); at.editor.tell('focus'); };
    const labels = make(view, 'div');
    labels.className = 'diff-labels';
    make(labels, 'span', before ? label : 'New file');
    make(labels, 'span', after ? 'Current' : 'Deleted');
    if (diff.coarse) make(view, 'small', 'Large rewrite shown as a single replacement.');
    const scroll = make(view, 'div');
    scroll.className = 'diff-scroll';
    scroll.tabIndex = 0;
    scroll.setAttribute('aria-label', 'File differences');
    const blocks = render(scroll, diff);
    if (!blocks.length) make(scroll, 'p', before ? 'Empty file deleted' : 'Empty file added');
    let index = 0;
    const go = n => {
      if (!blocks.length) return;
      blocks[index].removeAttribute('aria-current');
      index = (n + blocks.length) % blocks.length;
      blocks[index].setAttribute('aria-current', 'true');
      position.textContent = (index + 1) + ' / ' + blocks.length;
      scroll.scrollTop = blocks[index].offsetTop - scroll.clientHeight / 4;
    };
    prev.hidden = next.hidden = blocks.length < 2;
    prev.onclick = () => go(index - 1);
    next.onclick = () => go(index + 1);
    view.onkeydown = event => {
      if (event.key === 'Escape') exit.click();
      if (event.key === 'F7') { event.preventDefault(); go(index + (event.shiftKey ? -1 : 1)); }
    };
    scroll.focus({ preventScroll: true });
    go(0);
  };
  const controller = {
    show, close, ask, get path() { return active; },
    updated(path) { if (active === path) show(path); },
  };
  return controller;
}
