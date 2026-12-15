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

export async function api(path, { method = 'GET', body } = {}) {
  let response;
  try {
    response = await fetch('/api' + path, {
      method,
      headers: { 'X-Simple-RCON': '1', ...(body && { 'Content-Type': 'application/json' }) },
      body: body && JSON.stringify(body),
    });
  } catch {
    throw new Error('The panel is not responding. Check that the Simple RCON window is still open.');
  }
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  if (!response.ok) throw new Error(data?.error ?? `The panel answered with an error (${response.status}).`);
  return data;
}

export function toast(text, bad = false) {
  const note = el('p', { class: bad ? 'bad' : '' }, el('span', {}, text),
    el('button', { type: 'button', onclick: () => note.remove() }, 'Close'));
  $('toasts').append(note);
  setTimeout(() => note.remove(), bad ? 12000 : 4000);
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

export const stateNames = { stopped: 'Stopped', starting: 'Starting', running: 'Running', stopping: 'Stopping' };
