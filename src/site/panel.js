// What `page.js` takes for its panel: the workshop where there is a place for the editor, and else the page that only plays.
export const { page, studio } = await import(document.getElementById('editor') ? './studio.js' : './site_game.js');

// Compress the source and game bundles even on hosts without content negotiation.
export async function loadBundle(path) {
  const response = await fetch(path + '.zlib');
  if (!response.ok) throw new Error('Cannot load ' + path + ': ' + response.status);
  const stream = response.body.pipeThrough(new DecompressionStream('deflate'));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

// Both show what a world takes in a dialog of their own (`SiteDataSheet`), and not as fields of a question.
export const has_data_sheet = true;
