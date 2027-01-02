// How the panes stand belongs on the path to the first picture. Show what the program showed last before it is there.
import { set_on_grid } from './interface.js';

const asks = new URLSearchParams(location.search);
// What plays alone has a page of its own.
if (asks.has('play')) location.replace(`play.html${location.search}`);
else {
  let cells = [];
  try { cells = JSON.parse(localStorage.getItem('puck.workshop.cells')) ?? []; } catch { /* It also works without. */ }
  document.querySelectorAll('.panes > section').forEach((pane, n) => { if (cells[n]) pane.dataset.at = cells[n]; });
  for (const part of document.querySelectorAll('[data-at]')) set_on_grid(part);
  import('./page.js');
}
