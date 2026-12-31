// The blocks of `example`, `property` and `identity` as tests: a mark beside each, and what puckc says of it.

// What an answer says of each of `items`, blocks of one file, where the file has the `version` now (`undefined` for one
// that is not open). The answer names the version that it tried and has a result for each block that it tried, by the
// line where that begins: what it says of another text, or does not say of a block, is not shown as right.
function outcomesOf(items, failures, answer, version) {
  return items.map(item => {
    if (version !== undefined && answer.version !== version) return { item, how: 'stale', own: [] };
    const own = failures.filter(one => item.range?.contains(one.range));
    const tried = answer.blocks?.find(one => one.line === item.range?.start.line);
    const how = own.length > 0 || tried?.passed === false ? 'failed' : tried?.passed === true ? 'passed' : 'untried';
    return { item, how, own };
  });
}

// `clientOf` gives the client that answers for a file, one of `clients`.
function blocksOf(vscode, clientOf, clients) {
  const tests = vscode.tests.createTestController('puck', 'Puck');
  const timers = new Map();
  // All of them write places and names of files alike.
  const [{ protocol2CodeConverter: heard, code2ProtocolConverter: said }] = clients;
  const toUri = text => heard.asUri(text);
  const toRange = range => heard.asRange(range);

  // The item of a file, with one for each of its blocks.
  async function list(document) {
    if (document.languageId !== 'puck' || document.uri.scheme !== 'file') return;
    const id = document.uri.toString();
    const found = await clientOf(document.uri).sendRequest('puck/blocks', { textDocument: { uri: said.asUri(document.uri) } }).catch(() => undefined);
    if (!found) return;
    if (found.length === 0) return tests.items.delete(id);
    let file = tests.items.get(id);
    if (!file) {
      file = tests.createTestItem(id, vscode.workspace.asRelativePath(document.uri), document.uri);
      tests.items.add(file);
    }
    const seen = new Map();
    file.children.replace(found.map((one, at) => {
      // A block has no name, so its words say which it is, and its number among those with the same ones.
      const words = `${one.word} ${one.begins}`;
      const nth = seen.get(words) ?? 0;
      seen.set(words, nth + 1);
      const key = `${words}#${nth}`;
      const item = file.children.get(key) ?? tests.createTestItem(key, words, document.uri);
      item.range = toRange(one.range);
      item.sortText = String(at).padStart(6, '0');
      return item;
    }));
  }

  function listSoon(document) {
    const id = document.uri.toString();
    clearTimeout(timers.get(id));
    timers.set(id, setTimeout(() => { timers.delete(id); void list(document); }, 250));
  }

  // Shows what `answer` says of `items`, blocks of one file.
  function show(run, items, answer) {
    const failures = answer.failures.filter(one => one.severity === 1).map(one => ({ range: toRange(one.range), message: one.message }));
    const uri = items[0]?.uri.toString();
    const version = vscode.workspace.textDocuments.find(one => one.uri.toString() === uri)?.version;
    for (const { item, how, own } of outcomesOf(items, failures, answer, version)) {
      if (how === 'stale') run.skipped(item);
      else if (how === 'passed') run.passed(item);
      else if (how === 'failed' && own.length > 0) run.failed(item, own.map(one => Object.assign(new vscode.TestMessage(one.message), { location: new vscode.Location(item.uri, one.range) })));
      else if (how === 'failed') run.failed(item, new vscode.TestMessage(answer.said));
      else run.errored(item, new vscode.TestMessage(failures[0]?.message ?? answer.said));
    }
    run.appendOutput(`${answer.said}\r\n`);
  }

  const childrenOf = file => { const all = []; file.children.forEach(one => all.push(one)); return all; };

  async function tryItems(request, token) {
    const run = tests.createTestRun(request);
    const wanted = new Map();
    const left = new Set((request.exclude ?? []).map(one => one.id));
    const add = (file, items, whole) => {
      const some = items.filter(one => !left.has(one.id));
      if (some.length > 0) wanted.set(file, { items: [...(wanted.get(file)?.items ?? []), ...some], whole: whole && some.length === items.length });
    };
    if (request.include) for (const one of request.include) one.parent ? add(one.parent, [one], false) : add(one, childrenOf(one), true);
    else tests.items.forEach(file => add(file, childrenOf(file), true));
    for (const [file, { items, whole }] of wanted) {
      const uri = said.asUri(file.uri);
      for (const one of items) run.started(one);
      for (const some of whole ? [items] : items.map(one => [one])) {
        if (token?.isCancellationRequested) { for (const one of some) run.skipped(one); continue; }
        try {
          const line = whole ? undefined : some[0].range?.start.line;
          show(run, some, await clientOf(file.uri).sendRequest('puck/try', { textDocument: { uri }, line }));
        } catch (error) {
          for (const one of some) run.errored(one, new vscode.TestMessage(error.message));
        }
      }
    }
    run.end();
  }

  tests.createRunProfile('Try', vscode.TestRunProfileKind.Run, tryItems, true);
  const listeners = [
    vscode.workspace.onDidOpenTextDocument(document => void list(document)),
    vscode.workspace.onDidChangeTextDocument(event => listSoon(event.document)),
    vscode.workspace.onDidCloseTextDocument(document => tests.items.delete(document.uri.toString())),
    // What a file that was saved gives.
    ...clients.map(client => client.onNotification('puck/tried', async answer => {
      const document = vscode.workspace.textDocuments.find(one => one.uri.toString() === toUri(answer.uri).toString());
      if (document) await list(document);
      const file = tests.items.get(toUri(answer.uri).toString());
      if (!file) return;
      const run = tests.createTestRun(new vscode.TestRunRequest([file]), 'saved', false);
      show(run, childrenOf(file), answer);
      run.end();
    }))
  ];
  vscode.workspace.textDocuments.forEach(document => void list(document));

  return {
    tests,
    async tryAt(editor) {
      if (!editor) return;
      await list(editor.document);
      const file = tests.items.get(editor.document.uri.toString());
      const item = file && childrenOf(file).find(one => one.range?.contains(editor.selection.active));
      if (!item) return void vscode.window.showInformationMessage('The cursor is in no example, property or identity.');
      await tryItems(new vscode.TestRunRequest([item]));
    },
    dispose() {
      for (const one of timers.values()) clearTimeout(one);
      for (const one of listeners) one.dispose();
      tests.dispose();
    }
  };
}

module.exports = { blocksOf, outcomesOf };
