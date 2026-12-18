// Run after a Release build. The server and each publisher are real CLI processes.
// This process is the observer. Time from spawning publish to the last byte of a pending GET.
import assert from 'node:assert/strict';
import { execFile, spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { request } from 'node:http';
import { dirname, join } from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { certificate, checkRecord, checkText, hash } from './verify.mjs';

const bin = fileURLToPath(new URL('../../bootstrap/Channel/bin/Release/net11.0/', import.meta.url));
const cli = join(bin, process.platform === 'win32' ? 'puck-channel.exe' : 'puck-channel');
const cwd = mkdtempSync(join(bin, 'loopback-'));
const options = { cwd, windowsHide: true };
const run = async (...args) => (await promisify(execFile)(cli, args, { ...options, timeout: 30000 })).stdout;
const sign = async (...args) => (await promisify(execFile)(cli, ['sign', ...args], { ...options, encoding: 'buffer', timeout: 30000 })).stdout;
const save = (name, bytes) => writeFileSync(join(cwd, name), bytes);
const path = '/c/test/head';
let server, address;

async function start(root) {
    server = spawn(cli, ['serve', 'store', root, '127.0.0.1:0'], { ...options, stdio: ['ignore', 'pipe', 'inherit'] });
    const lines = createInterface({ input: server.stdout });
    const [banner] = await once(lines, 'line', { signal: AbortSignal.timeout(10000) });
    address = banner.match(/ on (127\.0\.0\.1:\d+), root /)[1];
    console.log('serve', address);
}

async function stop() {
    if (server?.exitCode === null && !server.signalCode) {
        const exited = once(server, 'exit');
        server.kill();
        await exited;
    }
}

function http(method, target, status, headers = {}, body) {
    if (body) headers['Content-Length'] = body.length;
    const req = request('http://' + address + target, { method, headers, signal: AbortSignal.timeout(30000) });
    const reply = once(req, 'response').then(async ([res]) => {
        const chunks = [];
        for await (const chunk of res) chunks.push(chunk);
        const end = performance.now();
        const bytes = Buffer.concat(chunks);
        assert.equal(res.statusCode, status, method + ' ' + target + ' ' + res.statusCode + ' ' + bytes.toString().slice(0, 100));
        return { bytes, headers: res.headers, end };
    });
    req.end(body);
    return reply;
}

try {
    const root = (await run('root', 'owner')).trim();
    save('key.pub', await run('key', 'seed'));
    const cert = Buffer.from(await run('certify', 'owner', 'key.pub', 'test', String(Math.floor(Date.now() / 1000) + 3600)));
    const signer = certificate(cert, root);
    save('cert', cert);
    save('stub', 'probe stub');
    save('node', 'probe node');
    await start(root);
    await http('GET', path, 404);
    const publish = () => run('publish', address, 'test', 'seed', 'cert', 'stub:win=stub', 'node:win=node', 'world:slice=world');
    function validate(head, output, sequence, parent, world) {
        const name = hash(head.bytes);
        assert.equal(head.headers.etag, '"' + name + '"');
        assert.equal(output.trim(), 'channel test head ' + sequence + ' ' + name);
        const text = head.bytes.toString();
        assert(text.includes('\nparent ' + parent + '\n'));
        assert(text.includes('\nsigner ' + hash(cert) + '\n'));
        assert(text.includes('\nworld slice ' + hash(world) + ' ' + world.length + '\n'));
        checkText(head.bytes, signer);
    }
    let world = Buffer.alloc(4096, 1);
    save('world', world);
    const first = await publish();
    let head = await http('GET', path, 200);
    validate(head, first, 1, '0'.repeat(64), world);
    const original = head;
    const times = [];
    for (let seq = 2; seq <= 11; seq++) {
        world = Buffer.alloc(4096, seq);
        save('world', world);
        const poll = http('GET', path, 200, { 'If-None-Match': head.headers.etag, Prefer: 'wait=25' });
        assert.equal(await Promise.race([poll, delay(100, 'waiting')]), 'waiting');
        const startTime = performance.now();
        const [output, next] = await Promise.all([publish(), poll]);
        validate(next, output, seq, hash(head.bytes), world);
        times.push(next.end - startTime);
        if (seq === 2) {
            const stale = await http('PUT', path, 412, { 'If-Match': head.headers.etag, 'Content-Type': 'text/plain; charset=us-ascii' }, next.bytes);
            assert.equal(stale.headers.etag, next.headers.etag);
        }
        head = next;
    }
    // Independently compose signing inputs for the other four kinds (channel.md §5, input.md §4 and §6).
    const node = (await run('key', 'node-key')).trim();
    const id = hash(Buffer.from(node, 'hex'));
    const rootId = hash(Buffer.from(root, 'hex'));
    const digest = s => Buffer.from(hash(s), 'hex');
    const build = Buffer.from(['puck-build 1', 'channel test', 'key ' + hash('build'),
        'image ' + hash('image') + ' 5', 'interface ' + hash('interface') + ' 9', 'signer ' + hash(cert), ''].join('\\n'));
    const report = Buffer.from(['puck-report 1', 'world ' + hash('world'), 'node ' + id, 'epoch 0',
        'release ' + hash(head.bytes), 'plan ' + hash('plan'), 'outcome accepted 301', ''].join('\\n'));
    const lease = Buffer.concat([Buffer.from('puck.lease.v1\\0'), digest('world'), Buffer.alloc(4), Buffer.from(rootId, 'hex'),
        Buffer.from([1, 0, 0, 0, 0, 0, 0, 0]), Buffer.alloc(64)]);
    const prepare = Buffer.concat([Buffer.from('puck.prepare.v1\\0'), digest('world'), Buffer.alloc(4), Buffer.from(id, 'hex'),
        digest('plan'), digest('candidate'), Buffer.from([1, 0, 0, 0, 0, 0])]);
    for (const [name, bytes] of Object.entries({ build, report, lease, prepare })) save(name, bytes);
    assert.deepEqual(checkText(await sign('build', 'seed', 'build', 'cert'), signer), build);
    assert.deepEqual(checkText(await sign('report', 'node-key', 'report'), node), report);
    assert.deepEqual(checkRecord('lease', await sign('lease', 'owner', 'lease'), root), lease);
    assert.deepEqual(checkRecord('prepare', await sign('prepare', 'node-key', 'prepare'), node), prepare);
    await assert.rejects(sign('prepare', 'seed', 'prepare'), /node/);
    await assert.rejects(sign('report', 'seed', 'report'), /node/);
    console.log('pass fresh build, lease, prepare and report, including node identity checks');
    const object = '/o/' + hash(world);
    for (const [first, last] of [[0, 127], [2048, 4095]]) {
        const span = first + '-' + last;
        const r = await http('GET', object, 206, { Range: 'bytes=' + span });
        assert.equal(r.headers['content-range'], 'bytes ' + span + '/' + world.length);
        assert.deepEqual(r.bytes, world.subarray(first, last + 1));
    }
    await http('GET', object, 416, { Range: 'bytes=4096-4100' });
    const missing = '/o/' + hash('other');
    await http('PUT', missing, 422, { 'Content-Type': 'application/octet-stream' }, Buffer.from('otheR'));
    await http('GET', missing, 404);
    await stop();
    await start(root);
    assert.deepEqual((await http('GET', path, 200)).bytes, head.bytes);
    assert.deepEqual((await http('GET', object, 200)).bytes, world);
    assert.deepEqual((await http('GET', '/o/' + hash(original.bytes), 200)).bytes, original.bytes);
    console.log('pass fresh certificate + 11 signed heads, stale 412, ranges 206/416, mismatch 422/404, restart');
    console.log('publish to wake (ms)', times.map(t => t.toFixed(2)).join(' '));
    times.sort((a, b) => a - b);
    console.log('median', ((times[4] + times[5]) / 2).toFixed(2), 'max', times[9].toFixed(2));
} finally {
    await stop();
    assert.equal(dirname(cwd), dirname(cli));
    rmSync(cwd, { recursive: true });
}
