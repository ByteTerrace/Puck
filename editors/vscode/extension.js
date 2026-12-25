// Starts `puckc language`, which does all that needs to know the language, and shows the blocks that it can try as tests.
const vscode = require('vscode');
const fs = require('node:fs');
const path = require('node:path');
const { execFile } = require('node:child_process');
const { LanguageClient } = require('vscode-languageclient/node');
const { blocksOf } = require('./blocks');

let client;
let blocks;
let programWatcher;
let pending = Promise.resolve();

const program = process.platform === 'win32' ? 'puckc.exe' : 'puckc';

// The checkout above `folder`: what has the library of the language.
function checkoutOf(folder) {
  for (let at = folder; ; at = path.dirname(at)) {
    if (fs.existsSync(path.join(at, 'src/std/memory/memory.puck'))) return at;
    if (path.dirname(at) === at) return undefined;
  }
}

// Whether the compiler at `file` knows the command. One without it says so at once.
function answers(file) {
  return new Promise(done => execFile(file, ['help', 'language'], { timeout: 10000 }, (error, out) => done(!error && /puckc language/.test(out))));
}

// A copy of the compiler at `file`. Windows lets nobody replace a program that runs, and a checkout gets new ones.
function copied(context, file) {
  const { size, mtimeMs } = fs.statSync(file);
  const folder = path.join(context.globalStorageUri.fsPath, 'servers');
  const own = path.join(folder, `${size}-${Math.trunc(mtimeMs)}`);
  const to = path.join(own, program);
  if (!fs.existsSync(to)) {
    fs.mkdirSync(own, { recursive: true });
    fs.copyFileSync(file, `${to}.new`);
    fs.renameSync(`${to}.new`, to);
  }
  for (const one of fs.readdirSync(folder)) {
    // One that still runs in another window stays.
    if (path.join(folder, one) !== own) try { fs.rmSync(path.join(folder, one), { recursive: true }); } catch { /* It runs. */ }
  }
  return to;
}

async function serverFor(context, folder) {
  const own = vscode.workspace.getConfiguration('puck').get('server.path', '');
  const checkout = folder && checkoutOf(folder);
  const bundled = path.join(context.extensionPath, 'server', `${process.platform}-${process.arch}`, program);
  // What is kept of checks goes into the checkout, and for others where VS Code keeps things of an extension.
  const args = checkout ? ['language'] : ['language', '--out', path.join(context.globalStorageUri.fsPath, 'kept')];
  if (own) return { command: own, args, from: own };
  const seed = checkout && path.join(checkout, 'bootstrap/seed', program);
  if (seed && fs.existsSync(seed) && await answers(seed)) return { command: copied(context, seed), args, from: seed };
  if (fs.existsSync(bundled)) {
    if (process.platform !== 'win32') fs.chmodSync(bundled, 0o755);
    return { command: bundled, args };
  }
  throw new Error(`no puckc for ${process.platform} on ${process.arch} comes with this extension. Set puck.server.path to one`);
}

// Starts anew once somebody puts another compiler in the place of `file`.
function watchProgram(context, file) {
  programWatcher?.dispose();
  programWatcher = undefined;
  if (!file) return;
  let timer;
  const soon = () => { clearTimeout(timer); timer = setTimeout(() => void restart(context), 2000); };
  const watcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(path.dirname(file)), path.basename(file)));
  watcher.onDidChange(soon);
  watcher.onDidCreate(soon);
  programWatcher = { dispose() { clearTimeout(timer); watcher.dispose(); } };
}

async function stop() {
  programWatcher?.dispose();
  programWatcher = undefined;
  blocks?.dispose();
  blocks = undefined;
  const was = client;
  client = undefined;
  await was?.dispose();
}

async function start(context) {
  await stop();
  if (!vscode.workspace.isTrusted) return;
  const folder = vscode.workspace.workspaceFolders?.find(one => one.uri.scheme === 'file')?.uri.fsPath;
  const server = await serverFor(context, folder);
  const settings = vscode.workspace.getConfiguration('puck');
  client = new LanguageClient('puck', 'Puck', {
    command: server.command,
    args: server.args,
    options: { cwd: folder }
  }, {
    documentSelector: [{ scheme: 'file', language: 'puck' }, { scheme: 'untitled', language: 'puck' }],
    synchronize: { fileEvents: vscode.workspace.createFileSystemWatcher('**/*.puck') },
    initializationOptions: {
      programs: settings.get('programs', []),
      triesOnSave: settings.get('tryOnSave', true)
    }
  });
  client.outputChannel.appendLine(`Starts ${server.from ?? server.command} ${server.args.join(' ')}`);
  watchProgram(context, server.from);
  await client.start();
  blocks = blocksOf(vscode, client);
}

function restart(context) {
  pending = pending.then(() => start(context)).catch(error => {
    void vscode.window.showErrorMessage(`Puck could not start its language server: ${error.message}`);
  });
  return pending;
}

async function activate(context) {
  context.subscriptions.push(
    vscode.commands.registerCommand('puck.restartLanguageServer', () => restart(context)),
    vscode.commands.registerCommand('puck.tryAtCursor', () => blocks?.tryAt(vscode.window.activeTextEditor)),
    vscode.workspace.onDidGrantWorkspaceTrust(() => restart(context)),
    vscode.workspace.onDidChangeConfiguration(event => {
      if (['server', 'programs', 'tryOnSave'].some(one => event.affectsConfiguration(`puck.${one}`))) void restart(context);
    })
  );
  await restart(context);
}

async function deactivate() {
  await pending;
  await stop();
}

module.exports = { activate, deactivate };
