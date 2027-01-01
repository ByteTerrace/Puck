// What `page.js` takes for its panel: the workshop where there is a place for the editor, and else the page that only plays.
export const { page, studio } = await import(document.getElementById('editor') ? './studio.js' : './site_game.js');
