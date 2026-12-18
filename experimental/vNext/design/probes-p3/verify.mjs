// Independent wire reader and verifier. No output from the bootstrap is used to locate a signing boundary.
import assert from 'node:assert/strict';
import { createECDH, createHash, createPublicKey, verify } from 'node:crypto';
import { readFileSync } from 'node:fs';

export const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const hex = s => Buffer.from(s, 'hex');
const scheme = 'ecdsa-p384-sha384';
// RFC 5903 §3.2, order of the base point.
const n = 0xffffffffffffffffffffffffffffffffffffffffffffffffc7634d81f4372ddf581a0db248b0a77aecec196accc52973n;
const field = (b, name) => b.toString('latin1').split('\n').find(l => l.startsWith(name + ' ')).split(' ').at(-1);

function check(point, input, signature) {
    assert.match(point, /^04[0-9a-f]{192}$/);
    const raw = hex(point);
    const key = createPublicKey({ format: 'jwk', key: {
        kty: 'EC', crv: 'P-384', x: raw.subarray(1, 49).toString('base64url'), y: raw.subarray(49).toString('base64url')
    } });
    assert.equal(signature.length, 96);
    const r = BigInt('0x' + signature.toString('hex', 0, 48));
    const s = BigInt('0x' + signature.toString('hex', 48));
    assert(r > 0n && r < n && s > 0n && s <= n / 2n, 'P1363 scalar range or high S');
    const options = { key, dsaEncoding: 'ieee-p1363' };
    assert(verify('sha384', input, options, signature), 'P-384 signature did not verify');
    const changed = Buffer.from(input);
    changed[changed.length - 1] ^= 1;
    assert(!verify('sha384', changed, options, signature), 'accepted changed final byte');
}

// Rebuild the LF-terminated lines preceding the signature, including the last LF.
export function checkText(bytes, point) {
    const lines = bytes.toString('latin1').split('\n');
    assert.equal(lines.pop(), '');
    const [name, algorithm, value, extra] = lines.pop().split(' ');
    assert.deepEqual([name, algorithm, extra], ['signature', scheme, undefined]);
    assert.match(value, /^[0-9a-f]{192}$/);
    assert(lines.every(l => /^[ -~]+$/.test(l) && !l.startsWith('signature ')));
    const input = Buffer.from(lines.join('\n') + '\n');
    check(point, input, hex(value));
    return input;
}

export function certificate(bytes, root) {
    const signer = field(bytes, 'key');
    assert.match(signer, /^04[0-9a-f]{192}$/);
    assert(bytes.includes('\nkey ' + scheme + ' ' + signer + '\n'));
    assert(bytes.includes('\nroot ' + scheme + ' ' + root + '\n'));
    checkText(bytes, root);
    return signer;
}

// input.md §4 and §6. The signer id, scheme and signature length follow the signed body.
export function checkRecord(kind, bytes, point) {
    const tag = Buffer.from('puck.' + kind + '.v1\0');
    assert(bytes.subarray(0, tag.length).equals(tag));
    let i = tag.length + 32 + 4; // world and epoch
    const id = hash(hex(point));
    if (kind === 'lease') {
        i += 32 + 8 + 32 + 32;
    } else {
        assert.equal(kind, 'prepare');
        assert.equal(bytes.toString('hex', i, i + 32), id);
        i += 32 * 3 + 4;
        i += 2 + bytes.readUInt16LE(i);
    }
    const body = bytes.subarray(0, i);
    if (kind === 'lease') {
        assert.equal(bytes.toString('hex', i, i + 32), id);
        i += 32;
    }
    const end = i + 2 + bytes.readUInt16LE(i);
    assert.equal(bytes.toString('latin1', i + 2, end), scheme);
    assert.equal(bytes.readUInt32LE(end), 96);
    check(point, body, bytes.subarray(end + 4));
    return body;
}

// The scalars are public test data, release.md and input.md, Vectors.
function fixturePoint(role) {
    const ec = createECDH('secp384r1');
    ec.setPrivateKey(createHash('sha384').update('puck.test.' + role + '.ecdsa\0').digest());
    return ec.getPublicKey('hex', 'uncompressed');
}

if (import.meta.main) {
    console.log(process.version, 'OpenSSL', process.versions.openssl);
    const read = path => readFileSync(new URL('../../spec/vectors/' + path, import.meta.url));
    const binary = path => hex(read(path + '.hex').toString().replace(/#.*/g, '').replace(/\s/g, ''));
    const root = fixturePoint('root'), node = fixturePoint('node');
    const cert = read('release/certificate.txt');
    const signer = certificate(cert, root);
    assert.equal(signer, fixturePoint('signer'));
    const first = read('release/manifest-1.txt'), next = read('release/manifest-2.txt');
    assert.equal(field(next, 'parent'), hash(first));
    function release(bytes) {
        assert.equal(field(bytes, 'signer'), hash(cert));
        checkText(bytes, signer);
    }
    function report(bytes) {
        assert.equal(field(bytes, 'node'), hash(hex(node)));
        assert.equal(field(bytes, 'release'), hash(next));
        checkText(bytes, node);
    }
    for (const bytes of [first, next, read('release/build.txt')]) release(bytes);
    const genesis = binary('lease/genesis');
    assert.deepEqual(checkRecord('lease', genesis, root), binary('lease/genesis-body'));
    assert.equal(binary('lease/transfer-body').subarray(-32).toString('hex'), hash(genesis));
    assert.deepEqual(checkRecord('prepare', binary('prepare/ready-signed'), node), binary('prepare/ready'));
    for (const name of ['accepted', 'refused']) report(read('report/' + name + '.txt'));
    console.log('pass certificate, two heads, build, lease, prepare and two reports');
    for (const name of ['head-put-first', 'head-put', 'head-200', 'head-200-new', 'build-200', 'report-post', 'report-200']) {
        const message = binary('channel/' + name);
        const body = message.subarray(message.indexOf('\r\n\r\n') + 4);
        if (name === 'report-200') report(body.subarray(body.indexOf('\n') + 1));
        else if (name === 'report-post') report(body);
        else release(body);
        console.log('pass channel/' + name);
    }
}
