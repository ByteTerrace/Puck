// The first script of a workshop that a visitor built. It leads back to what was there before, whatever the workshop
// does: it needs nothing of the page and draws beside it. Nobody can edit this file in the workshop.

(() => {
  const keeper = navigator.serviceWorker?.controller;
  if (!keeper) return;
  const home = new URL('../', location.href.split(/[?#]/)[0]);
  const ask = (does, more) => new Promise((done, fail) => {
    const { port1, port2 } = new MessageChannel();
    port1.onmessage = ({ data }) => (data.error ? fail(new Error(data.error)) : done(data.said));
    keeper.postMessage({ does, ...more }, [port2]);
  });
  // So long a workshop may take to show its editor, and so much longer once something has gone wrong.
  const patience = 20000, patience_then = 4000;
  let wrong = '', state, bar, is_asleep = false, hears = () => {};
  const goes_wrong = what => {
    const text = String(what?.message ?? what);
    wrong ||= text;
    hears(text);
  };
  addEventListener('error', event => goes_wrong(event.error ?? event.message));
  addEventListener('unhandledrejection', event => goes_wrong(event.reason));
  // The programs of a page tell it here that they have stopped (`interface.js`).
  const tell = console.error;
  console.error = (...all) => { goes_wrong(all[0]); tell.apply(console, all); };

  const has_begun = () => {
    if (!document.querySelector('puck-editor, #editor')) return !!document.querySelector('canvas');
    const field = document.querySelector('puck-editor')?.shadowRoot?.querySelector('textarea');
    return !!field?.value && field.getBoundingClientRect().width > 0;
  };

  const sheet = `
    div { margin: 0 auto; width: max-content; max-width: calc(100vw - 2rem); box-sizing: border-box;
      display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; padding: .6rem .8rem; border: 1px solid #6c6a7c; border-radius: .6rem;
      background: #1b1a24; color: #f2f0fa; font: 14px/1.4 system-ui, sans-serif; box-shadow: 0 .5rem 2rem rgb(0 0 0 / 50%); }
    p { margin: 0 .5rem 0 0; max-width: 36rem; overflow-wrap: anywhere; }
    button { font: inherit; color: inherit; background: #33313f; border: 1px solid #6c6a7c; border-radius: .4rem; padding: .35rem .7rem; cursor: pointer; }
    button:hover { background: #454254; }
    button:focus-visible { outline: 2px solid #f2f0fa; outline-offset: 2px; }`;
  const show = (text, buttons) => {
    bar?.remove();
    const host = bar = document.createElement('puck-guard'), root = host.attachShadow({ mode: 'closed' }), box = document.createElement('div');
    const style = new CSSStyleSheet();
    style.replaceSync(sheet);
    root.adoptedStyleSheets = [style];
    box.setAttribute('role', 'region');
    box.setAttribute('aria-label', 'Your workshop');
    const said = box.appendChild(document.createElement('p'));
    said.textContent = text;
    said.setAttribute('role', 'status');
    for (const [name, does] of buttons) {
      const button = box.appendChild(document.createElement('button'));
      button.textContent = name;
      button.onclick = async () => {
        for (const one of box.querySelectorAll('button')) one.disabled = true;
        try { await does(); } catch (error) { show(error.message, [['Open the original', () => location.replace(home)]]); }
      };
    }
    root.append(box);
    // Above all that the page draws, and out of reach of its styles.
    host.style.cssText = 'all: initial !important; display: block !important; position: fixed !important; inset: auto 0 1rem !important; z-index: 2147483647 !important';
    host.popover = 'manual';
    document.documentElement.append(host);
    host.showPopover?.();
  };

  const hide = () => { bar?.remove(); bar = undefined; };
  const go_back = async restores => {
    const { now } = await ask('back', { restores });
    // The page has to let go of what it keeps before another one takes that.
    if (now) location.reload(); else location.replace(home.href + location.search);
  };
  const back = async () => {
    if (!await ask('edited').catch(() => false)) return go_back(false);
    show('You edited files since this build. Should those edits stay?', [
      ['Keep the edits', () => go_back(false)], ['Undo the edits', () => go_back(true)], ['Cancel', () => hide()],
    ]);
  };
  const way_back = () => [state.kept && state.kept !== state.now ? 'Back to the one before' : 'Back to the original', back];

  // What a build did not make comes from the website, which may be another one by now.
  const is_outdated = async () => {
    const answer = await fetch('of', { cache: 'no-cache' });
    return answer.ok && await answer.text() !== state.builds[state.now]?.of;
  };

  const look = async () => {
    state = await ask('state');
    const is_tried = state.now === state.kept;
    const begun = new Promise(done => {
      let end = performance.now() + patience;
      hears = () => { end = Math.min(end, performance.now() + patience_then); hears = () => {}; };
      if (wrong) hears();
      const turn = () => (has_begun() ? done(true) : performance.now() > end ? done(false) : setTimeout(turn, 250));
      turn();
    });
    if (!await begun) {
      // It can still come.
      const turn = () => { if (is_asleep) return; if (has_begun()) { hide(); if (!is_tried) tries(); } else setTimeout(turn, 500); };
      show('The workshop you built hasn’t started.' + (wrong ? ` It says: ${wrong.slice(0, 200)}` : ''), [way_back()]);
      turn();
    } else if (!is_tried) tries();
    else if (await is_outdated()) show('The website has changed since you built this workshop. Build again to put your edits into the new one.', [
      ['Open the original', () => location.assign(home.href + location.search)], ['Close', async () => hide()],
    ]);
    hears = text => {
      if (/ faults: /.test(text)) show(`A part of the workshop you built has stopped. It says: ${text.slice(0, 200)}`, [way_back(), ['Close', async () => hide()]]);
    };
  };
  const tries = () => show('This is the workshop you just built.', [
    ['Keep it', async () => { await ask('keep'); hide(); }],
    way_back(),
  ]);
  addEventListener('pagehide', () => { is_asleep = true; });
  const begin = () => look().catch(error => show(`Your workshop is not in order: ${error.message}`, [['Open the original', () => location.replace(home)]]));
  if (document.readyState === 'loading') addEventListener('DOMContentLoaded', begin); else begin();
})();
