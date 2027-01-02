// The first pane spans one edge. The remaining two share the other side. Leave the mounts in document
// order throughout a drag: moving either into a new parent would disconnect the editor or the canvas.
const presets = [
  ['Side by side', 'left', 'cg', 56, 50],
  ['Top and bottom', 'top', 'cg', 52, 50],
  ['Below game', 'left', 'cgo', 56, 64],
  ['Below code', 'right', 'gco', 56, 66],
  ['Across bottom', 'bottom', 'ocg', 70, 56],
  ['On the right', 'right', 'ocg', 68, 52],
];
const key = 'puck.workshop.layout';
const vertical = side => side === 'left' || side === 'right';
const earlier = side => side === 'left' || side === 'top';
const valid = ([side, order, ...sizes]) => ['left','right','top','bottom'].includes(side)
  && typeof order === 'string' && ['cg','cgo'].includes([...order].sort().join(''))
  && sizes.length === 2 && sizes.every(n => Number.isFinite(n) && n >= 0 && n <= 100);

export function make(parent, tag, text = '') {
  const part = document.createElement(tag);
  part.textContent = text;
  parent.append(part);
  return part;
}

// Keep the search field's editing keys and skip actions in hidden groups.
export function menuKeys(menu, event) {
  if (event.defaultPrevented || event.altKey || event.metaKey || event.ctrlKey || event.isComposing) return;
  const key = event.key;
  if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(key)) return;
  if (event.target.type === 'number' || (event.target.type === 'search' && (key === 'Home' || key === 'End'))) return;
  const rows = [...menu.querySelectorAll('button:enabled, [role=switch]:enabled, a[href]')].filter(row => !row.closest('[hidden]'));
  if (!rows.length) return;
  const n = rows.indexOf(document.activeElement);
  const index = { ArrowDown: n + 1, ArrowUp: n < 0 ? -1 : n - 1, Home: 0, End: rows.length - 1 }[key];
  event.preventDefault();
  rows[(index + rows.length) % rows.length].focus();
}

export function popover(host, label, title, menu) {
  const trigger = make(host, 'button');
  make(trigger, 'span', label);
  trigger.setAttribute('aria-label', label);
  // Export and Help render the same heading in Puck when their panel opens.
  if (!menu) {
    menu = make(host, 'div');
    if (host.closest('.bar')) {
      const header = make(menu, 'header');
      header.className = 'row';
      make(header, 'h2', label).className = 'headline';
      const close = make(header, 'button', 'Close');
      close.className = 'sheet-close';
      close.onclick = () => menu.hidePopover();
    }
  }
  if (host.closest('.bar')) {
    menu.setAttribute('role', 'dialog');
    menu.setAttribute('aria-label', label);
    trigger.setAttribute('aria-haspopup', 'dialog');
  }
  menu.popover = 'auto';
  trigger.addEventListener('keydown', event => {
    if (menu.matches(':popover-open')) menuKeys(menu, event);
  });
  menu.addEventListener('keydown', event => menuKeys(menu, event));
  menu.addEventListener('toggle', event => {
    if (event.newState === 'open' && trigger.matches(':focus-visible')) {
      const target = menu.querySelector('[aria-pressed=true], [aria-current]') ??
        menu.querySelector('button:enabled:not([hidden], .sheet-close), [role=switch], a[href]');
      (target ?? menu.querySelector('.sheet-close'))?.focus();
    }
  });
  trigger.popoverTargetElement = menu;
  trigger.title = title;
  const position = () => {
    const box = trigger.getBoundingClientRect();
    if (menu.classList.contains('dock-options') || host.id === 'speed') {
      const above = box.top > innerHeight - box.bottom;
      menu.style.top = above ? 'auto' : box.bottom + 7 + 'px';
      menu.style.bottom = above ? innerHeight - box.top + 7 + 'px' : 'auto';
      menu.style.setProperty('--left', box.left + 'px');
      menu.style.maxHeight = Math.max(box.top, innerHeight - box.bottom) - 15 + 'px';
    } else {
      menu.style.top = box.bottom + 7 + 'px';
      menu.style.setProperty('--right', innerWidth - box.right + 'px');
    }
  };
  menu.addEventListener('beforetoggle', event => {
    if (event.newState === 'open') {
      position();
      window.addEventListener('resize', position);
    } else window.removeEventListener('resize', position);
  });
  return { menu, trigger };
}

export function settings(at) {
  const storage = 'puck.workshop.defaults';
  const { menu } = popover(document.getElementById('settings'), 'Settings', 'Workshop settings');
  const option = (name, label, detail) => {
    const row = make(menu, 'label');
    const text = make(row, 'span');
    make(text, 'strong', label);
    const hint = make(text, 'small', detail);
    hint.id = name + '-hint';
    const toggle = make(row, 'input');
    toggle.name = name;
    toggle.type = 'checkbox';
    toggle.setAttribute('role', 'switch');
    toggle.setAttribute('aria-label', label);
    toggle.setAttribute('aria-describedby', hint.id);
    toggle.onchange = save;
    return toggle;
  };
  make(menu, 'h3', 'Editor');
  const expand = option('expand', 'Expand hover cards', 'Show full declarations when you hover over code.');
  const map = option('map', 'Show minimap', 'Show a code overview when the editor has room.');
  make(menu, 'h3', 'Preview');
  const pause = option('pause', 'Start games paused', 'Applies when you open or restart a world.');
  make(menu, 'h3', 'Right-click');
  const native = option('native', 'Use browser context menu', 'Applies to code and files. Shift + right-click always opens the browser menu.');
  const foot = make(menu, 'div');
  const status = make(foot, 'small', 'Saved in this browser');
  status.setAttribute('role', 'status');
  const reset = make(foot, 'button', 'Restore defaults');
  reset.onclick = () => {
    pause.checked = expand.checked = map.checked = true;
    native.checked = false;
    save();
  };
  function save() {
    const values = { pauseOnLoad: pause.checked, expandHovers: expand.checked, browserMenu: native.checked };
    at.defaults({ ...values, minimap: map.checked });
    try {
      localStorage.setItem(storage, JSON.stringify(values));
      status.textContent = 'Saved in this browser';
    } catch { status.textContent = 'Only for this tab'; }
  }
  let saved;
  try { saved = JSON.parse(localStorage.getItem(storage)); }
  catch { status.textContent = 'Using defaults'; }
  pause.checked = saved?.pauseOnLoad !== false;
  expand.checked = saved?.expandHovers !== false;
  native.checked = saved?.browserMenu === true;
  map.checked = at.has_map();
  at.editor.addEventListener('sets', () => { map.checked = at.has_map(); });
  at.defaults({ pauseOnLoad: pause.checked, expandHovers: expand.checked, minimap: map.checked });
  return native;
}

export function desk() {
  const wide = matchMedia('(min-width: 56rem)');
  const host = document.getElementById('layout'), layer = document.getElementById('dividers');
  const grid = layer.parentElement, names = { c: 'Code', g: 'Game', o: 'Output' };
  const panes = Object.fromEntries([...grid.querySelectorAll(':scope > section')].map((node, i) => ['cgo'[i], node]));
  const { menu } = popover(host, 'Layout', 'Arrange panes');
  let state = presets[2].slice(1);
  try {
    const saved = JSON.parse(localStorage.getItem(key));
    if (Array.isArray(saved) && valid(saved)) state = saved;
  } catch { /* The default also works without local storage. */ }

  // Grid cells, in row/column order, with a spanning cell for the undivided pane.
  const cells = (side, pair) => {
    const first = earlier(side) ? 1 : 2, other = 3 - first;
    const cell = (a, b, end) => vertical(side) ? [b,a,end,a+1] : [a,b,a+1,end];
    return [cell(first,1,3), cell(other,1,pair ? 2 : 3), cell(other,2,3)].map(one => one.join(' / '));
  };
  const choose = next => {
    state = next;
    draw();
    try { localStorage.setItem(key, JSON.stringify(state)); } catch { /* Keep this tab's layout. */ }
    if (menu.matches(':popover-open')) menu.hidePopover();
  };
  const choices = make(menu, 'div');
  const buttons = presets.map(([label, side, order, primary, secondary], index) => {
    if (presets[index - 1]?.[2].length !== order.length) {
      make(choices, 'h3', order.length === 2 ? 'Code and game' : 'With output');
    }
    const button = make(choices, 'button'), icon = make(button, 'span');
    const areas = cells(side, order.length === 3);
    [...order].forEach((id, i) => {
      const part = make(icon, 'i');
      part.dataset.pane = id;
      part.style.gridArea = areas[i];
    });
    make(button, 'span', label);
    button.onclick = () => choose([side, order, primary, secondary]);
    return button;
  });
  make(menu, 'hr');
  make(menu, 'button', 'Reset layout').onclick = () => choose(presets[2].slice(1));

  const bars = [0,1].map(index => {
    const bar = make(layer, 'div');
    bar.tabIndex = 0;
    bar.setAttribute('role', 'separator');
    bar.setAttribute('aria-label', index ? 'Resize stacked panes' : 'Resize main panes');
    bar.title = 'Drag to resize or double-click to balance';
    bar.ondblclick = () => choose(state.with(index + 2, 50));
    bar.onkeydown = event => {
      const keys = bar.dataset.axis === 'x' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
      if (!keys.includes(event.key)) return;
      event.preventDefault();
      choose(state.with(index + 2, state[index + 2] + (event.key === keys[0] ? -3 : 3)));
    };
    return bar;
  });
  const preview = make(layer, 'div');
  preview.className = 'dock-hint';
  preview.hidden = true;
  const badge = make(layer, 'div');
  badge.className = 'dock-badge';
  badge.hidden = true;
  badge.setAttribute('aria-hidden', 'true');
  const grips = {};
  let cancel;
  // Preview and final placement must use the same minimum pane sizes.
  const split = (x, requested) => {
    const extent = x ? grid.clientWidth : grid.clientHeight;
    const min = Math.min(50, Math.ceil(100 * (x ? 270 : 135) / Math.max(1, extent)));
    const percent = Math.max(min, Math.min(100-min, requested));
    return { min, percent, tracks: percent + 'fr ' + (100-percent) + 'fr' };
  };
  function draw() {
    const [side, order] = state, pair = order.length === 3, across = vertical(side);
    const areas = cells(side, pair);
    for (const [id, pane] of Object.entries(panes)) {
      pane.style.gridArea = wide.matches ? areas[order.indexOf(id)] ?? '' : '';
      pane.style.display = wide.matches && !order.includes(id) ? 'none' : '';
    }
    if (!wide.matches) {
      cancel?.();
      menu.hidePopover();
      for (const grip of Object.values(grips)) grip.popoverTargetElement.hidePopover();
      return;
    }
    bars.forEach((bar, i) => {
      const x = i === 0 ? across : !across;
      const { min, percent, tracks } = split(x, state[i+2]);
      state[i+2] = percent;
      grid.style[x ? 'gridTemplateColumns' : 'gridTemplateRows'] = tracks;
      bar.hidden = i === 1 && !pair;
      bar.dataset.axis = x ? 'x' : 'y';
      bar.setAttribute('aria-orientation', x ? 'vertical' : 'horizontal');
      bar.setAttribute('aria-valuemin', min);
      bar.setAttribute('aria-valuemax', 100-min);
      bar.setAttribute('aria-valuenow', percent);
      const start = i && earlier(side) ? state[2] : 0, end = i && !earlier(side) ? 100-state[2] : 0;
      bar.style.inset = x ? start + '% auto ' + end + '% ' + percent + '%' : percent + '% ' + end + '% auto ' + start + '%';
    });
    buttons.forEach((button,i) => button.setAttribute('aria-pressed', presets[i][1] === side && presets[i][2] === order));
  }
  new ResizeObserver(draw).observe(grid);
  wide.addEventListener('change', draw);
  draw();

  // A click, a keyboard choice and a drop all produce the same layout.
  const docked = (from, id, edge) => {
    if (!edge) return state.with(1, [...state[1]].map(one => one === id ? from : one === from ? id : one).join(''));
    const other = [...state[1]].find(one => one !== id && one !== from);
    if (!other) return [edge, from + id, 50, 50];
    const box = panes[id].getBoundingClientRect(), otherBox = panes[other].getBoundingClientRect();
    const side = vertical(edge) ? (otherBox.y < box.y ? 'top' : 'bottom') : (otherBox.x < box.x ? 'left' : 'right');
    const main = side === state[0] ? state[2] : other === 'o' ? (earlier(side) ? 30 : 70) : 50;
    return [side, other + (earlier(edge) ? from + id : id + from), main, from === 'o' ? (earlier(edge) ? 32 : 68) : 50];
  };
  const directions = [['left', 'Left'], ['right', 'Right'], ['top', 'Above'], ['bottom', 'Below'], [null, 'Swap']];
  for (const [from, name] of Object.entries(names)) {
    const mount = document.getElementById('move-' + name.toLowerCase());
    const { trigger, menu: options } = popover(mount, 'Move ' + name, 'Drag to dock ' + name + ' or click for options');
    grips[from] = trigger;
    trigger.className = 'dock-grip';
    options.className = 'dock-options';
    options.setAttribute('role', 'group');
    options.setAttribute('aria-label', 'Move ' + name);
    for (const [id, target] of Object.entries(names)) {
      if (id === from) continue;
      const group = make(options, 'fieldset');
      make(group, 'legend', 'Relative to ' + target);
      for (const [edge, label] of directions) {
        const button = make(group, 'button', label);
        button.setAttribute('aria-label', edge ? label + (vertical(edge) ? ' of ' : ' ') + target : 'Swap with ' + target);
        button.onclick = () => {
          options.hidePopover();
          choose(docked(from, id, edge));
          trigger.focus({ preventScroll: true });
        };
      }
      options.addEventListener('beforetoggle', () => { group.hidden = !state[1].includes(id); });
    }
  }

  const hit = (from, x, y) => {
    for (const [id, node] of Object.entries(panes)) {
      if (id === from || !state[1].includes(id)) continue;
      const box = node.getBoundingClientRect();
      const u = (x-box.left)/box.width, v = (y-box.top)/box.height;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) continue;
      const distances = [u, 1-u, v, 1-v], nearest = Math.min(...distances);
      const edge = nearest > 0.28 ? null : ['left','right','top','bottom'][distances.indexOf(nearest)];
      const next = docked(from, id, edge);
      const [side, order, main, secondary] = next;
      layer.style.gridTemplateColumns = split(true, vertical(side) ? main : secondary).tracks;
      layer.style.gridTemplateRows = split(false, vertical(side) ? secondary : main).tracks;
      preview.style.gridArea = cells(side, order.length === 3)[order.indexOf(from)];
      preview.textContent = edge ? 'Dock ' + names[from] + ' · ' + edge : 'Swap with ' + names[id];
      return next;
    }
  };
  // The grid captures the pointer, so it receives the click too. Wait for that click:
  // opening a popover on pointerup lets the browser dismiss it with the very same press.
  let clicked;
  grid.addEventListener('click', event => {
    const grip = clicked;
    clicked = undefined;
    if (grip && event.target === grid) {
      grip.focus({ preventScroll: true });
      grip.click();
    }
  });
  grid.addEventListener('pointerdown', event => {
    clicked = undefined;
    if (!wide.matches || cancel || !event.isPrimary || event.button !== 0 || event.target.closest('[popover]')) return;
    const index = bars.indexOf(event.target);
    const strip = event.target.closest('.strip, .strip-game');
    if (index < 0 && (!strip || event.target.closest('button:not(.dock-grip), input, select, a'))) return;
    const from = Object.keys(panes).find(id => panes[id].contains(strip));
    if (index < 0 && !from) return;
    const wasOpen = from && grips[from].popoverTargetElement.matches(':popover-open');
    if (wasOpen) grips[from].popoverTargetElement.hidePopover();
    event.preventDefault();
    const before = [...state];
    let drop, moved = false;
    const pointer = event.pointerId;
    const follow = move => {
      const box = grid.getBoundingClientRect();
      const x = move.clientX - box.left, y = move.clientY - box.top;
      const gap = 16;
      badge.style.left = Math.max(0, Math.min(x + gap, box.width - badge.offsetWidth)) + 'px';
      badge.style.top = (y + gap + badge.offsetHeight < box.height ? y + gap : y - gap - badge.offsetHeight) + 'px';
    };
    if (from) {
      grid.classList.add('docking');
      panes[from].classList.add('moving');
      badge.textContent = 'Move ' + names[from] + ' · Drag to another pane';
      badge.hidden = false;
      follow(event);
    }
    // Keep both clicks on the separator for a double-click, even though the grid hears its motion.
    const capture = bars[index] ?? grid;
    capture.setPointerCapture(pointer);
    grid.onpointermove = move => {
      if (move.pointerId !== pointer) return;
      if (index >= 0) {
        const box = grid.getBoundingClientRect();
        const ratio = bars[index].dataset.axis === 'x' ? (move.clientX-box.x)/box.width : (move.clientY-box.y)/box.height;
        state[index+2] = Math.round(ratio * 100);
        draw();
      } else {
        moved ||= Math.hypot(move.clientX - event.clientX, move.clientY - event.clientY) >= 4;
        drop = hit(from, move.clientX, move.clientY);
        preview.hidden = !drop;
        badge.hidden = !!drop;
        if (!drop) follow(move);
      }
    };
    const escape = key => {
      if (key.key !== 'Escape') return;
      key.preventDefault();
      key.stopPropagation();
      cancel();
    };
    const finish = end => {
      if (end && end.pointerId !== pointer) return;
      grid.onpointermove = grid.onpointerup = grid.onpointercancel = grid.onlostpointercapture = cancel = null;
      window.removeEventListener('keydown', escape, true);
      window.removeEventListener('blur', stop);
      if (capture.hasPointerCapture(pointer)) capture.releasePointerCapture(pointer);
      preview.hidden = badge.hidden = true;
      grid.classList.remove('docking');
      panes[from]?.classList.remove('moving');
      if (end?.type !== 'pointerup') {
        if (index >= 0) { state = before; draw(); }
      } else if (index >= 0) choose(state);
      else if (drop) choose(drop);
      else if (!moved && !wasOpen) clicked = grips[from];
    };
    const stop = () => finish();
    cancel = stop;
    window.addEventListener('keydown', escape, true);
    window.addEventListener('blur', stop);
    grid.onlostpointercapture = grid.onpointercancel = grid.onpointerup = finish;
  });
  return {
    showOutput() {
      const [side, order, split] = state;
      if (order.includes('o') || !wide.matches) return;
      // Keep the visible pair in order when a build needs the console.
      choose([side, order + 'o', split, 64]);
    },
  };
}
