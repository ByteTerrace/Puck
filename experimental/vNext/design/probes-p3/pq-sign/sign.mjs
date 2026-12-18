// The same measurement through OpenSSL (node's), which has SLH-DSA where .NET on Windows does not; .NET on Linux uses
// OpenSSL 3.5 too. Median and max of 20 after 3 warm-ups, over the probe's 4 KiB message. Run: node sign.mjs
import crypto from 'node:crypto';
const message = Buffer.alloc(4096);
for (let i = 0; i < message.length; i++) message[i] = (i * 31 + 7) & 0xff;
const time = (f) => { for (let i = 0; i < 3; i++) f(); const ms = []; for (let i = 0; i < 20; i++) { const t = process.hrtime.bigint(); f(); ms.push(Number(process.hrtime.bigint() - t) / 1e6); } ms.sort((a, b) => a - b); return [(ms[9] + ms[10]) / 2, ms[19]]; };
const f = (v) => v < 10 ? v.toFixed(3) : v.toFixed(1);
const t = ([m, x]) => f(m) + ' ms median, ' + f(x) + ' ms max';
console.log('node ' + process.version + ', OpenSSL ' + process.versions.openssl + ', ' + process.platform + ' ' + process.arch);
const h = time(() => { for (let i = 0; i < 1000; i++) crypto.createHash('sha256').update(message).digest(); });
console.log('SHA-256 of 4 KiB: ' + f(h[0]) + ' us median, ' + f(h[1]) + ' us max per hash (20 samples of 1000 hashes, node call overhead included)');
{
  const ec = crypto.generateKeyPairSync('ec', { namedCurve: 'P-384' });
  const sig = crypto.sign('sha384', message, ec.privateKey);
  console.log('ecdsa-p384-sha384: sig ' + sig.length + ' B (DER); sign ' + t(time(() => crypto.sign('sha384', message, ec.privateKey))) + '; verify ' + t(time(() => { if (!crypto.verify('sha384', message, ec.publicKey, sig)) throw new Error('verify'); })));
}
for (const alg of ['ml-dsa-65', 'ml-dsa-87', 'slh-dsa-sha2-128s', 'slh-dsa-sha2-128f', 'slh-dsa-sha2-192f', 'slh-dsa-sha2-256s']) {
  const keygen = time(() => crypto.generateKeyPairSync(alg));
  const { publicKey, privateKey } = crypto.generateKeyPairSync(alg);
  const sig = crypto.sign(null, message, privateKey);
  const sign = time(() => crypto.sign(null, message, privateKey));
  const verify = time(() => { if (!crypto.verify(null, message, publicKey, sig)) throw new Error('verify'); });
  console.log(alg + ': sig ' + sig.length + ' B, spki ' + publicKey.export({ format: 'der', type: 'spki' }).length + ' B; keygen ' + t(keygen) + '; sign ' + t(sign) + '; verify ' + t(verify));
}
