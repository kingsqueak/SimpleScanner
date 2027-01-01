// Lightweight browser-state tests for the embedded web interface.
// Run with: node tests/web/app.test.mjs
// They execute the real Streaming/Web/app.js against a small DOM/fetch stub, so no browser or dev server is needed.

import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const source = fs.readFileSync(path.resolve(here, "../../src/SimpleScanner/Streaming/Web/app.js"), "utf8");

class ClassList {
  constructor() {
    this.set = new Set();
  }
  add(...names) { for (const n of names) this.set.add(n); }
  remove(...names) { for (const n of names) this.set.delete(n); }
  contains(name) { return this.set.has(name); }
  toggle(name, force) {
    const on = force === undefined ? !this.set.has(name) : !!force;
    if (on) this.set.add(name); else this.set.delete(name);
    return on;
  }
}

class Element {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase();
    this.children = [];
    this.parentNode = null;
    this.classList = new ClassList();
    this.dataset = {};
    this.style = {};
    this.hidden = false;
    this.disabled = false;
    this.checked = false;
    this.value = "";
    this.type = "";
    this.title = "";
    this.href = "";
    this.ariaLabel = "";
    this.selected = false;
    this.onclick = null;
    this.oninput = null;
    this.onchange = null;
    this.onsubmit = null;
  }
  get className() { return [...this.classList.set].join(" "); }
  set className(value) {
    this.classList.set = new Set(String(value || "").split(/\s+/).filter(Boolean));
  }
  set textContent(value) { this._text = String(value === undefined || value === null ? "" : value); }
  get textContent() { return this._text || ""; }
  appendChild(child) {
    child.parentNode = this;
    this.children.push(child);
    return child;
  }
  replaceChildren(...nodes) {
    for (const child of this.children) child.parentNode = null;
    this.children = [];
    for (const node of nodes) this.appendChild(node);
  }
  removeAttribute() { }
  load() { }
  pause() { }
  play() { return Promise.resolve(); }
}

class FakeDocument {
  constructor() {
    this.byId = new Map();
    this.modeButtons = ["AUTO", "AM", "NFM", "WFM"].map((mode) => {
      const b = new Element("button");
      b.dataset.mode = mode;
      return b;
    });
    this.freqModeButtons = ["all", "on", "off"].map((mode) => {
      const b = new Element("button");
      b.dataset.fmode = mode;
      return b;
    });
    this.navLinks = ["displays", "heard", "setup"].map((view) => {
      const a = new Element("a");
      a.dataset.nav = view;
      return a;
    });
    this.subtabLinks = ["freqs", "groups", "params"].map((subtab) => {
      const a = new Element("a");
      a.dataset.subtab = subtab;
      return a;
    });
  }
  createElement(tag) { return new Element(tag); }
  getElementById(id) {
    if (!this.byId.has(id)) {
      const e = new Element("div");
      e.id = id;
      this.byId.set(id, e);
    }
    return this.byId.get(id);
  }
  querySelector(selector) {
    if (selector === 'meta[name="ss-token"]') return { content: "test-token" };
    if (selector === "#tune-form button") return this.getElementById("tune-submit");
    throw new Error("Unsupported querySelector: " + selector);
  }
  querySelectorAll(selector) {
    if (selector === "[data-nav]") return this.navLinks;
    if (selector === "[data-subtab]") return this.subtabLinks;
    if (selector === "#param-mode button") return this.modeButtons;
    if (selector === "#freq-mode button") return this.freqModeButtons;
    if (selector === "#tune-form button") {
      return [this.getElementById("tune-submit"), this.getElementById("step-down"), this.getElementById("step-up")];
    }
    throw new Error("Unsupported querySelectorAll: " + selector);
  }
}

function scanData(number, name) {
  return {
    radio: { number, name: "Radio " + number },
    activeCount: 1,
    groups: { user: [], location: [], tag: [] },
    frequencies: [{
      place: 100000000, hz: 100e6, freq: "100.0000", name, mode: "NFM", tag: "", agency: "",
      scan: true, tuned: false,
    }],
  };
}

function paramsData(number, isOn, overrides = {}) {
  return {
    radio: { number, name: "Radio " + number },
    isOn, isBusy: false, frequencyHz: 145e6, freqText: "145.0000", autoMode: true, mode: "NFM",
    squelchDb: -100, squelchOn: true, autoSquelch: false, toneSquelch: false, shapingOn: false,
    multiMonitor: false, isTrunking: false, hasTrunkSystems: false, stepHz: 12500,
    steps: [{ label: "12.5 kHz", value: 12500 }],
    avoidMinutes: 1, avoidChoices: [{ label: "1 min", value: 1 }],
    resumeSeconds: 5, resumeChoices: [{ label: "5 s", value: 5 }],
    multiHangSeconds: 2, multiHangChoices: [{ label: "2 s", value: 2 }],
    kbps: 32, stereo: true, listeners: 0,
    ...overrides,
  };
}

function radio(number, on, extra = {}) {
  return {
    number, path: "/radio" + number, name: "Radio " + number, kbps: 32, stereo: true, on,
    title: "", open: false, level: -100, scanning: false, canSkip: false, canAvoid: false,
    listeners: 0, callCount: 0, display: null, ...extra,
  };
}

function call(id, seconds, title, detail = "", digital = "") {
  return {
    id, at: "2027-01-01T15:00:00Z", seconds, freq: "155.0000", title, detail, digital,
    seat: "", encrypted: false,
  };
}

function createApp() {
  const document = new FakeDocument();
  const fetchLog = [];
  const pending = [];
  const confirmCalls = [];
  const listeners = {};
  const timeouts = new Map();
  const intervals = new Map();
  let nextTimer = 1;
  let nowMs = 1000;
  let confirmAnswer = true;

  const sandbox = {
    document,
    location: { hash: "#/" },
    window: {
      addEventListener(name, fn) { listeners[name] = fn; },
    },
    fetch: (url, opts = {}) => {
      const callLog = {
        url,
        method: opts.method || "GET",
        headers: opts.headers || {},
        body: opts.body ? JSON.parse(opts.body) : null,
      };
      fetchLog.push(callLog);
      let settle;
      const promise = new Promise((resolve, reject) => {
        settle = {
          resolve(data, status = 200) {
            resolve({ ok: status >= 200 && status < 300, status, json: async () => data });
          },
          reject,
        };
      });
      pending.push({ ...callLog, settle });
      return promise;
    },
    confirm(msg) {
      confirmCalls.push(msg);
      return confirmAnswer;
    },
    performance: { now: () => nowMs },
    Audio: class {
      constructor() {
        this.buffered = { length: 0, end() { return 0; } };
        this.paused = true;
        this.currentTime = 0;
        this.volume = 1;
      }
    },
    setTimeout(fn, ms) {
      const id = nextTimer++;
      timeouts.set(id, { fn, ms });
      return id;
    },
    clearTimeout(id) { timeouts.delete(id); },
    setInterval(fn, ms) {
      const id = nextTimer++;
      intervals.set(id, { fn, ms });
      return id;
    },
    clearInterval(id) { intervals.delete(id); },
    console,
  };

  vm.createContext(sandbox);
  vm.runInContext(source, sandbox, { filename: "app.js" });
  const state = vm.runInContext("state", sandbox);

  const flush = async () => {
    await Promise.resolve();
    await new Promise((resolve) => setImmediate(resolve));
    await Promise.resolve();
  };

  const take = (url, method = "GET") => {
    const i = pending.findIndex((p) => p.url === url && p.method === method);
    assert.ok(i >= 0, `no pending ${method} ${url}; pending: ${pending.map((p) => p.method + " " + p.url).join(", ")}`);
    return pending.splice(i, 1)[0];
  };

  return {
    sandbox,
    document,
    state,
    fetchLog,
    pending,
    confirmCalls,
    flush,
    take,
    run(code) { return vm.runInContext(code, sandbox); },
    respond(url, data, { method = "GET", status = 200 } = {}) {
      take(url, method).settle.resolve(data, status);
    },
    setConfirm(value) { confirmAnswer = value; },
    advance(ms) { nowMs += ms; },
    async startup(radios) {
      await flush();
      this.respond("/status?brief=1", { radios });
      await flush();
    },
    go(hash) {
      sandbox.location.hash = hash;
      listeners.hashchange();
    },
  };
}

const freqName = (app) => {
  const row = app.document.getElementById("freq-list").children[0];
  return row.children.find((c) => c.className === "freq-name").textContent;
};

const heardRow = (app, title) => app.document.getElementById("heard-list").children
  .find((row) => row.children.find((c) => c.className === "heard-title").textContent === title);
const heardField = (row, cls) => row.children.find((c) => c.className === cls).textContent;

const tests = [];
const test = (name, fn) => tests.push({ name, fn });

test("radio switch clears stale setup data and ignores an older radio's scan response", async () => {
  const app = createApp();
  await app.startup([radio(1, true), radio(2, true)]);
  app.go("#/setup");
  await app.flush();
  let request = app.take("/api/radio/1/scan");
  assert.equal(app.state.scanData, null);
  assert.equal(app.document.getElementById("freq-list").children.length, 0);
  assert.equal(app.document.getElementById("groups-all").disabled, true);

  request.settle.resolve(scanData(1, "ONE"));
  await app.flush();
  assert.equal(app.state.scanRadio, 1);
  assert.equal(freqName(app), "ONE");
  assert.equal(app.document.getElementById("groups-all").disabled, false);

  app.document.getElementById("setup-radios").children[1].onclick();
  await app.flush();
  assert.equal(app.state.route.radio, 2);
  assert.equal(app.state.scanData, null);
  assert.equal(app.state.scanRadio, 0);
  assert.equal(app.document.getElementById("freq-list").children.length, 0);
  assert.equal(app.document.getElementById("groups-all").disabled, true);
  const oldRadio2 = app.take("/api/radio/2/scan");

  app.document.getElementById("setup-radios").children[0].onclick();
  await app.flush();
  const freshRadio1 = app.take("/api/radio/1/scan");
  freshRadio1.settle.resolve(scanData(1, "ONE-NEW"));
  await app.flush();
  assert.equal(app.state.scanRadio, 1);
  assert.equal(freqName(app), "ONE-NEW");

  oldRadio2.settle.resolve(scanData(2, "TWO"));
  await app.flush();
  assert.equal(app.state.scanRadio, 1);
  assert.equal(app.state.scanData.radio.number, 1);
  assert.equal(freqName(app), "ONE-NEW");
});

test("a frequency edit posts to the radio it was loaded from and its stale result is ignored", async () => {
  const app = createApp();
  await app.startup([radio(1, true), radio(2, true)]);
  app.go("#/setup");
  await app.flush();
  app.respond("/api/radio/1/scan", scanData(1, "ONE"));
  await app.flush();

  app.document.getElementById("setup-radios").children[1].onclick();
  await app.flush();
  app.respond("/api/radio/2/scan", scanData(2, "TWO"));
  await app.flush();
  const row = app.document.getElementById("freq-list").children[0];
  const cb = row.children.find((c) => c.tagName === "INPUT");
  assert.ok(cb);
  const edit = cb.onchange();
  await app.flush();
  const post = app.take("/api/radio/2/freq-scan", "POST");
  assert.deepEqual(post.body, { place: 100000000, scan: true });
  assert.equal(post.headers["X-SimpleScanner"], "1");
  assert.equal(post.headers["X-SimpleScanner-Token"], "test-token");
  assert.equal(post.headers["Content-Type"], "application/json");

  app.document.getElementById("setup-radios").children[0].onclick();
  await app.flush();
  const radio1Scan = app.take("/api/radio/1/scan");
  post.settle.resolve({ ok: true, activeCount: 5 });
  await edit;
  await app.flush();
  assert.equal(app.state.scanData, null);
  radio1Scan.settle.resolve(scanData(1, "ONE"));
  await app.flush();
  assert.equal(app.state.scanData.activeCount, 1);
  assert.equal(app.state.scanData.frequencies[0].scan, true);
  assert.equal(app.fetchLog.filter((c) => c.method === "POST" && c.url.endsWith("/freq-scan")
    && c.url !== "/api/radio/2/freq-scan").length, 0);
});

test("params are cleared, stale responses are ignored, and power confirms the selected radio", async () => {
  const app = createApp();
  await app.startup([radio(1, false), radio(2, true)]);
  app.go("#/setup/params");
  await app.flush();
  assert.equal(app.state.paramsData, null);
  assert.equal(app.document.getElementById("param-power").disabled, true);
  assert.equal(app.document.getElementById("tune-mhz").disabled, true);
  assert.equal(app.document.getElementById("tune-mhz").value, "");
  const staleRadio1 = app.take("/api/radio/1/params");

  app.document.getElementById("setup-radios").children[1].onclick();
  await app.flush();
  assert.equal(app.state.route.radio, 2);
  assert.equal(app.state.paramsData, null);
  assert.equal(app.state.paramsRadio, 0);
  assert.equal(app.document.getElementById("param-power").disabled, true);
  assert.equal(app.document.getElementById("param-power").textContent, "Power");
  const radio2Params = app.take("/api/radio/2/params");

  // The previous radio's off state must not enable controls or skip confirmation for radio 2.
  staleRadio1.settle.resolve(paramsData(1, false));
  await app.flush();
  assert.equal(app.state.paramsData, null);
  assert.equal(app.document.getElementById("param-power").disabled, true);

  radio2Params.settle.resolve(paramsData(2, true));
  await app.flush();
  assert.equal(app.state.paramsRadio, 2);
  assert.equal(app.document.getElementById("param-power").disabled, false);
  assert.equal(app.document.getElementById("param-power").textContent, "Power On");
  assert.equal(app.document.getElementById("tune-mhz").value, "145.0000");

  const power = app.document.getElementById("param-power");
  app.setConfirm(false);
  await power.onclick();
  assert.equal(app.confirmCalls.length, 1);
  assert.equal(app.fetchLog.filter((c) => c.method === "POST").length, 0);

  app.setConfirm(true);
  let click = power.onclick();
  await app.flush();
  assert.equal(app.confirmCalls.length, 2);
  let action = app.take("/api/radio/2/action", "POST");
  assert.deepEqual(action.body, { action: "power", on: false });
  assert.equal(action.headers["X-SimpleScanner"], "1");
  assert.equal(action.headers["X-SimpleScanner-Token"], "test-token");
  action.settle.resolve({ ok: true, on: false, scanning: false, multiMonitor: false, trunking: false });
  await app.flush();
  app.respond("/api/radio/2/params", paramsData(2, false));
  await click;
  await app.flush();
  assert.equal(power.textContent, "Power Off");
  assert.equal(power.disabled, false);

  click = power.onclick();
  await app.flush();
  assert.equal(app.confirmCalls.length, 2);          // turning on never asks to confirm
  action = app.take("/api/radio/2/action", "POST");
  assert.deepEqual(action.body, { action: "power", on: true });
  action.settle.resolve({ ok: true, on: true, scanning: false, multiMonitor: false, trunking: false });
  await app.flush();
  app.respond("/api/radio/2/params", paramsData(2, true));
  await click;
  await app.flush();

  // A timed-out power-off is pending, not retried; polling sees it finish and refreshes params.
  click = power.onclick();
  await app.flush();
  assert.equal(app.confirmCalls.length, 3);
  action = app.take("/api/radio/2/action", "POST");
  assert.deepEqual(action.body, { action: "power", on: false });
  const actionsBeforePending = app.fetchLog.filter((c) => c.method === "POST" && c.url === "/api/radio/2/action").length;
  action.settle.resolve({ ok: true, pending: true, message: "The scanner is still working on that" }, 202);
  await app.flush();
  app.respond("/api/radio/2/params", paramsData(2, true));
  await click;
  await app.flush();
  assert.equal(app.state.powerPending.number, 2);
  assert.equal(app.state.powerPending.on, false);
  assert.equal(power.disabled, true);
  assert.equal(app.fetchLog.filter((c) => c.method === "POST" && c.url === "/api/radio/2/action").length, actionsBeforePending);

  const polling = app.run("poll()");
  await app.flush();
  app.respond("/status?brief=1", { radios: [radio(1, false), radio(2, false)] });
  await polling;
  await app.flush();
  assert.equal(app.state.powerPending, null);
  app.respond("/api/radio/2/params", paramsData(2, false));
  await app.flush();
  assert.equal(power.disabled, false);
  assert.equal(power.textContent, "Power Off");
  assert.equal(app.fetchLog.filter((c) => c.method === "POST" && c.url === "/api/radio/2/action").length, actionsBeforePending);
  assert.equal(app.fetchLog.filter((c) => c.method === "POST" && c.url.includes("/api/radio/1/")).length, 0);
});

test("Last Heard re-renders when an older concurrent call's duration or details change", async () => {
  const app = createApp();
  await app.startup([radio(1, true), radio(2, true)]);
  app.go("#/heard/1");
  await app.flush();
  const first = app.take("/api/radio/1/calls");
  first.settle.resolve({ calls: [call("a", 5, "Alpha", "A detail", "P25"), call("b", 10, "Bravo", "B old")] });
  await app.flush();
  let bravo = heardRow(app, "Bravo");
  assert.equal(heardField(bravo, "heard-dur"), "10 s");
  assert.equal(heardField(bravo, "heard-detail"), "B old");

  const reload = app.run("loadHeard()");
  await app.flush();
  app.take("/api/radio/1/calls").settle.resolve({
    calls: [call("a", 5, "Alpha", "A detail", "P25"), call("b", 25, "Bravo", "B now")],
  });
  await reload;
  await app.flush();
  bravo = heardRow(app, "Bravo");
  assert.equal(heardField(bravo, "heard-dur"), "25 s");
  assert.equal(heardField(bravo, "heard-detail"), "B now");

  // A slow response for the radio we left cannot overwrite the new radio's calls.
  const oldRadio = app.run("loadHeard()");
  await app.flush();
  const stale = app.take("/api/radio/1/calls");
  app.go("#/heard/2");
  await app.flush();
  const fresh = app.take("/api/radio/2/calls");
  fresh.settle.resolve({ calls: [call("c", 3, "Charlie", "New radio")] });
  await app.flush();
  assert.equal(app.document.getElementById("heard-list").children.length, 1);
  assert.ok(heardRow(app, "Charlie"));
  stale.settle.resolve({ calls: [call("a", 5, "Alpha", "A detail", "P25")] });
  await oldRadio;
  await app.flush();
  assert.equal(app.document.getElementById("heard-list").children.length, 1);
  assert.ok(heardRow(app, "Charlie"));
  assert.equal(heardRow(app, "Charlie") && app.state.heardData[0].id, "c");
});

test("an older status poll cannot overwrite a newer one", async () => {
  const app = createApp();
  await app.startup([radio(1, true)]);
  const older = app.run("poll()");
  await app.flush();
  app.run("refreshNow()");
  await app.flush();
  const polls = app.pending.filter((p) => p.url === "/status?brief=1");
  assert.equal(polls.length, 2);
  polls[1].settle.resolve({ radios: [radio(1, true)] });     // the newer poll returns first
  await app.flush();
  polls[0].settle.resolve({ radios: [radio(1, false)] });
  await older;
  await app.flush();
  assert.equal(app.state.radios[0].on, true);
});

test("card action buttons re-enable immediately even when the following poll fails", async () => {
  const app = createApp();
  await app.startup([radio(1, true, { scanning: false, canSkip: true, canAvoid: true })]);
  const card = app.state.cards.get("/radio1");
  assert.ok(card);
  const act = card.scan.onclick();
  await app.flush();
  assert.equal(card.busy, true);
  assert.equal(card.scan.disabled, true);
  assert.equal(card.skip.disabled, true);

  app.take("/api/radio/1/action", "POST").settle.resolve({
    ok: true, on: true, scanning: true, multiMonitor: false, trunking: false,
  });
  await act;
  // Re-enabled immediately before /status?brief=1 responds.
  assert.equal(card.busy, false);
  assert.equal(card.scan.disabled, false);
  assert.equal(card.skip.disabled, false);

  // Even if the follow-up poll rejects, buttons stay enabled.
  const poll = app.pending.find((p) => p.url === "/status?brief=1");
  if (poll) {
    poll.settle.reject(new Error("offline"));
    await app.flush();
  }
  assert.equal(card.busy, false);
  assert.equal(card.scan.disabled, false);
  assert.equal(card.skip.disabled, false);
});

let failed = 0;
for (const { name, fn } of tests) {
  try {
    await fn();
    console.log("ok - " + name);
  } catch (error) {
    failed++;
    console.error("not ok - " + name);
    console.error(error);
  }
}
if (failed) {
  console.error(`${failed} of ${tests.length} failed`);
  process.exit(1);
}
console.log(`${tests.length} passed`);
