namespace Ember.Features.Ai;

/// <summary>
/// The chat UI. Model output is rendered by building DOM nodes (never innerHTML), images are not
/// loaded, and links only open as tabs when clicked.
/// </summary>
internal static class ChatPage
{
    public const string Html = """"
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
<style>
  :root { --accent: #FF4D2E; --bg: #0E0E12; --surface: #17171D; --hover: #24242C; --line: #2A2A33; --text: #ECECF1; --muted: #8A8A99; }
  * { box-sizing: border-box; }
  html, body { margin: 0; height: 100%; background: var(--bg); color: var(--text); font: 13px/1.5 "Segoe UI Variable Text", "Segoe UI", sans-serif; }
  body { display: flex; flex-direction: column; }
  [hidden] { display: none !important; }
  button, select, textarea { font: inherit; color: var(--text); }
  button { cursor: pointer; background: var(--hover); border: 1px solid var(--line); border-radius: 6px; padding: 5px 10px; }
  button:hover { border-color: var(--accent); }
  .primary { background: var(--accent); border-color: var(--accent); color: #fff; }
  header { display: flex; gap: 8px; padding: 8px 10px; border-bottom: 1px solid var(--line); }
  select { flex: 1; min-width: 0; background: var(--surface); border: 1px solid var(--line); border-radius: 6px; padding: 4px 6px; color-scheme: dark; }
  #log { flex: 1; overflow-y: auto; padding: 12px; }
  .empty { color: var(--muted); text-align: center; margin-top: 32px; }
  .empty b { display: block; color: var(--text); font-size: 15px; margin-bottom: 4px; }
  .msg { margin-bottom: 14px; overflow-wrap: anywhere; user-select: text; }
  .msg.user { margin-left: 28px; background: var(--surface); border: 1px solid var(--line); border-radius: 10px 10px 2px 10px; padding: 8px 11px; white-space: pre-wrap; }
  .attached { color: var(--muted); font-size: 11px; margin-top: 4px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .msg p, .msg ul, .msg ol, .msg pre, .msg blockquote, .msg table { margin: 0 0 8px; }
  .msg ul, .msg ol { padding-left: 20px; }
  .msg h3, .msg h4 { margin: 12px 0 6px; font-size: 14px; }
  .msg code { background: var(--hover); border-radius: 4px; padding: 0 4px; font: 12px Consolas, monospace; }
  .msg pre { background: #08080B; border: 1px solid var(--line); border-radius: 8px; padding: 10px; overflow-x: auto; }
  .msg pre code { background: none; padding: 0; }
  .msg blockquote { border-left: 3px solid var(--accent); padding-left: 10px; color: var(--muted); }
  .msg table { border-collapse: collapse; display: block; overflow-x: auto; }
  .msg td, .msg th { border: 1px solid var(--line); padding: 3px 8px; text-align: left; }
  .msg a { color: var(--accent); }
  .msg hr { border: 0; border-top: 1px solid var(--line); }
  .notice { color: var(--muted); font-size: 12px; margin-bottom: 12px; }
  .notice.error { color: #FF8A8A; }
  .thinking { color: var(--muted); animation: pulse 1.2s ease-in-out infinite; }
  @keyframes pulse { 50% { opacity: .35; } }
  footer { border-top: 1px solid var(--line); padding: 8px 10px 10px; }
  .chips { display: flex; gap: 6px; margin-bottom: 6px; font-size: 12px; }
  .chips button.on { background: color-mix(in srgb, var(--accent) 22%, transparent); border-color: var(--accent); }
  .box { display: flex; gap: 6px; align-items: flex-end; }
  textarea { flex: 1; resize: none; background: var(--surface); border: 1px solid var(--line); border-radius: 8px; padding: 7px 9px; outline: 0; max-height: 140px; }
  textarea:focus { border-color: var(--accent); }
  #setup { margin: 24px 16px; background: var(--surface); border: 1px solid var(--line); border-radius: 10px; padding: 16px; }
</style>
</head>
<body>
<header>
  <select id="model" aria-label="Model"></select>
  <button id="reset" type="button">New chat</button>
</header>
<div id="setup" hidden>
  <p><b>Connect Claude</b></p>
  <p>Add your Anthropic API key to chat and summarize pages. It's stored encrypted for your Windows account.</p>
  <button id="open-settings" type="button" class="primary">Open AI settings</button>
</div>
<div id="log"></div>
<footer>
  <div class="chips">
    <button id="summarize" type="button">Summarize this page</button>
    <button id="include" type="button" aria-pressed="false">Ask about this page</button>
  </div>
  <div class="box">
    <textarea id="input" rows="2" placeholder="Message Claude"></textarea>
    <button id="send" type="button" class="primary">Send</button>
  </div>
</footer>
<script>
'use strict';
const bridge = window.chrome.webview;
const post = (type, value, extra) => bridge.postMessage({ type, value, ...extra });
const $ = id => document.getElementById(id);
const el = (tag, cls, text) => {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text != null) n.textContent = text;
  return n;
};

let busy = false, hasKey = false, includePage = false, current = null, raw = '', queued = false;

function inline(parent, text) {
  const re = /(`[^`]+`)|(\*\*[^*]+(?:\*(?!\*)[^*]*)*\*\*)|(\*[^*\s][^*]*\*)|\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)|(https?:\/\/[^\s<>()]+[^\s<>().,;:!?'"])/g;
  let last = 0, m;
  while ((m = re.exec(text))) {
    parent.append(text.slice(last, m.index));
    if (m[1]) parent.append(el('code', null, m[1].slice(1, -1)));
    else if (m[2]) { const b = el('strong'); inline(b, m[2].slice(2, -2)); parent.append(b); }
    else if (m[3]) { const i = el('em'); inline(i, m[3].slice(1, -1)); parent.append(i); }
    else {
      const url = m[5] || m[6];
      const a = el('a', null, m[4] || url);
      a.href = url;
      a.title = url;   // show the real destination
      a.addEventListener('click', e => { e.preventDefault(); post('openUrl', url); });
      parent.append(a);
    }
    last = re.lastIndex;
  }
  parent.append(text.slice(last));
}

function markdown(target, source) {
  target.replaceChildren();
  const lines = source.replace(/\r/g, '').split('\n');
  const isBlock = l => /^\s*(```|#{1,6}\s|>|[-*+]\s|\d+[.)]\s|\|)/.test(l);
  const cells = l => l.trim().replace(/^\||\|$/g, '').split('|').map(c => c.trim());
  let i = 0;
  while (i < lines.length) {
    const line = lines[i];
    let m;
    if (!line.trim()) { i++; continue; }
    if (/^\s*```/.test(line)) {
      const code = [];
      for (i++; i < lines.length && !/^\s*```/.test(lines[i]); i++) code.push(lines[i]);
      i++;
      const pre = el('pre');
      pre.append(el('code', null, code.join('\n')));
      target.append(pre);
    } else if ((m = line.match(/^(#{1,6})\s+(.*)/))) {
      const h = el(m[1].length <= 2 ? 'h3' : 'h4');
      inline(h, m[2]);
      target.append(h);
      i++;
    } else if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) {
      target.append(el('hr'));
      i++;
    } else if (/^\s*>/.test(line)) {
      const quote = [];
      for (; i < lines.length && /^\s*>/.test(lines[i]); i++) quote.push(lines[i].replace(/^\s*>\s?/, ''));
      const q = el('blockquote');
      inline(q, quote.join(' '));
      target.append(q);
    } else if (/^\s*\|/.test(line) && /^\s*\|?[\s:|-]+\|?\s*$/.test(lines[i + 1] || '')) {
      const table = el('table');
      const row = (text, tag) => {
        const tr = el('tr');
        for (const c of cells(text)) { const td = el(tag); inline(td, c); tr.append(td); }
        table.append(tr);
      };
      row(line, 'th');
      for (i += 2; i < lines.length && /^\s*\|/.test(lines[i]); i++) row(lines[i], 'td');
      target.append(table);
    } else if ((m = line.match(/^\s*([-*+]|\d+[.)])\s+/))) {
      const ordered = /\d/.test(m[1]);
      const list = el(ordered ? 'ol' : 'ul');
      if (ordered) list.start = parseInt(m[1], 10);
      let item;
      while (i < lines.length && (item = lines[i].match(/^(\s*)([-*+]|\d+[.)])\s+(.*)/))) {
        const li = el('li');
        li.style.marginLeft = `${Math.min(item[1].length, 8) * 6}px`;
        inline(li, item[3]);
        list.append(li);
        i++;
      }
      target.append(list);
    } else {
      const para = [line];
      for (i++; i < lines.length && lines[i].trim() && !isBlock(lines[i]); i++) para.push(lines[i]);
      const p = el('p');
      inline(p, para.join(' '));
      target.append(p);
    }
  }
}

const log = $('log');
const nearBottom = () => log.scrollHeight - log.scrollTop - log.clientHeight < 60;
const toBottom = () => { log.scrollTop = log.scrollHeight; };

function showEmpty() {
  const box = el('div', 'empty');
  box.append(el('b', null, 'Ask Claude'), 'Chat, or summarize the page you’re reading.');
  log.replaceChildren(box);
}

function setBusy(value) {
  busy = value;
  $('send').textContent = busy ? 'Stop' : 'Send';
  $('summarize').disabled = busy;
}

function setInclude(value) {
  includePage = value;
  $('include').classList.toggle('on', value);
  $('include').setAttribute('aria-pressed', value);
  $('input').placeholder = value ? 'Ask about this page' : 'Message Claude';
}

function submit() {
  const text = $('input').value.trim();
  if (!text || busy || !hasKey) return;
  setBusy(true);
  post('send', text, { includePage });
}

$('send').addEventListener('click', () => busy ? post('stop') : submit());
$('input').addEventListener('keydown', e => {
  if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); }
});
$('summarize').addEventListener('click', () => { if (!busy && hasKey) { setBusy(true); post('summarize'); } });
$('include').addEventListener('click', () => { setInclude(!includePage); $('input').focus(); });
$('reset').addEventListener('click', () => post('reset'));
$('model').addEventListener('change', e => post('setModel', e.target.value));
$('open-settings').addEventListener('click', () => post('openSettings'));

function render() {
  queued = false;
  if (!current) return;
  const stick = nearBottom();
  markdown(current, raw);
  if (stick) toBottom();
}

function finish() {
  if (current) {
    if (raw) markdown(current, raw); else current.remove();
  }
  current = null;
  raw = '';
  setBusy(false);
}

bridge.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'state') {
    hasKey = m.hasKey;
    document.documentElement.style.setProperty('--accent', m.accent);
    $('setup').hidden = m.hasKey;
    $('model').replaceChildren(...m.models.map(x => new Option(x.name, x.id, false, x.id === m.model)));
  } else if (m.type === 'user') {
    log.querySelector('.empty')?.remove();
    const bubble = el('div', 'msg user', m.text);
    if (m.attached) bubble.append(el('div', 'attached', `Page: ${m.attached}`));
    current = el('div', 'msg assistant');
    current.append(el('span', 'thinking', 'Thinking…'));
    raw = '';
    log.append(bubble, current);
    if (!busy) setBusy(true);
    $('input').value = '';
    setInclude(false);
    toBottom();
  } else if (m.type === 'delta' && current) {
    raw += m.text;
    if (!queued) { queued = true; setTimeout(render, 80); }
  } else if (m.type === 'done') {
    if (m.discard) raw = '';
    finish();
    if (m.notice) log.append(el('div', 'notice', m.notice));
    toBottom();
  } else if (m.type === 'error') {
    finish();
    log.querySelector('.empty')?.remove();
    log.append(el('div', 'notice error', m.message));
    toBottom();
  } else if (m.type === 'reset') {
    current = null;
    raw = '';
    setBusy(false);
    showEmpty();
  }
});

showEmpty();
post('ready');
</script>
</body>
</html>
"""";
}
