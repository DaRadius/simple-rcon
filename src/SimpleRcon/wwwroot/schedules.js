import { el, api, run, toast, confirm, setText, when } from './lib.js';

const days = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const week = [1, 2, 3, 4, 5, 6, 0]; // Shown from Monday.

function describe(s) {
  const what = s.action === 'restart' ? 'Restart' : s.action === 'backup' ? 'Back up' : `Run ${s.command}`;
  const on = s.days.length ? `on ${s.days.map(d => days[d].slice(0, 3)).join(', ')}` : 'every day';
  const time = s.everyHours ? `every ${s.everyHours === 1 ? 'hour' : `${s.everyHours} hours`} from ${s.time}, ${on}` : `${on} at ${s.time}`;
  const warn = s.action === 'restart' && s.warnMinutes ? `, warning players ${s.warnMinutes} ${s.warnMinutes === 1 ? 'minute' : 'minutes'} before` : '';
  return `${what} ${time}${warn}`;
}

export function schedules(server) {
  const path = `/servers/${server.id}/schedules`;
  let editing = null;

  const list = el('ul', { class: 'rows' });
  const empty = el('p', { class: 'hint' }, 'No schedules yet. Add one below.');

  // ---------------------------------------------------------------- the form
  const field = (label, control, hint) => {
    control.id ||= `s-${label.toLowerCase().replaceAll(' ', '-')}`;
    return el('div', { class: 'field' }, el('label', { for: control.id }, label), control, hint && el('small', {}, hint));
  };
  const action = el('select', {}, el('option', { value: 'restart' }, 'Restart the server'), el('option', { value: 'backup' }, 'Back up'), el('option', { value: 'command' }, 'Run a command'));
  const command = el('input', { type: 'text', spellcheck: 'false', autocomplete: 'off', maxlength: '1400', placeholder: 'say Remember to vote!' });
  const often = el('select', {}, el('option', { value: 'daily' }, 'Every day'), el('option', { value: 'days' }, 'On chosen days'), el('option', { value: 'hours' }, 'Every few hours'));
  const dayBoxes = week.map(d => el('input', { type: 'checkbox', id: `s-day-${d}`, value: String(d) }));
  const dayPicker = el('fieldset', { class: 'days' }, el('legend', {}, 'Days'),
    week.map((d, i) => el('label', { for: `s-day-${d}` }, dayBoxes[i], days[d].slice(0, 3))));
  const hours = el('input', { type: 'number', min: '1', max: '23', value: '6' });
  const time = el('input', { type: 'time', value: '04:00', required: true });
  const warn = el('input', { type: 'number', min: '0', max: '30', value: '5' });
  const hint = el('p', { class: 'hint' });
  const save = el('button', { type: 'submit', class: 'primary' }, 'Add schedule');
  const cancel = el('button', { type: 'button', hidden: true, onclick: () => fill(null) }, 'Cancel');
  const heading = el('h2', {}, 'Add a schedule');

  const commandRow = field('Command', command);
  const hoursRow = field('Every', el('div', { class: 'with-unit' }, hours, 'hours'));
  hours.id = 's-every';
  hoursRow.querySelector('label').htmlFor = 's-every';
  const timeLabel = el('label', { for: 's-time' }, 'At');
  time.id = 's-time';
  const timeRow = el('div', { class: 'field' }, timeLabel, time);
  const warnRow = field('Warn players', el('div', { class: 'with-unit' }, warn, 'minutes before'), 'Messages in chat count down to the restart. Use 0 for no warning.');
  warn.id = 's-warn-players';
  warnRow.querySelector('label').htmlFor = 's-warn-players';

  function shape() {
    commandRow.hidden = action.value !== 'command';
    warnRow.hidden = action.value !== 'restart';
    dayPicker.hidden = often.value !== 'days';
    hoursRow.hidden = often.value !== 'hours';
    setText(timeLabel, often.value === 'hours' ? 'Starting at' : 'At');
    setText(hint, action.value === 'backup'
      ? 'Skipped while the server is offline, or if nobody has played since the last one. The newest 48 automatic backups are kept.'
      : action.value === 'restart' ? 'Skipped if the server is offline.' : 'Skipped if the server is offline. The reply shows under the schedule.');
  }
  action.addEventListener('change', shape);
  often.addEventListener('change', shape);

  function fill(s) {
    editing = s;
    action.value = s?.action ?? 'restart';
    command.value = s?.command ?? '';
    often.value = !s ? 'daily' : s.everyHours ? 'hours' : s.days.length ? 'days' : 'daily';
    dayBoxes.forEach(b => { b.checked = s?.days.includes(Number(b.value)) ?? false; });
    hours.value = String(s?.everyHours ?? 6);
    time.value = s?.time ?? '04:00';
    warn.value = String(s?.warnMinutes ?? 5);
    setText(heading, s ? 'Change the schedule' : 'Add a schedule');
    setText(save, s ? 'Save changes' : 'Add schedule');
    cancel.hidden = !s;
    shape();
    if (s) form.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  const form = el('form', {
    class: 'form',
    onsubmit: async e => {
      e.preventDefault();
      const chosen = dayBoxes.filter(b => b.checked).map(b => Number(b.value));
      if (often.value === 'days' && !chosen.length) { toast('Choose at least one day.', true); return; }
      const body = {
        ...(editing ?? {}), id: editing?.id ?? '', action: action.value, command: command.value, time: time.value,
        everyHours: often.value === 'hours' ? Number(hours.value) : null,
        days: often.value === 'days' ? chosen : [], warnMinutes: Number(warn.value) || 0,
      };
      if (await run(save, () => api(path, { method: 'POST', body }))) {
        toast(editing ? 'Schedule saved' : 'Schedule added');
        fill(null);
        load();
      }
    },
  }, heading, field('What', action), commandRow, field('How often', often), dayPicker, hoursRow, timeRow, warnRow, hint, el('div', { class: 'buttons' }, save, cancel));

  // ---------------------------------------------------------------- the list
  function row({ schedule: s, nextUtc, running }) {
    const act = (label, action, extra = {}) => {
      const b = el('button', { type: 'button', class: 'quiet', ...extra, onclick: async () => { if (await run(b, action) !== false) load(); } }, label);
      return b;
    };
    const next = running ? 'Running now' : !s.enabled ? 'Paused' : nextUtc ? `Next: ${when(nextUtc)}` : 'Not due in the next week';
    return el('li', { class: s.enabled ? '' : 'paused' },
      el('div', { class: 'grow' }, el('strong', {}, describe(s)), el('small', {}, next),
        s.lastRunUtc && el('small', { class: s.lastOk ? '' : 'bad' }, `Last run ${when(s.lastRunUtc)}: ${s.lastResult}`)),
      act('Run now', async () => {
        const text = s.action === 'restart'
          ? (s.warnMinutes ? `Players are warned in chat first, and the restart happens in ${s.warnMinutes} ${s.warnMinutes === 1 ? 'minute' : 'minutes'}.` : 'Everyone online will be disconnected for about a minute.')
          : s.action === 'backup' ? 'This makes an automatic backup now.' : `This runs ${s.command} now.`;
        if (await confirm(`${describe(s).split(' every')[0].split(' on ')[0]} now?`, text, 'Run now'))
          await api(`${path}/${s.id}/run`, { method: 'POST' });
      }, { disabled: running }),
      act('Change', async () => fill(s)),
      act(s.enabled ? 'Pause' : 'Resume', () => api(path, { method: 'POST', body: { ...s, enabled: !s.enabled } })),
      act('Delete', async () => {
        if (await confirm('Delete this schedule?', describe(s), 'Delete schedule')) await api(`${path}/${s.id}`, { method: 'DELETE' });
      }));
  }

  function draw(items) {
    empty.hidden = items.length > 0;
    list.replaceChildren(...items.map(row));
  }

  const load = () => api(path).then(draw).catch(e => toast(e.message, true));
  load();
  const timer = setInterval(load, 10000);
  fill(null);

  return {
    node: [
      el('p', { class: 'hint' }, 'Times are in this PC\'s time zone. Schedules run while Simple RCON is open, so keep its window open.'),
      el('section', {}, el('h2', {}, 'Schedules'), empty, list),
      el('section', { class: 'section' }, form),
    ],
    update() {},
    close: () => clearInterval(timer),
  };
}
