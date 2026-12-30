'use strict';

// Zebar 3.3.1 hosts each monitor in a Tauri window. Use its local providers
// directly so startup and launch actions never depend on a CDN or a shell.
const api = window.__TAURI_INTERNALS__;
const byId = id => document.getElementById(id);
const socket = new WebSocket(document.body.dataset.endpoint);
let monitor, screens = [], current, audio, lastWheel = 0;
const invoke = (name, args = {}) => api.invoke(name, args);
const send = (action, value) => {
  if (socket.readyState === WebSocket.OPEN)
    socket.send(JSON.stringify({ action, value, workspace: current?.workspace }));
};
function buttons(element, left, right, middle) {
  element.onclick = left;
  if (right) element.oncontextmenu = e => { e.preventDefault(); right(e); };
  if (middle) element.onauxclick = e => { if (e.button === 1) middle(e); };
}
function wheel(element, callback) {
  element.onwheel = e => {
    e.preventDefault();
    const now = performance.now();
    if (!e.deltaY || now - lastWheel < 100) return;
    lastWheel = now;
    callback(e.deltaY < 0 ? 1 : -1);
  };
}
function text(id, value) {
  if (byId(id).textContent !== value) byId(id).textContent = value;
}
function step(items, active, direction) {
  if (!items?.length) return;
  const i = items.findIndex(active);
  return items[(i + direction + items.length) % items.length];
}
buttons(byId('apps'), () => send('apps'), () => send('apps'), () => send('palette'));
buttons(byId('layout'), () => send('next'), () => send('prev'), () => send('first'));
wheel(byId('layout'), d => send(d > 0 ? 'next' : 'prev'));
wheel(byId('tags'), d => send('tag', step(current?.tags, t => t.active, d)?.name));
wheel(byId('tasks'), d => send('focus', step(current?.tasks, t => t.focused, d)?.id));
wheel(byId('display'), d => send(d > 0 ? 'brighter' : 'dimmer'));
buttons(byId('power'), () => send('power'), () => send('settings'));
for (const id of ['cpu', 'memory', 'display', 'network', 'clock'])
  byId(id).onclick = () => send(({cpu:'performance', memory:'performance', clock:'calendar'})[id] || id);
document.oncontextmenu = e => e.preventDefault();

// Preserve nodes, pointer targets and scroll position across focus changes.
function sync(parent, rows, update) {
  rows.forEach((row, i) => {
    const child = parent.children[i] || parent.appendChild(document.createElement('button'));
    update(child, row);
  });
  while (parent.children.length > rows.length) parent.lastChild.remove();
}
function render() {
  const view = screens.find(s => s.monitor === monitor) || (screens.length === 1 ? screens[0] : null);
  if (!view) return;
  if (view.monitor === current?.monitor && JSON.stringify(view) === JSON.stringify(current)) return;
  current = view;
  text('label', view.label);
  const diagram = byId('diagram');
  if (diagram.className !== view.style) {
    diagram.className = view.style;
    const n = ['left','right','down','up'].includes(view.style) ? 3 : 2;
    diagram.replaceChildren(...Array.from({length:n}, () => document.createElement('i')));
  }
  sync(byId('tags'), view.tags, (button, tag) => {
    const caption = button.firstChild || button.appendChild(document.createElement('span'));
    if (caption.textContent !== tag.label) caption.textContent = tag.label;
    button.title = tag.label + '  /  Shift+クリックで選択窓を移動';
    button.className = [tag.active ? 'active' : '', tag.occupied ? 'occupied' : ''].join(' ');
    buttons(button, e => send(e.shiftKey ? 'move' : 'tag', tag.name), () => send('tag', tag.name));
    if (tag.active && byId("tags").scrollWidth > byId("tags").clientWidth) button.scrollIntoView({block:'nearest',inline:'nearest'});
  });
  sync(byId('tasks'), view.tasks, (button, task) => {
    button.className = task.minimized ? 'minimized' : task.focused ? 'focused' : '';
    const title = (task.minimized ? '▁ ' : '') + task.title;
    if (button.textContent !== title) button.title = button.textContent = title;
    buttons(button, () => send('task', task.id), () => send('tasks'));
  });
}
async function locate() {
  try { monitor = (await invoke('plugin:window|current_monitor'))?.name; render(); }
  catch (error) { console.warn(error); }
}
socket.onopen = () => { socket.send('ready'); locate(); };
socket.onmessage = e => { screens = JSON.parse(e.data); render(); };
socket.onclose = async () => {
  // Release shared providers when the resident closes all of its widgets.
  await Promise.allSettled(providers.map(type => invoke('unlisten_provider',{configHash:key(type)})));
  invoke('plugin:window|close').catch(() => window.close());
};
window.addEventListener('resize', locate);
setTimeout(locate, 750);

const clockFormat = new Intl.DateTimeFormat('ja-JP', {month:'numeric',day:'numeric',weekday:'short',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
function clock() {
  text('clock', clockFormat.format(new Date()));
  setTimeout(clock, 60010 - Date.now() % 60000);
}
clock();

const providers = ['cpu','memory','network','battery','audio','keyboard','media','systray'];
const key = type => 'wintools-powerarrow-v1-' + type;
function call(type, name, args = {}) {
  return invoke('call_provider_function', {configHash:key(type), function:{type,function:{name,args}}});
}
buttons(byId('media'), () => call('media','toggle_play_pause'), () => call('media','next'), () => call('media','previous'));
buttons(byId('audio'), () => audio && call('audio','set_mute',{mute:!audio.isMuted}), () => send('sound'));
wheel(byId('audio'), d => audio && call('audio','set_volume',{volume:Math.min(100,Math.max(0,audio.volume+d*2))}));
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
wheel(byId('tray'), d => { byId('tray').scrollLeft -= 60*d; });
function speed(v) {
  return v.bytes >= 1048576 ? (v.bytes/1048576).toFixed(1)+'M' : Math.round(v.bytes/1024)+'K';
}
function provider({payload:{configHash,result}}) {
  const data = result.output;
  if (!data) return;
  switch (configHash) {
    case key('cpu'): text('cpu', 'CPU '+Math.round(data.usage)+'%'); break;
    case key('memory'): text('memory', 'RAM '+Math.round(data.usage)+'%'); break;
    case key('network'):
      if (data.traffic) {
        text('down','↓ '+speed(data.traffic.received));
        text('up','↑ '+speed(data.traffic.transmitted));
      }
      break;
    case key('battery'):
      byId('battery').hidden = false;
      text('battery',(data.isCharging ? '⚡ ' : '▰ ')+Math.round(data.chargePercent)+'%');
      break;
    case key('audio'):
      audio = data.defaultPlaybackDevice;
      if (audio) text('volume',audio.isMuted ? '消音' : audio.volume+'%');
      break;
    case key('keyboard'): text('keyboard',data.layout); break;
    case key('media'):
      byId('media').hidden = !data.currentSession;
      if (data.currentSession) {
        text('media', data.currentSession.isPlaying ? '♫' : '▷');
        byId('media').title = [data.currentSession.title,data.currentSession.artist].filter(Boolean).join(' / ');
      }
      break;
    case key('systray'): updateTray(data.icons); break;
  }
}
async function subscribe() {
  await invoke('plugin:event|listen',{event:'provider-emit',target:{kind:'Any'},handler:api.transformCallback(provider)});
  for (const type of providers) {
    const config = {type};
    if (['cpu','memory','network','battery','keyboard'].includes(type))
      config.refreshInterval = type === 'battery' ? 30000 : type === 'keyboard' ? 1000 : 2000;
    invoke('listen_provider',{configHash:key(type),config}).catch(console.warn);
  }
}
subscribe().catch(console.warn);
