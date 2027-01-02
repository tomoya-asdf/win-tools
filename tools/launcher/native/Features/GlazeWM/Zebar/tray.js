'use strict';

// Shared by the compact bar and the notification area popup.
const api = window.__TAURI_INTERNALS__;
const byId = id => document.getElementById(id);
const invoke = (name, args = {}) => api.invoke(name, args);
function buttons(element, left, right, middle) {
  element.onclick = left;
  if (right) element.oncontextmenu = e => { e.preventDefault(); right(e); };
  if (middle) element.onauxclick = e => { if (e.button === 1) middle(e); };
}
// Preserve nodes, pointer targets and scroll position across focus changes.
function sync(parent, rows, update) {
  rows.forEach((row, i) => {
    const child = parent.children[i] || parent.appendChild(document.createElement('button'));
    update(child, row);
  });
  while (parent.children.length > rows.length) parent.lastChild.remove();
}
const key = type => 'wintools-powerarrow-v1-' + type;
function call(type, name, args = {}) {
  return invoke('call_provider_function', {configHash:key(type), function:{type,function:{name,args}}});
}
const icons = new Map();
function updateTray(rows) {
  const used = new Set();
  sync(byId('tray'), rows, (button, icon) => {
    const id = icon.iconHash || icon.id;
    used.add(id);
    if (!icons.has(id)) icons.set(id, URL.createObjectURL(new Blob([new Uint8Array(icon.iconBytes)], {type:'image/png'})));
    const img = button.firstChild || button.appendChild(document.createElement('img'));
    if (img.src !== icons.get(id)) img.src = icons.get(id);
    button.title = icon.tooltip;
    const click = name => call('systray','icon_' + name,{iconId:icon.id});
    buttons(button, () => click('left_click'), () => click('right_click'), () => click('middle_click'));
    button.ondblclick = () => click('left_double_click');
    button.onmouseenter = () => click('hover_enter');
    button.onmouseleave = () => click('hover_leave');
  });
  for (const [hash,url] of icons) if (!used.has(hash)) { URL.revokeObjectURL(url); icons.delete(hash); }
}

if (document.body.id === 'popup') {
  const configHash = key('systray');
  const close = () => invoke('plugin:window|close').catch(() => window.close());
  window.addEventListener('blur', close);
  document.onkeydown = e => { if (e.key === 'Escape') close(); };
  document.oncontextmenu = e => e.preventDefault();
  const handler = api.transformCallback(({payload}) => {
    if (payload.configHash !== configHash || !payload.result.output) return;
    const rows = payload.result.output.icons;
    updateTray(rows);
    byId('status').hidden = rows.length > 0;
    byId('status').textContent = '通知アイコンはありません';
  });
  // Request the cached output. The bar owns the shared provider lifetime.
  invoke('plugin:event|listen', {event:'provider-emit',target:{kind:'Any'},handler})
    .then(() => invoke('listen_provider', {configHash,config:{type:'systray'}}))
    .then(() => invoke('plugin:window|set_focus'))
    .catch(error => { console.warn(error); byId('status').textContent = '通知領域に接続できません'; });
}
