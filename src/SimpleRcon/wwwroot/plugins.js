import { el, api, upload, run, toast, confirm, setText, size, when, dropZone } from './lib.js';

export function plugins(server) {
  let kind = server.addonKind;
  let running = false;
  const one = () => (kind === 'mods' ? 'mod' : 'plugin');
  const path = `/servers/${server.id}/plugins`;

  const zone = dropZone({
    title: () => `Drop ${one()} .jar files here`,
    accept: '.jar',
    onfiles: async files => {
      for (const file of files) {
        zone.busy(`Installing ${file.name}…`);
        try {
          const r = await upload(`${path}?file=${encodeURIComponent(file.name)}`, file);
          const name = [r.name, r.version].filter(Boolean).join(' ');
          toast(!r.replaced ? `Installed ${name}`
            : r.waiting ? `${name} will replace ${r.oldVersion ?? 'the old version'} when the server restarts`
              : `Updated ${r.name} from ${r.oldVersion ?? 'the old version'} to ${r.version ?? 'the new one'}`);
        } catch (e) { toast(e.message, true); }
      }
      zone.busy(null);
      await load();
    },
  });

  const waitingTitle = el('h2');
  const waitingText = el('p', { class: 'hint' });
  const waitingList = el('ul', { class: 'rows' });
  const waiting = el('section', { class: 'waiting', hidden: true }, waitingTitle, waitingText, waitingList);
  const report = el('section', { class: 'report', hidden: true }, el('h2', {}, 'Changed at the last start'), el('ul', { class: 'rows' }));
  const title = el('h2');
  const list = el('ul', { class: 'rows' });
  const empty = el('p', { class: 'hint', hidden: true });
  const oldList = el('ul', { class: 'rows' });
  const old = el('details', { hidden: true }, el('summary', {}, 'Older and removed versions'),
    el('p', { class: 'hint' }, 'Replaced and removed files are kept in the _old folder, so you can put one back.'), oldList);

  const row = (name, version, text, ...buttons) => el('li', {},
    el('div', { class: 'grow' }, el('div', {}, el('strong', {}, name), version && el('span', { class: 'version-tag' }, version)), text && el('small', {}, text)),
    ...buttons);

  function button(label, action, extra = {}) {
    const b = el('button', { type: 'button', ...extra, onclick: async () => { if (await run(b, action) !== false) await load(); } }, label);
    return b;
  }

  async function remove(p) {
    const text = running
      ? `It stays active until the server restarts. The file then moves to _old, and its settings folder is left alone.`
      : `The file moves to _old, so you can put it back. Its settings folder is left alone.`;
    if (!await confirm(`Remove ${p.name}?`, text, `Remove ${one()}`)) return;
    const r = await api(`${path}?file=${encodeURIComponent(p.file)}`, { method: 'DELETE' });
    toast(r.waiting ? `${p.name} will be removed when the server restarts` : `Removed ${p.name}`);
  }

  function draw(data) {
    ({ kind, running } = data);
    zone.refresh();
    const changes = data.changes.map(c => row(c.name, null,
      c.newFile ? `Update from ${c.oldVersion ?? 'the old version'} to ${c.newVersion ?? 'the new one'}` : `Remove${c.oldVersion ? ` ${c.oldVersion}` : ''}`,
      button('Cancel', () => api(`${path}/changes/${c.id}`, { method: 'DELETE' }))));
    const added = data.added.map(name => row(name, null, 'New'));
    const count = changes.length + added.length;
    waiting.hidden = count === 0;
    setText(waitingTitle, `${count} ${count === 1 ? 'change needs' : 'changes need'} a restart`);
    setText(waitingText, running ? 'Press Restart when it suits your players.' : 'These are made the next time the server starts.');
    waitingList.replaceChildren(...changes, ...added);

    setText(title, `Installed ${kind} (${data.installed.length})`);
    empty.hidden = data.installed.length > 0;
    setText(empty, `No ${kind} yet. Drop a .jar file above to install one.`);
    list.replaceChildren(...data.installed.map(p => row(p.name, p.version,
      p.duplicate ? `Installed twice (${p.file}). Remove one of them, because the server can only load one.`
        : p.waiting === 'remove' ? 'Will be removed at the next restart'
          : p.waiting === 'update' ? 'Will be updated at the next restart'
            : p.description,
      p.waiting !== 'remove' && button('Remove', () => remove(p), { class: 'quiet', 'aria-label': `Remove ${p.name}` }))));

    old.hidden = data.old.length === 0;
    oldList.replaceChildren(...data.old.map(p => row(p.name, p.version, `${p.file}, ${size(p.size)}, from ${when(p.modifiedUtc)}`,
      button('Put back', async () => {
        const r = await api(`${path}/restore?file=${encodeURIComponent(p.file)}`, { method: 'POST' });
        toast(r.waiting ? `${r.name} ${r.version ?? ''} comes back when the server restarts` : `${r.name} ${r.version ?? ''} is back`);
      }, { class: 'quiet' }))));
  }

  const load = () => api(path).then(draw).catch(e => toast(e.message, true));

  let seen = null;
  function update(s) {
    report.hidden = !s.addonReport;
    if (s.addonReport && report.dataset.id !== String(s.addonReport.id)) {
      report.dataset.id = s.addonReport.id;
      report.classList.toggle('bad', s.addonReport.items.some(i => !i.ok));
      report.lastChild.replaceChildren(...s.addonReport.items.map(i => el('li', {}, el('div', { class: 'grow' }, i.text))));
    }
    const key = `${s.state}:${s.waitingForRestart}:${s.startedUtc}`;
    if (key !== seen) { seen = key; load(); }
  }

  return { node: [zone.node, waiting, report, el('section', {}, title, empty, list), old], update };
}
