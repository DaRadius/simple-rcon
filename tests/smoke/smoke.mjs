// Runs the finished program against a stand-in server, the way a person would use it.
//   node tests/smoke/smoke.mjs <path to SimpleRCON or SimpleRCON.exe>
// Needs Node 20+ and a JDK. --keep leaves everything running, to look at in a browser.
import { spawn, execFileSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, existsSync, copyFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const exe = resolve(process.argv[2]);
const keep = process.argv.includes('--keep');
const here = dirname(fileURLToPath(import.meta.url));
const root = mkdtempSync(join(tmpdir(), 'simple-rcon-'));
const windows = process.platform === 'win32';
const PORT = 18080;
const base = `http://localhost:${PORT}`;
const sleep = ms => new Promise(r => setTimeout(r, ms));
let panel;
let external;

async function call(path, method = 'GET', body, headers = {}) {
  const r = await fetch(`${base}/api${path}`, {
    method, headers: { 'X-Simple-RCON': '1', 'Content-Type': 'application/json', ...headers }, body: body && JSON.stringify(body),
  });
  return { status: r.status, data: r.status === 204 ? null : await r.json() };
}
async function ok(...args) {
  const r = await call(...args);
  assert.ok(r.status < 300, `${args[0]}: ${JSON.stringify(r.data)}`);
  return r.data;
}
async function until(what, test, seconds = 25) {
  const end = Date.now() + seconds * 1000;
  for (;;) {
    const value = await test().catch(() => null);
    if (value) return value;
    if (Date.now() > end) throw new Error(`Timed out waiting for: ${what}\n${JSON.stringify(await call('/servers').catch(String), null, 1)}`);
    await sleep(200);
  }
}
const status = async id => (await ok('/servers')).find(s => s.id === id);
const state = (id, wanted, seconds) => until(`${id} ${wanted}`, async () => { const s = await status(id); return s.state === wanted && s; }, seconds);

async function openPanel() {
  panel = spawn(exe, ['--port', String(PORT), '--data', join(root, 'data'), '--no-browser'], { stdio: ['ignore', 'inherit', 'inherit'] });
  await until('the panel to open', async () => (await call('/about')).status === 200);
}
async function send(path, content) {
  const r = await fetch(`${base}/api${path}`, { method: 'POST', headers: { 'X-Simple-RCON': '1' }, body: content });
  return { status: r.status, data: r.status === 204 ? null : await r.json() };
}
function plugin(name, version) {
  const folder = mkdtempSync(join(root, 'plugin-'));
  writeFileSync(join(folder, 'plugin.yml'), `name: ${name}\nversion: ${version}\n`);
  execFileSync('jar', ['cf', join(folder, 'p.jar'), '-C', folder, 'plugin.yml']);
  return readFileSync(join(folder, 'p.jar'));
}
const jars = folder => (existsSync(folder) ? readdirSync(folder).filter(f => f.endsWith('.jar')).sort() : []);
async function closePanel() {
  const gone = new Promise(r => panel.once('exit', r));
  panel.kill('SIGKILL');
  await gone;
}
async function logLines(id) {
  const stop = new AbortController();
  const r = await fetch(`${base}/api/events?server=${id}`, { signal: stop.signal });
  let text = '';
  for await (const chunk of r.body.pipeThrough(new TextDecoderStream())) {
    text += chunk;
    const m = text.match(/event: log\ndata: (.*)\n\n/);
    if (m) { stop.abort(); return JSON.parse(m[1]).lines; }
  }
}

function makeServer(name, gamePort, rconPort, rcon = true) {
  const folder = join(root, name);
  mkdirSync(folder);
  copyFileSync(join(root, 'paper-fake.jar'), join(folder, 'paper-fake.jar'));
  writeFileSync(join(folder, 'eula.txt'), 'eula=true\n');
  writeFileSync(join(folder, 'server.properties'),
    `#Minecraft server properties\nserver-port=${gamePort}\nenable-rcon=${rcon}\nrcon.port=${rconPort}\nrcon.password=${rcon ? 'test-only' : ''}\nlevel-name=main\nmotd=\\u00A7cHello\n`);
  return folder;
}

async function step(name, action) {
  process.stdout.write(`${name} ... `);
  await action();
  console.log('ok');
}

try {
  mkdirSync(join(root, 'classes'));
  execFileSync('javac', ['--release', '17', '-d', join(root, 'classes'), join(here, 'FakeServer.java')]);
  writeFileSync(join(root, 'classes', 'version.json'), '{"java_version": 17}');
  execFileSync('jar', ['cfe', join(root, 'paper-fake.jar'), 'FakeServer', '-C', join(root, 'classes'), '.']);

  const live = makeServer('My Live Server', 25765, 25775);
  const test = makeServer('staging', 25766, 25776, false);
  let a, b;

  await step('the panel opens and serves its pages', async () => {
    await openPanel();
    for (const path of ['/', '/app.js', '/lib.js', '/overview.js', '/console.js', '/plugins.js', '/files.js', '/settings.js', '/style.css', '/icon.svg'])
      assert.equal((await fetch(base + path)).status, 200, path);
  });

  await step('requests from other websites are refused', async () => {
    assert.equal((await call('/servers', 'POST', {}, { Origin: 'https://example.com' })).status, 403);
    const plain = await fetch(`${base}/api/servers`, { method: 'POST', body: '{}' });
    assert.equal(plain.status, 403);
  });

  await step('servers can be added, with sensible errors', async () => {
    a = (await ok('/servers', 'POST', { name: 'Live', folder: `"${live}"`, memoryMb: 512 })).id;
    b = (await ok('/servers', 'POST', { name: 'Staging', folder: test, memoryMb: 512 })).id;
    assert.match((await call('/servers', 'POST', { name: 'Again', folder: live, memoryMb: 512 })).data.error, /already in the panel as Live/);
    assert.match((await call('/servers', 'POST', { name: 'Nope', folder: join(root, 'data'), memoryMb: 512 })).data.error, /no server.properties/);
    assert.match((await call(`/servers/${a}/stop`, 'POST')).data.error, /not running/);
  });

  await step('a server starts, and shows players and TPS', async () => {
    await ok(`/servers/${a}/start`, 'POST');
    const s = await until('players', async () => { const s = await status(a); return s.state === 'running' && s.online === 2 && s; });
    assert.deepEqual(s.players, ['Steve', 'Alex']);
    assert.equal(s.maxPlayers, 15);
    assert.deepEqual(s.tps, [20, 19.8, 19.5]);
    assert.ok(s.memory > 50 * 2 ** 20);
    assert.match((await call(`/servers/${a}/start`, 'POST')).data.error, /already running/);
  });

  await step('the log is live and sorted into kinds', async () => {
    // The panel reads the log four times a second, so the newest lines can be a moment behind the status.
    const lines = await until('the whole log', async () => {
      const lines = await logLines(a);
      return lines.some(l => l.text.includes('Done (')) && lines;
    }, 5);
    const kind = text => lines.find(l => l.text.includes(text))?.kind;
    assert.equal(kind('This is a warning'), 'warn');
    assert.equal(lines.filter(l => l.text.includes('This is a warning')).length, 1, 'no line is lost or repeated');
    assert.equal(kind('Plugin.java:1'), 'error');
    assert.equal(kind('hello é☃'), 'chat');
    assert.equal(kind('joined the game'), 'join');
    assert.ok(lines.some(l => l.text.includes('memory 512 MB')), 'the memory setting is used');
  });

  await step('commands work, including long replies', async () => {
    assert.equal((await ok(`/servers/${a}/command`, 'POST', { command: '/say hi' })).reply, 'ok say hi');
    assert.equal((await ok(`/servers/${a}/command`, 'POST', { command: 'long' })).reply, 'x'.repeat(4096) + 'y'.repeat(4096) + 'z'.repeat(500));
    assert.equal((await ok(`/servers/${a}/command`, 'POST', { command: 'again' })).reply, 'ok again');
    await until('the command in the log', async () => (await logLines(a)).some(l => l.text.includes('ran: say hi')));
  });

  await step('the server keeps running when the panel closes, and is found again', async () => {
    await closePanel();
    await sleep(1500);
    assert.match(readFileSync(join(live, 'logs', 'latest.log'), 'utf8'), /Done/);
    await openPanel();
    assert.notEqual((await status(a)).state, 'stopped', 'a running server is never shown as offline, even at first');
    const s = await state(a, 'running');
    assert.ok(s.memory > 0);
  });

  await step('restart gives a new process', async () => {
    const before = (await status(a)).startedUtc;
    await ok(`/servers/${a}/restart`, 'POST');
    const s = await state(a, 'running');
    assert.notEqual(s.startedUtc, before);
  });

  await step('RCON can be set up without changing other settings', async () => {
    await ok(`/servers/${b}/set-up-rcon`, 'POST');
    const text = readFileSync(join(test, 'server.properties'), 'utf8');
    assert.match(text, /enable-rcon=true\nrcon.port=25776\nrcon.password=[A-Za-z0-9]{24}\nlevel-name=main\nmotd=\\u00A7cHello\n/);
    assert.ok(existsSync(join(test, 'server.properties.bak')));
  });

  await step('plugins install at once, and updates wait for the restart', async () => {
    const add = (file, content) => send(`/servers/${a}/plugins?file=${file}`, content);
    const folder = join(live, 'plugins');
    assert.equal((await add('Kits-1.0.jar', plugin('Kits', '1.0'))).data.waiting, false);
    assert.equal((await add('Chat-1.0.jar', plugin('Chat', '1.0'))).data.waiting, false);
    assert.equal((await status(a)).waitingForRestart, 2);
    assert.equal((await add('Oops-1.0.jar', plugin('Oops', '1.0'))).data.waiting, false);
    assert.equal((await ok(`/servers/${a}/plugins?file=Oops-1.0.jar`, 'DELETE')).waiting, false, 'it was never loaded, so it can go at once');
    assert.equal((await status(a)).waitingForRestart, 2);
    assert.match((await add('bad.jar', 'hello')).data.error, /damaged/);
    await ok(`/servers/${a}/restart`, 'POST');
    await state(a, 'running');
    assert.equal((await status(a)).waitingForRestart, 0);

    const told = await until('the report', async () => (await status(a)).addonReport);
    assert.deepEqual(told.items.map(i => i.text), ['Installed Kits 1.0', 'Installed Chat 1.0'], 'not Oops, which came and went');

    // The server now has both jars open.
    const update = await add('Kits-2.0.jar', plugin('Kits', '2.0'));
    assert.deepEqual([update.data.waiting, update.data.oldVersion], [true, '1.0']);
    assert.equal((await ok(`/servers/${a}/plugins?file=Chat-1.0.jar`, 'DELETE')).waiting, true);
    assert.deepEqual(jars(folder), ['Chat-1.0.jar', 'Kits-1.0.jar']);
    assert.equal((await status(a)).waitingForRestart, 2);
    await ok(`/servers/${a}/restart`, 'POST');
    await state(a, 'running');
    assert.deepEqual(jars(folder), ['Kits-2.0.jar']);
    assert.deepEqual(jars(join(folder, '_old')), ['Chat-1.0.jar', 'Kits-1.0.jar', 'Oops-1.0.jar']);
    assert.equal((await status(a)).waitingForRestart, 0);
    assert.match(readFileSync(join(live, 'logs', 'latest.log'), 'utf8'), /Enabling Kits v2.0/);
    const report = await until('the report', async () => (await status(a)).addonReport);
    assert.deepEqual(report.items, [{ text: 'Updated Kits from 1.0 to 2.0', ok: true }, { text: 'Removed Chat 1.0', ok: true }]);

    await add('Broken-1.0.jar', plugin('Broken', '1.0'));
    await ok(`/servers/${a}/restart`, 'POST');
    await state(a, 'running');
    const bad = await until('the report', async () => (await status(a)).addonReport);
    assert.deepEqual(bad.items, [{ text: 'Installed Broken 1.0, but it did not start. The console shows why.', ok: false }]);
  });

  await step('Save now works, and the last save and backup are shown', async () => {
    writeFileSync(join(live, 'bukkit.yml'), 'ticks-per:\n  autosave: 6000\n');
    mkdirSync(join(live, 'backups'));
    writeFileSync(join(live, 'backups', 'Backup-1.zip'), '');
    await ok(`/servers/${a}/save`, 'POST');
    const s = await until('the details', async () => { const s = await status(a); return s.lastBackup && s; });
    assert.ok(Date.now() - new Date(s.savedUtc) < 20000);
    assert.equal(s.autosaveMinutes, 5);
    assert.equal(s.lastBackup.name, 'Backup-1.zip');
    assert.match((await call(`/servers/${b}/save`, 'POST')).data.error, /not running/);
  });

  await step('files can be edited, uploaded and downloaded while the server runs', async () => {
    const files = `/servers/${a}/files`;
    const props = await ok(`${files}?path=server.properties`);
    assert.ok(!props.text.includes('test-only'), 'the password is hidden');
    await ok(`${files}?path=server.properties`, 'PUT', { text: props.text.replace('level-name', 'difficulty=hard\nlevel-name'), version: props.version, overwrite: false });
    const saved = readFileSync(join(live, 'server.properties'), 'utf8');
    assert.match(saved, /rcon.password=test-only\ndifficulty=hard\n/);
    assert.equal((await call(`${files}?path=server.properties`, 'PUT', { text: 'x', version: props.version, overwrite: false })).data.code, 'changed');
    assert.equal((await ok(`${files}/versions?path=server.properties`)).length, 1);

    const big = Buffer.alloc(40 * 2 ** 20, 7); // More than other requests may send.
    assert.equal((await send(`${files}?folder=plugins&name=big%20one.dat`, big)).status, 204);
    assert.equal((await send(`${files}?folder=plugins&name=big%20one.dat`, big)).data.code, 'exists');
    const download = await fetch(`${base}/api${files}/download?path=plugins/big%20one.dat`);
    assert.match(download.headers.get('content-disposition'), /attachment.*big one.dat/);
    assert.ok(big.equals(Buffer.from(await download.arrayBuffer())));
    assert.equal((await fetch(`${base}/api${files}/download?path=logs/latest.log`)).status, 200, 'the open log can be read');
    for (const path of ['../data/servers.json', '..%5Cdata%5Cservers.json', 'plugins/../../data/servers.json'])
      assert.equal((await call(`${files}?path=${path}`)).status, 400, path);
    rmSync(join(live, 'plugins', 'big one.dat'));
  });

  await step('two servers run side by side', async () => {
    await ok(`/servers/${b}/start`, 'POST');
    await state(b, 'running');
    assert.equal((await status(a)).state, 'running');
    if (keep) return;
    await ok(`/servers/${b}/command`, 'POST', { command: 'stop' });
    await state(b, 'stopped');
    assert.equal((await status(b)).problem, null);
    assert.equal((await status(a)).state, 'running');
  });

  if (keep) {
    console.log(`\nLeft running: ${base}  (panel ${panel.pid}, files in ${root})`);
    process.exit(0);
  }

  await step('a server started outside the panel is found, and stopped for good', async () => {
    writeFileSync(join(test, 'start.bat'), 'rem checks stop.flag\r\n');
    external = spawn('java', ['-Xmx128M', '-jar', 'paper-fake.jar'], { cwd: test, stdio: 'ignore' });
    await state(b, 'running');
    assert.ok((await status(b)).memory > 0);
    await ok(`/servers/${b}/stop`, 'POST');
    await state(b, 'stopped');
    assert.ok(existsSync(join(test, 'stop.flag')), 'start.bat is told to stay off');
  });

  await step('a port that is taken is reported', async () => {
    const file = join(test, 'server.properties');
    const original = readFileSync(file, 'utf8');
    writeFileSync(file, original.replace('server-port=25766', 'server-port=25765'));
    assert.match((await call(`/servers/${b}/start`, 'POST')).data.error, /Port 25765 is already in use/);
    writeFileSync(file, original);
  });

  await step('too much memory is explained', async () => {
    const change = { name: 'Staging', javaPath: '', autoStart: false, restartAfterCrash: true };
    await ok(`/servers/${b}`, 'PUT', { ...change, memoryMb: 262144 });
    // Java can take a while to give up on a slow PC, so the reason comes with the answer or soon after.
    await call(`/servers/${b}/start`, 'POST');
    await until('the reason', async () => /could not start with 262144 MB/.test((await status(b)).problem));
    assert.equal((await status(b)).state, 'stopped');
    await ok(`/servers/${b}`, 'PUT', { ...change, memoryMb: 512 });
  });

  await step('a quick crash is reported, and not repeated', async () => {
    await ok(`/servers/${b}/start`, 'POST');
    await state(b, 'running');
    await call(`/servers/${b}/command`, 'POST', { command: 'crash' });
    const s = await state(b, 'stopped');
    assert.match(s.problem, /stopped unexpectedly \(exit code 1\)/);
    await sleep(4000);
    assert.equal((await status(b)).state, 'stopped');
  });

  await step('a crash after a minute starts the server again', async () => {
    await ok(`/servers/${b}/start`, 'POST');
    const before = (await state(b, 'running')).startedUtc;
    await sleep(61000);
    await call(`/servers/${b}/command`, 'POST', { command: 'crash' });
    await until('the restart', async () => { const s = await status(b); return s.state === 'running' && s.startedUtc !== before; });
    await ok(`/servers/${b}/stop`, 'POST');
    await state(b, 'stopped');
  });

  await step('removing a server leaves its folder alone', async () => {
    await ok(`/servers/${b}`, 'DELETE');
    assert.equal((await ok('/servers')).length, 1);
    assert.ok(existsSync(join(test, 'server.properties')));
  });

  await step('the server stops', async () => {
    await ok(`/servers/${a}/stop`, 'POST');
    await state(a, 'stopped');
  });
  console.log('\nEverything passed.');
} catch (e) {
  console.error('\nFAILED:', e);
  process.exitCode = 1;
  for (const s of (await call('/servers').catch(() => ({ data: [] }))).data ?? [])
    await call(`/servers/${s.id}/command`, 'POST', { command: 'stop' }).catch(() => {});
} finally {
  if (!keep) {
    external?.kill();
    panel?.kill();
    await sleep(1500);
    try { rmSync(root, { recursive: true, force: true, maxRetries: 5 }); } catch { console.log(`Left behind: ${root}`); }
  }
}
