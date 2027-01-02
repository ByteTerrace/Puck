import { desk } from './desk.js';

// Only the pane geometry belongs on the path to first paint. Restore even a
// custom split before loading the programs that populate the three mounts.
const asks = new URLSearchParams(location.search);
export const layout = asks.has('play') ? null : desk();
// What plays alone has a page of its own.
if (!layout) location.replace(`play.html${location.search}`);
else import('./page.js');
