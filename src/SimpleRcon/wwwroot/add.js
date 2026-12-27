import { el, api, run, toast, withBrowse, field, check, memoryInput, setText } from './lib.js';

const modes = [['new', 'New server'], ['copy', 'Copy a server'], ['folder', 'Add a folder']];
const select = options => el('select', {}, options.map(([value, text]) => el('option', { value }, text)));

/** Adds a server: a fresh one, a copy of one in the panel, or one that is already on this PC. */
export function addServer({ servers, open, mode, from }) {
  let creation = null;
  const megabytes = input => Math.round(input.value * 1024);

  // ------------------------------------------------------------ boxes shared by the three forms

  const name = el('input', { type: 'text', required: true, maxlength: '40', placeholder: 'Creative' });
  const place = el('input', { type: 'text', required: true, spellcheck: 'false' });
  const existing = el('input', { type: 'text', required: true, spellcheck: 'false', placeholder: 'C:\\MinecraftServer' });
  const memory = memoryInput(4096);
  const placeBox = withBrowse(place, 'folder', 'Choose an empty folder for the server');
  const existingBox = withBrowse(existing, 'folder', 'Choose the server folder');

  // The folder follows the name until it is changed by hand.
  let folderStart = null;
  let suggested = '';
  const suggest = () => {
    if (folderStart === null || place.value !== suggested) return;
    const ending = name.value.trim().replace(/[^\p{L}\p{N}_-]+/gu, '-').replace(/^-+|-+$/g, '');
    place.value = suggested = ending && folderStart + ending;
  };
  name.addEventListener('input', suggest);

  const ports = el('small');
  const loadDefaults = () => api('/new-server').then(d => {
    folderStart = d.folderStart;
    place.placeholder = `${folderStart}Creative`;
    setText(ports, `Players will connect on port ${d.ports.game}, the next one that is free. RCON is set up for you with its own password.`);
    suggest();
  }).catch(e => toast(e.message, true));

  // ------------------------------------------------------------ a fresh server

  const version = select([['', 'Loading…']]);
  version.required = true;
  let versionsAsked = false;
  const versionProblem = el('p', { class: 'notice bad', role: 'alert', hidden: true });
  function loadVersions() {
    if (versionsAsked) return;
    versionsAsked = true;
    versionProblem.hidden = true;
    api('/new-server/versions').then(v => {
      version.replaceChildren(...v.versions.map(x => el('option', { value: x }, x === v.recommended ? `${x} (newest)` : x)));
    }).catch(e => {
      versionsAsked = false;
      version.replaceChildren(el('option', { value: '' }, 'Not available'));
      versionProblem.replaceChildren(`${e.message} `, el('button', { type: 'button', class: 'quiet', onclick: loadVersions }, 'Try again'));
      versionProblem.hidden = false;
    });
  }
  const gameMode = select([['survival', 'Survival'], ['creative', 'Creative'], ['adventure', 'Adventure']]);
  const difficulty = select([['peaceful', 'Peaceful'], ['easy', 'Easy'], ['normal', 'Normal'], ['hard', 'Hard']]);
  difficulty.value = 'normal';
  const whitelist = el('input', { type: 'checkbox', checked: true });
  const eula = el('input', { type: 'checkbox', required: true });

  // ------------------------------------------------------------ a copy

  const source = select([]);
  const worlds = el('input', { type: 'checkbox', checked: true });
  const sourceNote = el('small');
  source.addEventListener('change', () => {
    const s = servers().find(x => x.id === source.value);
    if (s) memory.value = String(s.memoryMb / 1024);
    describeSource();
  });
  function describeSource() {
    const s = servers().find(x => x.id === source.value);
    setText(sourceNote, !s ? '' : s.state === 'stopped' ? `${s.name} is offline, so everything is copied.`
      : `${s.name} is on. Players can stay, and saving pauses while its files are copied. Files it has locked, such as permissions, are left out. Stop it first to copy everything.`);
  }

  // ------------------------------------------------------------ the forms

  const submit = el('button', { type: 'submit', class: 'primary' });
  const fields = el('div', { class: 'form' });
  const start = body => api('/new-server', { method: 'POST', body: { name: name.value, folder: place.value, memoryMb: megabytes(memory), ...body } });
  const actions = {
    new: () => start({ version: version.value, gameMode: gameMode.value, difficulty: difficulty.value, whitelist: whitelist.checked, acceptEula: eula.checked }),
    copy: () => start({ from: source.value, worlds: worlds.checked }),
    folder: async () => open(await api('/servers', { method: 'POST', body: { name: name.value, folder: existing.value, memoryMb: megabytes(memory) } })),
  };
  const form = el('form', { class: 'form', onsubmit: e => { e.preventDefault(); run(submit, actions[mode]); } }, fields, el('div', {}, submit));

  const placeField = () => field('Folder', 'A new folder is made for it. If you choose one with Browse, it has to be empty.', place);
  const memoryField = () => field('Memory', 'Leave enough for Windows and your other servers.', memory, 'GB');
  const contents = {
    new: () => [
      el('p', { class: 'hint' }, 'Downloads Paper and sets up a server that is ready to start.'),
      versionProblem,
      field('Name', null, name), field('Minecraft version', null, version), placeField(), memoryField(),
      el('div', { class: 'pair' }, field('Game mode', null, gameMode), field('Difficulty', null, difficulty)),
      check('Only let people on the whitelist join', 'Add yourself on the Players page once the server is online.', whitelist),
      check('I accept the Minecraft EULA', null, eula),
      el('p', { class: 'hint' }, 'These are Mojang\'s rules for running a server. ', el('a', { href: 'https://aka.ms/MinecraftEULA', target: '_blank', rel: 'noreferrer' }, 'Read the EULA')),
      ports,
    ],
    copy: () => servers().length === 0 ? [el('p', { class: 'hint' }, 'There is no server to copy yet. Make a new one or add a folder first.')] : [
      el('p', { class: 'hint' }, 'Makes a second server with the same plugins, settings, whitelist and operators. The original stays as it is.'),
      sourceField(), field('Name', null, name), placeField(), memoryField(),
      check('Copy the worlds too', 'Without them the copy starts with new worlds. That is quicker and takes less space.', worlds),
      ports,
    ],
    folder: () => [
      el('p', { class: 'hint' }, 'Adds a server that is already on this PC. Nothing in its folder changes.'),
      field('Name', null, name), field('Server folder', 'The folder with server.properties in it.', existing), memoryField(),
    ],
  };
  function sourceField() {
    const row = field('Copy from', null, source);
    row.append(sourceNote);
    return row;
  }

  const choice = el('div', { class: 'choice', role: 'group', 'aria-label': 'How to add a server' },
    modes.map(([key, label]) => el('button', { type: 'button', onclick: () => { location.hash = `#/add/${key}`; } }, label)));

  function choose(next, id) {
    mode = contents[next] ? next : 'new';
    [...choice.children].forEach((b, i) => b.setAttribute('aria-pressed', String(modes[i][0] === mode)));
    if (mode === 'new') loadVersions();
    if (mode === 'copy') {
      const wanted = id ?? source.value;
      source.replaceChildren(...servers().map(s => el('option', { value: s.id }, s.name)));
      if (servers().some(s => s.id === wanted)) source.value = wanted;
      source.dispatchEvent(new Event('change'));
    }
    fields.replaceChildren(...contents[mode]());
    submit.textContent = { new: 'Create server', copy: 'Copy server', folder: 'Add server' }[mode];
    submit.hidden = mode === 'copy' && servers().length === 0;
  }

  // ------------------------------------------------------------ while one is made, and afterwards

  const phase = el('span');
  const bar = el('progress', { max: '100' });
  const cancel = el('button', { type: 'button', onclick: () => run(cancel, clear) }, 'Cancel');
  const clear = () => api('/new-server', { method: 'DELETE' });
  const working = el('div', { class: 'job' }, phase, bar, el('div', {}, cancel));
  const title = el('h2');
  const progress = el('section', { class: 'making' }, title, working);

  function finished(c) {
    const go = el('button', {
      type: 'button', class: 'primary',
      onclick: () => run(go, async () => { const added = (await api('/servers')).find(s => s.id === c.serverId); await clear(); if (added) open(added); }),
    }, `Open ${c.name}`);
    const again = el('button', { type: 'button', onclick: () => run(again, async () => { name.value = place.value = suggested = ''; await clear(); }) }, 'Add another');
    return el('section', { class: 'making' }, el('h2', {}, `${c.name} is ready`),
      el('ul', { class: 'notes' }, c.notes.map(n => el('li', {}, n))),
      el('div', { class: 'buttons' }, go, again));
  }
  const page = el('div', { class: 'adding' });
  const failure = el('p', { class: 'notice bad', role: 'alert' });
  let shown = null;

  function draw() {
    const now = !creation ? 'form' : !creation.done ? 'working' : creation.ok ? 'done' : 'failed';
    const key = `${now}:${creation?.id}`;
    if (creation && !creation.done) {
      setText(phase, `${creation.phase}${creation.percent != null ? `, ${creation.percent}%` : '…'}`);
      if (creation.percent != null) bar.value = creation.percent; else bar.removeAttribute('value');
    }
    if (key === shown) return;
    shown = key;
    if (now === 'working') {
      setText(title, `${creation.copy ? 'Copying to' : 'Creating'} ${creation.name}`);
      page.replaceChildren(progress);
    } else if (now === 'done') page.replaceChildren(finished(creation));
    // What was typed is still there, so it can be put right and tried again.
    else {
      loadDefaults();
      if (creation) setText(failure, creation.problem);
      page.replaceChildren(choice, ...(creation ? [failure] : []), form);
    }
  }

  choose(mode, from);
  draw();
  return { node: [el('h1', {}, 'Add a server'), page], choose, update(c) { creation = c; draw(); describeSource(); } };
}
