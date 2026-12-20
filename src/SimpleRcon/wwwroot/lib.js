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
    el('span', {}, text), el('button', { type: 'button', onclick: () => note.remove() }, 'Close'), time);
  // The line running out is what removes it, so holding the line holds the message.
  time.addEventListener('animationend', () => note.remove());
  $('toasts').append(note);
  while ($('toasts').childElementCount > 3) $('toasts').firstElementChild.remove();
}

/** Runs an action with its button disabled, and shows any problem. Returns true if it worked. */
export async function run(button, action) {
  if (button) button.disabled = true;
  try { await action(); return true; }
  catch (e) { toast(e.message, true); return false; }
  finally { if (button) button.disabled = false; }
}

export function confirm(title, text, yes) {
  const dialog = $('confirm');
  $('confirm-title').textContent = title;
  $('confirm-text').textContent = text;
  $('confirm-yes').textContent = yes;
  return new Promise(resolve => {
    $('confirm-yes').onclick = () => dialog.close('yes');
    $('confirm-no').onclick = () => dialog.close('no');
    dialog.onclose = () => resolve(dialog.returnValue === 'yes');
    dialog.returnValue = '';
    dialog.showModal();
  });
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
