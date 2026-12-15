import { el, api, setText, toast } from './lib.js';

const MAX_LINES = 3000;
const filters = {
  all: ['Everything', () => true],
  problems: ['Warnings and errors', l => l.kind === 'warn' || l.kind === 'error'],
  chat: ['Chat and players', l => l.kind === 'chat' || l.kind === 'join'],
};

export function consolePage(server) {
  let lines = [];
  let filter = 'all';
  let sticking = true; // Follow new lines, until the person scrolls up to read.

  const log = el('div', { class: 'log', role: 'log', 'aria-label': 'Server log', tabindex: '0' });
  const latest = el('button', { type: 'button', class: 'latest', hidden: true, onclick: () => { sticking = true; follow(); } }, 'Go to latest');
  const search = el('input', { type: 'search', placeholder: 'Search the log', 'aria-label': 'Search the log', oninput: redraw });
  const choice = el('div', { class: 'choice', role: 'group', 'aria-label': 'Show' },
    Object.entries(filters).map(([key, [label]]) => el('button', {
      type: 'button', 'aria-pressed': String(key === filter),
      onclick: e => {
        filter = key;
        for (const b of choice.children) b.setAttribute('aria-pressed', String(b === e.target));
        redraw();
      },
    }, label)));
  const copy = el('button', {
    type: 'button',
    onclick: async () => {
      const shown = lines.filter(visible);
      try {
        await navigator.clipboard.writeText(shown.map(l => l.text).join('\n'));
        toast(`Copied ${shown.length} lines. Check for player IP addresses before you share them.`);
      } catch { toast('The browser did not allow copying.', true); }
    },
  }, 'Copy log');

  const input = el('input', {
    type: 'text', 'aria-label': 'Command', autocomplete: 'off', spellcheck: 'false', maxlength: '1400',
  });
  const send = el('button', { type: 'submit', class: 'primary' }, 'Send');
  const entry = el('form', { class: 'entry', onsubmit: submit }, input, send);

  log.addEventListener('scroll', () => {
    sticking = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
    latest.hidden = sticking;
  });

  const visible = line => filters[filter][1](line) && line.text.toLowerCase().includes(search.value.trim().toLowerCase());
  const draw = line => el('div', { class: line.kind }, line.text || ' ');
  function follow() { if (sticking) log.scrollTop = log.scrollHeight; }

  function redraw() {
    log.replaceChildren(...lines.filter(visible).map(draw));
    sticking = true;
    follow();
  }

  function onLog({ reset, lines: added }) {
    if (reset) { lines = added; redraw(); return; }
    lines.push(...added);
    log.append(...added.filter(visible).map(draw));
    if (lines.length > MAX_LINES) lines = lines.slice(-MAX_LINES);
    // Trimming while someone reads further up would move the text under them.
    if (sticking) while (log.childElementCount > MAX_LINES) log.firstElementChild.remove();
    follow();
  }

  // Command history, kept in this browser for each server.
  const key = `history:${server.id}`;
  let history = [];
  try { history = JSON.parse(localStorage.getItem(key)) ?? []; } catch { /* Start empty. */ }
  let at = history.length;
  let draft = '';
  input.addEventListener('keydown', e => {
    if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
    e.preventDefault();
    if (at === history.length) draft = input.value;
    at = Math.min(history.length, Math.max(0, at + (e.key === 'ArrowUp' ? -1 : 1)));
    input.value = at === history.length ? draft : history[at];
    input.setSelectionRange(input.value.length, input.value.length);
  });

  async function submit(e) {
    e.preventDefault();
    const command = input.value.trim();
    if (!command || send.disabled) return;
    if (history.at(-1) !== command) history = [...history, command].slice(-100);
    try { localStorage.setItem(key, JSON.stringify(history)); } catch { /* Not essential. */ }
    at = history.length;
    input.value = '';
    sticking = true;
    try { await api(`/servers/${server.id}/command`, { method: 'POST', body: { command } }); }
    catch (problem) {
      toast(problem.message, true);
      if (!input.value) input.value = command;
    }
  }

  function update(s) {
    const ready = s.state === 'running';
    input.disabled = send.disabled = !ready;
    const hint = ready ? 'Type a command and press Enter' : s.state === 'stopped' ? 'Start the server to send commands' : 'Commands are available when the server is running';
    if (input.placeholder !== hint) input.placeholder = hint;
  }

  return {
    node: [el('div', { class: 'tools' }, choice, copy, search), el('div', { class: 'console' }, log, latest, entry)],
    update, onLog,
  };
}
