import { el, api, setText, gb, duration, when, stateNames } from './lib.js';

const MINUTES = 60;

/** The server says nothing when it saves by itself, so only saves the panel knows about get a time. */
function saves(s) {
  const every = Math.round(s.autosaveMinutes * 10) / 10;
  const auto = s.autosaveMinutes === null ? 'Automatic'
    : every === 0 ? 'Automatic saving is off' : `Automatic, every ${every === 1 ? 'minute' : `${every} minutes`} while running`;
  return s.savedUtc ? `${auto}. Last known save: ${when(s.savedUtc)}` : auto;
}

export function overview(server) {
  const now = el('span', { class: 'ticks-now' });
  const unit = el('span', { class: 'ticks-unit' });
  const more = el('span', { class: 'ticks-more' });
  const strip = el('div', { class: 'strip', role: 'img', 'aria-label': 'TPS over the last hour' });
  const scale = el('span');
  const blocks = Array.from({ length: MINUTES }, () => el('i'));
  strip.append(...blocks);

  const facts = {};
  const list = el('dl', { class: 'facts' });
  for (const [key, label] of [['players', 'Players'], ['cpu', 'CPU'], ['memory', 'Memory'], ['up', 'Running for'], ['saves', 'World saves'], ['backup', 'Last backup'],
    ['address', 'Address on this PC'], ['rcon', 'RCON'], ['voice', 'Voice chat port'], ['jar', 'Server jar'], ['folder', 'Folder']]) {
    facts[key] = el('dd');
    list.append(el('dt', {}, label), facts[key]);
  }
  const players = el('ul', { class: 'players' });
  const nobody = el('p', { class: 'hint' });

  const node = [
    el('section', { class: 'ticks' },
      el('div', { class: 'ticks-head' }, now, unit, more),
      strip,
      el('div', { class: 'strip-scale' }, el('span', {}, '1 hour ago'), scale, el('span', {}, 'Now'))),
    el('div', { class: 'columns' },
      el('section', {}, el('h2', {}, 'Server'), list),
      el('section', {}, el('h2', {}, 'Online now'), players, nobody)),
  ];

  let shownNames = null;
  function update(s) {
    const running = s.state === 'running';
    setText(now, running && s.tps ? s.tps[0].toFixed(1) : stateNames[s.state]);
    setText(unit, !running ? 'TPS shows here while the server is running'
      : s.tps ? 'ticks per second (20 is full speed)' : 'TPS is not available');
    setText(more, running && s.tps ? `${s.tps[1].toFixed(1)} over 5 min, ${s.tps[2].toFixed(1)} over 15 min` : '');

    setText(facts.players, running ? `${s.online} of ${s.maxPlayers}` : '–');
    setText(facts.cpu, s.cpu === null ? '–' : `${Math.round(s.cpu)}% of this PC`);
    setText(facts.memory, s.memory === null ? '–' : `${gb(s.memory)} reserved (set to ${(s.memoryMb / 1024).toFixed(1)} GB)`);
    setText(facts.up, s.startedUtc ? duration(Date.now() - new Date(s.startedUtc)) : '–');
    setText(facts.saves, saves(s));
    setText(facts.backup, s.lastBackup ? when(s.lastBackup.timeUtc) : 'None found');
    facts.backup.title = s.lastBackup?.name ?? '';
    setText(facts.address, `localhost:${s.gamePort}`);
    setText(facts.rcon, !s.rconEnabled ? 'Off. Turn it on in Settings' : `Port ${s.rconPort}${s.rconConnected ? ', connected' : ''}`);
    setText(facts.voice, s.voicePort ?? 'None');
    setText(facts.jar, s.jar ?? 'Not found');
    setText(facts.folder, s.folder);

    const names = [...s.players].sort((a, b) => a.localeCompare(b));
    if (names.join() !== shownNames) {
      shownNames = names.join();
      players.replaceChildren(...names.map(n => el('li', {}, n)));
      nobody.hidden = names.length > 0;
    }
    setText(nobody, running ? 'Nobody is online.' : 'Start the server to see who joins.');
  }

  function draw(samples) {
    const end = Date.now();
    blocks.forEach((block, i) => {
      const from = end - (MINUTES - i) * 60000;
      const mine = samples.filter(s => s.time > from && s.time <= from + 60000);
      const ticking = mine.filter(s => s.tps !== null);
      const average = (items, key) => items.reduce((sum, s) => sum + s[key], 0) / items.length;
      const tps = ticking.length ? average(ticking, 'tps') : null;
      block.className = tps === null ? '' : tps >= 19 ? 'ok' : tps >= 15 ? 'slow' : 'poor';
      block.style.setProperty('--level', tps === null ? '0%' : `${Math.max(6, tps / 20 * 100)}%`);
      const time = new Date(from + 60000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
      const text = tps === null ? `${time}: not running`
        : `${time}: ${tps.toFixed(1)} TPS, ${Math.round(average(ticking, 'cpu'))}% CPU, ${gb(average(ticking, 'memory'))}, ${Math.max(...ticking.map(s => s.players))} online`;
      block.onmouseenter = () => setText(scale, text);
      block.onmouseleave = () => setText(scale, '');
    });
  }

  const load = () => api(`/servers/${server.id}/history`).then(draw).catch(() => {});
  load();
  const timer = setInterval(load, 5000);
  return { node, update, close: () => clearInterval(timer) };
}
