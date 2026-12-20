import { el, api, run, toast, confirm, withBrowse } from './lib.js';

function field(label, hint, input, unit) {
  input.id = 'f-' + label.toLowerCase().replaceAll(' ', '-');
  // A box that sits inside something, such as a Browse button, brings that along.
  const control = unit ? el('div', { class: 'with-unit' }, input, unit) : input.parentElement ?? input;
  return el('div', { class: 'field' }, el('label', { for: input.id }, label), control, hint && el('small', {}, hint));
}

function check(label, hint, input) {
  input.id = 'f-' + label.toLowerCase().replaceAll(' ', '-');
  return el('div', { class: 'check' }, input, el('label', { for: input.id }, label, el('small', {}, hint)));
}

const memoryInput = mb => el('input', { type: 'number', min: '0.5', max: '256', step: '0.5', required: true, value: String(mb / 1024) });

export function settings(server, { reload }) {
  const name = el('input', { type: 'text', required: true, maxlength: '40', value: server.name });
  const memory = memoryInput(server.memoryMb);
  const java = el('input', { type: 'text', spellcheck: 'false', value: server.javaPath ?? '', placeholder: 'Found automatically' });
  const autoStart = el('input', { type: 'checkbox', checked: server.autoStart });
  const restart = el('input', { type: 'checkbox', checked: server.restartAfterCrash });
  const save = el('button', { type: 'submit', class: 'primary' }, 'Save changes');

  const form = el('form', {
    class: 'form',
    onsubmit: async e => {
      e.preventDefault();
      if (await run(save, () => api(`/servers/${server.id}`, {
        method: 'PUT',
        body: {
          name: name.value, memoryMb: Math.round(memory.value * 1024), javaPath: java.value,
          autoStart: autoStart.checked, restartAfterCrash: restart.checked,
        },
      }))) toast('Changes saved');
    },
  },
  field('Name', null, name),
  field('Memory', 'Used the next time the server starts. Leave enough for Windows and your other servers.', memory, 'GB'),
  (withBrowse(java, 'java', 'Choose java.exe'), field('Java path', 'Leave this empty to use the Java that suits the server jar. Or choose java.exe in a Java folder, such as C:\\Program Files\\Eclipse Adoptium\\jdk-25\\bin.', java)),
  check('Start with the panel', 'Starts this server when Simple RCON opens.', autoStart),
  check('Start again after a crash', 'Only if it ran for at least a minute, so a broken server does not keep restarting.', restart),
  el('div', {}, save));

  const rconButton = el('button', {
    type: 'button',
    onclick: async () => {
      if (await run(rconButton, () => api(`/servers/${server.id}/set-up-rcon`, { method: 'POST' }))) toast('RCON is set up. Start the server to use it.');
    },
  }, 'Set up RCON');
  const rcon = el('section', { class: 'section' }, el('h2', {}, 'RCON is off'),
    el('p', {}, 'The panel needs RCON to send commands and stop the server. This turns it on in server.properties with a new random password, and keeps the old file as server.properties.bak. Stop the server first.'),
    rconButton);

  const remove = el('button', {
    type: 'button', class: 'danger',
    onclick: async () => {
      if (!await confirm(`Remove ${server.name}?`, 'This only takes it off the list. The server folder, its worlds and a running server are left alone.', 'Remove server', { hold: true })) return;
      if (await run(remove, () => api(`/servers/${server.id}`, { method: 'DELETE' }))) { toast('Server removed from the panel'); reload(); }
    },
  }, 'Remove server');

  return {
    node: [form, rcon, el('section', { class: 'section' }, el('h2', {}, 'Remove from the panel'),
      el('p', {}, 'Takes this server off the list. Nothing in its folder is deleted.'), remove)],
    update: s => { rcon.hidden = s.rconEnabled; },
  };
}

export function addServer({ open }) {
  const name = el('input', { type: 'text', required: true, maxlength: '40', placeholder: 'Survival' });
  const folder = el('input', { type: 'text', required: true, spellcheck: 'false', placeholder: 'C:\\MinecraftServer' });
  const memory = memoryInput(4096);
  const add = el('button', { type: 'submit', class: 'primary' }, 'Add server');
  const form = el('form', {
    class: 'form',
    onsubmit: e => {
      e.preventDefault();
      run(add, async () => open(await api('/servers', {
        method: 'POST', body: { name: name.value, folder: folder.value, memoryMb: Math.round(memory.value * 1024) },
      })));
    },
  },
  el('h1', {}, 'Add a server'),
  el('p', { class: 'hint' }, 'Add a server that is already on this PC. Nothing in its folder changes.'),
  field('Name', null, name),
  (withBrowse(folder, 'folder', 'Choose the server folder'), field('Server folder', 'The folder with server.properties in it.', folder)),
  field('Memory', null, memory, 'GB'),
  el('div', {}, add));
  return { node: [form], update() {} };
}
