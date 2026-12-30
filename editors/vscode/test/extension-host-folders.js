// Runs inside VS Code with a workspace of two folders, `one` and `two`, which PUCK_TEST_FOLDER has: each has modules of
// the same names, and its own server.
const assert = require('node:assert/strict');
const path = require('node:path');
const vscode = require('vscode');

async function until(what, ask, most = 60000) {
  const begun = Date.now();
  for (;;) {
    const found = await ask();
    if (found) return found;
    if (Date.now() - begun > most) throw new Error(`waited too long for: ${what}`);
    await new Promise(done => setTimeout(done, 20));
  }
}

exports.run = async function () {
  await vscode.extensions.getExtension('ByteTerrace.vscode-puck').activate();
  assert.equal(vscode.workspace.workspaceFolders.length, 2);
  const seen = [];
  for (const name of ['one', 'two']) {
    const document = await vscode.workspace.openTextDocument(path.join(process.env.PUCK_TEST_FOLDER, name, 'counts.puck'));
    const editor = await vscode.window.showTextDocument(document);
    const at = document.positionAt(document.getText().indexOf('.next') + 2);
    const cards = await until(`hover in ${name}`, async () => { const all = await vscode.commands.executeCommand('vscode.executeHoverProvider', document.uri, at); return all.length > 0 && all; });
    assert.equal(cards.length, 1, 'one server answers');
    assert.match(cards[0].contents[0].value, new RegExp(`In ${name}`));
    const [target] = await vscode.commands.executeCommand('vscode.executeDefinitionProvider', document.uri, at);
    assert.equal(path.basename(path.dirname((target.uri ?? target.targetUri).fsPath)), name, 'it leads to the same folder');
    await editor.edit(edit => edit.insert(document.positionAt(document.getText().indexOf('.next')), 'x'));
    const wrong = await until(`a mistake in ${name}`, async () => { const all = vscode.languages.getDiagnostics(document.uri); return all.length > 0 && all; });
    seen.push(wrong.length);
    await vscode.commands.executeCommand('undo');
    await until(`no mistake in ${name}`, async () => vscode.languages.getDiagnostics(document.uri).length === 0);
  }
  console.log(`Each folder has a server of its own. Mistakes: ${seen}`);
};
