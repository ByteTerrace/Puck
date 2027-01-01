// The scripts of the workshop: the account in its bar, and the page that compiles and plays (`src/host/web/page.js`).
const asks = new URLSearchParams(location.search);
// What plays alone has a page of its own.
if (asks.has('play')) location.replace(`play.html${location.search}`);
else {
  import('./account.js');
  import('./page.js');
}
