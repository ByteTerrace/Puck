// Puts `<puck-account>` into the bar of a page and runs the sign-in for it (`site_session.puck`). Every page of the
// website has this script, since the sign-in of a window goes on from page to page.

import { Files, Program } from './system.js';
import { net } from './net.js';
import './site_account.js';

// The first page says before anybody presses something that a browser cannot run a world.
const cannot = document.getElementById('cannot');
const lacks = [['WebGPU', 'gpu' in navigator], ['JavaScript Promise Integration', 'Suspending' in WebAssembly]].filter(([, has]) => !has);
if (cannot && lacks.length) cannot.textContent = `This browser cannot play worlds yet: it has no ${lacks.map(([name]) => name).join(' and no ')}.`;

const element = document.createElement('puck-account');
document.getElementById('account').append(element);

// Where the program asks. All of it is at the address of the website but the sign-in, whose variable only trials set.
const variables = { ORIGIN: location.origin, HERE: location.href.split('#')[0], ...globalThis.puck_account };
const code = WebAssembly.compileStreaming(fetch('site_session.wasm'));
let last;

async function run(word) {
  // One question takes the place of another: whoever signs out does not wait for the setup.
  last?.stop(true);
  const program = last = new Program(new Files(), [word], {
    variables, say: (kind, text) => { if (program === last) element.tell('line', text); },
    imports: { net: net(() => program) },
  });
  try { await program.run(await code); } catch (error) { if (program === last) element.tell('lost', String(error?.message ?? error)); }
}

for (const [name, word] of [['sign_in', 'in'], ['sign_out', 'out'], ['retry', 'look']]) {
  element.addEventListener(name, event => { event.stopPropagation(); run(word); });
}
run('look');
