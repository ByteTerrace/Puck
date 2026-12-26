// A native node, a linked Puck peer and a second program that holds the port. See README.md.
import { spawn, spawnSync } from 'node:child_process';
import { createSocket } from 'node:dgram';
import { once } from 'node:events';
import { setTimeout as sleep } from 'node:timers/promises';
import assert from 'node:assert/strict';

const [,, puckc, peer] = process.argv;
assert(puckc && peer, 'give the paths of puckc and the linked peer');
const host = '127.0.0.1', first = 18741, next = 18742;
const run = ['run', 'tests/datagramtrials/echo', '--network', '--headless', '--fresh', '--seed', '7'];
const bind = async port => {
  const socket = createSocket('udp4');
  socket.bind(port, host);
  await once(socket, 'listening');
  return socket;
};
const holds = (what, ok) => {
  assert(ok, what);
  console.log('held  ' + what);
};

// Bind before starting the node. A cache hit must not decide who gets the port first.
const holder = await bind(first);
const control = await bind(18740);
const node = spawn(puckc, [...run, '--record', '--out', 'out/datagramtrials'], { stdio: ['ignore', 'pipe', 'pipe'] });
let log = '', ended = false;
for (const stream of [node.stdout, node.stderr]) {
  stream.setEncoding('utf8');
  stream.on('data', text => { log += text; });
}
node.on('close', () => { ended = true; });
const wait = async (test, limit = 5000) => {
  for (const end = Date.now() + limit; !test() && !ended && Date.now() < end; await sleep(10));
  return test();
};
const came = [];
control.on('message', (data, from) => came.push({ data, from }));
const echo = async (word, port, reply = port) => {
  control.send(word, port, host);
  assert(await wait(() => came.length > 0), 'missing echo for ' + word);
  const { data, from } = came.shift();
  holds(word + ' came back from ' + reply, from.address === host && from.port === reply && data.equals(Buffer.from(word)));
};

try {
  const busy = 'datagrams: port 18741 cannot be opened: the port is in use or reserved';
  holds('a busy port is reported', await wait(() => log.includes(busy), 120000));
  holder.close();
  holds('the node retries and opens it', await wait(() => log.includes('datagrams: port 18741 is open, for this machine alone')));
  const result = spawnSync(peer, [], { encoding: 'utf8', timeout: 15000 });
  if (result.error) throw result.error;
  console.log(result.stdout.trim());
  assert.equal(result.status, 0, result.stderr);
  holds('0, 120 and 121 bytes and a burst of 20', result.status === 0);

  // The first send in this batch has destination port zero. The next one is the ordinary echo.
  await echo('bad', first);
  holds('a failed send is reported', await wait(() => log.includes('datagrams: sends fail')));
  await sleep(150);
  holds('empty ticks do not report recovery', !log.includes('datagrams: sends go out again'));
  await echo('good', first);
  holds('the next successful send reports recovery', await wait(() => log.includes('datagrams: sends go out again')));

  await echo('move', first, next);
  const old = await bind(first);
  holds('the old port is free while the node runs', old.address().port === first);
  old.close();
  await echo('after', next);
  control.send('over', next, host);
  holds('the node ends', await wait(() => ended, 30000) && node.exitCode === 0);
  holds('no unexpected socket errors', !log.includes('datagrams: receives fail') && !log.includes('socket failed'));
  const freed = await bind(next);
  holds('the final port is free', freed.address().port === next);
  freed.close();

  const recording = log.match(/recorded (\d+) ticks of echo in ([^\r\n]+)/);
  assert(recording, 'no recording');
  const replay = spawnSync(puckc, [...run, '--replay', recording[2], '--out', 'out/datagramreplay'],
    { encoding: 'utf8', timeout: 120000 });
  const text = replay.stdout + replay.stderr;
  if (replay.status !== 0) console.error(text.slice(-2000));
  const final = log.match(/echo tick \d+, state [0-9a-f]{32}, holds [0-9a-f]{32}/)?.[0];
  holds('the replay reaches the same state with no live datagrams',
    replay.status === 0 && !text.includes('datagrams:') && final && text.includes(final));
  const moon = spawnSync(puckc, ['run', 'worlds/moon', '--network', '--headless', '--fresh', '--seed', '7',
    '--out', 'out/datagramtrials'], { encoding: 'utf8', input: 'wait 5\nquit\n', timeout: 120000 });
  holds('a world without a datagrams export runs without opening a port',
    moon.status === 0 && moon.stdout.includes('moon tick') && !(moon.stdout + moon.stderr).includes('datagrams:'));
  console.log('All held.');
} catch (error) {
  console.error(log.slice(-3000));
  throw error;
} finally {
  control.close();
  if (!ended) node.kill();
}
