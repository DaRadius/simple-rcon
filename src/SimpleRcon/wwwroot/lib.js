// Small helpers shared by the pages.

/** Builds an element: el('button', { class: 'primary', onclick: fn }, 'Start'). Text is never treated as HTML. */
export function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) continue;
    if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
    else if (key in node && key !== 'list' && typeof value !== 'string') node[key] = value;
    else node.setAttribute(key, value === true ? '' : value);
  }
  node.append(...children.flat().filter(c => c !== null && c !== undefined && c !== false));
  return node;
}

export const $ = id => document.getElementById(id);

/** Sets text only when it changed, so selecting text on the page isn't interrupted. */
export function setText(node, text) {
  if (node.textContent !== String(text)) node.textContent = text;
}

/** Sends a file as it is, rather than as a form. */
export const upload = (path, file) => api(path, { method: 'POST', file });

export async function api(path, { method = 'GET', body, file } = {}) {
  let response;
  try {
    response = await fetch('/api' + path, {
      method,
      headers: { 'X-Simple-RCON': '1', ...(body && { 'Content-Type': 'application/json' }), ...(file && { 'Content-Type': 'application/octet-stream' }) },
      body: file ?? (body && JSON.stringify(body)),
    });
  } catch {
    throw new Error('The panel is not responding. Check that the Simple RCON window is still open.');
  }
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  if (!response.ok) throw Object.assign(new Error(data?.error ?? `The panel answered with an error (${response.status}).`), { code: data?.code });
  return data;
}

/**
 * A short message in the corner. The line along its bottom shows how long it stays. Pointing at it,
 * or moving into it with the keyboard, holds it until you move away, so there is time to read it.
 * Problems stay a little longer than good news.
 */
export function toast(text, bad = false, ms = bad ? 8000 : 5000) {
  const time = el('span', { class: 'time', 'aria-hidden': 'true' });
  time.style.animationDuration = `${ms}ms`;
  const note = el('p', { class: bad ? 'bad' : '', role: bad ? 'alert' : null },
    el('span', {}, text), el('button', { type: 'button' }, 'Close'), time);
  // The line running out is what removes it, so holding the line holds the message.
  time.addEventListener('animationend', () => leave(note));
  note.querySelector('button').onclick = () => leave(note);
  $('toasts').append(note);
  if (!calm()) note.animate([{ opacity: 0, transform: 'translateX(24px)' }, { opacity: 1, transform: 'none' }], { duration: 200, easing: 'ease-out' });
  const showing = [...$('toasts').querySelectorAll('p:not(.leaving)')];
  for (const old of showing.slice(0, -3)) leave(old);
}

const calm = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

/** Fades a message out and closes the gap it leaves, so the others slide into place. */
function leave(note) {
  if (note.classList.contains('leaving')) return;
  note.classList.add('leaving');
  const fade = note.animate(calm() ? [{ opacity: 1 }, { opacity: 0 }] : [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateX(24px)' }],
    { duration: calm() ? 120 : 200, easing: 'ease-in', fill: 'forwards' });
  fade.finished
    .then(() => calm() ? null : note.animate(
      [{ height: `${note.offsetHeight}px` }, { height: '0px', marginTop: '-8px', paddingTop: '0px', paddingBottom: '0px', borderWidth: '0px' }],
      { duration: 160, easing: 'ease-out', fill: 'forwards' }).finished)
    .catch(() => {})
    .finally(() => note.remove());
}

/** Runs an action with its button disabled, and shows any problem. Returns true if it worked. */
export async function run(button, action) {
  if (button) button.disabled = true;
  try { await action(); return true; }
  catch (e) { toast(e.message, true); return false; }
  finally { if (button) button.disabled = false; }
}

const HOLD_MS = 1000;

/**
 * Asks before doing something. With hold, the button has to be held down (mouse, touch, Space or
 * Enter) while it fills, so a stray click can't stop a server or delete something.
 */
export function confirm(title, text, yes, { hold = false } = {}) {
  const dialog = $('confirm');
  const button = $('confirm-yes');
  const hint = $('confirm-hint');
  $('confirm-title').textContent = title;
  $('confirm-text').textContent = text;
  button.textContent = hold ? `Hold to ${yes.charAt(0).toLowerCase()}${yes.slice(1)}` : yes;
  button.classList.toggle('hold', hold);
  button.style.setProperty('--fill', '0%');
  hint.hidden = true;

  let progress = 0;
  let frame = 0;
  let pressed = false;
  const show = () => button.style.setProperty('--fill', `${progress * 100}%`);

  function press(e) {
    if (e.type === 'keydown' && (e.repeat || (e.key !== ' ' && e.key !== 'Enter'))) return;
    e.preventDefault();
    if (e.pointerId !== undefined) button.setPointerCapture(e.pointerId);
    pressed = true;
    hint.hidden = true;
    cancelAnimationFrame(frame);
    const start = performance.now() - progress * HOLD_MS;
    const fill = now => {
      progress = Math.min(1, (now - start) / HOLD_MS);
      show();
      if (progress >= 1) dialog.close('yes');
      else frame = requestAnimationFrame(fill);
    };
    frame = requestAnimationFrame(fill);
  }

  function release(e) {
    if (!pressed || (e.type === 'keyup' && e.key !== ' ' && e.key !== 'Enter')) return;
    pressed = false;
    if (progress >= 1) return;
    cancelAnimationFrame(frame);
    hint.hidden = false;
    // Let go too soon: the fill drains back, quickly.
    const from = progress;
    const start = performance.now();
    const drain = now => {
      progress = Math.max(0, from - (now - start) / 300);
      show();
      if (progress > 0) frame = requestAnimationFrame(drain);
    };
    frame = requestAnimationFrame(drain);
  }

  for (const [type, handler] of [['pointerdown', press], ['keydown', press], ['pointerup', release], ['pointercancel', release], ['keyup', release]])
    button[`on${type}`] = hold ? handler : null;
  // Without hold, a click is enough. With it, a click alone only explains what to do.
  button.onclick = hold ? e => { e.preventDefault(); if (progress === 0) hint.hidden = false; } : () => dialog.close('yes');

  return new Promise(resolve => {
    $('confirm-no').onclick = () => dialog.close('no');
    dialog.onclose = () => { cancelAnimationFrame(frame); resolve(dialog.returnValue === 'yes'); };
    dialog.returnValue = '';
    dialog.showModal();
    if (hold) $('confirm-no').focus();
  });
}

let browsing = null;
/** Whether the panel can open Windows' own window to choose a folder or file. */
export const canBrowse = () => (browsing ??= api('/about').then(a => Boolean(a.canBrowse)).catch(() => false));

/**
 * A path box with a Browse button that opens Windows' own window to choose, starting from the path
 * already typed. Typing a path still works.
 */
export function withBrowse(input, kind, title) {
  const button = el('button', {
    type: 'button', hidden: true,
    onclick: () => run(button, async () => {
      const { path } = await api('/browse', { method: 'POST', body: { kind, title, start: input.value } });
      if (!path) return;
      input.value = path;
      input.dispatchEvent(new Event('input', { bubbles: true }));
    }),
  }, 'Browse…');
  canBrowse().then(yes => { button.hidden = !yes; });
  return el('div', { class: 'with-browse' }, input, button);
}

export const gb = bytes => `${(bytes / 2 ** 30).toFixed(1)} GB`;

export function duration(ms) {
  const minutes = Math.max(0, Math.floor(ms / 60000));
  const [days, hours, mins] = [Math.floor(minutes / 1440), Math.floor(minutes / 60) % 24, minutes % 60];
  if (days) return `${days}d ${hours}h`;
  if (hours) return `${hours}h ${mins}m`;
  return minutes ? `${mins}m` : 'Less than a minute';
}

export const stateNames = { stopped: 'Offline', starting: 'Starting', running: 'Online', stopping: 'Stopping' };

export function size(bytes) {
  if (bytes < 1024) return `${bytes} bytes`;
  const units = ['KB', 'MB', 'GB', 'TB'];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1000 && unit < units.length - 1) { value /= 1024; unit++; }
  return `${value < 10 ? value.toFixed(1) : Math.round(value)} ${units[unit]}`;
}

/** "14:20" for today, otherwise "13 Dec 2026, 14:20". */
export function when(utc) {
  const date = new Date(utc);
  const time = date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  return date.toDateString() === new Date().toDateString() ? time
    : `${date.toLocaleDateString([], { day: 'numeric', month: 'short', year: 'numeric' })}, ${time}`;
}

/** A place to drop files, with a button that does the same for anyone not using a mouse. */
export function dropZone({ title, accept, onfiles }) {
  const input = el('input', { type: 'file', multiple: true, hidden: true, accept });
  const text = el('p');
  const choose = el('button', { type: 'button', onclick: () => input.click() }, 'Choose files');
  const node = el('section', { class: 'drop' }, text, choose, input);
  let working = false;
  let depth = 0; // Moving over something inside the zone also counts as leaving it.

  async function take(files) {
    if (working || !files.length) return;
    working = choose.disabled = true;
    try { await onfiles(files); }
    finally { working = choose.disabled = false; busy(null); }
  }
  function busy(message) { setText(text, message ?? title()); }
  input.addEventListener('change', () => { const files = [...input.files]; input.value = ''; take(files); });
  node.addEventListener('dragenter', () => { depth++; node.classList.add('over'); });
  node.addEventListener('dragleave', () => { if (--depth <= 0) { depth = 0; node.classList.remove('over'); } });
  node.addEventListener('drop', e => {
    depth = 0;
    node.classList.remove('over');
    const items = [...e.dataTransfer.items].filter(i => i.kind === 'file');
    const folders = items.filter(i => i.webkitGetAsEntry?.()?.isDirectory);
    if (folders.length) toast('Folders can\'t be dropped here. Open the folder and drop the files inside it.', true);
    take(items.filter(i => !folders.includes(i)).map(i => i.getAsFile()).filter(Boolean));
  });
  busy(null);
  return { node, busy, refresh: () => { if (!working) busy(null); } };
}

/**
 * A dialog with a few fields. Resolves to their values, or null if cancelled.
 * fields: [{ name, label, type: 'text' | 'checkbox', value, hint, placeholder, maxlength, required }]
 */
export function ask({ title, text, fields, yes, danger = false }) {
  const inputs = {};
  const rows = fields.map(f => {
    const id = `ask-${f.name}`;
    const hint = f.hint && el('small', {}, f.hint);
    if (f.type === 'checkbox') {
      inputs[f.name] = el('input', { type: 'checkbox', id, checked: Boolean(f.value) });
      return el('div', { class: 'check' }, inputs[f.name], el('label', { for: id }, f.label, hint));
    }
    inputs[f.name] = el('input', { type: 'text', id, value: f.value ?? '', placeholder: f.placeholder, maxlength: f.maxlength, required: f.required, autocomplete: 'off' });
    return el('div', { class: 'field' }, el('label', { for: id }, f.label), inputs[f.name], hint);
  });
  const dialog = el('dialog', { 'aria-labelledby': 'ask-title' }, el('form', { method: 'dialog' },
    el('h2', { id: 'ask-title' }, title), text && el('p', {}, text), el('div', { class: 'ask-fields' }, rows),
    el('div', { class: 'buttons' },
      el('button', { type: 'button', onclick: () => dialog.close() }, 'Cancel'),
      el('button', { type: 'submit', value: 'yes', class: danger ? 'danger' : 'primary' }, yes))));
  document.body.append(dialog);
  return new Promise(resolve => {
    dialog.addEventListener('close', () => {
      const values = dialog.returnValue !== 'yes' ? null
        : Object.fromEntries(Object.entries(inputs).map(([k, i]) => [k, i.type === 'checkbox' ? i.checked : i.value.trim()]));
      dialog.remove();
      resolve(values);
    });
    dialog.showModal();
  });
}

/** A labelled box, with a hint below and a unit beside it if given. */
export function field(label, hint, input, unit) {
  input.id = 'f-' + label.toLowerCase().replaceAll(' ', '-');
  // A box that sits inside something, such as a Browse button, brings that along.
  const control = unit ? el('div', { class: 'with-unit' }, input, unit) : input.closest('.with-browse') ?? input;
  return el('div', { class: 'field' }, el('label', { for: input.id }, label), control, hint && el('small', {}, hint));
}

/** A checkbox with its label and hint. */
export function check(label, hint, input) {
  input.id = 'f-' + label.toLowerCase().replaceAll(' ', '-');
  return el('div', { class: 'check' }, input, el('label', { for: input.id }, label, hint && el('small', {}, hint)));
}

export const memoryInput = mb => el('input', { type: 'number', min: '0.5', max: '256', step: '0.5', required: true, value: String(mb / 1024) });
