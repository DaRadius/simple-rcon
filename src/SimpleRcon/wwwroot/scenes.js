import { el, api, run, toast, confirm, ask, setText, when } from './lib.js';

const controls = [
  ['Time', [['morning', 'Morning'], ['noon', 'Noon'], ['sunset', 'Sunset'], ['midnight', 'Midnight'], ['lock-time', 'Lock time'], ['unlock-time', 'Unlock time']]],
  ['Weather', [['clear', 'Clear'], ['rain', 'Rain'], ['thunder', 'Thunder'], ['lock-weather', 'Lock weather'], ['unlock-weather', 'Unlock weather']]],
  ['World and chat', [['freeze-world', 'Freeze world'], ['unfreeze-world', 'Unfreeze world'], ['clear-chat', 'Clear chat']]],
];
const forCast = [['freeze-cast', 'Freeze'], ['unfreeze-cast', 'Unfreeze'], ['hide-tags', 'Hide name tags'], ['show-tags', 'Show name tags']];

export function scenes(server) {
  const base = `/servers/${server.id}`;
  const q = encodeURIComponent;
  let status = server;
  let cast = [];
  let asked = 0; // Ignores an answer that a newer one has overtaken.
  let complained = false;

  const live = []; // Buttons that only work while the server is online.
  function action(name, label) {
    const b = el('button', {
      type: 'button',
      onclick: async () => {
        await run(b, async () => toast((await api(`${base}/scene/${name}`, { method: 'POST' })).text));
        if (forCast.some(([n]) => n === name)) load();
      },
    }, label);
    live.push(b);
    return b;
  }

  const offline = el('p', { class: 'notice' }, 'The server is offline. Start it to use these.');
  const chips = el('div', { class: 'chips', role: 'group', 'aria-label': 'Who is in the cast' });
  const nobody = el('p', { class: 'hint' }, 'Nobody is online. Players show here when they join.');
  const setCast = (names, inCast) => api(`${base}/scene/cast`, { method: 'PUT', body: { names, inCast } });
  const everyone = el('button', { type: 'button', class: 'quiet', onclick: () => run(everyone, () => setCast(cast.filter(c => !c.inCast).map(c => c.name), true)).then(load) }, 'Add everyone');
  const noone = el('button', { type: 'button', class: 'quiet', onclick: () => run(noone, () => setCast(cast.filter(c => c.inCast).map(c => c.name), false)).then(load) }, 'Remove everyone');

  const save = el('button', { type: 'button', class: 'primary', onclick: () => run(save, saveSpots).then(load) }, 'Save spots…');
  live.push(save);
  const spots = el('ul', { class: 'rows' });
  const noSpots = el('p', { class: 'hint' }, 'No saved spots yet.');

  async function saveSpots() {
    const time = new Date().toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }).replace(':', '');
    const v = await ask({
      title: 'Save where everyone is standing', text: 'This saves the position, view, world and game mode of everyone online.',
      fields: [{ name: 'label', label: 'Name', value: `scene ${time}`, maxlength: '60', required: true }], yes: 'Save spots',
    });
    if (!v) return;
    const send = replace => api(`${base}/spots`, { method: 'POST', body: { label: v.label, replace } });
    let saved;
    try { saved = await send(false); }
    catch (e) {
      if (e.code !== 'exists') throw e;
      if (!await confirm('Replace these spots?', `${e.message} Saving replaces them.`, 'Replace')) return;
      saved = await send(true);
    }
    toast(saved.text);
  }

  function drawCast() {
    const running = status.state === 'running';
    nobody.hidden = cast.length > 0 || !running;
    chips.replaceChildren(...cast.map(c => {
      const chip = el('button', {
        type: 'button', class: 'chip', 'aria-pressed': String(c.inCast), disabled: !running,
        title: c.inCast ? `Remove ${c.name} from the cast` : `Add ${c.name} to the cast`,
        onclick: () => run(chip, () => setCast([c.name], !c.inCast)).then(load),
      }, c.name, c.frozen && el('small', {}, 'Frozen'));
      return chip;
    }));
    everyone.disabled = !running || cast.every(c => c.inCast);
    noone.disabled = !running || !cast.some(c => c.inCast);
  }

  function drawSpots(list) {
    noSpots.hidden = list.length > 0;
    spots.replaceChildren(...list.map(s => {
      const back = el('button', {
        type: 'button', class: 'quiet', disabled: status.state !== 'running', 'aria-label': `Put everyone back to ${s.label}`,
        onclick: () => run(back, async () => toast((await api(`${base}/spots/restore?file=${q(s.file)}`, { method: 'POST' })).text)),
      }, 'Put back');
      const remove = el('button', {
        type: 'button', class: 'quiet danger', 'aria-label': `Delete ${s.label}`,
        onclick: async () => {
          if (!await confirm('Delete these spots?', `${s.label} will be deleted for good.`, 'Delete spots', { hold: true })) return;
          if (await run(remove, () => api(`${base}/spots?file=${q(s.file)}`, { method: 'DELETE' }))) toast('Spots deleted');
          load();
        },
      }, 'Delete');
      return el('li', {}, el('div', { class: 'grow' }, el('strong', {}, s.label),
        el('small', {}, [s.savedUtc && when(s.savedUtc), s.players.join(', ')].filter(Boolean).join(': '))), back, remove);
    }));
  }

  async function load() {
    const mine = ++asked;
    try {
      const d = await api(`${base}/scene`);
      if (mine !== asked) return;
      cast = d.cast;
      complained = false;
      drawCast();
      drawSpots(d.spots);
    } catch (e) {
      if (!complained) toast(e.message, true); // Once, not every time it looks again.
      complained = true;
    }
  }
  const timer = setInterval(() => { if (status.state === 'running') load(); }, 10000);

  const group = ([title, items]) => el('section', {}, el('h2', {}, title), el('div', { class: 'buttons' }, items.map(([n, l]) => action(n, l))));
  let seen = null;

  return {
    node: [
      offline,
      el('section', {}, el('h2', {}, 'Cast'),
        el('p', { class: 'hint' }, 'Pick who is in the scene. The buttons below then work on all of them at once.'),
        chips, nobody,
        el('div', { class: 'buttons cast-all' }, everyone, noone),
        el('div', { class: 'buttons' }, forCast.map(([n, l]) => action(n, l))),
        el('p', { class: 'hint small' }, 'Freeze stops walking and jumping, but not looking around. Players stay frozen even after a restart, until you press Unfreeze while they are online.')),
      ...controls.map(group),
      el('section', {}, el('h2', {}, 'Saved spots'),
        el('p', { class: 'hint' }, 'Save where everyone stands before a take, then put them back for the next one.'),
        el('div', { class: 'buttons' }, save), noSpots, spots),
    ],
    update(s) {
      status = s;
      const running = s.state === 'running';
      offline.hidden = running;
      const key = `${s.state}:${s.players.join()}`;
      if (key === seen) return;
      seen = key;
      for (const b of live) b.disabled = !running;
      load();
    },
    close: () => clearInterval(timer),
  };
}
