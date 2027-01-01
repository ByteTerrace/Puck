// Works with GitHub beside the page, and alone holds the key of the user: the page hands it over once and keeps none.
// A question is a program of its own (`site_git_program.puck`) over the files that come with it, and what it changed
// goes back. The key is in this variable and in the memory of a program that runs, and nowhere else.
//
// A world and a compiler that somebody built run in programs without `fetch`, in other workers or beside the page, so
// none of them reaches this one. `src/site/README.md` says what the website has to send with this file.

import { Files, Program } from './system.js';
import { net } from './net.js';

const code = WebAssembly.compileStreaming(fetch('site_git.wasm'));
code.catch(() => {});
let key = '', before = Promise.resolve();
// Only a stand-in on this machine takes the place of GitHub, so that nobody can have the key go elsewhere.
const is_trial = /^(localhost|127\.0\.0\.1)$/.test(location.hostname);

async function answer({ number, words, given, host }) {
  const files = new Files(), changed = new Map();
  files.take(given);
  // Git waits for the disk at each step. The page keeps all of them as one, once the program is over.
  files.keeper = async () => 0;
  files.listeners.push(all => { for (const [path, bytes] of all) changed.set(path, bytes); });
  let ended = null, why = '';
  const program = new Program(files, ['site_git', ...words], {
    variables: { KEY: key, HOST: (is_trial && host) || '' },
    say: (kind, text) => postMessage({ number, text }),
    imports: { net: net(() => program) },
  });
  try {
    ended = await program.run(await code);
    files.tell();
  } catch (error) { why = String(error?.message ?? error); }
  postMessage({ number, ended, why, changed: [...changed] });
}

// One thing after the other. An answer with `ready` is the one of `system.js`, which this takes the place of.
onmessage = ({ data }) => {
  if ('key' in data) key = data.key;
  else before = before.then(() => answer(data));
};
