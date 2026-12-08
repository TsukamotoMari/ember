'use strict';

const bridge = window.chrome && window.chrome.webview;
const send = (type, value) => bridge && bridge.postMessage({ type, value });
const $ = id => document.getElementById(id);

// Feed and history text is untrusted: build DOM nodes, never innerHTML.
function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text != null) node.textContent = text;
  return node;
}

function image(src) {
  const img = el('img');
  img.alt = '';
  img.loading = 'lazy';
  img.referrerPolicy = 'no-referrer';
  img.addEventListener('error', () => img.remove());
  img.src = src;
  return img;
}

function link(url, className) {
  const a = el('a', className);
  a.href = url;
  a.title = url;
  a.rel = 'noreferrer';
  a.addEventListener('click', e => {
    e.preventDefault();
    send(e.ctrlKey || e.metaKey ? 'openTab' : 'open', url);
  });
  a.addEventListener('auxclick', e => {
    if (e.button !== 1) return;
    e.preventDefault();
    send('openTab', url);
  });
  return a;
}

function tick() {
  const now = new Date();
  $('time').textContent = now.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  $('date').textContent = now.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric' });
}

function renderDials(dials) {
  $('dial').replaceChildren(...dials.map(d => {
    const tile = link(d.url, 'tile');
    const host = new URL(d.url).hostname.replace(/^www\./, '');
    const icon = el('span', 'icon', host.charAt(0).toUpperCase());
    icon.append(image(new URL('/favicon.ico', d.url).href));
    tile.append(icon, el('span', 'name', d.title));
    return tile;
  }));
}

function ago(iso) {
  const minutes = Math.max(0, (Date.now() - Date.parse(iso)) / 60000);
  if (!Number.isFinite(minutes)) return '';
  if (minutes < 60) return `${Math.round(minutes)} min ago`;
  if (minutes < 1440) return `${Math.round(minutes / 60)} h ago`;
  return `${Math.round(minutes / 1440)} d ago`;
}

function story(item) {
  const card = link(item.url, 'story');
  const shot = el('div', 'shot');
  if (item.image) shot.append(image(item.image));
  const meta = [item.meta, item.date ? ago(item.date) : ''].filter(Boolean).join(' · ');
  card.append(shot, el('div', 'title', item.title), el('div', 'meta', meta));
  return card;
}

function game(item) {
  const row = link(item.url, 'game');
  const thumb = el('div', 'thumb');
  if (item.image) thumb.append(image(item.image));
  const text = el('div');
  text.style.minWidth = '0';
  const meta = el('div', 'meta', item.meta);
  if (item.old) meta.append(el('s', null, item.old));
  text.append(el('div', 'title', item.title), meta);
  row.append(thumb, text, item.badge ? el('span', 'badge', item.badge) : el('span'));
  return row;
}

const LIMITS = { news: 18, free: 5, deals: 7 };

function renderFeed(message) {
  const list = $(`${message.kind}-list`);
  if (!list) return;
  $(`${message.kind}-status`).textContent = message.stale ? 'offline copy' : '';
  if (message.failed || message.items.length === 0) {
    list.replaceChildren(el('div', 'empty',
      message.failed ? "Couldn't load this right now. Check your connection." : 'Nothing here at the moment.'));
    return;
  }
  const render = message.kind === 'news' ? story : game;
  list.replaceChildren(...message.items.slice(0, LIMITS[message.kind]).map(render));
}

function placeholders() {
  for (const kind of ['news', 'free', 'deals']) {
    const list = $(`${kind}-list`);
    if (!list.childElementCount) list.append(el('div', 'empty', 'Loading…'));
  }
}

// A video wallpaper plays only while the page is visible; with reduced motion it stays on its first frame.
const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
let video = null;

function syncVideo() {
  if (!video) return;
  if (reducedMotion.matches) {
    video.pause();
    if (video.currentTime) video.currentTime = 0;
  } else if (document.hidden) video.pause();
  else video.play().catch(() => {});
}
document.addEventListener('visibilitychange', syncVideo);
reducedMotion.addEventListener('change', syncVideo);

function setWallpaper(url, isVideo) {
  const layer = $('wallpaper');
  layer.style.backgroundImage = url && !isVideo ? `url("${url}")` : '';
  document.body.classList.toggle('has-wallpaper', !!url);
  const source = url && isVideo ? url : '';
  if (video && video.getAttribute('src') === source) return; // keep playing across setting changes
  video = null;
  layer.replaceChildren();
  if (!source) return;
  const next = el('video');
  next.muted = true;
  next.loop = true;
  next.playsInline = true;
  next.disablePictureInPicture = true;
  next.preload = 'auto';
  next.addEventListener('error', () => {
    // Unreadable file or unsupported codec: fall back to the default background.
    if (video !== next) return;
    next.remove();
    document.body.classList.remove('has-wallpaper');
  });
  next.src = source;
  video = next;
  layer.append(next);
  syncVideo();
}

function renderPage(page) {
  const root = document.documentElement.style;
  root.setProperty('--accent', page.accent);
  root.setProperty('--dim', page.dim);
  setWallpaper(page.wallpaper, page.wallpaperIsVideo);
  $('query').placeholder = `Search ${page.searchName} or enter address`;
  $('dial').hidden = !page.show.dial;
  renderDials(page.dials);
  $('news').hidden = !page.show.news;
  $('free').hidden = !page.show.free;
  $('deals').hidden = !page.show.deals;
  $('side').hidden = !page.show.free && !page.show.deals;
  $('columns').classList.toggle('single', !page.show.news || $('side').hidden);
}

$('search').addEventListener('submit', e => {
  e.preventDefault();
  const query = $('query').value.trim();
  if (query) send('search', query);
});
$('settings').addEventListener('click', () => send('settings'));

tick();
setInterval(tick, 10000);

if (bridge) {
  bridge.addEventListener('message', e => {
    if (e.data.type === 'page') renderPage(e.data);
    else if (e.data.type === 'feed') renderFeed(e.data);
  });
  placeholders();
  send('ready');
}
