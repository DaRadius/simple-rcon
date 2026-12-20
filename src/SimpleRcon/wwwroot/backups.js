import { el, api, run, toast, confirm, ask, setText, size, when, canBrowse } from './lib.js';

const groups = [
  ['archive', 'Archived', () => 'Kept until you delete them.'],
  ['manual', 'Made by you', () => 'Kept until you delete them.'],
  ['before-restore', 'Made before a restore', () => 'The server as it was just before a restore. Restore one of these to undo it.'],
  ['auto', 'Automatic', keep => `The newest ${keep} are kept, and older ones are deleted by themselves.`],
  ['other', 'Other zip files', () => 'Found in the backups folder.'],
];

export function backups(server) {
  const path = `/servers/${server.id}/backups`;
  const q = encodeURIComponent;
  let status = server;
  let data = null;
  let lastResult = server.jobResult?.id;

  const start = label => api(path + (label ? `?label=${q(label)}` : ''), { method: 'POST' });
  const now = el('button', { type: 'button', class: 'primary', onclick: () => run(now, () => start(null)) }, 'Back up now');
  const archive = el('button', {
    type: 'button',
    onclick: async () => {
      const v = await ask({
        title: 'Archive the server',
        text: 'An archive is kept until you delete it. Give it a name so you can find it later.',
        fields: [{ name: 'label', label: 'Name', placeholder: 'Before the finale', maxlength: '50', required: true }],
        yes: 'Archive',
      });
      if (v) run(archive, () => start(v.label));
    },
  }, 'Archive…');
  const intro = el('p', { class: 'hint' });
  const where = el('code');
  const setFolder = path => api(`${path_}/folder`, { method: 'PUT', body: { path } });
  const path_ = path;
  const change = el('button', {
    type: 'button', class: 'quiet',
    onclick: () => run(change, async () => {
      let chosen;
      if (await canBrowse()) ({ path: chosen } = await api('/browse', { method: 'POST', body: { kind: 'folder', title: 'Choose where to keep backups', start: data?.folder } }));
      else chosen = (await ask({ title: 'Where should backups go?', fields: [{ name: 'path', label: 'Folder', value: data?.folder, required: true }], yes: 'Use this folder' }))?.path;
      if (!chosen) return;
      await setFolder(chosen);
      toast('New backups will go to the chosen folder. The ones made before stay where they are, and are still listed here.');
      await load();
    }),
  }, 'Change…');
  const reset = el('button', {
    type: 'button', class: 'quiet',
    onclick: () => run(reset, async () => { await setFolder(null); toast('New backups will go to the server\'s backups folder.'); await load(); }),
  }, 'Use the default');
  const folderLine = el('p', { class: 'folder-line hint' }, el('span', {}, 'Saved in'), where, change, reset);
  const phase = el('span');
  const bar = el('progress', { max: '100' });
  const job = el('div', { class: 'job', role: 'status', hidden: true }, phase, bar);
  const list = el('div', { class: 'groups' });

  function row(b) {
    const title = b.label ?? when(b.timeUtc);
    const restore = el('button', { type: 'button', class: 'quiet', 'aria-label': `Restore ${title}`, onclick: () => putBack(b, restore) }, 'Restore');
    const remove = el('button', {
      type: 'button', class: 'quiet danger', 'aria-label': `Delete ${title}`,
      onclick: async () => {
        if (!await confirm('Delete this backup?', `${b.name} will be deleted for good.`, 'Delete backup', { hold: true })) return;
        if (await run(remove, () => api(`${path}?name=${q(b.name)}`, { method: 'DELETE' }))) { toast('Backup deleted'); load(); }
      },
    }, 'Delete');
    return el('li', {},
      el('div', { class: 'grow' }, el('strong', {}, title), el('small', {}, [b.label && when(b.timeUtc), size(b.size)].filter(Boolean).join(', '))),
      restore,
      el('a', { class: 'button quiet', href: `/api${path}/download?name=${q(b.name)}`, download: b.name, 'aria-label': `Download ${title}` }, 'Download'),
      remove);
  }

  async function putBack(b, button) {
    if (status.state !== 'stopped') {
      toast('Stop the server first. A backup can only be restored while the server is offline.', true);
      return;
    }
    const v = await ask({
      title: `Restore ${b.label ?? `the backup from ${when(b.timeUtc)}`}?`,
      text: 'The server as it is now is backed up first, so you can undo this.',
      fields: [
        { name: 'worlds', type: 'checkbox', value: true, label: 'The world', hint: 'Replaces the world, with its Nether and End.' },
        { name: 'settings', type: 'checkbox', value: false, label: 'Plugin settings',
          hint: 'Puts back plugin settings, the whitelist and ops. Plugin versions, permissions and server.properties stay as they are.' },
      ],
      yes: 'Restore', danger: true,
    });
    if (!v) return;
    if (!v.worlds && !v.settings) { toast('Choose what to restore.', true); return; }
    run(button, () => api(`${path}/restore?name=${q(b.name)}&worlds=${v.worlds}&settings=${v.settings}`, { method: 'POST' }));
  }

  function draw() {
    const found = groups.map(([kind, title, hint]) => {
      const items = data.backups.filter(b => b.kind === kind);
      return items.length > 0 && el('section', {}, el('h2', {}, `${title} (${items.length})`), el('p', { class: 'hint' }, hint(data.keep)), el('ul', { class: 'rows' }, items.map(row)));
    }).filter(Boolean);
    list.replaceChildren(...(found.length ? found : [el('p', { class: 'hint' }, 'No backups yet. Back up now makes the first one.')]));
    drawIntro();
  }

  function drawIntro() {
    setText(where, data?.folder ?? '');
    reset.hidden = data?.isDefault ?? true;
    const free = data?.free != null ? ` ${size(data.free)} is free where they are saved.` : '';
    setText(intro, (status.state === 'running'
      ? 'Players stay online. Saving pauses while the files are copied.'
      : status.state === 'stopped' ? 'The server is offline, so its files are copied as they are.'
        : 'Wait until the server is online or offline.') + free);
  }

  const load = () => api(path).then(d => { data = d; draw(); }).catch(e => toast(e.message, true));
  load();

  return {
    node: [el('div', { class: 'tools' }, now, archive), intro, folderLine, job, list],
    update(s) {
      status = s;
      const busy = Boolean(s.job) || s.state === 'starting' || s.state === 'stopping';
      now.disabled = archive.disabled = busy;
      job.hidden = !s.job;
      if (s.job) {
        setText(phase, `${s.job.phase}${s.job.percent != null ? `, ${s.job.percent}%` : ''}`);
        if (s.job.percent != null) bar.value = s.job.percent; else bar.removeAttribute('value');
      }
      if (s.jobResult?.id !== lastResult) { lastResult = s.jobResult?.id; load(); }
      if (data) drawIntro();
    },
  };
}
