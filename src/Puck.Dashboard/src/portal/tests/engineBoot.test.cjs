// Proves the official-tree boot path (engineBoot.ts/workerBoot.ts) over a REAL served official
// tree — fetched through actual HTTP, never the filesystem, because that is exactly what proves
// the resourceLoader path (a content-addressed object URL has no "_framework/" directory of its
// own to relatively fetch against; see workerBoot.ts's own remarks). The server is the published
// `puck official serve` binary itself, run as a child process, so the wire format under test is
// the real one `puck official build` produces — not a hand-rolled stand-in.
const assert = require('node:assert/strict');
const { test, after } = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { spawn } = require('node:child_process');
const { findRepositoryRoot, puckCommand } = require('../scripts/puckCli.cjs');

require('./support/register.cjs');

const { resolveOfficial } = require('../src/official/officialBase.ts');
const { loadOfficial, generatorCommit, schemaBundleIdentity } = require('../src/official/officialClient.ts');
const { createByteStore } = require('../src/official/byteStore.ts');
const { OfficialRefusal } = require('../src/official/verify.ts');
const { bootEngineFromOfficial, bootEngineFromLocalBundle } = require('../src/native/engineBoot.ts');
const { bootEngineFromOfficialFiles } = require('../src/native/workerBoot.ts');

const root = findRepositoryRoot(__dirname);
const officialManifest = process.env.PUCK_TEST_OFFICIAL_MANIFEST || path.join(root, 'artifacts', 'official', 'dev', 'manifest.json');
const officialTreeDir = path.dirname(path.dirname(officialManifest));
const pckExe = puckCommand(root);
const appBundleDir = path.join(root, 'src', 'Puck.World.Browser', 'bin', 'Release', 'net11.0', 'publish', 'wwwroot');
const CHANNEL = path.basename(path.dirname(officialManifest));

const ready = fs.existsSync(path.join(officialTreeDir, CHANNEL, 'manifest.json'));
if (!ready && (process.env.GITHUB_ACTIONS === 'true' || process.env.PUCK_TEST_OFFICIAL_MANIFEST)) throw new Error(`The release requires the official tree at ${officialTreeDir}.`);

if (!ready) {
  test(`engineBoot (SKIPPED: no official tree at ${officialTreeDir} — run 'puck official build')`, { skip: true }, () => {});
} else {
  const servers = [];

  function copyTree(from, to) {
    fs.mkdirSync(to, { recursive: true });
    fs.cpSync(from, to, { recursive: true });
  }

  /** Asks the OS for a free TCP port: a fixed port collides with whatever ephemeral connection happens to hold it. */
  function freePort() {
    return new Promise((resolve, reject) => {
      const probe = require('node:net').createServer();
      probe.unref();
      probe.on('error', reject);
      probe.listen(0, '127.0.0.1', () => {
        const { port } = probe.address();
        probe.close(() => resolve(port));
      });
    });
  }

  /** Starts `puck official serve` over `treeDir` on a free port and resolves once it reports ready. */
  async function startServer(treeDir) {
    const port = await freePort();
    return new Promise((resolve, reject) => {
      const proc = spawn(pckExe, ['official', 'serve', '--tree', treeDir, '--port', String(port)], { stdio: ['ignore', 'pipe', 'pipe'] });
      let settled = false;
      const onData = (chunk) => {
        if (settled) return;
        if (chunk.toString().includes('serving')) {
          settled = true;
          proc.stdout.off('data', onData);
          resolve({ proc, baseUrl: `http://localhost:${port}` });
        }
      };
      proc.stdout.on('data', onData);
      proc.stderr.on('data', (chunk) => { if (!settled) reject(new Error(`puck official serve stderr: ${chunk}`)); });
      proc.on('error', reject);
      proc.on('exit', (code) => { if (!settled) reject(new Error(`puck official serve exited early with code ${code}`)); });
      servers.push(proc);
    });
  }

  after(() => {
    for (const proc of servers) {
      try { proc.kill(); } catch { /* already gone */ }
    }
  });

  function officialFor(baseUrl) {
    return resolveOfficial({ VITE_PUCK_OFFICIAL_BASE: baseUrl, VITE_PUCK_OFFICIAL_CHANNEL: CHANNEL });
  }

  test('bootEngineFromOfficial (inline) reaches version() with the schema identity the manifest\'s schema bundle carries', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const official = await loadOfficial(officialFor(baseUrl), fetch, createByteStore());

    const engine = await bootEngineFromOfficial(official, { mode: 'inline' });
    try {
      const version = await engine.version();
      assert.equal(version.schemaVersion, official.build.worldSchema);
      assert.match(version.schemaIdentity, /^[0-9a-f]{64}$/);
      assert.equal(version.schemaIdentity, schemaBundleIdentity(official));
      assert.equal(version.engine, 'Puck.World.Browser');
    } finally {
      await engine.dispose();
    }
  });

  // Serves the real tree through `fetch`, with the manifest rewritten by `rewrite`; a replaced schema bundle is served
  // at its object URL under the manifest's rewritten hash and size, so it verifies.
  function rewritingFetch(resolved, rewrite) {
    let replacedBundle = null;
    return async (input) => {
      const url = typeof input === 'string' ? input : input.href;
      if (url === resolved.manifestUrl.href) {
        const manifest = await (await fetch(url)).json();
        const bundleUrl = resolved.objectUrl(manifest.worldSchemaBundle.path).href;
        const bundle = await (await fetch(bundleUrl)).json();
        const rewritten = rewrite({ manifest, bundle });
        if (rewritten.bundle) {
          const bytes = new TextEncoder().encode(JSON.stringify(rewritten.bundle));
          const digest = Buffer.from(await crypto.subtle.digest('SHA-256', bytes)).toString('hex');
          rewritten.manifest.worldSchemaBundle = { ...rewritten.manifest.worldSchemaBundle, hash: `sha256/${digest}`, size: bytes.length };
          replacedBundle = { url: bundleUrl, bytes };
        }
        return new Response(JSON.stringify(rewritten.manifest), { status: 200, headers: { 'content-type': 'application/json' } });
      }
      if (replacedBundle && url === replacedBundle.url) {
        return new Response(replacedBundle.bytes, { status: 200, headers: { 'content-type': 'application/json' } });
      }
      return fetch(input);
    };
  }

  test('build.commit names the worlds tree, not the engine: a tree no commit holds still boots its engine', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const resolved = officialFor(baseUrl);

    // Only the manifest's build changes; every engine object is the real, untouched one.
    const official = await loadOfficial(resolved, rewritingFetch(resolved, ({ manifest }) => ({
      manifest: { ...manifest, build: { ...manifest.build, commit: 'none', dirty: true } },
    })), createByteStore());
    assert.equal(official.build.commit, 'none');

    const engine = await bootEngineFromOfficial(official, { mode: 'inline' });
    try {
      assert.equal((await engine.version()).schemaIdentity, schemaBundleIdentity(official));
    } finally {
      await engine.dispose();
    }
  });

  test('a schema bundle generated at another commit with the same schema boots: commits are provenance', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const resolved = officialFor(baseUrl);

    // A generator built one documentation commit away from the engine writes the same schema.
    const official = await loadOfficial(resolved, rewritingFetch(resolved, ({ manifest, bundle }) => ({
      manifest,
      bundle: { ...bundle, 'x-puck': { ...bundle['x-puck'], commit: 'deadbeefdeadbeefdeadbeefdeadbeefdeadbeef' } },
    })), createByteStore());
    assert.equal(generatorCommit(official), 'deadbeefdeadbeefdeadbeefdeadbeefdeadbeef');

    const engine = await bootEngineFromOfficial(official, { mode: 'inline' });
    try {
      assert.notEqual((await engine.version()).commit, generatorCommit(official));
    } finally {
      await engine.dispose();
    }
  });

  test('a schema bundle describing another schema than the running engine was built with is refused by name', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const resolved = officialFor(baseUrl);
    const otherIdentity = 'feed'.repeat(16);

    // The bundle is rewritten and re-hashed, so it verifies; the engine objects are the real ones, so the booted
    // engine reports its own REAL schema identity.
    const official = await loadOfficial(resolved, rewritingFetch(resolved, ({ manifest, bundle }) => ({
      manifest,
      bundle: { ...bundle, 'x-puck': { ...bundle['x-puck'], identity: otherIdentity } },
    })), createByteStore());
    assert.equal(schemaBundleIdentity(official), otherIdentity);

    await assert.rejects(bootEngineFromOfficial(official, { mode: 'inline' }), (error) => {
      assert.ok(error instanceof OfficialRefusal, error.stack);
      // Names both the rewritten bundle identity and the real engine's own reported identity.
      assert.match(error.message, new RegExp(otherIdentity));
      assert.match(error.message, /world schema identity '[0-9a-f]{64}'/);
      return true;
    });
  });

  test('a tampered engine object is refused by name before the engine runs', async () => {
    const tamperedTreeDir = fs.mkdtempSync(path.join(os.tmpdir(), 'puck-official-tampered-'));
    copyTree(officialTreeDir, tamperedTreeDir);

    const manifest = JSON.parse(fs.readFileSync(path.join(tamperedTreeDir, CHANNEL, 'manifest.json'), 'utf8'));
    const stateEntry = manifest.engine.files.find((f) => f.name === '_framework/Puck.State.wasm');
    assert.ok(stateEntry, 'manifest names no _framework/Puck.State.wasm engine file');
    const objectPath = path.join(tamperedTreeDir, ...stateEntry.path.split('/'));
    const bytes = fs.readFileSync(objectPath);
    bytes[0] = bytes[0] ^ 0xff;
    fs.writeFileSync(objectPath, bytes);

    const { baseUrl } = await startServer(tamperedTreeDir);
    const official = await loadOfficial(officialFor(baseUrl), fetch, createByteStore());

    let engineRan = false;
    await assert.rejects(
      bootEngineFromOfficialFiles({ engineFiles: official.engineFiles }, fetch, createByteStore()).then((engine) => {
        engineRan = true;
        return engine;
      }),
      (error) => {
        assert.ok(error instanceof OfficialRefusal, error.stack);
        assert.match(error.message, /Puck\.State\.wasm/);
        assert.equal(error.expectedHash, stateEntry.hash);
        assert.notEqual(error.actualHash, stateEntry.hash);
        return true;
      },
    );
    assert.equal(engineRan, false, 'the engine must never run once one of its objects fails verification');
  });

  test('the byte store is warm after the first boot: a second boot makes zero network fetches', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const official = await loadOfficial(officialFor(baseUrl), fetch, createByteStore());
    const store = createByteStore();

    let fetchCount = 0;
    const countingFetch = (input) => {
      fetchCount += 1;
      return fetch(input);
    };

    const first = await bootEngineFromOfficialFiles({ engineFiles: official.engineFiles }, countingFetch, store);
    const firstCount = fetchCount;
    assert.ok(firstCount > 0, 'the first boot must fetch every engine file at least once');
    await first.dispose();

    fetchCount = 0;
    const second = await bootEngineFromOfficialFiles({ engineFiles: official.engineFiles }, countingFetch, store);
    assert.equal(fetchCount, 0, 'a warm byte store must answer the second boot with zero fetchImpl calls');
    const version = await second.version();
    assert.equal(version.schemaIdentity, schemaBundleIdentity(official));
    await second.dispose();
  });

  test('worker-mode\'s pure core (workerBoot.ts) boots and refuses through a fake postMessage pair, exercising engine.worker.ts itself', async () => {
    const { baseUrl } = await startServer(officialTreeDir);
    const official = await loadOfficial(officialFor(baseUrl), fetch, createByteStore());

    // engine.worker.ts reads `self`/`postMessage` from the global scope - fake both so its own
    // message event listener attaches here, then drive it exactly as
    // engineBoot.ts's real Worker construction would (a MessageEvent-shaped object in, a captured
    // postMessage call out). This is engine.worker.ts's OWN file under test, not a re-implementation.
    const posted = [];
    let onMessage;
    const fakeSelf = { onmessage: null, addEventListener: (kind, handler) => {
      assert.equal(kind, 'message');
      onMessage = handler;
    }, close: () => {} };
    global.self = fakeSelf;
    global.postMessage = (message) => posted.push(message);
    try {
      delete require.cache[require.resolve('../src/native/engine.worker.ts')];
      require('../src/native/engine.worker.ts');
      assert.equal(fakeSelf.onmessage, null, 'the global handler must stay unset for .NET sidecar detection');
      assert.equal(typeof onMessage, 'function');

      await onMessage({ data: { kind: 'boot', engineFiles: official.engineFiles } });
      assert.equal(posted.length, 1);
      assert.equal(posted[0].kind, 'ready');

      // A second 'boot' over a fresh corrupted copy, through the SAME worker module instance,
      // proves the refusal path posts 'init-error' naming the corrupted file.
      const tamperedTreeDir = fs.mkdtempSync(path.join(os.tmpdir(), 'puck-official-worker-tampered-'));
      copyTree(officialTreeDir, tamperedTreeDir);
      const manifest = JSON.parse(fs.readFileSync(path.join(tamperedTreeDir, CHANNEL, 'manifest.json'), 'utf8'));
      const abstractionsEntry = manifest.engine.files.find((f) => f.name === '_framework/Puck.Abstractions.wasm');
      const objectPath = path.join(tamperedTreeDir, ...abstractionsEntry.path.split('/'));
      const bytes = fs.readFileSync(objectPath);
      bytes[0] = bytes[0] ^ 0xff;
      fs.writeFileSync(objectPath, bytes);
      const { baseUrl: tamperedBaseUrl } = await startServer(tamperedTreeDir);
      const tamperedOfficial = await loadOfficial(officialFor(tamperedBaseUrl), fetch, createByteStore());

      // workerBoot.ts's default byte store is a module-level singleton (one warm cache per realm
      // - see its own remarks): the first 'boot' above already cached Puck.Abstractions.wasm's
      // CORRECT bytes under its (unchanged) hash, which would silently mask this corruption. A
      // real Worker gets a fresh module graph per instance; clearing the require cache for both
      // engine.worker.ts and workerBoot.ts before re-requiring reproduces that same fresh state.
      delete require.cache[require.resolve('../src/native/engine.worker.ts')];
      delete require.cache[require.resolve('../src/native/workerBoot.ts')];
      require('../src/native/engine.worker.ts');

      posted.length = 0;
      await onMessage({ data: { kind: 'boot', engineFiles: tamperedOfficial.engineFiles } });
      assert.equal(posted.length, 1);
      assert.equal(posted[0].kind, 'init-error');
      assert.match(posted[0].error, /Puck\.Abstractions\.wasm/);
    } finally {
      delete global.self;
      delete global.postMessage;
    }
  });

  test('bootEngineFromLocalBundle boots a plain AppBundle directory with no official manifest', { skip: !fs.existsSync(path.join(appBundleDir, 'main.mjs')) }, async () => {
    const engine = await bootEngineFromLocalBundle(appBundleDir);
    try {
      const version = await engine.version();
      assert.equal(version.engine, 'Puck.World.Browser');
    } finally {
      await engine.dispose();
    }
  });
}
