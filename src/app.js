"use strict";
// ANDREMU companion. The native application owns all settings, devices and dialogs.
const api = window.andremu;
const $ = (sel) => document.querySelector(sel);
const navEl = $("#nav");
const bodyEl = $("#body");
const pickEl = $("#device-pick");
const stateEl = $("#state-text");
const statusEl = $("#status-text");
const newBtn = $("#new-device-btn");

let currentId = null;
let page = "home";
let busy = false;
let devices = [];
let refreshTimer = null;
let lastSettings = {};

const PAGES = [
  { id: "home", label: "Home", glyph: "\uE80F" },
  { id: "instances", label: "Instances", glyph: "\uE8B2" },
  { id: "apps", label: "Apps", glyph: "\uE71D" },
  { id: "player", label: "Player", glyph: "\uE7F4" },
  { id: "snapshots", label: "Snapshots", glyph: "\uE91B" },
  { id: "performance", label: "Performance", glyph: "\uE9D9" },
  { id: "setup", label: "Setup", glyph: "\uE896" },
  { id: "settings", label: "Settings", glyph: "\uE713" },
  { id: "diagnostics", label: "Diagnostics", glyph: "\uE9CE" },
];


let connected = false;
let includeSystem = false;
let live = null;
const selected = () => devices.find(m => m.Id === currentId);
const status = text => { statusEl.textContent = text; };

async function call(method, ...args) {
  const reply = await api[method](...args);
  if (reply.disconnected) connected = false;
  if (reply.error) throw new Error(reply.error);
  if (reply.result === false) throw new Error("Canceled.");
  return reply.result;
}

async function run(action, message = "") {
  if (busy) return;
  busy = true;
  const app = $("#app");
  app.inert = true;
  app.setAttribute("aria-busy", "true");
  if (message) status(message);
  try { await action(); }
  catch (err) {
    status(err.message);
    if (!connected) offline();
  } finally {
    app.inert = false;
    app.removeAttribute("aria-busy");
    busy = false;
  }
}

function txt(text, className = "", tag = "span") {
  const el = document.createElement(tag);
  el.textContent = text;
  if (className) el.className = className;
  return el;
}

function btn(label, onClick, opts = {}) {
  const b = txt(label, "btn" + (opts.primary ? " btn--primary" : ""), "button");
  b.disabled = !!opts.disabled;
  b.addEventListener("click", () => run(onClick, opts.message));
  return b;
}

function section(title) { bodyEl.append(txt(title, "", "h2")); }
function hint(text) { bodyEl.append(txt(text, "hint", "p")); }
function row(...controls) {
  const wrap = txt("", "row", "div");
  wrap.append(...controls);
  bodyEl.append(wrap);
  return wrap;
}

function strip(data) {
  const wrap = txt("", "strip", "div");
  for (const [name, value] of data) {
    const cell = txt("", "strip__cell", "div");
    cell.append(txt(name, "strip__label"), txt(value ?? "Unavailable", "strip__value"));
    wrap.append(cell);
  }
  bodyEl.append(wrap);
  return wrap;
}

function input(value, label) {
  const i = document.createElement("input");
  i.className = "input";
  i.value = value;
  i.placeholder = label;
  i.setAttribute("aria-label", label);
  return i;
}

function select(options, current, label) {
  const s = document.createElement("select");
  s.className = "input";
  s.setAttribute("aria-label", label);
  for (const option of options) s.add(new Option(option, option));
  s.value = current;
  return s;
}

function checkbox(label, checked) {
  const i = input("", label);
  i.type = "checkbox";
  i.checked = !!checked;
  const l = txt("", "check", "label");
  l.append(i, label);
  return { element: l, input: i };
}

function native(label, target) {
  return btn(label, () => call("native.open", target, currentId || ""));
}

async function execute(method, args, message, reload = true) {
  status(message);
  const result = await call(method, ...args);
  if (reload) await navigate(page);
  status(typeof result === "string" && result ? result : "Done.");
}

function buildNav() {
  navEl.replaceChildren();
  for (const p of PAGES) {
    const b = btn("", () => navigate(p.id));
    b.className = "nav__item" + (p.id === page ? " is-active" : "");
    b.dataset.page = p.id;
    if (p.id === page) b.setAttribute("aria-current", "page");
    const glyph = txt(p.glyph, "nav__glyph");
    glyph.setAttribute("aria-hidden", "true");
    b.append(glyph, p.label);
    navEl.append(b);
  }
}

function renderPicker(list) {
  devices = list;
  if (!selected()) currentId = devices[0]?.Id ?? null;
  pickEl.replaceChildren();
  for (const m of list) pickEl.add(new Option(m.Name + (m.Active ? "  (" + m.State + ")" : ""), m.Id));
  if (currentId) pickEl.value = currentId;
  else pickEl.add(new Option("No devices", ""));
  pickEl.disabled = !list.length;
  newBtn.disabled = false;
  stateEl.textContent = selected()?.State ?? "";
}

function scheduleRefresh() {
  clearTimeout(refreshTimer);
  if (document.hidden || !connected || !currentId || !["home", "performance", "instances"].includes(page)) return;
  if (page !== "performance" && !devices.some(m => m.Active)) return;
  refreshTimer = setTimeout(async () => {
    if (busy) return scheduleRefresh();
    const previous = devices.map(m => [m.Id, m.State, m.Name]);
    await run(async () => {
      const updated = await call("machines.list");
      if (JSON.stringify(previous) !== JSON.stringify(updated.map(m => [m.Id, m.State, m.Name])))
        await navigate(page, updated);
      else {
        devices = updated;
        if (live) updatePerformance(selected());
      }
    });
    scheduleRefresh();
  }, 3500);
}

async function navigate(target, list) {
  clearTimeout(refreshTimer);
  live = null;
  page = target;
  status("Loading…");
  buildNav();
  bodyEl.replaceChildren();
  bodyEl.scrollTop = 0;
  renderPicker(list ?? await call("machines.list"));
  const m = selected();
  const screen = PAGES.find(p => p.id === target);
  bodyEl.append(txt(screen.label, "", "h1"));
  if (["apps", "player", "snapshots"].includes(target) && !m?.Online) {
    hint(m?.Paused ? "Resume the selected device to continue." : "Start an Android device to continue.");
    row(btn("Home", () => navigate("home"), { primary: true }));
  } else {
    await ({ home: homePage, instances: instancesPage, apps: appsPage, player: playerPage,
      snapshots: snapshotsPage, performance: perfPage, setup: setupPage, settings: settingsPage,
      diagnostics: diagnosticsPage })[target](m);
  }
  status("Connected");
  scheduleRefresh();
}

pickEl.addEventListener("change", () => run(() => { currentId = pickEl.value; return navigate(page); }));
newBtn.addEventListener("click", () => run(() => editDeviceForm()));
document.addEventListener("visibilitychange", scheduleRefresh);
$("#refresh").addEventListener("click", () => run(() => connected ? navigate(page) : init()));

function installButton() {
  return btn("Install APK", () => execute("machines.install", [currentId], "Select APKs in the native window…"), { primary: true });
}

function homePage(m) {
  if (!m) {
    section("Create your first Android device");
    hint("Choose an SDK image in Setup, then create an instance.");
    row(btn("Open Setup", () => navigate("setup"), { primary: true }), btn("New instance", () => editDeviceForm()));
    return;
  }
  section(m.Name);
  strip([["Android", "API " + m.Api], ["Profile", m.Profile], ["Guest request", m.Ram + " MiB"],
    ["Display", m.Width + " × " + m.Height]]);
  if (!m.Active) {
    const start = mode => execute("machines.start", [m.Id, mode], "Starting Android. Check the native window for prompts.");
    row(btn("Start", () => start("quick"), { primary: true }),
      btn("Cold boot", () => start("cold")), btn("Safe boot", () => start("safe")), btn("Configure", () => editDeviceForm(m)));
    hint("Quick Boot resumes a saved state when available. Safe boot disables audio and snapshots and uses software graphics.");
  } else {
    const stop = mode => execute("machines.stop", [m.Id, mode], "Stopping Android. Check the native window for prompts.");
    row(btn(m.Paused ? "Resume" : "Pause", () => execute("machines.pause", [m.Id, !m.Paused], "Changing state…"),
      { disabled: !m.Online && !m.Paused }), btn("Stop", () => stop("stop")),
      btn("Power off", () => stop("power"), { disabled: !m.Online }), btn("Force stop", () => stop("force")));
  }
  if (m.Online) {
    section("Applications");
    row(installButton(), btn("App library", () => navigate("apps")), btn("Snapshots", () => navigate("snapshots")));
  }
}

function instancesPage() {
  row(btn("New instance", () => editDeviceForm(), { primary: true }), native("Import or clone in ANDREMU", "Instances"));
  if (!devices.length) hint("No instances yet.");
  for (const m of devices) {
    section(m.Name + "   ·   " + m.State);
    hint(["API " + m.Api, m.Profile, m.Ram + " MiB", m.Cores + " vCPU", m.Width + " × " + m.Height].join("   ·   "));
    const stopped = { disabled: m.Active };
    row(btn("Open", () => { currentId = m.Id; return navigate("home"); }, { primary: true }),
      btn("Edit", () => editDeviceForm(m), stopped),
      btn("Export", () => execute("machines.export", [m.Id], "Choose a destination in ANDREMU…"), stopped),
      btn("Delete", () => execute("machines.delete", [m.Id], "Confirm deletion in ANDREMU…"), stopped));
  }
}

async function editDeviceForm(existing) {
  const images = existing ? [existing.Image] : (await call("images.list")).map(i => i.id);
  if (!images.length) { await navigate("setup"); status("Install an Android image before creating a device."); return; }
  clearTimeout(refreshTimer);
  page = "instances";
  buildNav();
  bodyEl.replaceChildren();
  bodyEl.scrollTop = 0;
  const m = existing ?? { Id: "am_" + crypto.randomUUID().replaceAll("-", ""), Name: "Android " + (devices.length + 1),
    Image: images[0], Profile: "Lite", Ram: 1536, Cores: 2, Width: 720, Height: 1280,
    Dpi: 320, DiskGb: 6, Gpu: "auto", Audio: true, SoftwareCpu: false, Dns: "" };
  section(existing ? "Edit " + m.Name : "New instance");
  const name = input(m.Name, "Device name");
  name.maxLength = 48;
  const image = select(images, m.Image, "System image");
  image.disabled = !!existing;
  const profile = select(["Nano", "Lite", "Balanced", "Turbo", "Custom"], m.Profile, "Performance profile");
  row(txt("Name"), name, txt("Image"), image);
  row(txt("Profile"), profile);
  const preset = select(["One UI 5–inspired", "Minimal"], "One UI 5–inspired", "Android 13 interface");
  if (existing) preset.selectedIndex = m.Appearance === "Minimal" ? 1 : m.Appearance === "Galaxy" ? 0 : -1;
  const presetRow = row(txt("Android 13 interface"),preset,txt("Android settings only. Samsung software is not included."));
  const showPreset = () => {presetRow.style.display = image.value.includes(";android-33;") ? "flex" : "none";};
  image.addEventListener("change",showPreset);
  showPreset();
  const fields = {};
  const dimensions = [
    ["Ram", "RAM (MiB)", 512, 8192], ["Cores", "Cores", 1, 8], ["Width", "Width", 320, 3840],
    ["Height", "Height", 320, 3840], ["Dpi", "DPI", 120, 640], ["DiskGb", "Storage (GiB)", 2, 64],
  ];
  for (const [key, label, min, max] of dimensions) {
    const field = input(m[key], label);
    field.type = "number"; field.min = min; field.max = max; field.required = true;
    if (key === "DiskGb") field.disabled = !!existing;
    else field.addEventListener("input", () => { profile.value = "Custom"; });
    fields[key] = field;
  }
  for (let i = 0; i < dimensions.length; i += 2)
    row(...dimensions.slice(i, i + 2).flatMap(([key, label]) => [txt(label), fields[key]]));
  profile.onchange = () => {
    const preset = { Nano: [768, 1, 540, 960, 240], Lite: [1536, 2, 720, 1280, 320],
      Balanced: [2048, 2, 900, 1600, 360], Turbo: [4096, 4, 1080, 1920, 420] }[profile.value];
    preset?.forEach((value, i) => { fields[dimensions[i][0]].value = value; });
  };
  const gpu = select(["auto", "host", "software"], m.Gpu, "Graphics");
  const audio = checkbox("Audio", m.Audio);
  const software = checkbox("Software CPU", m.SoftwareCpu);
  const dns = input(m.Dns, "Automatic DNS");
  row(txt("Graphics"), gpu, audio.element, software.element, txt("DNS"), dns);
  hint("Software CPU emulation can be very slow. Use automatic DNS or one IPv4 address.");
  row(btn(existing ? "Save" : "Create", async () => {
    for (const field of Object.values(fields)) if (!field.checkValidity()) throw new Error("Check " + field.placeholder + " limits.");
    const config = { Id: m.Id, Name: name.value.trim(), Image: image.value, Profile: profile.value,
      Appearance: preset.selectedIndex < 0 ? "" : image.value.includes(";android-33;") ? (preset.selectedIndex ? "Minimal" : "Galaxy") : "", Gpu: gpu.value, Dns: dns.value.trim(), Audio: audio.input.checked, SoftwareCpu: software.input.checked };
    for (const [key, field] of Object.entries(fields)) config[key] = field.valueAsNumber;
    status("Saving in ANDREMU…");
    await call(existing ? "machines.update" : "machines.create", config);
    currentId = config.Id;
    await navigate("instances");
  }, { primary: true }), btn("Cancel", () => navigate("instances")));
}

async function appsPage() {
  const filter = input("", "Search packages");
  filter.type = "search";
  const system = checkbox("Include system", includeSystem);
  system.input.onchange = () => run(async () => { includeSystem = system.input.checked; await navigate("apps"); });
  row(filter, system.element, installButton(), native("Open Apps for drawer", "Apps"));
  const apps = await call("machines.apps", currentId, includeSystem);
  const list = txt("", "app-list", "div");
  bodyEl.append(list);
  function renderApps() {
    list.replaceChildren();
    for (const pkg of apps.filter(s => s.toLowerCase().includes(filter.value.toLowerCase()))) {
      const item = txt("", "app-item", "div");
      item.append(txt(pkg), btn("Launch", () => execute("machines.launch", [currentId, pkg], "Launching…", false)));
      if (!includeSystem)
        item.append(btn("Uninstall", () => execute("guest.uninstall", [currentId, pkg], "Confirm removal in ANDREMU…")));
      list.append(item);
    }
    if (!list.childElementCount) list.append(txt("No matching packages.", "hint"));
  }
  filter.oninput = renderApps;
  renderApps();
}

function playerPage() {
  hint("Use the Android Emulator window for live video, mouse and keyboard interaction.");
  section("Navigation");
  const key = (label, code) => btn(label, () => execute("guest.key", [currentId, code], "Sending…", false));
  row(key("Back", 4), key("Home", 3), key("Recents", 187),
    btn("Rotate", () => execute("guest.rotate", [currentId], "Rotating…", false)), key("Lock / wake", 26));
  row(key("Volume −", 25), key("Volume +", 24), key("Mute", 164));
  section("Tools");
  row(installButton(), btn("Screenshot", () => execute("machines.screenshot", [currentId], "Choose a destination in ANDREMU…", false)),
    native("Fullscreen, FPS and transfers", "Player"));
}

async function snapshotsPage() {
  const name = input("", "Snapshot name");
  name.maxLength = 64;
  const snapshot = (action, value) => execute("machines.snapshots", [currentId, action, value], "Check the native window for confirmation.");
  row(name, btn("Save", () => snapshot("save", name.value.trim()), { primary: true }));
  hint("Use letters, numbers, underscores or dashes. Restoring discards changes made since the snapshot.");
  const snapshots = await call("machines.snapshots", currentId);
  if (!snapshots.length) hint("No named snapshots.");
  for (const s of snapshots)
    row(txt(s), btn("Restore", () => snapshot("load", s)), btn("Delete", () => snapshot("delete", s)));
}

function perfPage(m) {
  if (m) {
    strip([["Profile", m.Profile], ["Guest request", m.Ram + " MiB"], ["vCPUs", m.Cores],
      ["Resolution", m.Width + " × " + m.Height]]);
    section("Runtime");
    live = txt("", "perf-grid", "div");
    bodyEl.append(live);
    updatePerformance(m);
  }
  section("Measurements");
  hint("See working set, CPU samples and benchmark recording in ANDREMU.");
  row(native("Open Performance in ANDREMU", "Performance"));
}

function updatePerformance(m) {
  if (!m || !live) return;
  const entries = [["State", m.State], ["Serial", m.Serial || "Unavailable"],
    [m.Active ? "Renderer" : "Graphics preference", (m.Active ? m.Graphics : m.Gpu) || "Unavailable"],
    ["Boot to ready", Number.isFinite(m.BootTime) ? m.BootTime.toFixed(2) + " s" : "Unavailable"]];
  live.replaceChildren(...entries.map(([key, value]) => {
    const cell = document.createElement("div");
    cell.append(txt(key + "   ", "", "strong"), String(value));
    return cell;
  }));
}

async function setupPage() {
  const diag = await call("diagnostics");
  lastSettings = await call("settings.get");
  strip([["RAM", diag.HostRam.Total ? (diag.HostRam.Total / 1024).toFixed(1) + " GiB" : "Unavailable"],
    ["Logical CPUs", diag.LogicalProcessors],
    ["Hypervisor", diag.Hypervisor === true ? "Present" : diag.Hypervisor === false ? "Not detected" : "Unavailable"],
    ["Images", diag.Images.length]]);
  section("01    Choose your Android SDK");
  const path = input(lastSettings.SdkRoot, "SDK path");
  path.classList.add("wide");
  row(path, btn("Apply", () => execute("settings.set", [{ SdkRoot: path.value.trim() }], "Confirm the SDK folder in ANDREMU…")));
  if (diag.SdkProblem) bodyEl.append(txt(diag.SdkProblem, "warning", "p"));
  hint("Use the native setup window to browse, install or verify SDK components. Refresh here after installation.");
  row(btn("Open native Setup", () => call("setup.open"), { primary: true }), btn("Diagnostics", () => navigate("diagnostics")));
  section("02    Select an Android image");
  for (const img of diag.Images) hint([(String(img.Api)==="33" ? "Android 13   ·   " : "") + "API " + img.Api, img.Flavor, img.Arch].join("   /   "));
  section("03    Personalize your device");
  if (diag.Images.length) row(btn("Create device", () => editDeviceForm(), { primary: true }));
  else hint("No supported images installed.");
}

function appearance(settings) {
  const root = document.documentElement;
  root.dataset.theme = settings.Theme;
  root.dataset.scale = settings.Scale;
  root.classList.toggle("compact", settings.Compact);
}

async function settingsPage() {
  const prefs = await call("settings.get");
  appearance(prefs);
  section("Appearance");
  const theme = select(["System", "Light", "Dark"], prefs.Theme, "Theme");
  const scale = select(["90", "100", "110", "125"], String(prefs.Scale), "Scale");
  const compact = checkbox("Compact", prefs.Compact);
  row(txt("Theme"), theme, txt("Scale (%)"), scale, compact.element);
  section("Power");
  const eco = checkbox("Eco scheduling", prefs.Eco);
  const battery = checkbox("Battery saver", prefs.BatterySaver);
  row(eco.element, battery.element);
  row(btn("Save preferences", () => execute("settings.set", [{
    Theme: theme.value, Scale: Number(scale.value), Compact: compact.input.checked,
    Eco: eco.input.checked, BatterySaver: battery.input.checked,
  }], "Saving preferences…"), { primary: true }), native("Startup preferences", "Settings"));
  hint("SDK folder   " + prefs.SdkRoot);
}

async function diagnosticsPage() {
  const d = await call("diagnostics");
  if (d.SdkProblem) bodyEl.append(txt(d.SdkProblem, "warning", "p"));
  for (const warning of d.Warnings) hint(warning);
  if (d.Report) bodyEl.append(txt(d.Report, "report", "pre"));
  row(native("Open native Diagnostics", "Diagnostics"));
  if (devices.length) section("Instances");
  for (const m of devices) hint(m.Name + "   ·   " + m.State);
}

function offline() {
  clearTimeout(refreshTimer);
  navEl.replaceChildren();
  pickEl.disabled = true;
  newBtn.disabled = true;
  stateEl.textContent = "Offline";
  bodyEl.replaceChildren(txt("Connection unavailable", "", "h1"));
  hint("Install the .NET 8 Desktop Runtime for Windows x64 and use the matching ANDREMU release.");
  row(btn("Reconnect", init, { primary: true }));
}

async function init() {
  status("Connecting to ANDREMU…");
  const list = await call("connect");
  connected = true;
  lastSettings = await call("settings.get");
  appearance(lastSettings);
  currentId = lastSettings.Selected ?? null;
  await navigate(list.length ? "home" : "setup", list);
}

run(init);

