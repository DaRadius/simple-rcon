import { $, el, api, run, toast, confirm, setText, stateNames } from './lib.js';
import { overview } from './overview.js';
import { consolePage } from './console.js';
import { files } from './files.js';
import { players } from './players.js';
import { scenes } from './scenes.js';
import { plugins } from './plugins.js';
import { backups } from './backups.js';
import { schedules } from './schedules.js';
import { settings } from './settings.js';
import { addServer } from './add.js';

const pages = {
  overview: [() => 'Overview', overview],
  console: [() => 'Console', consolePage],
  players: [() => 'Players', players],
  scenes: [() => 'Scenes', scenes],
  plugins: [s => (s.addonKind === 'mods' ? 'Mods' : 'Plugins'), plugins],
  files: [() => 'Files', files],
  backups: [() => 'Backups', backups],
  schedules: [() => 'Schedules', schedules],
  settings: [() => 'Settings', settings],
};

let servers = null;
let creation = null; // The server being made, or the last one that was.
let creationKnown = false;
let current = null; // { id, name, path, hash, view } for the open page
let events = null;
let streamFor;

const find = id => servers?.find(s => s.id === id);
const link = (id, page = 'overview') => `#/${id}/${page}`;

// ---------------------------------------------------------------- header, with the controls on every page

const header = (() => {
  const title = el('h1', { class: 'name' });
  const dot = el('span', { class: 'dot' });
  const state = el('span');
  const post = (button, action) => run(button, () => api(`/servers/${current.id}/${action}`, { method: 'POST' }));
  const playersWarning = s => s.online ? `${s.online} ${s.online === 1 ? 'player' : 'players'} will be disconnected.` : 'Nobody is online.';

  const start = el('button', { type: 'button', class: 'primary', onclick: () => post(start, 'start').then(refresh) }, 'Start');
  const save = el('button', { type: 'button', title: 'Saves the worlds and players now', onclick: async () => { if (await post(save, 'save')) toast('World saved'); } }, 'Save now');
  const restart = el('button', {
    type: 'button', onclick: async () => {
      const s = find(current.id);
      if (await confirm(`Restart ${s.name}?`, `${playersWarning(s)} It usually takes about a minute.`, 'Restart')) post(restart, 'restart').then(refresh);
    },
  }, 'Restart');
  const stop = el('button', {
    type: 'button', class: 'danger', onclick: async () => {
      const s = find(current.id);
      if (await confirm(`Stop ${s.name}?`, `${playersWarning(s)} The world is saved, and the server stays off until you start it.`, 'Stop', { hold: true })) post(stop, 'stop').then(refresh);
    },
  }, 'Stop');
  const force = el('button', {
    type: 'button', class: 'danger', onclick: async () => {
      const s = find(current.id);
      if (await confirm(`Force ${s.name} to stop?`, 'It has not stopped by itself. Anything since the last world save will be lost.', 'Force stop', { hold: true })) post(force, 'force-stop').then(refresh);
    },
  }, 'Force stop');
  const node = [el('div', { class: 'title' }, title, el('div', { class: 'state' }, dot, state)), el('div', { class: 'buttons' }, start, save, restart, stop, force)];

  function refresh() { const s = current && find(current.id); if (s) update(s); }
  function update(s) {
    setText(title, s.name);
    dot.className = `dot ${s.state}`;
    setText(state, stateNames[s.state]);
    start.hidden = s.state !== 'stopped';
    save.hidden = restart.hidden = stop.hidden = s.state === 'stopped';
    for (const b of [save, restart, stop]) b.disabled = s.state !== 'running';
    force.hidden = !s.canForceStop;
    const problem = !s.folderExists ? `The server folder was not found: ${s.folder}` : s.problem ?? s.rconProblem;
    $('problem').hidden = !problem;
    setText($('problem'), problem ?? '');
  }
  return { node, update };
})();

// ---------------------------------------------------------------- sidebar

const switcher = $('switch');
const switchList = $('switch-list');

function openSwitcher(open) {
  switchList.hidden = !open;
  switcher.setAttribute('aria-expanded', String(open));
}
switcher.addEventListener('click', () => openSwitcher(switchList.hidden));
document.addEventListener('click', e => { if (!e.target.closest('.switcher')) openSwitcher(false); });
document.addEventListener('keydown', e => {
  if (e.key === 'Escape' && !switchList.hidden) { openSwitcher(false); switcher.focus(); }
});

let drawnSidebar = '';
function drawSidebar() {
  const key = JSON.stringify([current?.id, current?.name, servers.map(s => [s.id, s.name, s.state, s.addonKind, s.waitingForRestart])]);
  if (key === drawnSidebar) return;
  drawnSidebar = key;
  const s = find(current?.id);
  const dot = server => el('span', { class: `dot ${server.state}`, role: 'img', 'aria-label': stateNames[server.state] });
  switcher.replaceChildren(...(s ? [dot(s), el('span', { class: 'name' }, s.name)] : [el('span', {}, 'Choose a server')]));
  switchList.replaceChildren(
    ...servers.map(server => el('a', { href: link(server.id, s ? current.name : 'overview') }, dot(server), el('span', { class: 'name' }, server.name))),
    el('a', { href: '#/add', class: 'add' }, '+ Add server'));
  $('nav').replaceChildren(...(s ? Object.entries(pages).map(([name, [label]]) =>
    el('a', { href: link(s.id, name), 'aria-current': name === current.name ? 'page' : null }, label(s),
      name === 'plugins' && s.waitingForRestart > 0 && el('span', { class: 'count', title: 'Changes that need a restart' }, s.waitingForRestart))) : []));
}

// ---------------------------------------------------------------- pages

function show() {
  if (!servers) return;
  const [, id, name, rest] = location.hash.split('/');
  const unsaved = location.hash !== current?.hash && current?.view.unsaved?.();
  if (unsaved) { leave(unsaved); return; }
  const s = find(id);
  if (!s && id !== 'add') {
    let last = null;
    try { last = localStorage.getItem('server'); } catch { /* Not essential. */ }
    const next = find(last) ?? servers[0];
    location.replace(next ? link(next.id) : '#/add');
    return;
  }
  openSwitcher(false);
  const page = s ? (pages[name] ? name : 'overview') : 'add';
  let path = '';
  try { path = decodeURIComponent(rest ?? ''); } catch { /* A damaged link opens the top folder. */ }
  if (current?.id === id && current.name === page) {
    if (current.path !== path) current.view.go?.(path);
    if (!s && location.hash !== current.hash) current.view.choose(name, rest);
    Object.assign(current, { path, hash: location.hash });
    return;
  }

  current?.view.close?.();
  const view = s
    ? pages[page][1](s, { path, reload: () => { servers = servers.filter(x => x.id !== s.id); location.hash = ''; show(); } })
    : addServer({
      servers: () => servers, mode: name, from: rest,
      open: added => { if (!find(added.id)) servers = [...servers, added]; location.hash = link(added.id); },
    });
  current = { id, name: page, path, hash: location.hash, view };
  $('page').replaceChildren(...view.node);
  $('header').replaceChildren(...(s ? header.node : []));
  document.title = s ? `${s.name} – ${pages[page][0](s)}` : 'Add a server';
  if (s) { try { localStorage.setItem('server', s.id); } catch { /* Not essential. */ } }
  else $('problem').hidden = true;
  update();
  listen(s && page === 'console' ? s.id : '');
}

/** Stays on the page until the person decides what happens to their changes. */
async function leave(name) {
  const next = location.hash;
  history.replaceState(null, '', current.hash);
  if (!await confirm('Leave without saving?', `Your changes to ${name} will be lost.`, 'Leave without saving')) return;
  current.hash = next;
  current.view.unsaved = null;
  current.path = null;
  if (location.hash === next) show(); else location.hash = next;
}
window.addEventListener('beforeunload', e => { if (current?.view.unsaved?.()) e.preventDefault(); });

/** Says once, on any page, what a restart did to the plugins. */
const told = new Set();
function tellReports() {
  for (const { id, name, jobResult: r } of servers) {
    if (!r || told.has(`${id}:job:${r.id}`)) continue;
    told.add(`${id}:job:${r.id}`);
    if (Date.now() - r.id < 60000) toast(`${name}: ${r.text}`, !r.ok, 8000);
  }
  for (const { id, name, addonReport: report } of servers) {
    if (!report || told.has(`${id}:${report.id}`)) continue;
    told.add(`${id}:${report.id}`);
    if (Date.now() - report.id > 60000) continue; // Old news after opening the page later.
    const bad = report.items.filter(i => !i.ok);
    const good = report.items.filter(i => i.ok);
    for (const item of bad) toast(`${name}: ${item.text}`, true);
    if (good.length) toast(good.length <= 2 ? `${name}: ${good.map(i => i.text).join('. ')}` : `${name}: ${good.length} plugin changes are in place`, false, 8000);
  }
}

/** The add page shows the result itself. Anywhere else, say it once. */
function tellCreation() {
  if (!creation?.done || told.has(`new:${creation.id}`)) return;
  told.add(`new:${creation.id}`);
  if (current?.id === 'add' || Date.now() - creation.id > 3600000) return;
  toast(creation.ok ? `${creation.name} is ready. Choose + Add server to see its details.` : `${creation.name}: ${creation.problem}`, !creation.ok, 8000);
}

function update() {
  drawSidebar();
  const s = find(current.id);
  if (!s) { current.view.update(creation); return; }
  header.update(s);
  current.view.update(s);
}

// ---------------------------------------------------------------- live updates

function listen(id) {
  if (events && streamFor === id && events.readyState !== EventSource.CLOSED && !id) return;
  events?.close();
  streamFor = id;
  const source = events = new EventSource('/api/events' + (id ? `?server=${encodeURIComponent(id)}` : ''));
  source.addEventListener('open', () => { $('offline').hidden = true; });
  source.addEventListener('error', () => {
    $('offline').hidden = false;
    if (source.readyState === EventSource.CLOSED) setTimeout(() => { if (events === source) { events = null; listen(id); } }, 2000);
  });
  source.addEventListener('status', e => {
    const first = servers === null;
    servers = JSON.parse(e.data);
    tellReports();
    if (first || (current && current.id !== 'add' && !find(current.id))) show();
    if (current) update();
  });
  source.addEventListener('creation', e => {
    const first = !creationKnown;
    creationKnown = true;
    creation = JSON.parse(e.data);
    // One that finished before this page was opened is old news.
    if (creation?.done && first) told.add(`new:${creation.id}`);
    tellCreation();
    if (current?.id === 'add') current.view.update(creation);
  });
  source.addEventListener('log', e => current?.view.onLog?.(JSON.parse(e.data)));
}

// A file dropped beside a drop zone would otherwise open in place of the panel.
for (const type of ['dragover', 'drop']) window.addEventListener(type, e => e.preventDefault());

window.addEventListener('hashchange', show);
api('/about').then(about => setText($('version'), `Version ${about.version}`)).catch(() => {});
listen('');
