// Runs the upload that the form (`upload_form.puck`) asks for. Beside this lie what `tools/interfaces` makes of the form,
// `system.js` of src/host/web, `net.js` and `back.html` of src/net/web, and the program `page_upload.wasm`.
import { Files, Program } from './system.js';
import { net } from './net.js';
import { page } from './upload_form.js';

// None of these is a secret. What a real account has to allow for them stands in src/azure/README.md.
const variables = {
  TENANT: 'organizations',
  CLIENT: '<the client id of the application>',
  BACK: new URL('back.html', location.href).href,
  BLOBS: 'https://<account>.blob.core.windows.net',
  CONTAINER: '<container>',
};
const code = WebAssembly.compileStreaming(fetch('page_upload.wasm'));

// A browser opens the window of a sign-in only for a click, and this comes while it is one.
document.addEventListener('send', async ({ detail: { name, text } }) => {
  const program = new Program(new Files(), [name, text], {
    variables, say: (kind, said) => page.tell('line', said), imports: { net: net(() => program) },
  });
  try { await program.run(await code); } catch (error) { page.tell('line', `${error}\n`); }
  page.tell('end');
});
