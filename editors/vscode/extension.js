// Starts `puckc language`, which does all that needs to know the language, and shows the blocks that it can try as tests.
const vscode = require('vscode');
const fs = require('node:fs');
const path = require('node:path');
const { execFile } = require('node:child_process');
const { LanguageClient } = require('vscode-languageclient/node');
const { blocksOf } = require('./blocks');

// One for each checkout or folder that is open: what is right depends on the compiler and the library there.
let servers = [];
let blocks;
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
  const own = vscode.workspace.getConfiguration('puck', folder?.uri).get('server.path', '');
  const checkout = folder && checkoutOf(folder.uri.fsPath);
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
  if (!file) return undefined;
  let timer;
  const soon = () => { clearTimeout(timer); timer = setTimeout(() => void restart(context), 2000); };
  const watcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(path.dirname(file)), path.basename(file)));
  watcher.onDidChange(soon);
  watcher.onDidCreate(soon);
  return { dispose() { clearTimeout(timer); watcher.dispose(); } };
}

async function stop() {
  blocks?.dispose();
  blocks = undefined;
  const were = servers;
  servers = [];
  for (const one of were) {
    one.watcher?.dispose();
    one.judging.dispose();
  }
  await Promise.all(were.map(one => one.client.dispose()));
}

// An empty Problems list cannot say which parts of a program are still being checked.
function showJudgment(client) {
  const reasons = new Map();
  const status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left);
  function show() {
    const document = vscode.window.activeTextEditor?.document;
    const answer = document && reasons.get(document.uri.toString());
    if (!answer || answer.version !== document.version) return status.hide();
    status.text = answer.pending ? '$(sync~spin) Puck checking program' : '$(warning) Puck check incomplete';
    status.tooltip = answer.reason;
    status.show();
  }
  return vscode.Disposable.from(status,
    vscode.window.onDidChangeActiveTextEditor(show),
    vscode.workspace.onDidCloseTextDocument(document => { reasons.delete(document.uri.toString()); show(); }),
    client.onNotification('puck/judging', answer => {
      const uri = client.protocol2CodeConverter.asUri(answer.uri);
      const key = uri.toString();
      const document = vscode.workspace.textDocuments.find(one => one.uri.toString() === key);
      if (!document || document.version !== answer.version) return;
      if (answer.pending) client.diagnostics?.delete(uri);
      if (answer.reason) reasons.set(key, answer);
      else reasons.delete(key);
      show();
    }));
}

// The folders that are open, those of one checkout together.
function roots() {
  const all = new Map();
  for (const folder of vscode.workspace.workspaceFolders ?? []) {
    if (folder.uri.scheme !== 'file') continue;
    const root = checkoutOf(folder.uri.fsPath) ?? folder.uri.fsPath;
    all.set(root, [...(all.get(root) ?? []), folder]);
  }
  return [...all];
}

async function startOne(context, root, folders, nth, count) {
  const folder = folders[0];
  const server = await serverFor(context, folder);
  const settings = vscode.workspace.getConfiguration('puck', folder?.uri);
  // Several servers would each answer for one file, so each has its own then. The first one takes what lies in none.
  const below = at => ({ scheme: 'file', language: 'puck', pattern: { baseUri: vscode.Uri.file(at).toString(), pattern: '**' } });
  const own = count < 2 ? [{ scheme: 'file', language: 'puck' }] : nth === 0 ? [below(root), below(context.extensionPath)] : [below(root)];
  const client = new LanguageClient('puck', count < 2 ? 'Puck' : `Puck (${path.basename(root)})`, {
    command: server.command,
    args: server.args,
    options: { cwd: folder?.uri.fsPath }
  }, {
    documentSelector: nth === 0 ? [...own, { scheme: 'untitled', language: 'puck' }] : own,
    workspaceFolder: folder,
    synchronize: { fileEvents: vscode.workspace.createFileSystemWatcher(count < 2 ? '**/*.puck' : new vscode.RelativePattern(vscode.Uri.file(root), '**/*.puck')) },
    initializationOptions: {
      programs: folders.flatMap(one => vscode.workspace.getConfiguration('puck', one.uri).get('programs', [])),
      triesOnSave: settings.get('tryOnSave', true)
    }
  });
  client.outputChannel.appendLine(`Starts ${server.from ?? server.command} ${server.args.join(' ')}`);
  const watcher = watchProgram(context, server.from);
  const judging = showJudgment(client);
  try {
    await client.start();
  } catch (error) {
    watcher?.dispose();
    judging.dispose();
    throw error;
  }
  servers.push({ root, client, watcher, judging });
}

// Who answers for the file at `uri`.
function clientOf(uri) {
  if (servers.length < 2) return servers[0]?.client;
  const isBelow = root => { const way = path.relative(root, uri.fsPath); return !way.startsWith('..') && !path.isAbsolute(way); };
  return (servers.find(one => isBelow(one.root)) ?? servers[0]).client;
}

async function start(context) {
  await stop();
  if (!vscode.workspace.isTrusted) return;
  const all = roots();
  if (all.length === 0) all.push([undefined, []]);
  const wrong = [];
  for (const [nth, [root, folders]] of all.entries()) await startOne(context, root, folders, nth, all.length).catch(error => wrong.push(error));
  // One that cannot start leaves the others alone.
  if (servers.length > 0) blocks = blocksOf(vscode, clientOf, servers.map(one => one.client));
  if (wrong.length > 0) throw wrong[0];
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
    vscode.workspace.onDidChangeWorkspaceFolders(() => restart(context)),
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
