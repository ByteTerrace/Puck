// Runs inside VS Code: opens sources as an author does and looks at what the editor then has. PUCK_TEST_FOLDER is a
// folder that may be written to.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');

const times = [];
async function until(what, ask, most = 60000) {
  const begun = Date.now();
  for (;;) {
    const found = await ask();
    if (found) { times.push(`${what}: ${Date.now() - begun} ms`); return found; }
    if (Date.now() - begun > most) throw new Error(`waited too long for: ${what}`);
    await new Promise(done => setTimeout(done, 5));
  }
}

exports.run = async function () {
  const extension = vscode.extensions.getExtension('ByteTerrace.vscode-puck');
  assert.ok(extension, 'the extension is there');
  await extension.activate();
  const folder = process.env.PUCK_TEST_FOLDER;
  const file = path.join(folder, 'counts.puck');
  fs.writeFileSync(path.join(folder, 'sums.puck'), '/// Sums.\nmodule Sums\n\n/// Adds [a] and 1.\nexport positional fn next(a: u32 in 0..=100) -> u32 in 1..=101 { return a + 1 }\n');
  fs.writeFileSync(file, 'module Counts\nimport Sums\n\n/// Twice what [n] is.\nexport positional fn twice(n: u32 in 0..=9) -> u32 {\n  let more = Sums.next(n)\n  return more * 2\n}\n\nexample { twice(1) == 4 }\n');
  const document = await vscode.workspace.openTextDocument(file);
  const editor = await vscode.window.showTextDocument(document);
  const uri = document.uri;
  const at = (word, nth = 0) => { let k = -1; for (let i = 0; i <= nth; i++) k = document.getText().indexOf(word, k + 1); return document.positionAt(k + 1); };
  const run = (name, ...rest) => vscode.commands.executeCommand(name, uri, ...rest);
  const problems = () => vscode.languages.getDiagnostics(uri);

  const cards = await until('hover', async () => { const all = await run('vscode.executeHoverProvider', at('next')); return all.length > 0 && all; });
  assert.match(cards[0].contents[0].value, /Adds `a` and 1/);
  assert.match((await run('vscode.executeHoverProvider', at('(n)')))[0].contents[0].value, /n: u32 in 0\.\.=9/);
  const target = await run('vscode.executeDefinitionProvider', at('next'));
  assert.ok((target[0].uri ?? target[0].targetUri).fsPath.endsWith('sums.puck'), 'the definition is in the other file');
  assert.equal((await run('vscode.executeReferenceProvider', at('twice'))).length, 2);

  // A mistake, and its fix.
  await editor.edit(edit => edit.replace(document.lineAt(6).range, '  return mroe * 2'));
  const wrong = await until('an error after an edit', async () => problems().find(one => one.code === 'N001'));
  assert.match(wrong.message, /Cannot find `mroe`/);
  const fixes = await run('vscode.executeCodeActionProvider', wrong.range);
  const fix = fixes.find(one => one.edit && /more/.test(one.title));
  assert.ok(fix, 'the error has a fix');
  await vscode.workspace.applyEdit(fix.edit);
  await until('no error after the fix', async () => problems().length === 0);
  assert.equal(document.lineAt(6).text, '  return more * 2');

  // What can follow a dot, in a line that is half written.
  await editor.edit(edit => edit.insert(new vscode.Position(6, 0), '  let other = Sums.\n'));
  const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', uri, new vscode.Position(6, 19), '.');
  assert.ok(list.items.some(one => (one.label.label ?? one.label) === 'next'), 'completion knows the module');
  await editor.edit(edit => edit.delete(new vscode.Range(6, 0, 7, 0)));

  // Another name.
  const renamed = await run('vscode.executeDocumentRenameProvider', at('next'), 'successor');
  assert.equal(renamed.entries().length, 2, 'a rename changes both files');

  // The layout.
  await editor.edit(edit => edit.replace(document.lineAt(6).range, '  return   more*2'));
  const edits = await run('vscode.executeFormatDocumentProvider', { tabSize: 4, insertSpaces: false });
  const change = new vscode.WorkspaceEdit();
  change.set(uri, edits);
  await vscode.workspace.applyEdit(change);
  assert.equal(document.lineAt(6).text, '  return more * 2');

  // A block that fails, once the file is saved.
  await editor.edit(edit => edit.replace(new vscode.Range(document.lineAt(document.lineCount - 2).range.start, document.lineAt(document.lineCount - 2).range.end), 'example { twice(1) == 5 }'));
  await document.save();
  const failed = await until('a failed example after saving', async () => problems().find(one => one.code === 'X004'));
  assert.match(failed.message, /4 is not 5/);
  const symbols = await run('vscode.executeDocumentSymbolProvider');
  assert.ok(symbols[0].children.some(one => one.name === 'twice'));
  const tokens = await run('vscode.provideDocumentSemanticTokens');
  assert.ok(tokens.data.length > 0, 'names have colours');

  await vscode.commands.executeCommand('puck.restartLanguageServer');
  await until('an answer after a restart', async () => (await run('vscode.executeHoverProvider', at('next'))).length > 0);
  fs.writeFileSync(path.join(folder, 'times.txt'), times.join('\n') + '\n');
  console.log(`The editor has all of it. ${times.join('. ')}`);
};
