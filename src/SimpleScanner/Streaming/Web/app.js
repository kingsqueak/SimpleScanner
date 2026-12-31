"use strict";

const LOW = -120;
const HIGH = -30;
const HEADERS_POST = { "X-SimpleScanner": "1", "Content-Type": "application/json" };

const state = {
  radios: [],           // latest brief radio records
  cards: new Map(),     // path -> display card refs
  audio: new Map(),     // path -> { el, volume }
  history: new Map(),   // path -> [{ t, r }]
  route: { view: "displays", radio: 1, subtab: "freqs" },
  heardTimer: 0,
  heardKey: "",
  heardData: [],
  heardFilter: "",
  freqMode: "all",
  freqFilter: "",
  groupFilter: "",
  scanData: null,
  paramsData: null,
  pollTimer: 0,
};

function el(tag, cls, parent, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined && text !== null) e.textContent = String(text);
  if (parent) parent.appendChild(e);
  return e;
}

function pct(level) {
  return Math.max(0, Math.min(100, ((level - LOW) / (HIGH - LOW)) * 100));
}

function fmtDur(sec) {
  const s = Math.round(sec || 0);
  if (s < 1) return "";
  if (s < 60) return s + " s";
  return Math.floor(s / 60) + "m " + (s % 60) + "s";
}

async function apiGet(path) {
  const res = await fetch(path, { cache: "no-store" });
  if (!res.ok) throw new Error(res.status);
  return res.json();
}

async function apiPost(path, body) {
  const res = await fetch(path, {
    method: "POST",
    headers: HEADERS_POST,
    body: JSON.stringify(body || {}),
    cache: "no-store",
  });
  if (!res.ok) throw new Error(res.status);
  return res.json();
}

// ---- Persistent audio pool (survives route changes) ----

function toggleAudio(path) {
  const existing = state.audio.get(path);
  if (existing) {
    existing.el.pause();
    existing.el.removeAttribute("src");
    existing.el.load();
    state.audio.delete(path);
    syncAudioUi();
    return;
  }
  const c = state.cards.get(path);
  const volume = c ? Number(c.vol.value) : 1;
  const a = new Audio(path + "?" + Date.now());
  a.volume = volume;
  a.onerror = () => {
    const cur = state.audio.get(path);
    if (cur && cur.el === a) {
      state.audio.delete(path);
      syncAudioUi();
      const card = state.cards.get(path);
      if (card) card.play.textContent = "Retry";
    }
  };
  a.onended = a.onerror;
  state.audio.set(path, { el: a, volume });
  syncAudioUi();
  a.play().catch(() => {
    const cur = state.audio.get(path);
    if (cur && cur.el === a) {
      state.audio.delete(path);
      syncAudioUi();
    }
  });
}

function setAudioVolume(path, value) {
  const cur = state.audio.get(path);
  if (cur) {
    cur.volume = value;
    cur.el.volume = value;
  }
}

function syncAudioUi() {
  for (const [path, c] of state.cards) {
    const playing = state.audio.has(path);
    c.play.textContent = playing ? "Stop" : "Listen";
    c.play.classList.toggle("on", playing);
  }
  const np = document.getElementById("now-playing");
  np.replaceChildren();
  for (const path of state.audio.keys()) {
    const r = state.radios.find((x) => x.path === path);
    const chip = el("button", "np-chip", np);
    chip.type = "button";
    chip.title = "Stop listening to " + (r ? r.name : path);
    el("span", "np-dot", chip);
    el("span", "", chip, (r ? r.name : path) + " · Stop");
    chip.onclick = () => toggleAudio(path);
  }
}

function lagOf(path) {
  const entry = state.audio.get(path);
  if (!entry) return 0;
  const a = entry.el;
  if (!a || a.paused || a.buffered.length === 0) return 0;
  return Math.max(0, a.buffered.end(a.buffered.length - 1) - a.currentTime) + 0.4;
}

// ---- Routing ----

function parseHash() {
  const raw = (location.hash || "#/").replace(/^#\/?/, "");
  const parts = raw.split("/").filter(Boolean);
  if (parts[0] === "heard") {
    const n = Math.max(1, parseInt(parts[1] || "1", 10) || 1);
    return { view: "heard", radio: n, subtab: "freqs" };
  }
  if (parts[0] === "setup") {
    const sub = parts[1] === "groups" || parts[1] === "params" ? parts[1] : "freqs";
    const n = state.route.radio || 1;
    return { view: "setup", radio: n, subtab: sub };
  }
  return { view: "displays", radio: state.route.radio || 1, subtab: "freqs" };
}

function applyRoute() {
  state.route = parseHash();
  const { view, subtab } = state.route;

  document.getElementById("view-displays").hidden = view !== "displays";
  document.getElementById("view-heard").hidden = view !== "heard";
  document.getElementById("view-setup").hidden = view !== "setup";

  for (const a of document.querySelectorAll("[data-nav]")) {
    a.classList.toggle("active", a.dataset.nav === view);
  }
  for (const a of document.querySelectorAll("[data-subtab]")) {
    a.classList.toggle("active", a.dataset.subtab === subtab);
  }

  document.getElementById("sub-freqs").hidden = subtab !== "freqs";
  document.getElementById("sub-groups").hidden = subtab !== "groups";
  document.getElementById("sub-params").hidden = subtab !== "params";

  clearInterval(state.heardTimer);
  state.heardTimer = 0;

  if (view === "heard") {
    renderHeardRadios();
    state.heardKey = "";
    loadHeard();
    state.heardTimer = setInterval(loadHeard, 1000);
  } else if (view === "setup") {
    renderSetupRadios();
    setSetupNote("");
    if (subtab === "params") loadParams();
    else loadScan();
  }
}

window.addEventListener("hashchange", applyRoute);

// ---- Displays view ----

function ensureCard(r) {
  let c = state.cards.get(r.path);
  if (c) return c;
  const host = document.getElementById("radios");
  const root = el("section", "display-card", host);

  const labelRow = el("div", "card-label-row", root);
  const name = el("span", "radio-name", labelRow, r.name);
  const listeners = el("span", "listeners-tag", labelRow, "");

  const lcd = el("div", "lcd", root);

  // Header line (shared style for single & slots)
  const header = el("div", "lcd-header", lcd);
  const band = el("div", "lcd-band", header, "");
  const flags = el("div", "lcd-flags", header);
  const flOv = el("span", "flag", flags, "OVERLOAD");
  const flEnc = el("span", "flag", flags, "ENCRYPTED");
  const flMute = el("span", "flag", flags, "MUTE");
  const flStereo = el("span", "flag stereo", flags, "STEREO");
  const mode = el("span", "lcd-mode", flags, "");
  const rx = el("span", "badge-rx", flags, "RX");

  // Single-channel body
  const singleBody = el("div", "", lcd);
  const detail = el("div", "lcd-detail", singleBody, "");
  const info = el("div", "lcd-info", singleBody, "");
  const freqRow = el("div", "lcd-freq-row", singleBody);
  const freq = el("div", "lcd-freq", freqRow, "");
  const unit = el("span", "lcd-unit", freqRow, "MHz");
  const digital = el("div", "lcd-digital", singleBody, "");
  const meterRow = el("div", "meter-row", singleBody);
  const track = el("div", "meter-track", meterRow);
  const fill = el("div", "meter-fill", track);
  const sqMark = el("div", "meter-sq", track);
  const db = el("span", "meter-db", meterRow, "");

  // 4-slot Multi Monitor body
  const slotsBody = el("div", "slots-list", lcd);
  slotsBody.hidden = true;
  const slots = [];
  for (let i = 0; i < 4; i++) {
    const row = el("div", "slot-row empty", slotsBody);
    const sSeat = el("span", "slot-seat", row, "");
    const sFreq = el("span", "slot-freq", row, "—");
    const sTitle = el("span", "slot-title", row, "");
    const sDig = el("span", "slot-digital", row, "");
    const sMeterWrap = el("div", "slot-meter", row);
    const sTrack = el("div", "meter-track mini", sMeterWrap);
    const sFill = el("div", "meter-fill", sTrack);
    const sSq = el("div", "meter-sq", sTrack);
    const sLamp = el("div", "slot-lamp", row);
    const sBadge = el("span", "badge-rx", sLamp, "");
    const sSub = el("div", "slot-sub", row);
    const sDetail = el("span", "slot-detail", sSub, "");
    const sInfo = el("span", "", sSub, "");
    const sActs = el("div", "slot-actions", row);
    const sSkip = el("button", "", sActs, "Skip");
    const sAvoid = el("button", "", sActs, "Avoid");
    sSkip.type = "button";
    sAvoid.type = "button";
    sSkip.onclick = () => sendAction(c, r.number, { action: "slotSkip", seat: i });
    sAvoid.onclick = () => sendAction(c, r.number, { action: "slotAvoid", seat: i });
    slots.push({ row, sSeat, sFreq, sTitle, sDig, sFill, sSq, sBadge, sDetail, sInfo, sSkip, sAvoid });
  }

  const footer = el("div", "lcd-footer", lcd);
  const gain = el("span", "", footer, "");
  const device = el("span", "", footer, "");

  // Slim control row
  const ctl = el("div", "ctl-strip", root);
  const audioBox = el("div", "ctl-audio", ctl);
  const play = el("button", "", audioBox, "Listen");
  play.type = "button";
  const vol = el("input", "", audioBox);
  vol.type = "range";
  vol.min = "0";
  vol.max = "1";
  vol.step = "0.05";
  vol.value = "1";
  vol.title = "Volume on this device";

  const btns = el("div", "ctl-btns", ctl);
  const scan = el("button", "", btns, "Scan");
  const multi = el("button", "", btns, "Multi");
  const trunk = el("button", "", btns, "Trunk");
  const skip = el("button", "", btns, "Skip");
  const avoid = el("button", "", btns, "Avoid");
  const heard = el("a", "btn-link", btns, "Heard");
  heard.href = "#/heard/" + r.number;
  for (const b of [scan, multi, trunk, skip, avoid]) b.type = "button";

  const note = el("div", "note", root, "");
  const statusLine = el("div", "status-line", root, "");

  c = {
    path: r.path,
    number: r.number,
    root,
    name,
    listeners,
    band,
    flOv,
    flEnc,
    flMute,
    flStereo,
    mode,
    rx,
    singleBody,
    detail,
    info,
    freq,
    unit,
    digital,
    fill,
    sqMark,
    db,
    slotsBody,
    slots,
    gain,
    device,
    play,
    vol,
    scan,
    multi,
    trunk,
    skip,
    avoid,
    heard,
    note,
    statusLine,
    noteTimer: 0,
    busy: false,
    now: r,
  };

  play.onclick = () => toggleAudio(r.path);
  vol.oninput = () => setAudioVolume(r.path, Number(vol.value));
  scan.onclick = () => sendAction(c, r.number, { action: "scan" });
  multi.onclick = () => sendAction(c, r.number, { action: "multi" });
  trunk.onclick = () => sendAction(c, r.number, { action: "trunk" });
  skip.onclick = () => sendAction(c, r.number, { action: "skip" });
  avoid.onclick = () => sendAction(c, r.number, { action: "avoid" });

  state.cards.set(r.path, c);
  syncAudioUi();
  return c;
}

function cardNote(c, msg) {
  clearTimeout(c.noteTimer);
  c.note.textContent = msg || "";
  if (msg) c.noteTimer = setTimeout(() => { c.note.textContent = ""; }, 5000);
}

async function sendAction(c, number, payload) {
  if (c.busy) return;
  c.busy = true;
  updateButtons(c);
  try {
    const j = await apiPost("/api/radio/" + number + "/action", payload);
    if (!j.ok) cardNote(c, j.message || "The scanner could not do that");
  } catch (e) {
    cardNote(c, "The scanner did not answer");
  }
  c.busy = false;
  refreshNow();
}

function updateButtons(c) {
  const r = c.now;
  if (!r) return;
  const d = r.display;
  const on = r.on;
  const scanning = d ? d.scanning : r.scanning;
  const multiOn = d ? d.multiMonitor : false;
  const trunkOn = d ? d.trunking : false;
  c.scan.textContent = scanning ? "Stop" : "Scan";
  c.scan.classList.toggle("on", on && scanning);
  c.scan.disabled = c.busy || !on;
  c.multi.classList.toggle("on", multiOn);
  c.multi.disabled = c.busy;
  c.trunk.classList.toggle("on", trunkOn);
  c.trunk.disabled = c.busy || !on;
  c.skip.disabled = c.busy || !on || !r.canSkip;
  c.avoid.disabled = c.busy || !on || !r.canAvoid;
  if (d && d.showSlots && d.slots) {
    for (let i = 0; i < c.slots.length; i++) {
      const s = d.slots[i];
      const ui = c.slots[i];
      ui.sSkip.disabled = c.busy || !s || !s.holding;
      ui.sAvoid.disabled = c.busy || !s || !s.holding || !s.canAvoid;
    }
  }
  const n = r.callCount || 0;
  c.heard.textContent = n > 0 ? "Heard (" + n + ")" : "Heard";
}

function renderCardDisplay(c, r) {
  c.name.textContent = r.name;
  const l = r.listeners || 0;
  c.listeners.textContent = (r.stereo ? "Stereo" : "Mono") + " · " + r.kbps + "k" + (l > 0 ? " · " + l + " listening" : "");
  const d = r.display;
  if (!d) {
    c.band.textContent = r.on ? (r.title || "—") : "Radio off";
    c.band.classList.toggle("off", !r.on);
    c.singleBody.hidden = false;
    c.slotsBody.hidden = true;
    c.flOv.hidden = c.flEnc.hidden = c.flMute.hidden = c.flStereo.hidden = true;
    c.mode.textContent = "";
    c.rx.classList.toggle("open", r.on && r.open);
    c.freq.textContent = "—";
    c.freq.classList.toggle("off", !r.on);
    c.fill.style.width = (r.on ? pct(r.level) : 0) + "%";
    c.fill.classList.toggle("open", r.open);
    c.sqMark.hidden = true;
    c.db.textContent = r.on ? Math.round(r.level) + " dB" : "";
    return;
  }

  c.flOv.hidden = !d.overloaded;
  c.flMute.hidden = !d.muted;
  c.flEnc.hidden = d.showSlots || !d.encrypted;
  c.flStereo.hidden = d.showSlots || !d.stereo;
  c.mode.hidden = d.showSlots;
  c.rx.hidden = d.showSlots;

  c.device.textContent = d.device || (d.on ? "" : "Off");
  c.gain.textContent = d.gain || "";
  c.statusLine.textContent = d.status || "";

  if (d.showSlots) {
    c.singleBody.hidden = true;
    c.slotsBody.hidden = false;
    c.band.textContent = d.slotsHeader || "MULTI";
    c.band.classList.toggle("off", !d.on);

    for (let i = 0; i < 4; i++) {
      const s = d.slots && d.slots[i];
      const ui = c.slots[i];
      if (!s || !s.holding) {
        ui.row.className = "slot-row empty";
        ui.sSeat.textContent = s ? s.seatLabel : "";
        ui.sFreq.textContent = "—";
        ui.sTitle.textContent = "";
        ui.sDig.textContent = "";
        ui.sDig.className = "slot-digital";
        ui.sFill.style.width = "0%";
        ui.sFill.classList.remove("open");
        ui.sSq.hidden = true;
        ui.sBadge.hidden = true;
        ui.sDetail.textContent = "";
        ui.sInfo.textContent = "";
        continue;
      }
      ui.row.className = "slot-row" + (s.waiting ? " waiting" : "");
      ui.sSeat.textContent = s.seatLabel;
      ui.sFreq.textContent = s.freq || "—";
      ui.sTitle.textContent = s.title || "";
      if (s.digital) {
        ui.sDig.textContent = s.digital;
        ui.sDig.className = "slot-digital dig" + (s.encrypted ? " enc" : "");
      } else {
        ui.sDig.textContent = s.mode || "";
        ui.sDig.className = "slot-digital";
      }
      ui.sFill.style.width = pct(s.level) + "%";
      ui.sFill.classList.toggle("open", s.open);
      ui.sSq.hidden = !d.squelchOn;
      ui.sSq.style.left = pct(d.squelchDb) + "%";
      if (s.open) {
        ui.sBadge.hidden = false;
        ui.sBadge.textContent = "RX";
        ui.sBadge.className = "badge-rx open";
      } else if (s.waiting) {
        ui.sBadge.hidden = false;
        ui.sBadge.textContent = "WAIT";
        ui.sBadge.className = "badge-rx wait";
      } else {
        ui.sBadge.hidden = true;
      }
      ui.sDetail.textContent = s.detail || "";
      ui.sInfo.textContent = s.info ? (s.detail ? " · " + s.info : s.info) : "";
    }
    return;
  }

  c.singleBody.hidden = false;
  c.slotsBody.hidden = true;
  c.band.textContent = d.on ? (d.bandName || "—") : "Radio off";
  c.band.classList.toggle("off", !d.on);
  c.mode.textContent = d.mode || "";
  c.rx.classList.toggle("open", d.on && d.open);
  c.detail.textContent = d.on ? (d.detail || "") : "";
  c.info.textContent = d.on ? (d.info || "") : "";
  c.freq.textContent = d.freq || "—";
  c.freq.classList.toggle("off", !d.on);
  c.unit.hidden = !d.freq;
  c.digital.textContent = d.on ? (d.digital || "") : "";
  c.digital.classList.toggle("enc", d.encrypted);
  c.fill.style.width = (d.on ? pct(d.level) : 0) + "%";
  c.fill.classList.toggle("open", d.on && d.open);
  c.sqMark.hidden = !d.on || !d.squelchOn;
  c.sqMark.style.left = pct(d.squelchDb) + "%";
  c.db.textContent = d.on ? Math.round(d.level) + " dB" : "";
}

// ---- Last Heard view ----

function renderHeardRadios() {
  const host = document.getElementById("heard-radios");
  host.replaceChildren();
  if (state.radios.length <= 1) return;
  for (const r of state.radios) {
    const b = el("button", r.number === state.route.radio ? "active" : "", host, r.name);
    b.type = "button";
    b.onclick = () => { location.hash = "#/heard/" + r.number; };
  }
}

async function loadHeard() {
  if (state.route.view !== "heard") return;
  const n = state.route.radio;
  try {
    const j = await apiGet("/api/radio/" + n + "/calls");
    state.heardData = j.calls || [];
    const top = state.heardData[0];
    const key = [n, state.heardData.length, top ? top.id + ":" + top.seconds + ":" + top.digital : "", state.heardFilter].join("|");
    if (key === state.heardKey) return;
    state.heardKey = key;
    renderHeardList();
  } catch (e) {
    // quiet; banner handles full disconnects
  }
}

function renderHeardList() {
  const q = state.heardFilter.trim().toLowerCase();
  const list = q
    ? state.heardData.filter((c) =>
        [c.title, c.freq, c.detail, c.digital, c.seat].some((v) => (v || "").toLowerCase().includes(q)))
    : state.heardData;

  const host = document.getElementById("heard-list");
  host.replaceChildren();
  document.getElementById("heard-empty").hidden = list.length > 0;
  document.getElementById("heard-count").textContent = list.length + (list.length === 1 ? " call" : " calls");

  for (const c of list) {
    const row = el("div", "heard-row", host);
    el("span", "heard-time", row, new Date(c.at).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" }));
    el("span", "heard-dur", row, fmtDur(c.seconds));
    el("span", "heard-freq", row, c.freq || "");
    el("span", "heard-title", row, c.title || "");
    el("span", "heard-detail", row, c.detail || "");
    const dig = el("span", "heard-dig" + (c.encrypted ? " enc" : ""), row, c.digital || "");
    if (c.seat) el("span", "seat-pill", row, c.seat);
    else el("span", "", row, "");
    const tune = el("button", "heard-tune", row, "Tune");
    tune.type = "button";
    tune.disabled = !c.freq;
    tune.onclick = async () => {
      const mhz = parseFloat(c.freq);
      if (!Number.isFinite(mhz)) return;
      try {
        await apiPost("/api/radio/" + state.route.radio + "/tune", { mhz });
        refreshNow();
      } catch (e) { }
    };
  }
}

// ---- Scan & Settings view ----

let setupNoteTimer = 0;
function setSetupNote(msg) {
  clearTimeout(setupNoteTimer);
  document.getElementById("setup-note").textContent = msg || "";
  if (msg) setupNoteTimer = setTimeout(() => { document.getElementById("setup-note").textContent = ""; }, 5000);
}

function renderSetupRadios() {
  const host = document.getElementById("setup-radios");
  host.replaceChildren();
  if (state.radios.length <= 1) return;
  for (const r of state.radios) {
    const b = el("button", r.number === state.route.radio ? "active" : "", host, r.name);
    b.type = "button";
    b.onclick = () => {
      state.route.radio = r.number;
      renderSetupRadios();
      if (state.route.subtab === "params") loadParams();
      else loadScan();
    };
  }
}

async function loadScan() {
  const n = state.route.radio;
  try {
    state.scanData = await apiGet("/api/radio/" + n + "/scan");
    renderFreqList();
    renderGroups();
  } catch (e) {
    setSetupNote("Could not load scan list.");
  }
}

function renderFreqList() {
  if (!state.scanData) return;
  const q = state.freqFilter.trim().toLowerCase();
  const mode = state.freqMode;
  const rows = (state.scanData.frequencies || []).filter((f) => {
    if (mode === "on" && !f.scan) return false;
    if (mode === "off" && f.scan) return false;
    if (!q) return true;
    return f.freq.startsWith(q) || [f.name, f.tag, f.agency, f.mode].some((v) => (v || "").toLowerCase().includes(q));
  });

  const host = document.getElementById("freq-list");
  host.replaceChildren();
  document.getElementById("freq-empty").hidden = rows.length > 0;
  document.getElementById("freq-count").textContent =
    state.scanData.activeCount + " of " + state.scanData.frequencies.length + " enabled";

  for (const f of rows) {
    const row = el("div", "freq-row" + (f.tuned ? " tuned" : "") + (!f.scan ? " disabled" : ""), host);
    const cb = el("input", "", row);
    cb.type = "checkbox";
    cb.checked = f.scan;
    cb.ariaLabel = "Scan " + f.freq + " " + f.name;
    cb.onchange = async () => {
      cb.disabled = true;
      try {
        const j = await apiPost("/api/radio/" + state.route.radio + "/freq-scan", { place: f.place, scan: cb.checked });
        if (!j.ok) {
          cb.checked = !cb.checked;
          setSetupNote(j.message || "Could not update frequency.");
        } else {
          f.scan = cb.checked;
          state.scanData.activeCount = j.activeCount;
          row.classList.toggle("disabled", !f.scan);
          document.getElementById("freq-count").textContent =
            state.scanData.activeCount + " of " + state.scanData.frequencies.length + " enabled";
        }
      } catch (e) {
        cb.checked = !cb.checked;
        setSetupNote("The scanner did not answer.");
      }
      cb.disabled = false;
    };
    el("span", "freq-mhz", row, f.freq);
    el("span", "freq-name", row, f.name);
    el("span", "freq-tag", row, f.tag || f.mode);
    const tune = el("button", "heard-tune", row, "Tune");
    tune.type = "button";
    tune.onclick = async () => {
      try {
        const j = await apiPost("/api/radio/" + state.route.radio + "/tune", { place: f.place });
        if (!j.ok) setSetupNote(j.message || "Could not tune.");
        else loadScan();
      } catch (e) {
        setSetupNote("The scanner did not answer.");
      }
    };
  }
}

function renderGroups() {
  if (!state.scanData) return;
  const q = state.groupFilter.trim().toLowerCase();
  const host = document.getElementById("groups-container");
  host.replaceChildren();
  const sections = [
    ["User Groups", state.scanData.groups.user || []],
    ["Location", state.scanData.groups.location || []],
    ["Tag", state.scanData.groups.tag || []],
  ];
  for (const [heading, items] of sections) {
    const shown = q ? items.filter((g) => g.label.toLowerCase().includes(q)) : items;
    if (shown.length === 0) continue;
    const col = el("div", "group-col", host);
    el("h3", "", col, heading);
    for (const g of shown) {
      const label = el("label", "group-item", col);
      const cb = el("input", "", label);
      cb.type = "checkbox";
      cb.checked = g.selected;
      cb.onchange = async () => {
        cb.disabled = true;
        try {
          const j = await apiPost("/api/radio/" + state.route.radio + "/groups", { group: g.name, selected: cb.checked });
          if (!j.ok) {
            cb.checked = !cb.checked;
            setSetupNote(j.message || "Could not update group.");
          } else {
            await loadScan();
          }
        } catch (e) {
          cb.checked = !cb.checked;
          setSetupNote("The scanner did not answer.");
        }
        cb.disabled = false;
      };
      el("span", "g-name", label, g.label);
      el("span", "g-count", label, g.count);
    }
  }
}

async function loadParams() {
  const n = state.route.radio;
  try {
    state.paramsData = await apiGet("/api/radio/" + n + "/params");
    renderParams();
  } catch (e) {
    setSetupNote("Could not load parameters.");
  }
}

function fillSelect(sel, choices, selectedValue) {
  sel.replaceChildren();
  for (const c of choices || []) {
    const opt = el("option", "", sel, c.label);
    opt.value = String(c.value);
    if (Math.abs(Number(c.value) - Number(selectedValue)) < 0.001) opt.selected = true;
  }
}

function renderParams() {
  const p = state.paramsData;
  if (!p) return;
  document.getElementById("tune-mhz").value = p.freqText || "";
  fillSelect(document.getElementById("param-step"), p.steps, p.stepHz);
  fillSelect(document.getElementById("param-avoid"), p.avoidChoices, p.avoidMinutes);
  fillSelect(document.getElementById("param-resume"), p.resumeChoices, p.resumeSeconds);
  fillSelect(document.getElementById("param-multihang"), p.multiHangChoices, p.multiHangSeconds);

  for (const b of document.querySelectorAll("#param-mode button")) {
    const active = p.autoMode ? b.dataset.mode === "AUTO" : b.dataset.mode === p.mode;
    b.classList.toggle("on", active);
  }

  const sq = document.getElementById("param-squelch");
  sq.value = String(Math.round(p.squelchDb));
  document.getElementById("param-squelch-val").textContent = p.squelchOn ? Math.round(p.squelchDb) + " dB" : "Off";
  document.getElementById("param-autosq").classList.toggle("on", !!p.autoSquelch);
  document.getElementById("param-tsql").classList.toggle("on", !!p.toneSquelch);
  document.getElementById("param-eq").classList.toggle("on", !!p.shapingOn);

  const pwr = document.getElementById("param-power");
  pwr.textContent = p.isOn ? "Power On" : "Power Off";
  pwr.classList.toggle("on", !!p.isOn);
  pwr.disabled = !!p.isBusy;

  document.getElementById("param-stream-info").textContent =
    (p.stereo ? "Joint stereo" : "Mono") + " · " + p.kbps + " kbps · " + (p.listeners || 0) + " listening";
}

async function postParams(patch) {
  try {
    const j = await apiPost("/api/radio/" + state.route.radio + "/params", patch);
    if (!j.ok) setSetupNote(j.message || "Could not update setting.");
    else await loadParams();
  } catch (e) {
    setSetupNote("The scanner did not answer.");
  }
}

// Wire static UI controls
document.getElementById("heard-filter").oninput = (e) => {
  state.heardFilter = e.target.value;
  renderHeardList();
};
document.getElementById("freq-filter").oninput = (e) => {
  state.freqFilter = e.target.value;
  renderFreqList();
};
for (const b of document.querySelectorAll("#freq-mode button")) {
  b.onclick = () => {
    state.freqMode = b.dataset.fmode;
    for (const o of document.querySelectorAll("#freq-mode button")) o.classList.toggle("active", o === b);
    renderFreqList();
  };
}
document.getElementById("group-filter").oninput = (e) => {
  state.groupFilter = e.target.value;
  renderGroups();
};
document.getElementById("groups-all").onclick = async () => {
  await apiPost("/api/radio/" + state.route.radio + "/groups", { all: true });
  await loadScan();
};
document.getElementById("groups-none").onclick = async () => {
  await apiPost("/api/radio/" + state.route.radio + "/groups", { all: false });
  await loadScan();
};

document.getElementById("tune-form").onsubmit = async (e) => {
  e.preventDefault();
  const mhz = parseFloat(document.getElementById("tune-mhz").value.replace(",", "."));
  if (!Number.isFinite(mhz) || mhz <= 0) {
    setSetupNote("Enter a valid frequency in MHz.");
    return;
  }
  const j = await apiPost("/api/radio/" + state.route.radio + "/tune", { mhz });
  if (!j.ok) setSetupNote(j.message || "Could not tune.");
  else loadParams();
};
document.getElementById("step-down").onclick = async () => {
  await apiPost("/api/radio/" + state.route.radio + "/action", { action: "stepDown" });
  loadParams();
};
document.getElementById("step-up").onclick = async () => {
  await apiPost("/api/radio/" + state.route.radio + "/action", { action: "stepUp" });
  loadParams();
};
document.getElementById("param-step").onchange = (e) => postParams({ stepHz: Number(e.target.value) });
for (const b of document.querySelectorAll("#param-mode button")) {
  b.onclick = () => {
    if (b.dataset.mode === "AUTO") postParams({ autoMode: true });
    else postParams({ mode: b.dataset.mode });
  };
}
const sqInput = document.getElementById("param-squelch");
sqInput.oninput = () => {
  const v = Number(sqInput.value);
  document.getElementById("param-squelch-val").textContent = v <= -140 ? "Off" : v + " dB";
};
sqInput.onchange = () => postParams({ squelchDb: Number(sqInput.value) });
document.getElementById("param-autosq").onclick = () => postParams({ autoSquelch: !(state.paramsData && state.paramsData.autoSquelch) });
document.getElementById("param-tsql").onclick = () => postParams({ toneSquelch: !(state.paramsData && state.paramsData.toneSquelch) });
document.getElementById("param-eq").onclick = () => postParams({ shapingOn: !(state.paramsData && state.paramsData.shapingOn) });
document.getElementById("param-power").onclick = async () => {
  if (state.paramsData && state.paramsData.isOn && !confirm("Turn off this receiver?")) return;
  const j = await apiPost("/api/radio/" + state.route.radio + "/action", { action: "power" });
  if (!j.ok) setSetupNote(j.message || "Could not change power state.");
  await loadParams();
};
document.getElementById("param-avoid").onchange = (e) => postParams({ avoidMinutes: Number(e.target.value) });
document.getElementById("param-resume").onchange = (e) => postParams({ resumeSeconds: Number(e.target.value) });
document.getElementById("param-multihang").onchange = (e) => postParams({ multiHangSeconds: Number(e.target.value) });

// ---- Polling & lagged display refresh ----

function refreshNow() {
  clearTimeout(state.pollTimer);
  poll();
}

async function poll() {
  try {
    const j = await apiGet("/status?brief=1");
    const now = performance.now() / 1000;
    document.getElementById("gone").style.display = "none";
    const radios = j.radios || [];
    const prevCount = state.radios.length;
    state.radios = radios;
    document.getElementById("sub").textContent = radios.length === 1 ? "1 radio" : radios.length + " radios";

    for (const r of radios) {
      const c = ensureCard(r);
      c.now = r;
      updateButtons(c);
      let h = state.history.get(r.path);
      if (!h) { h = []; state.history.set(r.path, h); }
      h.push({ t: now, r });
      while (h.length > 2 && h[1].t < now - 30) h.shift();
    }

    if (prevCount !== radios.length) {
      if (state.route.view === "heard") renderHeardRadios();
      if (state.route.view === "setup") renderSetupRadios();
      syncAudioUi();
    }
  } catch (e) {
    document.getElementById("gone").style.display = "block";
  }
  clearTimeout(state.pollTimer);
  state.pollTimer = setTimeout(poll, 500);
}

setInterval(() => {
  if (state.route.view !== "displays") return;
  const now = performance.now() / 1000;
  for (const [path, c] of state.cards) {
    const h = state.history.get(path);
    if (!h || h.length === 0) continue;
    const delay = lagOf(path);
    let pick = h[0];
    for (const item of h) if (item.t <= now - delay) pick = item;
    renderCardDisplay(c, pick.r);
  }
}, 200);

applyRoute();
poll();
