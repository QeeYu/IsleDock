const select = id => document.getElementById(id);
const panel = select('panel');
const viewport = select('viewport');
const items = select('items');
const search = select('search');
const crumbs = select('crumbs');
const dock = select('dock');
const menu = select('menu-placeholder');
const settings = select('settings');
const size = select('icon-size');
const hoverSetting = select('hover-setting');
const tools = ['画图', '压缩检查器', '日志浏览器', '颜色取样器', '字符表', '图像对比', '校验工具', '快速笔记', '批量改名'];
const tool = (key, name) => ({ key, name, kind: 'tool' });
const folder = (key, name, next) => ({ key, name, kind: 'folder', next });
const depthLevel = level => ({
  title: level ? `第 ${level} 层` : '深层目录',
  entries: level === 10 ? [tool('result', '处理结果'), tool('report', '汇总报告')] : [
    ...Array.from({ length: 29 }, (_, i) => tool(`depth-${level}-${i}`, `过程记录 ${i + 1}`)),
    folder(`child-${level}`, `第 ${level + 1} 层`, () => depthLevel(level + 1)),
  ],
});
const roots = {
  tool: { title: 'Tool', entries: [folder('images', '图像', () => ({ title: '图像', entries: [folder('convert', '转换', () => ({ title: '转换', entries: [tool('convert-tool', '格式转换')] })), tool('image-compare', '图像对比')] })), ...Array.from({ length: 26 }, (_, i) => tool(`tool-${i}`, tools[i] || `工具 ${i + 1}`))] },
  temp: { title: 'Temp', list: true, entries: ['设备配置快速入门.pdf', '图像资源和使用说明.docx', '工作计划与会议纪要.docx', '安装手册附录.pdf', '版本差异及环境验收记录.docx', ...Array.from({ length: 10 }, (_, i) => `文件 ${i + 6}.pdf`)].map((name, i) => ({ key: `doc-${i}`, name, kind: 'document' })) },
  syncTools: { title: 'Sync', entries: [tool('sync', '同步器'), tool('backup', '备份检查')] },
  full: { title: '恰好一屏', entries: [] },
  large: { title: '大目录', virtual: true, entries: Array.from({ length: 10000 }, (_, i) => tool(`large-${i}`, `项目 ${String(i + 1).padStart(5, '0')}`)) },
  empty: { title: '空目录', entries: [] },
  denied: { title: '无权限', denied: true, entries: [] },
};

let root = null;
let mode = null;
let history = [];
let menuKey = null;
let hoverTimer = null;
let leaveTimer = null;
let noticeTimer = null;
let viewColumns = 1;
let filtered = [];
let virtualRange = null;
let savedSize = 36;
let hoverEnabled = true;

function current() { return history.at(-1); }
function state(data) { return { data, query: '', scroll: 0, key: null }; }
function dockButton(key) { return dock.querySelector(`[data-root="${key}"]`); }
function focusTile(key) {
  const entry = key ? items.querySelector(`[data-key="${key}"]`) : items.querySelector('[data-key]');
  (entry || search).focus({ preventScroll: true });
}

function openRoot(key, stateMode) {
  clearTimeout(hoverTimer);
  clearTimeout(leaveTimer);
  const same = root === key;
  if (same && mode === 'held' && stateMode === 'held') {
    closePanel(true);
    return;
  }
  if (!same) {
    history = key === 'depth' ? Array.from({ length: 11 }, (_, level) => {
      const frame = state(depthLevel(level));
      frame.key = level === 10 ? 'result' : `child-${level}`;
      frame.scroll = level === 10 ? 0 : 460;
      return frame;
    }) : [state(roots[key])];
  }
  root = key;
  mode = stateMode;
  dock.querySelectorAll('[data-root]').forEach(button => button.setAttribute('aria-expanded', String(button.dataset.root === root)));
  panel.hidden = false;
  render();
  if (mode === 'held') focusTile(current().key);
}

function closePanel(focusDock = false) {
  const anchor = dockButton(root);
  hideMenu(false);
  clearTimeout(hoverTimer);
  clearTimeout(leaveTimer);
  root = null;
  mode = null;
  history = [];
  panel.hidden = true;
  dock.querySelectorAll('[data-root]').forEach(button => button.setAttribute('aria-expanded', 'false'));
  if (focusDock) anchor?.focus();
}

function button(label, className, onClick) {
  const element = document.createElement('button');
  element.textContent = label;
  element.className = className;
  element.addEventListener('click', onClick);
  return element;
}

function renderCrumbs() {
  select('back').hidden = history.length < 2;
  crumbs.replaceChildren();
  const currentTitle = document.createElement('span');
  currentTitle.textContent = current().data.title;
  const width = panel.clientWidth;
  if (history.length > 1) {
    const lastParent = history.length - 2;
    crumbs.append(button(history[0].data.title, 'compact', () => goBack(0)));
    if (lastParent > 1) {
      const collapsed = button('…', 'compact', () => {
        const chooser = document.createElement('select');
        chooser.setAttribute('aria-label', '跳转到隐藏的上层目录');
        chooser.append(new Option('选择上层目录', ''));
        history.slice(1, lastParent).forEach((entry, index) => chooser.append(new Option(entry.data.title, String(index + 1))));
        chooser.addEventListener('change', () => { if (chooser.value) goBack(Number(chooser.value)); });
        collapsed.replaceWith(chooser);
        chooser.focus();
      });
      collapsed.setAttribute('aria-label', '显示其他上层目录');
      crumbs.append(collapsed);
    }
    if (lastParent > 0 && width >= 320) crumbs.append(button(history[lastParent].data.title, 'compact', () => goBack(lastParent)));
    crumbs.append(document.createTextNode('›'));
  }
  crumbs.append(currentTitle);
}

function render() {
  const frame = current();
  const data = frame.data;
  const maxColumns = Math.max(1, Math.min(6, Math.floor((window.innerWidth - 55) / 92)));
  const fullRows = Math.max(1, Math.min(4, Math.floor((window.innerHeight * 0.55 - 96) / 92)));
  if (root === 'full') {
    data.entries = Array.from({ length: maxColumns * fullRows }, (_, i) => tool(`full-${i}`, `应用 ${i + 1}`));
  }
  viewColumns = data.list ? 1 : Math.max(1, Math.min(maxColumns, data.entries.length));
  const width = data.list ? 440 : Math.max(208, 24 + (viewColumns * 92) + (viewColumns > 2 ? 12 : 0));
  panel.style.setProperty('--panel-width', `${width}px`);
  items.style.setProperty('--columns', viewColumns);
  viewport.style.maxHeight = `${fullRows * 92}px`;
  items.className = data.virtual ? 'items virtual' : data.list ? 'items list' : 'items';
  const group = select('dock-group').getBoundingClientRect();
  const anchor = dockButton(root)?.getBoundingClientRect() || group;
  const halfWidth = panel.offsetWidth / 2;
  const edge = Math.min(window.innerWidth - halfWidth - 8, Math.max(halfWidth + 8, anchor.left + anchor.width / 2));
  panel.style.left = `${edge - group.left}px`;
  search.value = frame.query;
  renderCrumbs();
  updateItems();
}

function tile(entry) {
  const element = button('', 'tile', event => openEntry(entry, event.ctrlKey));
  element.dataset.key = entry.key;
  element.title = entry.name;
  const icon = document.createElement('span');
  icon.className = `icon ${entry.kind}`;
  icon.textContent = { tool: '⌘', document: '≡', folder: '' }[entry.kind];
  icon.setAttribute('aria-hidden', 'true');
  const name = document.createElement('span');
  name.className = 'name';
  name.textContent = entry.kind === 'folder' ? `${entry.name} ›` : entry.name;
  element.append(icon, name);
  return element;
}

function updateItems() {
  const frame = current();
  filtered = frame.data.entries.filter(entry => entry.name.toLocaleLowerCase().includes(frame.query.toLocaleLowerCase().trim()));
  select('count').textContent = `${filtered.length.toLocaleString()} 项`;
  select('explore').hidden = !!frame.data.denied;
  items.replaceChildren();
  items.style.height = '';
  if (!filtered.length) {
    const message = document.createElement('div');
    message.className = 'empty';
    message.textContent = frame.data.denied ? '无法读取此文件夹。' : frame.query ? '没有匹配的项目。' : '此文件夹为空。';
    if (frame.data.denied) message.append(button('重试', 'compact', () => notify('仍无权限读取此目录')));
    items.append(message);
  } else if (frame.data.virtual) {
    items.style.height = `${Math.ceil(filtered.length / viewColumns) * 92}px`;
  } else {
    items.append(...filtered.map(tile));
  }
  viewport.scrollTop = frame.scroll;
  virtualRange = null;
  renderVirtualRows();
}

function renderVirtualRows() {
  if (!current()?.data.virtual || filtered.length === 0) return;
  const top = Math.max(0, Math.floor(viewport.scrollTop / 92) - 1);
  const end = Math.min(Math.ceil(filtered.length / viewColumns), Math.ceil((viewport.scrollTop + viewport.clientHeight) / 92) + 1);
  const range = `${top}:${end}`;
  if (range === virtualRange) return;
  virtualRange = range;
  const rows = new Map(Array.from(items.children, child => [Number(child.dataset.row), child]));
  rows.forEach((row, index) => { if (index < top || index >= end) row.remove(); });
  for (let index = top; index < end; index++) {
    if (rows.has(index)) continue;
    const row = document.createElement('div');
    row.className = 'virtual-row';
    row.dataset.row = index;
    row.style.top = `${index * 92}px`;
    row.append(...filtered.slice(index * viewColumns, (index + 1) * viewColumns).map(tile));
    const nextRow = Array.from(items.children).find(child => Number(child.dataset.row) > index);
    items.insertBefore(row, nextRow || null);
  }
}

function openEntry(entry, continuous) {
  if (menuKey) return;
  current().key = entry.key;
  if (entry.next) {
    current().scroll = viewport.scrollTop;
    mode = 'held';
    history.push(state(entry.next()));
    render();
    focusTile();
    return;
  }
  if (continuous) mode = 'held';
  else closePanel();
  notify(`已模拟打开「${entry.name}」`);
}

function goBack(index = history.length - 2) {
  if (index < 0 || index >= history.length - 1) return;
  history.splice(index + 1);
  render();
  focusTile(current().key);
}

function showMenu(entry, x, y) {
  clearTimeout(leaveTimer);
  clearTimeout(hoverTimer);
  mode = 'held';
  menuKey = entry.dataset.key;
  menu.style.left = `${Math.max(8, Math.min(x, window.innerWidth - 188))}px`;
  menu.style.top = `${Math.max(8, Math.min(y, window.innerHeight - 82))}px`;
  menu.hidden = false;
  menu.focus();
}

function hideMenu(restore = true) {
  const key = menuKey;
  if (!key) return;
  menuKey = null;
  menu.hidden = true;
  if (restore) focusTile(key);
}

function notify(message) {
  const status = select('status');
  status.textContent = message;
  status.hidden = false;
  clearTimeout(noticeTimer);
  noticeTimer = setTimeout(() => { status.hidden = true; }, 3200);
}

dock.querySelectorAll('[data-root]').forEach(entry => {
  entry.addEventListener('pointerenter', () => {
    if (!hoverEnabled || mode === 'held' || menuKey) return;
    clearTimeout(hoverTimer);
    hoverTimer = setTimeout(() => openRoot(entry.dataset.root, 'preview'), 350);
  });
  entry.addEventListener('pointerleave', () => clearTimeout(hoverTimer));
  entry.addEventListener('click', () => { if (!menuKey) openRoot(entry.dataset.root, 'held'); });
});
select('dock-group').addEventListener('pointerenter', () => clearTimeout(leaveTimer));
select('dock-group').addEventListener('pointerleave', () => {
  if (mode === 'preview' && !menuKey) leaveTimer = setTimeout(() => closePanel(), 300);
});
panel.addEventListener('pointerdown', () => { if (!menuKey) mode = 'held'; });
select('close-panel').addEventListener('click', () => closePanel(true));
select('back').addEventListener('click', () => goBack());
select('explore').addEventListener('click', () => notify(`已模拟在 Explorer 打开「${current().data.title}」`));
document.querySelectorAll('[data-open]').forEach(entry => entry.addEventListener('click', () => openRoot(entry.dataset.open, 'held')));

viewport.addEventListener('scroll', () => {
  if (current()) current().scroll = viewport.scrollTop;
  renderVirtualRows();
});
items.addEventListener('contextmenu', event => {
  const entry = event.target.closest('[data-key]');
  if (!entry) return;
  event.preventDefault();
  showMenu(entry, event.clientX, event.clientY);
});
search.addEventListener('input', () => {
  current().query = search.value;
  current().scroll = 0;
  updateItems();
});

function navigateKey(event) {
  const entry = event.target.closest('[data-key]');
  const index = entry ? filtered.findIndex(item => item.key === entry.dataset.key) : -1;
  const offsets = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -viewColumns, ArrowDown: viewColumns };
  const step = offsets[event.key];
  if (entry && (event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10'))) {
    const box = entry.getBoundingClientRect();
    event.preventDefault();
    showMenu(entry, box.left + box.width / 2, box.bottom);
    return;
  }
  if ((!step && !['Home', 'End'].includes(event.key)) || !filtered.length) return;
  if (event.target === search && event.key !== 'ArrowDown') return;
  const next = Math.max(0, Math.min(filtered.length - 1,
    event.key === 'End' ? filtered.length - 1 : event.key === 'Home' || index < 0 ? 0 : index + step));
  if (current().data.virtual) {
    const top = Math.floor(next / viewColumns) * 92;
    if (top < viewport.scrollTop || top + 92 > viewport.scrollTop + viewport.clientHeight) viewport.scrollTop = top;
    renderVirtualRows();
  }
  event.preventDefault();
  focusTile(filtered[next].key);
  document.activeElement?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

document.addEventListener('keydown', event => {
  if (!root || mode !== 'held' || settings.open) return;
  if (event.key === 'Escape') {
    event.preventDefault();
    if (menuKey) hideMenu();
    else if (search.value) {
      search.value = '';
      search.dispatchEvent(new Event('input'));
      search.focus();
    } else if (history.length > 1) goBack();
    else closePanel(true);
    return;
  }
  if (menuKey) {
    if (event.key === 'Tab') event.preventDefault();
    return;
  }
  if (event.altKey && event.key === 'ArrowLeft' && history.length > 1) {
    event.preventDefault();
    goBack();
    return;
  }
  if (!panel.contains(event.target)) return;
  if (event.target === search && event.key === 'Enter' && filtered.length > 0) {
    event.preventDefault();
    openEntry(filtered[0], event.ctrlKey);
    return;
  }
  if (event.target !== search && !event.altKey && !event.ctrlKey && !event.metaKey && event.key.length === 1 && event.key.trim()) {
    event.preventDefault();
    search.value += event.key;
    search.dispatchEvent(new Event('input'));
    search.focus();
    return;
  }
  if (event.key === 'Process' && event.target !== search) search.focus();
  navigateKey(event);
});

document.addEventListener('pointerdown', event => {
  if (menuKey && !menu.contains(event.target)) {
    hideMenu();
    event.preventDefault();
  } else if (root && !select('dock-group').contains(event.target) && !event.target.closest('[data-open]')) closePanel();
});
window.addEventListener('resize', () => { if (root) render(); });
select('settings-button').addEventListener('click', () => {
  closePanel();
  size.value = savedSize;
  hoverSetting.checked = hoverEnabled;
  renderSettingsPreview();
  settings.showModal();
});
select('close-settings').addEventListener('click', () => settings.close());
size.addEventListener('input', renderSettingsPreview);
select('reset-settings').addEventListener('click', () => {
  size.value = savedSize;
  hoverSetting.checked = hoverEnabled;
  renderSettingsPreview();
});
select('apply-settings').addEventListener('click', () => {
  savedSize = Number(size.value);
  hoverEnabled = hoverSetting.checked;
  dock.style.setProperty('--dock-size', `${savedSize}px`);
  settings.close();
  notify(`Dock 图标已设为 ${savedSize} DIP`);
});

function renderSettingsPreview() {
  select('preview').style.setProperty('--dock-size', `${size.value}px`);
  select('size-text').textContent = `${size.value} DIP`;
}
