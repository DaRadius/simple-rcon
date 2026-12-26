import { el, api, run, toast, confirm, ask, setText } from './lib.js';

export function players(server) {
  const path = `/servers/${server.id}/players`;
  let status = server;
  let data = null;

  const act = (action, body) => api(`${path}/${action}`, { method: 'POST', body: body ?? {} }).then(r => toast(r.text));

  /** A button that asks first if it has to, does its job, and shows the result. */
  function button(label, action, extra = {}) {
    const b = el('button', { type: 'button', class: 'quiet', disabled: status.state !== 'running', ...extra, onclick: async () => { await run(b, action); load(); } }, label);
    return b;
  }

  const makeOp = name => async () => {
    if (await confirm(`Make ${name} an operator?`, 'Operators can use every command, including stopping the server and making others operators. Only do this for people you trust completely.', 'Make operator'))
      await act('op', { name });
  };
  const deop = name => () => act('deop', { name });
  const kick = name => async () => {
    const v = await ask({
      title: `Kick ${name}?`, text: 'They can join again straight away, unless you also take them off the whitelist.',
      fields: [{ name: 'reason', label: 'Reason', placeholder: 'Optional. They will see this', maxlength: '200' }], yes: 'Kick', danger: true,
    });
    if (v) await act('kick', { name, reason: v.reason });
  };
  const removeFromWhitelist = name => async () => {
    if (await confirm(`Take ${name} off the whitelist?`, 'They will not be able to join while the whitelist is on.', 'Remove')) await act('whitelist-remove', { name });
  };

  function addForm(label, submit) {
    const input = el('input', { type: 'text', 'aria-label': label, placeholder: 'Minecraft name', maxlength: '17', required: true, spellcheck: 'false', autocomplete: 'off' });
    const add = el('button', { type: 'submit' }, 'Add');
    const form = el('form', {
      class: 'add-player',
      onsubmit: async e => {
        e.preventDefault();
        const name = input.value.trim();
        if (await run(add, () => submit(name))) input.value = '';
        load();
      },
    }, input, add);
    return { form, enable: on => { input.disabled = add.disabled = !on; } };
  }

  const offline = el('p', { class: 'notice' }, 'The server is offline. Start it to change these lists.');
  const onlineTitle = el('h2');
  const online = el('ul', { class: 'rows' });
  const nobody = el('p', { class: 'hint' });
  const whitelistState = el('span');
  const whitelistSwitch = el('button', {
    type: 'button', class: 'quiet',
    onclick: async () => {
      if (data.whitelistOn && !await confirm('Turn off the whitelist?', 'Anyone who has the address will be able to join.', 'Turn off')) return;
      await run(whitelistSwitch, () => act(data.whitelistOn ? 'whitelist-off' : 'whitelist-on'));
      load();
    },
  });
  const whitelist = el('ul', { class: 'rows' });
  const addToWhitelist = addForm('Name to add to the whitelist', name => act('whitelist-add', { name }));
  const ops = el('ul', { class: 'rows' });
  const addOp = addForm('Name to make an operator', name => makeOp(name)());

  const row = (name, badge, ...buttons) => el('li', {}, el('div', { class: 'grow' }, el('strong', {}, name), badge && el('span', { class: 'badge' }, badge)), ...buttons);

  function draw() {
    const running = status.state === 'running';
    offline.hidden = running;
    setText(onlineTitle, `Online (${data.online.length})`);
    nobody.hidden = data.online.length > 0;
    setText(nobody, running ? 'Nobody is online.' : 'The server is offline.');
    online.replaceChildren(...data.online.map(p => row(p.name, p.op && 'Operator',
      !p.whitelisted && button('Whitelist', () => act('whitelist-add', { name: p.name }), { 'aria-label': `Add ${p.name} to the whitelist` }),
      button('Kick', kick(p.name), { class: 'quiet danger', 'aria-label': `Kick ${p.name}` }))));

    setText(whitelistState, data.whitelistOn ? 'On. Only these players can join.' : 'Off. Anyone can join.');
    setText(whitelistSwitch, data.whitelistOn ? 'Turn off' : 'Turn on');
    whitelistSwitch.disabled = !running;
    whitelist.replaceChildren(...data.whitelist.map(n => row(n, null,
      button('Remove', removeFromWhitelist(n), { class: 'quiet danger', 'aria-label': `Take ${n} off the whitelist` }))));
    ops.replaceChildren(...data.ops.map(n => row(n, null, button('Remove', deop(n), { class: 'quiet danger', 'aria-label': `Stop ${n} being an operator` }))));
    addToWhitelist.enable(running);
    addOp.enable(running);
  }

  const load = () => api(path).then(d => { data = d; draw(); }).catch(e => toast(e.message, true));
  let seen = null;

  return {
    node: [
      offline,
      el('section', {}, onlineTitle, online, nobody),
      el('div', { class: 'two' },
        el('section', {}, el('h2', {}, 'Whitelist'), el('p', { class: 'folder-line hint' }, whitelistState, whitelistSwitch), addToWhitelist.form, whitelist),
        el('section', {}, el('h2', {}, 'Operators'), el('p', { class: 'folder-line hint' }, 'They can use every command.'), addOp.form, ops)),
    ],
    update(s) {
      status = s;
      const key = `${s.state}:${s.players.join()}`;
      if (key !== seen) { seen = key; load(); }
    },
  };
}
