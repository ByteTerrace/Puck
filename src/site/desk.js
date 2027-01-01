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
const wide = matchMedia('(min-width: 56rem)');
const valid = ([side, order, ...sizes]) => ['left','right','top','bottom'].includes(side)
  && typeof order === 'string' && ['cg','cgo'].includes([...order].sort().join(''))
  && sizes.length === 2 && sizes.every(n => Number.isFinite(n) && n >= 0 && n <= 100);

export function make(parent, tag, text = '') {
  const part = document.createElement(tag);
  part.textContent = text;
  parent.append(part);
  return part;
}

export function popover(host, label, title) {
  const trigger = make(host, 'button');
  make(trigger, 'span', label);
  trigger.setAttribute('aria-label', label);
  const menu = make(host, 'div');
  menu.popover = 'auto';
  trigger.popoverTargetElement = menu;
  trigger.title = title;
  const position = () => {
    const box = trigger.getBoundingClientRect();
    menu.style.top = box.bottom + 7 + 'px';
    menu.style.setProperty('--right', innerWidth - box.right + 'px');
  };
  menu.addEventListener('beforetoggle', event => {
    if (event.newState === 'open') {
      position();
      window.addEventListener('resize', position);
    } else window.removeEventListener('resize', position);
  });
  return { menu, trigger };
}

export function desk() {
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
  make(menu, 'strong', 'Workspace layout');
  const choices = make(menu, 'div');
  const buttons = presets.map(([label, side, order, primary, secondary]) => {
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
  make(menu, 'p', 'Drag a pane header to dock it. Drop in the center to swap. Double-click a divider to balance it.');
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
  function draw() {
    const [side, order] = state, pair = order.length === 3, across = vertical(side);
    const areas = cells(side, pair);
    for (const [id, pane] of Object.entries(panes)) {
      pane.style.gridArea = wide.matches ? areas[order.indexOf(id)] ?? '' : '';
      pane.style.display = wide.matches && !order.includes(id) ? 'none' : '';
    }
    if (!wide.matches) { menu.hidePopover(); return; }
    bars.forEach((bar, i) => {
      const x = i === 0 ? across : !across;
      const extent = x ? grid.clientWidth : grid.clientHeight;
      const min = Math.min(50, Math.ceil(100 * (x ? 270 : 135) / Math.max(1, extent)));
      const percent = state[i+2] = Math.max(min, Math.min(100-min, state[i+2]));
      grid.style[x ? 'gridTemplateColumns' : 'gridTemplateRows'] = percent + 'fr ' + (100-percent) + 'fr';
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

  const hit = (from, x, y) => {
    for (const [id, node] of Object.entries(panes)) {
      if (id === from || !state[1].includes(id)) continue;
      const box = node.getBoundingClientRect();
      const u = (x-box.left)/box.width, v = (y-box.top)/box.height;
      if (!(u >= 0 && u <= 1 && v >= 0 && v <= 1)) continue;
      const distances = [u, 1-u, v, 1-v], nearest = Math.min(...distances);
      const edge = nearest > 0.28 ? null : ['left','right','top','bottom'][distances.indexOf(nearest)];
      const rect = grid.getBoundingClientRect(), style = preview.style;
      style.left = box.left - rect.left + (edge === 'right' ? box.width/2 : 0) + 'px';
      style.top = box.top - rect.top + (edge === 'bottom' ? box.height/2 : 0) + 'px';
      style.width = box.width / (vertical(edge) ? 2 : 1) + 'px';
      style.height = box.height / (edge && !vertical(edge) ? 2 : 1) + 'px';
      if (!edge) {
        preview.textContent = 'Swap with ' + names[id];
        return state.with(1, [...state[1]].map(one => one === id ? from : one === from ? id : one).join(''));
      }
      preview.textContent = 'Dock ' + names[from] + ' · ' + edge;
      const other = [...state[1]].find(one => one !== id && one !== from);
      if (!other) return [edge, from + id, 50, 50];
      const otherBox = panes[other].getBoundingClientRect();
      const side = vertical(edge) ? (otherBox.y < box.y ? 'top' : 'bottom') : (otherBox.x < box.x ? 'left' : 'right');
      const main = side === state[0] ? state[2] : other === 'o' ? (earlier(side) ? 30 : 70) : 50;
      return [side, other + (earlier(edge) ? from + id : id + from), main, from === 'o' ? (earlier(edge) ? 32 : 68) : 50];
    }
  };
  grid.addEventListener('pointerdown', event => {
    if (!wide.matches || !event.isPrimary || event.button !== 0) return;
    const index = bars.indexOf(event.target);
    const strip = event.target.closest('.strip, .strip-game');
    if (index < 0 && (!strip || event.target.closest('button, input, select, a'))) return;
    const from = Object.keys(panes).find(id => panes[id].contains(strip));
    if (index < 0 && !from) return;
    event.preventDefault();
    const before = [...state];
    let drop;
    // Keep both clicks on the separator for a double-click, even though the grid hears its motion.
    const capture = bars[index] ?? grid;
    capture.setPointerCapture(event.pointerId);
    grid.onpointermove = move => {
      if (index >= 0) {
        const box = grid.getBoundingClientRect();
        const ratio = bars[index].dataset.axis === 'x' ? (move.clientX-box.x)/box.width : (move.clientY-box.y)/box.height;
        state[index+2] = Math.round(ratio * 100);
        draw();
      } else {
        drop = hit(from, move.clientX, move.clientY);
        preview.hidden = !drop;
      }
    };
    grid.onlostpointercapture = grid.onpointerup = end => {
      grid.onpointermove = grid.onpointerup = grid.onlostpointercapture = null;
      preview.hidden = true;
      choose(end.type === 'pointerup' ? drop ?? state : before);
    };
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
