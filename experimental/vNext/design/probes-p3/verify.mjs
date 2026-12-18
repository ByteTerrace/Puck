// Independent of bootstrap, including the readers. Pure signatures with an empty context.
import assert from 'node:assert/strict';
import { createHash, createPrivateKey, createPublicKey, verify } from 'node:crypto';
import { readFileSync } from 'node:fs';

export const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const hex = s => Buffer.from(s, 'hex');
const ml = 'ml-dsa-87', slh = 'slh-dsa-sha2-128s';

// DER SubjectPublicKeyInfo for NIST sigAlgs 19 and 20. Raw key in a BIT STRING.
function key(scheme, raw) {
    const header = scheme === ml ? '30820a32300b060960864801650304031303820a2100' : '3030300b0609608648016503040314032100';
    const pk = createPublicKey({ format: 'der', type: 'spki', key: hex(header + raw) });
    assert.equal(pk.asymmetricKeyType, scheme);
    return pk;
}

function check(pk, input, signature) {
    assert(verify(null, input, pk, signature), 'invalid ' + pk.asymmetricKeyType + ' signature');
    const changed = Buffer.from(input);
    changed[changed.length - 1] ^= 1;
    assert(!verify(null, changed, pk, signature), 'accepted altered input');
}

const field = (bytes, name) => bytes.toString('latin1').split('\n').find(l => l.startsWith(name + ' ')).split(' ').at(-1);

export function checkText(bytes, pk) {
    const at = bytes.lastIndexOf('\nsignature ') + 1;
    assert(at > 0);
    const line = bytes.toString('latin1', at).match(/^signature ([a-z0-9-]+) ([0-9a-f]+)\n$/);
    assert.equal(line[1], pk.asymmetricKeyType);
    check(pk, bytes.subarray(0, at), hex(line[2]));
}

export function certificate(bytes, root) {
    assert.equal(field(bytes, 'root'), root);
    checkText(bytes, key(slh, root));
    return key(ml, field(bytes, 'key'));
}

function checkRecord(bytes, body, signer, pk) {
    assert.deepEqual(bytes.subarray(0, body.length), body);
    let i = body.length;
    if (signer) {
        assert.equal(bytes.toString('hex', i, i + 32), signer);
        i += 32;
    }
    const end = i + 2 + bytes.readUInt16LE(i);
    assert.equal(bytes.toString('latin1', i + 2, end), pk.asymmetricKeyType);
    assert.equal(bytes.readUInt32LE(end), bytes.length - end - 4);
    check(pk, body, bytes.subarray(end + 4));
}

// RFC 9881 §6, seed-only PKCS#8. The fixtures publish the seeds in release.md and input.md.
function fixtureKey(role) {
    const seed = hash('puck.test.' + role + '\0');
    return createPublicKey(createPrivateKey({ format: 'der', type: 'pkcs8',
        key: hex('3034020100300b060960864801650304031304228020' + seed) }));
}

// External pure cases only. Node's API adds the context prefix, so raw internal cases belong
// to SignatureLaws. The SLH-DSA test secret ends with its public key (FIPS 205, Algorithm 18).
function table(scheme, text) {
    let count = 0;
    for (const line of text.split('\n')) {
        const [op, a, message, context, arg, eq, expected] = line.trim().split(/\s+/);
        if (op !== 'verify' && !(op === 'sign' && scheme === slh)) continue;
        assert.equal(eq, '=');
        const pk = key(scheme, op === 'sign' ? a.slice(-64) : a);
        const sig = hex(op === 'sign' ? expected : arg);
        const bytes = s => s === '-' ? Buffer.alloc(0) : hex(s);
        const ok = verify(null, bytes(message), { key: pk, context: bytes(context) }, sig);
        assert.equal(ok, op === 'sign' || expected === 'ok', scheme + ' external case ' + ++count);
    }
    assert(count > 0);
    return count;
}

if (import.meta.main) {
    console.log(process.version, 'OpenSSL', process.versions.openssl);
    const read = path => readFileSync(new URL('../../spec/vectors/' + path, import.meta.url));
    const binary = path => hex(read(path + '.hex').toString().replace(/#.*/g, '').replace(/\s/g, ''));
    const cert = read('release/certificate.txt');
    const root = field(cert, 'root');
    const seeds = createHash('sha512').update('puck.test.root\0').digest('hex');
    assert.equal(root.slice(0, 32), seeds.slice(64, 96)); // PK.seed
    const signer = certificate(cert, root);
    assert(signer.equals(fixtureKey('signer')));
    console.log('pass certificate', slh);
    const node = fixtureKey('node');
    const id = hash(node.export({ format: 'der', type: 'spki' }).subarray(-2592));
    function test(name, run) {
        try {
            run();
            console.log('pass', name);
        } catch (e) {
            console.error('FAIL', name, e.message.slice(0, 160));
            process.exitCode = 1;
        }
    }
    function release(bytes) {
        assert.equal(field(bytes, 'signer'), hash(cert));
        checkText(bytes, signer);
    }
    function report(bytes) {
        checkText(bytes, node);
        assert.equal(field(bytes, 'node'), id);
    }
    for (const name of ['manifest-1', 'manifest-2', 'build'])
        test(name, () => release(read('release/' + name + '.txt')));
    test('lease/genesis', () => {
        const genesis = binary('lease/genesis');
        checkRecord(genesis, binary('lease/genesis-body'), hash(hex(root)), key(slh, root));
        assert.equal(binary('lease/transfer-body').subarray(-32).toString('hex'), hash(genesis));
    });
    test('prepare/ready-signed', () => {
        const body = binary('prepare/ready');
        assert.equal(body.toString('hex', 52, 84), id);
        checkRecord(binary('prepare/ready-signed'), body, null, node);
    });
    for (const name of ['accepted', 'refused'])
        test('report/' + name, () => report(read('report/' + name + '.txt')));
    for (const name of ['head-put-first', 'head-put', 'head-200', 'head-200-new', 'build-200', 'report-post', 'report-200']) {
        test('channel/' + name, () => {
            const message = binary('channel/' + name);
            const body = message.subarray(message.indexOf('\r\n\r\n') + 4);
            if (name === 'report-200') report(body.subarray(body.indexOf('\n') + 1));
            else if (name === 'report-post') report(body);
            else release(body);
        });
    }
    for (const [scheme, name] of [[ml, 'fips204'], [slh, 'fips205'], [slh, 'openssl']]) {
        const count = table(scheme, read(scheme + '/' + name + '.txt').toString());
        console.log('pass', scheme, name, count, 'external cases');
    }
}
