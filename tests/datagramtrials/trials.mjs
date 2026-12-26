// Trials of the datagram sockets of a native node ([DatagramSockets](../../src/os/datagramsockets.puck)), on 127.0.0.1
// alone. It plays the world [echo](echo/echo.puck) with `puckc run --network --headless` and is the program on the other
// side. The README beside it has the commands. It takes nothing but node:
//
//     node tests/datagramtrials/trials.mjs <puckc>

import { spawn } from 'node:child_process';
import { createSocket } from 'node:dgram';

const [,, puckc] = process.argv;
// The port of the world, as echo.puck says, and that of this side.
const port = 18741, here = 18740, host = '127.0.0.1';
const sleep = time => new Promise(done => setTimeout(done, time));
// For how long a line of the log may not come: the first has the compiler make the node.
const most = 120000;

let failed = 0;
const holds = (what, is_so) => {
  console.log(`${is_so ? 'held' : 'FAIL'}  ${what}`);
  if (!is_so) failed++;
};

// A socket at [at] of this machine, or the error of its bind.
const bound = at => new Promise(done => {
  const one = createSocket({ type: 'udp4', reuseAddr: false });
  one.once('error', error => { one.close(); done(error); });
  one.bind(at, host, () => done(one));
});

// ---- The node

const lines = [];
let ended = null;
const node = spawn(puckc, ['run', 'tests/datagramtrials/echo', '--network', '--headless', '--fresh', '--seed', '7',
  '--out', 'out/datagramtrials'], { stdio: ['ignore', 'pipe', 'pipe'] });
for (const stream of [node.stdout, node.stderr]) {
  let rest = '';
  stream.setEncoding('utf8');
  stream.on('data', text => {
    const all = (rest + text).split('\n');
    rest = all.pop();
    lines.push(...all);
  });
}
node.on('exit', code => { ended = code ?? -1; });
// Waits for a line of the log that has [part], after those that were seen. Returns whether one came.
let seen = 0;
const said = async (part, longest = most) => {
  for (const end = Date.now() + longest; Date.now() < end; await sleep(20)) {
    const at = lines.findIndex((line, k) => k >= seen && line.includes(part));
    if (at >= 0) { seen = at + 1; return true; }
    if (ended !== null) break;
  }
  console.log(`  no line with "${part}"`);
  return false;
};

// ---- This side

const came = [];
const peer = await bound(here);
peer.on('message', (bytes, from) => came.push({ bytes, from }));
// Sends each of [all] to the world, waits until as many came back or a second went by, and returns what came.
const echoed = async (...all) => {
  came.length = 0;
  for (const bytes of all) peer.send(bytes, port, host);
  for (const end = Date.now() + 1000; Date.now() < end && came.length < all.length; await sleep(10));
  await sleep(100);
  return came.splice(0);
};
const is_echo = (got, sent) => got.length === sent.length
  && got.every((one, k) => one.bytes.equals(sent[k]) && one.from.address === host && one.from.port === port);

try {
  // Another program has the port first.
  const holder = await bound(port);
  holds('this side has the port of the world', !(holder instanceof Error));
  holds('the node says that another program has it', await said(`datagrams: port ${port} cannot be opened: another program has it`));
  holder.close();
  holds('and opens it once it is free', await said(`datagrams: port ${port} is open, for this machine alone`, 5000));

  const nothing = Buffer.alloc(0), most_bytes = Buffer.alloc(120, 7), three = ['a', 'b', 'c'].map(one => Buffer.from(one));
  holds('one of 0 bytes goes there and back', is_echo(await echoed(nothing), [nothing]));
  holds('one of 120 bytes too', is_echo(await echoed(most_bytes), [most_bytes]));
  holds('three come back in their order', is_echo(await echoed(...three), three));
  const after = Buffer.from('after');
  holds('one of 121 bytes is dropped, and the one behind it comes', is_echo(await echoed(Buffer.alloc(121, 1), after), [after]));
  const many = Array.from({ length: 20 }, (_, k) => Buffer.from(`n${k}`));
  const back = await echoed(...many);
  holds('20 at once all come back, though a batch holds 16', back.length === 20
    && many.every(one => back.some(got => got.bytes.equals(one))));

  // The world wants to be reached by other machines too.
  peer.send(Buffer.from('wide'), port, host);
  holds('another reach of the same port opens anew', await said(`datagrams: port ${port} is open, for other machines`, 5000));
  const wide = Buffer.from('wide there');
  holds('and 127.0.0.1 still reaches it', is_echo(await echoed(wide), [wide]));
  const one_address = await bound(port);
  // Windows says EACCES where a socket has its port for itself.
  holds(`then one address of that port is taken for others: ${one_address.code ?? 'bound'}`,
    one_address instanceof Error && ['EADDRINUSE', 'EACCES'].includes(one_address.code));
  if (!(one_address instanceof Error)) one_address.close();
  peer.send(Buffer.from('near'), port, host);
  holds('and this machine alone again', await said(`datagrams: port ${port} is open, for this machine alone`, 5000));

  peer.send(Buffer.from('over'), port, host);
  for (const end = Date.now() + 30000; Date.now() < end && ended === null; await sleep(50));
  holds('the node ends with the world', ended === 0);
  holds('no send or receive failed', !lines.some(line => line.includes('datagrams: sends fail') || line.includes('datagrams: receives fail')));
  const freed = await bound(port);
  holds('and its port is free again', !(freed instanceof Error));
  if (!(freed instanceof Error)) freed.close();
} catch (error) {
  holds(`the trials ran: ${error.message}`, false);
} finally {
  peer.close();
  if (ended === null) node.kill();
}
if (failed) console.log(lines.join('\n'));
console.log(failed ? `${failed} did not hold.` : 'All held.');
process.exit(failed ? 1 : 0);
