// node tests/pagevisits/site.mjs <puckc> <built site> <chrome>
import assert from 'node:assert/strict';
import { browse, source } from './chrome.mjs';

const [,, puckc, folder, chrome] = process.argv;
const { home, command, connect, close, until, look } = browse({ puckc, folder, chrome, options: [], most: 60000 });
const visit = async path => {
  await command('Page.navigate', { url: new URL(path, home).href });
  await until(path, () => look(`location.pathname + location.search === '/${path}' && document.readyState === 'complete'`));
};
const named = async () => {
  const missing = await look(`[document, document.querySelector('puck-editor')?.shadowRoot].filter(Boolean)
    .flatMap(root => [...root.querySelectorAll('input, textarea, select')])
    .filter(field => !field.id && !field.name).map(field => field.outerHTML.slice(0, 100))`);
  assert.deepEqual(missing, []);
};
try {
  await connect();
  await command('Emulation.setDeviceMetricsOverride', { width: 1641, height: 900, deviceScaleFactor: 1, mobile: false });
  await command('Page.navigate', { url: new URL('/', home).href });
  await until('Workshop at the site root', () => look(`location.pathname === '/' && ${source}?.value &&
    !!document.querySelector('#world canvas')`));
  assert.equal(await look(`${source}.readOnly || !!document.querySelector('#editing button')?.offsetWidth`), false);
  await visit('reference.html');
  await named();
  for (const word of ['unsafe', 'tick', 'pass', 'world', 'state']) {
    const [hash, title, titled] = await look(`(() => {
      const field = document.querySelector('#topics input');
      field.value = '${word}';
      field.dispatchEvent(new Event('input'));
      const links = [...document.querySelectorAll('.sections a')];
      field.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      return [links[0]?.hash, links[0]?.textContent, links.some(a => a.textContent.toLowerCase().includes(field.value))];
    })()`);
    assert.ok(hash, word);
    if (titled) assert.ok(title.toLowerCase().includes(word), title);
    assert.equal(await look('location.hash'), hash);
    console.log(word, title);
  }

  // Count actual GPU submissions. Suppressing the log alone must not pass.
  await command('Page.addScriptToEvaluateOnNewDocument', { source: `
    window.draws = 0;
    const submit = GPUQueue.prototype.submit;
    GPUQueue.prototype.submit = function(...args) { draws++; return submit.apply(this, args); };
  ` });
  await visit('workshop.html?world=pinball');
  await until('paused preview', () => look(`draws > 0 && ${source}?.value && !!document.querySelector('button.step')`));
  await named();
  assert.equal(await look("document.querySelectorAll('summary button').length"), 0);
  assert.equal(await look("document.querySelector('.world-actions').getAttribute('aria-label')"), 'Actions for pinball');
  const still = async () => {
    const count = await look('draws');
    await look('new Promise(done => setTimeout(done, 400))');
    assert.equal(await look('draws'), count, 'a paused world stays still');
    return count;
  };
  const first = await still();
  await look("document.querySelector('button.step').click()");
  await until('one step', () => look('draws > ' + first));
  const second = await still();
  await command('Emulation.setDeviceMetricsOverride', { width: 1500, height: 840, deviceScaleFactor: 1, mobile: false });
  await until('resize', () => look('draws > ' + second));
  await still();
  console.log('Paused preview sleeps between steps and resizes');

  const button = "document.querySelector('#export > button')";
  await look(`${button}.click(); ${button}.popoverTargetElement.querySelector('.for-web').click();
    ${button}.popoverTargetElement.querySelector('.export-go').click()`);
  await until('building', () => look(`${button}.dataset.state === 'building' && ${button}.textContent === 'Building'`));
  await until('ZIP ready', () => look(`${button}.dataset.state === 'ready' && ${button}.textContent === 'Ready'`));
  console.log('Background export announces the ready ZIP');

  await look(`document.querySelector('button.source[title$="/field.puck"]').dispatchEvent(
    new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))`);
  const fileActions = await look(`[...document.querySelectorAll('#workshop-menu button')].map(b => b.textContent)`);
  assert.ok(fileActions.includes('Copy path') && fileActions.includes('Rename…'));
  assert.ok(!fileActions.some(action => /world/i.test(action)), 'file actions only affect files');
  await look(`[...document.querySelectorAll('#workshop-menu button')].find(b => b.textContent.startsWith('Rename')).click()`);
  const field = "document.querySelector('dialog[open] input[name=name]')";
  await until('copy', () => look(`Boolean(${field})`));
  await look(`${field}.value = 'my_copy'; ${field}.dispatchEvent(new Event('input', { bubbles: true })); ${field}.form.requestSubmit()`);
  await until('rename', () => look(`${field}?.value === 'field'`));
  assert.equal(await look(`document.activeElement === ${field}`), true);
  assert.equal(await look(`${source}.value.includes('module Field')`), true);
  console.log('Copy to rename keeps Field open and focuses Name');
  await look(`${field}.form.querySelector('button.second').click()`);
  const switchTo = async name => {
    await look("document.querySelector('.world-button').click()");
    await look(`[...document.querySelectorAll('#workshop-menu button.world')].find(b => b.textContent === '${name}').click()`);
    await until(name, () => look(`document.querySelector('button.source[title^="/worlds/${name}/"]') !== null`));
  };
  await switchTo('pinball');
  await look("document.querySelector('button.source[title$=\"/eclipse.puck\"]').click()");
  await until('Eclipse', () => look(`${source}.value.includes('module Eclipse')`));
  // Restore the redundant saturation in this disposable profile. The same hint
  // must disappear on switching worlds and stay out of the standalone player.
  const change = await look(`(() => {
    const text = ${source}, start = text.value.indexOf('there += 1', text.value.indexOf('fn let_in('));
    text.focus();
    text.setSelectionRange(start, start + 'there += 1'.length);
    return start;
  })()`);
  assert.ok(change > 0);
  await command('Input.insertText', { text: 'sat(there += 1)' });
  const foot = "document.querySelector('puck-editor').shadowRoot.querySelector('.foot').innerText";
  await until('one hint and one editor note', () => look(`document.querySelectorAll('.problem-row').length === 1 &&
    document.querySelector('.problem')?.title === 'T019' && ${foot}.includes('1 note')`));
  const browseScope = async scope => look(`(() => {
    const choice = document.querySelector('select.scope');
    choice.value = '${scope}';
    choice.dispatchEvent(new Event('change', { bubbles: true }));
  })()`);
  await browseScope('std');
  const library = "document.querySelector('.files button.source[title*=\"/src/std/\"]')";
  await until('standard library', () => look(`Boolean(${library})`));
  await look(`${library}.click()`);
  await until('library document', () => look(`!${source}.value.includes('module Eclipse') && !${foot}.includes('1 note')`));
  await browseScope('world');
  await look("document.querySelector('button.source[title$=\"/eclipse.puck\"]').click()");
  await until('restored hint', () => look(`document.querySelectorAll('.problem-row').length === 1 && ${foot}.includes('1 note')`));
  await switchTo('my_copy');
  await until('clean copy', () => look(`!document.body.innerText.includes('Apply ') && !${foot}.includes('note') && document.body.innerText.includes('No problems.')`));
  console.log('Switching to a clean world clears editor notes and fixes');

  // A worker can finish reading the files without producing a game.
  await until('copy source', () => look(`${source}.value.includes('module ')`));
  await look(`${source}.focus(); ${source}.setSelectionRange(0, 0)`);
  await command('Input.insertText', { text: 'module {\n' });
  await until('syntax error', () => look(`!!document.querySelector('.problem-row')`));
  const build = "document.querySelector('#build > button')";
  await look(`${build}.click()`);
  await until('failed world build', () => look(`${build}.dataset.state === 'failed' && !${build}.disabled &&
    document.querySelector('#build [role=status]').innerText === 'Build failed' &&
    getComputedStyle(document.querySelector('#build [role=status]'), '::before').content.includes('!')`));
  console.log('Build reports a failed world and allows retry');

  await visit('play.html?play=unknown_world');
  await until('unknown world', () => look("document.querySelector('[role=log]')?.innerText.includes('no world')"));
  assert.equal(await look("document.querySelector('.loading') === null"), true);
  // Hold the same save lock as a second tab before the player starts.
  await command('Page.addScriptToEvaluateOnNewDocument', { source: `
    navigator.locks.request('puck', () => new Promise(() => {}));
    new MutationObserver(() => {
      if (document.querySelector('.loading')) window.sawLoading = true;
    }).observe(document, { childList: true, subtree: true });
  ` });
  await visit('play.html?play=pinball');
  await until('player with save warning', () => look("draws > 0 && !!document.querySelector('[role=log]')"));
  const message = await look("document.querySelector('[role=log]').innerText");
  assert.match(message, /This tab can’t save changes/);
  assert.doesNotMatch(message, /T019|fix:|frames:/);
  await named();
  assert.equal(await look("!!window.sawLoading && !document.querySelector('.loading')"), true);
  assert.equal(await look("document.querySelector('.over').getBoundingClientRect().height < 100"), true);
  await look("document.querySelector('.over button').click()");
  await until('dismissed', () => look("!document.querySelector('[role=log]')"));
  const before = await look('draws');
  await until('first frame report', () => look('draws > ' + (before + 300)));
  assert.equal(await look("document.querySelector('[role=log]') === null"), true);
  console.log('Player shows loading, dismisses a compact save warning and continues playing');
} finally { await close(); }
