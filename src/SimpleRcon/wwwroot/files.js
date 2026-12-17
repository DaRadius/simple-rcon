import { el, api, upload, run, toast, confirm, setText, size, when, dropZone } from './lib.js';

export function files(server, { path: first }) {
  const base = `/servers/${server.id}/files`;
  const q = encodeURIComponent;
  const href = path => `#/${server.id}/files${path ? `/${q(path)}` : ''}`;
  const download = path => `/api${base}/download?path=${q(path)}`;

  let path = first;
  let status = server;
  let asked = 0; // Ignores an answer that arrives after the person has moved on.
  let editor = null;

  const crumbs = el('nav', { class: 'crumbs', 'aria-label': 'Folder' });
  const body = el('div', { class: 'files' });

  function drawCrumbs() {
    const parts = path.split('/').filter(Boolean);
    crumbs.replaceChildren(...['', ...parts].flatMap((part, i) => {
      const name = i === 0 ? server.name : part;
      const last = i === parts.length;
      return [i > 0 && el('span', { 'aria-hidden': 'true' }, '/'),
        last ? el('span', { 'aria-current': 'page' }, name) : el('a', { href: href(parts.slice(0, i).join('/')) }, name)];
    }).filter(Boolean));
  }

  async function go(next) {
    path = next;
    editor = null;
    const mine = ++asked;
    drawCrumbs();
    try {
      const view = await api(`${base}?path=${q(path)}`);
      if (mine !== asked) return;
      if (view.type === 'folder') showFolder(view); else showFile(view);
    } catch (e) {
      if (mine === asked) body.replaceChildren(el('p', { class: 'notice bad' }, e.message), el('p', {}, el('a', { href: href('') }, 'Back to the server folder')));
    }
  }

  // ---------------------------------------------------------------- folder

  function showFolder(view) {
    const here = view.path;
    const inside = name => (here ? `${here}/${name}` : name);
    const zone = dropZone({
      title: () => `Drop files here to upload them to ${here || 'the server folder'}`,
      onfiles: async chosen => {
        let done = 0;
        for (const file of chosen) {
          zone.busy(`Uploading ${file.name} (${size(file.size)})…`);
          const send = replace => upload(`${base}?folder=${q(here)}&name=${q(file.name)}&replace=${replace}`, file);
          try {
            await send(false).catch(async e => {
              if (e.code !== 'exists') throw e;
              if (!await confirm(`Replace ${file.name}?`, `${e.message} The old one is kept as an earlier version.`, 'Replace file')) return Promise.reject(null);
              return send(true);
            });
            done++;
          } catch (e) { if (e) toast(e.message, true); }
        }
        if (done) toast(done === 1 ? 'Uploaded 1 file' : `Uploaded ${done} files`);
        if (path === here && !editor) go(here);
      },
    });

    const rows = view.entries.map(e => {
      const link = el('a', { class: 'grow', href: href(inside(e.name)) }, e.name);
      if (e.private) link.addEventListener('click', async event => {
        event.preventDefault();
        if (await confirm(`Open ${e.name}?`, 'This file probably holds a password or key. Check that you are not sharing or recording your screen.', 'Open file')) location.hash = href(inside(e.name));
      });
      return el('li', { class: e.isFolder ? 'folder' : 'file' }, link,
        el('span', { class: 'meta' }, e.isFolder ? '' : size(e.size)), el('span', { class: 'meta date' }, when(e.modifiedUtc)),
        e.isFolder ? el('span', { class: 'get' }) : el('a', { class: 'get', href: download(inside(e.name)), download: e.name, 'aria-label': `Download ${e.name}` }, 'Download'));
    });
    body.replaceChildren(...[
      rows.length ? el('ul', { class: 'rows filelist' }, rows) : el('p', { class: 'hint' }, 'This folder is empty.'),
      view.hidden > 0 && el('p', { class: 'hint' }, `${view.hidden} more files are not shown. Open the folder in File Explorer to see them all.`),
      zone.node,
    ].filter(Boolean));
  }

  // ---------------------------------------------------------------- file

  function showFile(view) {
    const name = view.path.split('/').at(-1);
    const get = el('a', { class: 'button', href: download(view.path), download: name }, 'Download');
    if (view.text === null) {
      body.replaceChildren(el('h2', {}, name), el('p', { class: 'hint' }, `${view.problem} (${size(view.size)})`), el('div', { class: 'buttons' }, get));
      return;
    }

    let saved = view.text;
    let version = view.version;
    const text = el('textarea', { spellcheck: 'false', autocomplete: 'off', autocapitalize: 'off', wrap: 'off', 'aria-label': `Contents of ${name}` });
    text.value = saved;
    const state = el('span', { class: 'hint', role: 'status' });
    const save = el('button', { type: 'button', class: 'primary', onclick: () => store(false) }, 'Save');
    const undo = el('button', { type: 'button', onclick: async () => {
      if (await confirm('Discard your changes?', `${name} goes back to how it was last saved.`, 'Discard changes')) { text.value = saved; changed(); }
    } }, 'Discard changes');
    const versions = el('select', { 'aria-label': 'Earlier versions' });
    const note = el('p', { class: 'hint' });

    const dirty = () => text.value !== saved;
    function changed() {
      save.disabled = undo.disabled = !dirty();
      setText(state, dirty() ? 'Not saved yet' : '');
    }
    text.addEventListener('input', changed);
    text.addEventListener('keydown', e => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); if (dirty()) store(false); }
    });

    async function store(overwrite) {
      const sending = text.value;
      save.disabled = true;
      try {
        const { warning } = await api(`${base}?path=${q(view.path)}`, { method: 'PUT', body: { text: sending, version, overwrite } });
        const fresh = await api(`${base}?path=${q(view.path)}`);
        version = fresh.version;
        saved = sending;
        toast(warning ?? `Saved ${name}`, Boolean(warning));
        loadVersions();
      } catch (e) {
        if (e.code === 'changed') {
          if (await confirm('Save over the newer file?', `${e.message} Saving replaces that version, which is kept under Earlier versions.`, 'Save mine')) return store(true);
        } else toast(e.message, true);
      }
      changed();
    }

    async function loadVersions() {
      const list = await api(`${base}/versions?path=${q(view.path)}`).catch(() => []);
      versions.hidden = list.length === 0;
      versions.replaceChildren(el('option', { value: '' }, 'Earlier versions'), ...list.map(c => el('option', { value: c.id }, `Before ${when(c.savedUtc)}`)));
    }
    versions.addEventListener('change', async () => {
      const id = versions.value;
      versions.value = '';
      if (!id) return;
      if (dirty() && !await confirm('Replace your changes?', 'You have changes that are not saved. Opening an earlier version replaces them.', 'Open earlier version')) return;
      await run(null, async () => {
        text.value = (await api(`${base}/version?path=${q(view.path)}&version=${q(id)}`)).text;
        changed();
        toast('Opened the earlier version. Press Save to bring it back.');
      });
    });

    editor = {
      dirty, name,
      update() {
        setText(note, status.state === 'stopped'
          ? 'The server reads this when it starts.'
          : 'The server is running, so most changes need a restart. Some plugins also write their settings when they stop, which can undo yours. To be safe, stop the server first.');
      },
    };
    editor.update();
    body.replaceChildren(
      el('div', { class: 'tools' }, save, undo, get, versions, state),
      ...(view.hidesSecrets ? [el('p', { class: 'hint' }, 'Passwords are hidden here and stay the same when you save. Type over one to change it.')] : []),
      text, note);
    changed();
    loadVersions();
  }

  go(path);
  return {
    node: [crumbs, body], go,
    update(s) { status = s; editor?.update(); },
    unsaved: () => (editor?.dirty() ? editor.name : null),
  };
}
