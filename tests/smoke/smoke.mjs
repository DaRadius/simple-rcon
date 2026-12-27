// Runs the finished program against a stand-in server, the way a person would use it.
//   node tests/smoke/smoke.mjs <path to SimpleRCON or SimpleRCON.exe>
// Needs Node 20+ and a JDK. --keep leaves everything running, to look at in a browser.
import { spawn, execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { createHash } from 'node:crypto';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, existsSync, copyFileSync, readdirSync, realpathSync, rmSync } from 'node:fs';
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
const PAPER_PORT = 18081;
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

/** Stands in for PaperMC's download service. 26.3 only has a test build, and the 26.1 download is damaged. */
let paper;
let hold = null; // While set, downloads stop halfway until it is released.
async function openPaper(jar) {
  const sha256 = createHash('sha256').update(jar).digest('hex');
  const build = (id, channel, sum = sha256) => ({ id, channel, downloads: { 'server:default': {
    name: 'paper.jar', checksums: { sha256: sum }, size: jar.length, url: `http://localhost:${PAPER_PORT}/file` } } });
  const answers = {
    '/paper': { versions: { 26.3: ['26.3', '26.3-rc1'], 26.2: ['26.2'], 26.1: ['26.1.2'], 1.8: ['1.8.8'] } },
    '/paper/versions/26.3/builds': [build(3, 'ALPHA')],
    '/paper/versions/26.2/builds': [build(141, 'BETA'), build(140, 'STABLE'), build(135, 'STABLE')],
    '/paper/versions/26.1.2/builds': [build(9, 'STABLE', '0'.repeat(64))],
  };
  paper = createServer(async (q, r) => {
    if (!q.headers['user-agent']?.startsWith('simple-rcon/')) { r.writeHead(403).end(); return; }
    if (q.url === '/file') {
      r.writeHead(200, { 'Content-Length': jar.length });
      r.write(jar.subarray(0, jar.length / 2 | 0));
      if (hold) await hold.promise;
      r.end(jar.subarray(jar.length / 2 | 0));
    } else if (answers[q.url]) r.end(JSON.stringify(answers[q.url]));
    else r.writeHead(404).end();
  });
  await new Promise(done => paper.listen(PAPER_PORT, 'localhost', done));
}

async function openPanel() {
  panel = spawn(exe, ['--port', String(PORT), '--data', join(root, 'data'), '--no-browser'], {
    stdio: ['ignore', 'inherit', 'inherit'], env: { ...process.env, SIMPLE_RCON_PAPER_API: `http://localhost:${PAPER_PORT}/paper` },
  });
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

  await openPaper(readFileSync(join(root, 'paper-fake.jar')));

  const live = makeServer('My Live Server', 25765, 25775);
  const test = makeServer('staging', 25766, 25776, false);
  let a, b;

  await step('the panel opens and serves its pages', async () => {
    await openPanel();
    for (const path of ['/', '/app.js', '/lib.js', '/overview.js', '/console.js', '/players.js', '/scenes.js', '/plugins.js', '/files.js', '/backups.js', '/schedules.js', '/settings.js', '/add.js', '/style.css', '/icon.svg'])
      assert.equal((await fetch(base + path)).status, 200, path);
    assert.equal(typeof (await ok('/about')).canBrowse, 'boolean');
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

  const ran = () => readFileSync(join(live, 'logs', 'latest.log'), 'utf8').split('\n').filter(l => l.includes('ran: ')).map(l => l.split('ran: ')[1].trimEnd());

  await step('the whitelist, operators and kicking work', async () => {
    const path = `/servers/${a}/players`;
    assert.equal((await ok(`${path}/whitelist-add`, 'POST', { name: ' Steve ' })).text, 'Steve can now join');
    await ok(`${path}/op`, 'POST', { name: 'Alex' });
    const view = await ok(path);
    assert.deepEqual(view.online, [{ name: 'Alex', op: true, whitelisted: false }, { name: 'Steve', op: false, whitelisted: true }]);
    assert.deepEqual([view.whitelist, view.ops], [['Steve'], ['Alex']]);
    await ok(`${path}/deop`, 'POST', { name: 'Alex' });
    await ok(`${path}/whitelist-remove`, 'POST', { name: 'Steve' });
    assert.deepEqual((await ok(path)).whitelist, []);
    assert.equal((await ok(`${path}/kick`, 'POST', { name: 'Alex', reason: 'be\nnice' })).text, 'Kicked Alex');
    assert.ok(ran().includes('kick Alex be nice'));
    assert.match((await call(`${path}/whitelist-add`, 'POST', { name: 'Nobody_Here' })).data.error, /no Minecraft account called Nobody_Here/);
    assert.match((await call(`${path}/kick`, 'POST', { name: 'Gone' })).data.error, /not online any more/);
    for (const name of ['@a', 'Steve kill', '', 'a\nop Steve']) assert.equal((await call(`${path}/op`, 'POST', { name })).status, 400, name);
    assert.match((await call(`/servers/${b}/players/op`, 'POST', { name: 'Alex' })).data.error, /not online/);
  });

  await step('the cast can be chosen, frozen and hidden', async () => {
    const scene = `/servers/${a}/scene`;
    const cast = async () => (await ok(scene)).cast;
    assert.match((await call(`${scene}/freeze-cast`, 'POST')).data.error, /Nobody online is in the cast/);
    await ok(`${scene}/cast`, 'PUT', { names: ['Steve', 'Alex'], inCast: true });
    assert.equal((await ok(`${scene}/freeze-cast`, 'POST')).text, 'Froze 2 players');
    assert.deepEqual(await cast(), [{ name: 'Alex', inCast: true, frozen: true }, { name: 'Steve', inCast: true, frozen: true }]);
    await ok(`${scene}/cast`, 'PUT', { names: ['Alex'], inCast: false });
    assert.deepEqual((await cast())[0], { name: 'Alex', inCast: false, frozen: false }, 'leaving the cast also unfreezes');
    assert.equal((await ok(`${scene}/hide-tags`, 'POST')).text, 'Hid the name tags of 1 player, and the locator bar');
    assert.ok(ran().includes('gamerule locatorBar false'), 'the older name of a game rule is tried too');
    await ok(`${scene}/show-tags`, 'POST');
    await ok(`${scene}/unfreeze-cast`, 'POST');
    assert.equal((await cast())[1].frozen, false);
    for (const action of ['sunset', 'rain', 'lock-time', 'freeze-world', 'unfreeze-world', 'clear-chat']) await ok(`${scene}/${action}`, 'POST');
    for (const command of ['time set 12500', 'weather rain', 'gamerule advance_time false', 'tick freeze']) assert.ok(ran().includes(command), command);
    assert.equal((await call(`${scene}/nonsense`, 'POST')).status, 400);
  });

  await step('spots are saved, put back and deleted', async () => {
    const spots = `/servers/${a}/spots`;
    assert.match((await ok(spots, 'POST', { label: 'Scene 3', replace: false })).text, /Saved where 2 players stood as Scene 3/);
    assert.equal((await call(spots, 'POST', { label: 'Scene 3', replace: false })).data.code, 'exists');
    const [saved] = (await ok(`/servers/${a}/scene`)).spots;
    assert.deepEqual([saved.file, saved.players], ['Scene-3.json', ['Alex', 'Steve']]);
    assert.equal((await ok(`${spots}/restore?file=${saved.file}`, 'POST')).text, 'Put 2 players back to Scene 3');
    assert.ok(ran().includes('execute in minecraft:overworld run tp Steve 12.5 64 -3.25 90 -10.5'));
    assert.ok(ran().includes('gamemode creative Steve'));
    assert.equal((await call(`${spots}/restore?file=..%2Fserver.properties`, 'POST')).status, 400);
    await ok(`${spots}?file=${saved.file}`, 'DELETE');
    assert.deepEqual((await ok(`/servers/${a}/scene`)).spots, []);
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

  await step('a backup is made while the server runs, with saving paused', async () => {
    mkdirSync(join(live, 'plugins', 'LuckPerms'), { recursive: true });
    mkdirSync(join(live, 'plugins', 'Kits'), { recursive: true });
    writeFileSync(join(live, 'plugins', 'Kits', 'config.yml'), 'kits: 1\n');
    writeFileSync(join(live, 'main', 'level.dat'), 'the world');
    await ok(`/servers/${a}/backups`, 'POST');
    assert.match((await call(`/servers/${a}/backups`, 'POST')).data.error, /already running/);
    const s = await until('the backup', async () => { const s = await status(a); return !s.job && s.jobResult && s; }, 60);
    assert.ok(s.jobResult.ok, s.jobResult.text);
    const made = (await ok(`/servers/${a}/backups`)).backups.find(b => b.kind === 'manual');
    const zip = join(live, 'backups', made.name);
    const inside = execFileSync('jar', ['tf', zip], { encoding: 'utf8' }).split(/\r?\n/);
    for (const name of ['main/level.dat', 'plugins/Kits-2.0.jar', 'plugins/Kits/config.yml', 'plugins/LuckPerms/simple-rcon-backup.json.gz', 'server.properties'])
      assert.ok(inside.includes(name), `${name} is in the backup`);
    assert.ok(!inside.some(n => n.startsWith('plugins/_old/') || n.endsWith('session.lock')), 'old jars and locks are left out');
    const log = readFileSync(join(live, 'logs', 'latest.log'), 'utf8');
    assert.ok(log.indexOf('ran: save-off') < log.indexOf('ran: save-all flush') && log.indexOf('ran: save-all flush') < log.lastIndexOf('ran: save-on'), 'saving is paused, then turned back on');
    assert.match(readFileSync(join(live, 'backups', 'backup.log'), 'utf8'), /Backup OK: Backup-.*-manual\.zip/);
    assert.equal((await fetch(`${base}/api/servers/${a}/backups/download?name=${made.name}`)).status, 200);

    await ok(`/servers/${a}/backups?label=${encodeURIComponent('Before the finale!')}`, 'POST');
    await until('the archive', async () => (await ok(`/servers/${a}/backups`)).backups.find(b => b.kind === 'archive' && b.label === 'Before the finale'));
  });

  await step('backups can go to another folder, and earlier ones stay listed', async () => {
    const elsewhere = join(root, 'backups elsewhere');
    mkdirSync(elsewhere);
    assert.match((await call(`/servers/${a}/backups/folder`, 'PUT', { path: join(live, 'plugins') })).data.error, /outside the server folder/);
    assert.match((await call(`/servers/${a}/backups/folder`, 'PUT', { path: 'relative' })).data.error, /full folder path/);
    await ok(`/servers/${a}/backups/folder`, 'PUT', { path: elsewhere });
    const before = (await ok(`/servers/${a}/backups`)).backups.length;
    await ok(`/servers/${a}/backups`, 'POST');
    const s = await until('the backup', async () => { const s = await status(a); return !s.job && s.jobResult && Date.now() - s.jobResult.id < 30000 && s; }, 60);
    assert.ok(s.jobResult.ok, s.jobResult.text);
    const list = await ok(`/servers/${a}/backups`);
    // Windows may write the same folder in its short form (RUNNER~1) or its long one, so compare the real paths.
    assert.equal(realpathSync.native(list.folder), realpathSync.native(elsewhere));
    assert.equal(list.isDefault, false);
    assert.equal(list.backups.length, before + 1);
    assert.equal(readdirSync(elsewhere).filter(f => f.endsWith('.zip')).length, 1);
    assert.match(readFileSync(join(elsewhere, 'backup.log'), 'utf8'), /Backup OK/);
    assert.equal((await status(a)).lastBackup.name, readdirSync(elsewhere).find(f => f.endsWith('.zip')));
    await ok(`/servers/${a}/backups/folder`, 'PUT', { path: null });
    assert.equal((await ok(`/servers/${a}/backups`)).isDefault, true);
  });

  await step('a backup is restored only while offline, and can be undone', async () => {
    const made = (await ok(`/servers/${a}/backups`)).backups.find(b => b.kind === 'manual');
    const restore = `/servers/${a}/backups/restore?name=${made.name}&worlds=true&settings=true`;
    assert.match((await call(restore, 'POST')).data.error, /Stop the server first/);
    await ok(`/servers/${a}/stop`, 'POST');
    await state(a, 'stopped');
    writeFileSync(join(live, 'main', 'level.dat'), 'griefed');
    writeFileSync(join(live, 'main', 'new.mca'), 'added');
    writeFileSync(join(live, 'plugins', 'Kits', 'config.yml'), 'kits: 2\n');
    await call(restore, 'POST');
    const s = await until('the restore', async () => { const s = await status(a); return !s.job && s.jobResult?.text.includes('Restored') && s; }, 60);
    assert.ok(s.jobResult.ok, s.jobResult.text);
    assert.equal(readFileSync(join(live, 'main', 'level.dat'), 'utf8'), 'the world');
    assert.ok(!existsSync(join(live, 'main', 'new.mca')));
    assert.equal(readFileSync(join(live, 'plugins', 'Kits', 'config.yml'), 'utf8'), 'kits: 1\n');
    assert.ok(existsSync(join(live, 'plugins', 'Kits-2.0.jar')), 'plugin versions stay');
    assert.ok((await ok(`/servers/${a}/backups`)).backups.some(b => b.kind === 'before-restore'));
    assert.match((await call(`/servers/${a}/backups?name=nope.zip`, 'DELETE')).data.error, /isn't there/);
    await ok(`/servers/${a}/start`, 'POST');
    await state(a, 'running');
  });

  await step('schedules run at their time, and say what happened', async () => {
    const path = `/servers/${a}/schedules`;
    assert.match((await call(path, 'POST', { id: '', action: 'command', time: '04:00' })).data.error, /Type the command/);
    // Set for the next minute, or the one after if this one is nearly over.
    const at = new Date(Date.now() + (new Date().getSeconds() > 45 ? 120000 : 60000));
    const time = `${String(at.getHours()).padStart(2, '0')}:${String(at.getMinutes()).padStart(2, '0')}`;
    const timed = await ok(path, 'POST', { id: '', action: 'command', command: '/say on time', time });
    const views = await ok(path);
    assert.equal(new Date(views[0].nextUtc).getMinutes(), at.getMinutes());
    const done = await until('the scheduled command', async () => (await ok(path)).find(v => v.schedule.id === timed.id && v.schedule.lastRunUtc), 150);
    assert.ok(done.schedule.lastOk, done.schedule.lastResult);
    assert.match(readFileSync(join(live, 'logs', 'latest.log'), 'utf8'), /ran: say on time/);

    const backup = await ok(path, 'POST', { id: '', action: 'backup', time: '03:00' });
    await ok(`${path}/${backup.id}/run`, 'POST');
    const b = await until('the scheduled backup', async () => (await ok(path)).find(v => v.schedule.id === backup.id && v.schedule.lastRunUtc), 60);
    assert.ok(b.schedule.lastOk, b.schedule.lastResult);
    assert.ok((await ok(`/servers/${a}/backups`)).backups.some(x => x.kind === 'auto'));

    const restart = await ok(path, 'POST', { id: '', action: 'restart', time: '05:00', warnMinutes: 0 });
    const before = (await status(a)).startedUtc;
    await ok(`${path}/${restart.id}/run`, 'POST');
    await until('the scheduled restart', async () => { const s = await status(a); return s.state === 'running' && s.startedUtc !== before; }, 60);
    await until('its result', async () => (await ok(path)).find(v => v.schedule.id === restart.id && v.schedule.lastOk));
    for (const v of await ok(path)) await ok(`${path}/${v.schedule.id}`, 'DELETE');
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

  const fresh = { name: 'Creative', memoryMb: 512, version: '26.2', gameMode: 'creative', difficulty: 'easy', whitelist: true, acceptEula: true };
  const making = async () => {
    const text = await (async () => {
      const stop = new AbortController();
      const r = await fetch(`${base}/api/events`, { signal: stop.signal });
      let text = '';
      for await (const chunk of r.body.pipeThrough(new TextDecoderStream())) {
        text += chunk;
        const m = text.match(/event: creation\ndata: (.*)\n\n/);
        if (m) { stop.abort(); return m[1]; }
      }
    })();
    return JSON.parse(text);
  };
  const made = () => until('the new server', async () => { const c = await making(); return c?.done && c; }, 60);
  const settingsOf = folder => Object.fromEntries(readFileSync(join(folder, 'server.properties'), 'utf8').split(/\r?\n/).filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));

  await step('a fresh Paper server is made, and starts', async () => {
    const v = await ok('/new-server/versions');
    assert.deepEqual(v, { recommended: '26.2', versions: ['26.2', '26.1.2'] });
    const suggested = await ok('/new-server');
    // Windows can spell the same temporary folder two ways, so compare where the paths lead.
    assert.equal(realpathSync.native(dirname(suggested.folderStart)), realpathSync.native(root));
    assert.ok(suggested.folderStart.endsWith('MinecraftServer-'));
    const folder = join(root, 'MinecraftServer-Creative');
    const refused = async (change, message) => assert.match((await call('/new-server', 'POST', { ...fresh, folder, ...change })).data.error, message);
    await refused({ acceptEula: false }, /EULA/);
    await refused({ name: 'live' }, /already a server called/);
    await refused({ folder: join(live, 'new') }, /inside the folder of Live/);
    await refused({ folder: root }, /already has something in it/);
    await refused({ folder: 'here' }, /full folder path/);
    await refused({ gameMode: 'x\nop=1' }, /game mode/);
    assert.ok(!existsSync(folder));

    await ok('/new-server', 'POST', { ...fresh, folder, name: 'Créative' });
    const c = await made();
    assert.equal(c.problem, null);
    const s = settingsOf(folder);
    assert.deepEqual([s['server-port'], s['rcon.port'], s.gamemode, s['white-list'], s.motd], [String(suggested.ports.game), String(suggested.ports.rcon), 'creative', 'true', 'Cr\\u00E9ative']);
    assert.match(s['rcon.password'], /^[A-Za-z0-9]{24}$/);
    assert.ok(existsSync(join(folder, 'paper-26.2-140.jar')), 'the newest stable build');
    await ok(`/servers/${c.serverId}/start`, 'POST');
    assert.equal((await until('its players', async () => { const x = await status(c.serverId); return x.online === 2 && x; })).rconConnected, true);
    await ok(`/servers/${c.serverId}/stop`, 'POST');
    await state(c.serverId, 'stopped');
    await ok(`/servers/${c.serverId}`, 'DELETE');
    await ok('/new-server', 'DELETE');
    assert.equal(await making(), null);
  });

  await step('a damaged or cancelled download leaves nothing behind', async () => {
    const folder = join(root, 'MinecraftServer-Broken');
    await ok('/new-server', 'POST', { ...fresh, name: 'Broken', folder, version: '26.1.2' });
    assert.match((await made()).problem, /damaged on the way/);
    await ok('/new-server', 'POST', { ...fresh, name: 'Broken', folder, version: '26.3' });
    assert.match((await made()).problem, /no stable build/);
    let release;
    hold = { promise: new Promise(r => { release = r; }) };
    await ok('/new-server', 'POST', { ...fresh, name: 'Broken', folder });
    await until('the download', async () => (await making()).percent > 0);
    assert.match((await call('/new-server', 'POST', { ...fresh, name: 'Two', folder: folder + '2' })).data.error, /being made/);
    await ok('/new-server', 'DELETE');
    assert.match((await made()).problem, /Cancelled/);
    release();
    hold = null;
    assert.deepEqual(readdirSync(root).filter(f => f.startsWith('MinecraftServer-Broken')), []);
    assert.equal((await ok('/servers')).length, 2);
  });

  await step('a running server is copied, with its own ports and password', async () => {
    mkdirSync(join(live, 'plugins', 'voicechat'), { recursive: true });
    writeFileSync(join(live, 'plugins', 'voicechat', 'voicechat-server.properties'), '# voice\nport=24454\ncodec=VOIP\n');
    mkdirSync(join(live, 'tools'), { recursive: true });
    writeFileSync(join(live, 'tools', 'token.txt'), 'secret');
    writeFileSync(join(live, 'start.bat'), 'cd C:\\MinecraftServer');
    mkdirSync(join(live, 'other-world'));
    writeFileSync(join(live, 'other-world', 'level.dat'), 'x');
    const folder = join(root, 'Copy of Live');
    await ok('/new-server', 'POST', { name: 'Copy', folder, memoryMb: 512, from: a, worlds: true });
    const c = await made();
    assert.equal(c.problem, null);
    assert.ok(existsSync(join(folder, 'other-world', 'level.dat')) && existsSync(join(folder, 'main')));
    for (const left of ['tools', 'start.bat', 'backups', 'logs', join('plugins', '_old'), join('main', 'session.lock'), 'server.properties.bak'])
      assert.ok(!existsSync(join(folder, left)), left);
    assert.ok(c.notes.some(n => /start\.bat, tools/.test(n)), JSON.stringify(c.notes));
    const [was, is] = [settingsOf(live), settingsOf(folder)];
    for (const key of ['server-port', 'rcon.port', 'rcon.password']) assert.notEqual(is[key], was[key], key);
    assert.equal(is['level-name'], 'main');
    assert.match(readFileSync(join(folder, 'plugins', 'voicechat', 'voicechat-server.properties'), 'utf8'), /^# voice\nport=2445[5-9]\ncodec=VOIP\n$/);
    assert.deepEqual(ran().filter(x => x.startsWith('save-o')).slice(-2), ['save-off', 'save-on']);
    assert.equal((await status(a)).state, 'running');
    await ok(`/servers/${c.serverId}/start`, 'POST');
    await state(c.serverId, 'running');
    await ok(`/servers/${c.serverId}/stop`, 'POST');
    await state(c.serverId, 'stopped');
    await ok(`/servers/${c.serverId}`, 'DELETE');

    await ok('/new-server', 'POST', { name: 'No worlds', folder: folder + ' 2', memoryMb: 512, from: b, worlds: false });
    assert.equal((await made()).problem, null);
    assert.ok(!existsSync(join(folder + ' 2', 'main')));
    await ok(`/servers/${(await making()).serverId}`, 'DELETE');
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
  // A server can refuse to stop for a moment, such as during a backup, so keep asking for a while.
  for (let i = 0; i < 20; i++) {
    const running = ((await call('/servers').catch(() => ({ data: [] }))).data ?? []).filter(s => s.state !== 'stopped');
    if (!running.length) break;
    for (const s of running) await call(`/servers/${s.id}/stop`, 'POST').catch(() => {});
    await sleep(1000);
  }
} finally {
  if (!keep) {
    external?.kill();
    panel?.kill();
    paper?.close();
    paper?.closeAllConnections();
    await sleep(1500);
    try { rmSync(root, { recursive: true, force: true, maxRetries: 5 }); } catch { console.log(`Left behind: ${root}`); }
  }
}
