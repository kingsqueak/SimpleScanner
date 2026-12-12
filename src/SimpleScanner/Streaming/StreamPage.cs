// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Streaming;

/// <summary>
/// The stream server's web page: a card for each radio with a player, what its display says, its signal level, the
/// Scan (Stop), Skip and Avoid buttons, and the calls heard lately. It asks /status twice a second. The text is held back by as much as the player has buffered, so
/// it changes when the sound it describes is heard, not a few seconds before. Everything from the scanner is put on the
/// page as text, never as markup.
/// </summary>
internal static class StreamPage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>SimpleScanner</title>
<style>
  :root { color-scheme: dark; --amber: #ffb43c; --dim: #a07a3c; --bg: #121212; --card: #1d1d1d; --line: #2c2c2c; }
  * { box-sizing: border-box; }
  body { margin: 0; background: var(--bg); color: #ddd; font: 15px/1.4 -apple-system, "Segoe UI", Roboto, sans-serif; }
  header { padding: 14px 18px; display: flex; align-items: baseline; gap: 12px; border-bottom: 1px solid var(--line); }
  header h1 { margin: 0; font-size: 18px; font-weight: 600; color: #eee; }
  header span { color: #888; font-size: 13px; }
  main { display: grid; grid-template-columns: repeat(auto-fit, minmax(330px, 1fr)); gap: 14px; padding: 14px; }
  .card { background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 12px 14px; }
  .top { display: flex; align-items: center; gap: 10px; }
  .name { font-weight: 600; flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  button { background: #2a2a2a; color: #eee; border: 1px solid #444; border-radius: 6px; padding: 6px 14px; font: inherit; cursor: pointer; min-width: 74px; }
  button.on { background: var(--amber); color: #111; border-color: var(--amber); }
  button:disabled { color: #666; border-color: #333; background: #222; cursor: default; }
  .ctl { margin-top: 10px; display: flex; gap: 8px; }
  .ctl button { flex: 1; min-width: 0; padding: 8px 6px; }
  .note { color: #e0a060; font-size: 13px; margin-top: 6px; min-height: 0; }
  input[type=range] { width: 90px; accent-color: var(--amber); }
  .lcd { margin-top: 10px; background: #0b0b0b; border-radius: 6px; padding: 10px 12px; min-height: 64px; }
  .title { color: var(--amber); font: 600 17px/1.3 ui-monospace, Menlo, Consolas, monospace; word-break: break-word; }
  .title.off { color: var(--dim); }
  .meter { margin-top: 8px; display: flex; align-items: center; gap: 8px; color: #999; font-size: 12px; }
  .bar { flex: 1; height: 8px; background: #262626; border-radius: 4px; overflow: hidden; }
  .bar div { height: 100%; width: 0; background: var(--dim); transition: width .2s; }
  .bar div.open { background: var(--amber); }
  .dot { width: 9px; height: 9px; border-radius: 50%; background: #333; flex: none; }
  .dot.open { background: #4cd264; }
  h2 { font-size: 12px; font-weight: 600; letter-spacing: .06em; color: #888; margin: 12px 0 4px; }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  td { padding: 3px 4px; border-top: 1px solid var(--line); vertical-align: top; }
  td.t, td.s { color: #999; white-space: nowrap; width: 1%; }
  td.s { text-align: right; }
  .none { color: #777; font-size: 13px; }
  .gone { color: #e07060; padding: 10px 18px; display: none; }
</style>
</head>
<body>
<header><h1>SimpleScanner</h1><span id="sub">Connecting…</span></header>
<div class="gone" id="gone">The scanner is not answering. Trying again…</div>
<main id="radios"></main>
<script>
"use strict";
const cards = new Map();
const LOW = -120, HIGH = -30;

function el(tag, cls, parent, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  if (parent) parent.appendChild(e);
  return e;
}

function card(r) {
  let c = cards.get(r.path);
  if (c) return c;
  const root = el("section", "card", document.getElementById("radios"));
  const top = el("div", "top", root);
  const dot = el("span", "dot", top);
  const name = el("span", "name", top);
  const vol = el("input", "", top);
  vol.type = "range"; vol.min = 0; vol.max = 1; vol.step = 0.05; vol.value = 1; vol.title = "Volume on this device";
  const play = el("button", "", top, "Listen");
  const lcd = el("div", "lcd", root);
  const title = el("div", "title", lcd, "");
  const meter = el("div", "meter", lcd);
  const bar = el("div", "bar", meter);
  const fill = el("div", "", bar);
  const level = el("span", "", meter, "");
  const ctl = el("div", "ctl", root);
  const scan = el("button", "", ctl, "Scan");
  const skip = el("button", "", ctl, "Skip");
  const avoid = el("button", "", ctl, "Avoid");
  scan.title = "Scan the ticked channels of this radio's groups, or stop its scan, search or hunt";
  skip.title = "Leave the channel the scan has stopped on and carry on; in trunk mode, the call being followed";
  avoid.title = "Leave the channel the scan has stopped on and keep it out of the scan for a while. Not in Multi Monitor or trunk mode";
  const note = el("div", "note", root, "");
  el("h2", "", root, "HEARD LATELY");
  const calls = el("table", "", root);
  const none = el("div", "none", root, "Nothing yet.");
  c = { root, dot, name, vol, play, title, fill, level, calls, none, scan, skip, avoid, note, noteTimer: 0, busy: false, audio: null, history: [] };
  play.onclick = () => toggle(c, r.path);
  scan.onclick = () => press(c, r.path, "scan");
  skip.onclick = () => press(c, r.path, "skip");
  avoid.onclick = () => press(c, r.path, "avoid");
  vol.oninput = () => { if (c.audio) c.audio.volume = vol.value; };
  cards.set(r.path, c);
  return c;
}

function toggle(c, path) {
  if (c.audio) {
    c.audio.pause();
    c.audio.removeAttribute("src");
    c.audio.load();
    c.audio = null;
    c.play.textContent = "Listen";
    c.play.classList.remove("on");
    return;
  }
  const a = new Audio(path + "?" + Date.now());
  a.volume = c.vol.value;
  a.onerror = () => { if (c.audio === a) { toggle(c, path); c.play.textContent = "Retry"; } };
  a.onended = a.onerror;      // the server stopped, or dropped a player that fell behind
  c.audio = a;
  c.play.textContent = "Stop";
  c.play.classList.add("on");
  a.play().catch(() => { if (c.audio === a) toggle(c, path); });
}

// A button: the scanner does it, or says why not. The header marks it as from this page.
async function press(c, path, action) {
  if (c.busy) return;
  c.busy = true;
  showButtons(c);
  let message = null;
  try {
    const res = await fetch(path + "/" + action, { method: "POST", headers: { "X-SimpleScanner": "1" }, cache: "no-store" });
    if (!res.ok) throw new Error(res.status);
    const j = await res.json();
    if (!j.ok) message = j.message || "The scanner could not do that";
  } catch (e) {
    message = "The scanner did not answer";
  }
  c.busy = false;
  say(c, message);
  refresh();
}

function say(c, message) {
  clearTimeout(c.noteTimer);
  c.note.textContent = message || "";
  if (message) c.noteTimer = setTimeout(() => { c.note.textContent = ""; }, 5000);
}

// The buttons follow the scanner at once, not held back with the text: they are for what it is doing now.
function showButtons(c) {
  const r = c.now;
  if (!r) return;
  c.scan.textContent = r.scanning ? "Stop" : "Scan";
  c.scan.classList.toggle("on", r.on && r.scanning);
  c.scan.disabled = c.busy || !r.on;
  c.skip.disabled = c.busy || !r.on || !r.canSkip;
  c.avoid.disabled = c.busy || !r.on || !r.canAvoid;
}

// How far behind the scanner the player is: what it holds but has not played, and a little for the encoder.
function lag(c) {
  const a = c.audio;
  if (!a || a.paused || a.buffered.length === 0) return 0;
  return Math.max(0, a.buffered.end(a.buffered.length - 1) - a.currentTime) + 0.4;
}

function show(c, now) {
  const delay = lag(c);
  let s = c.history[0];
  for (const h of c.history) if (h.t <= now - delay) s = h;
  if (!s) return;
  const r = s.r;
  c.name.textContent = r.name;
  c.title.textContent = !r.on ? "Radio off" : (r.title || "—");
  c.title.classList.toggle("off", !r.on || !r.open);
  c.dot.classList.toggle("open", r.on && r.open);
  const pct = r.on ? Math.max(0, Math.min(100, (r.level - LOW) / (HIGH - LOW) * 100)) : 0;
  c.fill.style.width = pct + "%";
  c.fill.classList.toggle("open", r.open);
  c.level.textContent = r.on ? Math.round(r.level) + " dB" : "";
}

function showCalls(c, r) {
  c.calls.replaceChildren();
  for (const call of r.calls) {
    const tr = el("tr", "", c.calls);
    el("td", "t", tr, new Date(call.at).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" }));
    el("td", "", tr, call.title);
    el("td", "s", tr, call.seconds < 1 ? "" : call.seconds < 60 ? call.seconds + " s" : Math.floor(call.seconds / 60) + " min " + (call.seconds % 60) + " s");
  }
  c.none.style.display = r.calls.length ? "none" : "";
}

let polling = 0;
function refresh() { clearTimeout(polling); poll(); }

async function poll() {
  try {
    const res = await fetch("status", { cache: "no-store" });
    if (!res.ok) throw new Error(res.status);
    const j = await res.json();
    const now = performance.now() / 1000;
    document.getElementById("gone").style.display = "none";
    document.getElementById("sub").textContent = j.radios.length === 1 ? "1 radio" : j.radios.length + " radios";
    for (const r of j.radios) {
      const c = card(r);
      c.history.push({ t: now, r });
      c.now = r;
      showButtons(c);
      while (c.history.length > 2 && c.history[1].t < now - 30) c.history.shift();
      showCalls(c, r);
    }
  } catch (e) {
    document.getElementById("gone").style.display = "block";
  }
  clearTimeout(polling);
  polling = setTimeout(poll, 500);
}

setInterval(() => { const now = performance.now() / 1000; for (const c of cards.values()) show(c, now); }, 200);
poll();
</script>
</body>
</html>
""";
}
