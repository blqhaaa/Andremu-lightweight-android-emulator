"use strict";

const { app, BrowserWindow, ipcMain } = require("electron");
const path = require("node:path");
const fs = require("node:fs");
const { pathToFileURL } = require("node:url");
const { spawn } = require("node:child_process");
const { randomBytes } = require("node:crypto");
const { request } = require("./src/connection.cjs");

const token = randomBytes(16).toString("hex");
const pipe = "\\\\.\\pipe\\Andremu.Api." + token;
const index = path.join(__dirname, "src", "index.html");
const entry = pathToFileURL(index).href;
let win, connected = false, inFlight = false;

async function startBackend() {
  const root = app.isPackaged ? process.resourcesPath : path.join(__dirname, "release");
  const folder = path.join(root, "portable");
  const exe = path.join(folder, "Andremu.exe");
  const files = ["Andremu.exe", "Andremu.dll", "Andremu.runtimeconfig.json", "Andremu.deps.json"];
  if (!files.every(name => fs.statSync(path.join(folder, name), { throwIfNoEntry: false })?.isFile()))
    throw new Error("Missing native release. Build release/portable or reinstall the complete companion.");
  await new Promise((resolve, reject) => {
    // The native window remains independently usable when the companion closes.
    const child = spawn(exe, ["--companion", token], { cwd: folder, shell: false, stdio: "ignore" });
    child.once("error", () => reject(new Error("Cannot start ANDREMU. Check the Windows x64 .NET 8 Desktop Runtime.")));
    child.once("spawn", () => { child.unref(); resolve(); });
  });
  const result = await request(pipe, "machines.list", [], true);
  connected = true;
  win?.focus();
  return result;
}

ipcMain.handle("andremu:request", async (event, method, args) => {
  const frame = event.senderFrame;
  if (!win || win.isDestroyed() || event.sender !== win.webContents || !frame ||
      frame !== win.webContents.mainFrame || frame.url !== entry)
    throw new Error("Companion access denied.");
  if (inFlight) return { error: "Another operation is in progress." };
  inFlight = true;
  try {
    if (method === "connect" && Array.isArray(args) && args.length === 0 && !connected)
      return { result: await startBackend() };
    if (!connected) throw new Error("Connect to ANDREMU first.");
    return { result: await request(pipe, method === "connect" ? "machines.list" : method, args) };
  } catch (e) {
    if (e.retryable || /connection lost|closed the connection/i.test(e.message)) connected = false;
    return { error: String(e.message).slice(0, 2048), disconnected: !connected };
  } finally { inFlight = false; }
});

function createWindow() {
  win = new BrowserWindow({
    width: 1120, height: 720, minWidth: 800, minHeight: 520, show: false,
    backgroundColor: "#101010", autoHideMenuBar: true,
    titleBarStyle: "hidden",
    titleBarOverlay: { color: "#191919", symbolColor: "#ffffff", height: 48 },
    webPreferences: {
      preload: path.join(__dirname, "preload.cjs"),
      contextIsolation: true, nodeIntegration: false, sandbox: true,
      webSecurity: true, webviewTag: false, navigateOnDragDrop: false,
    },
  });
  win.setMenu(null);
  const wc = win.webContents;
  wc.setWindowOpenHandler(() => ({ action: "deny" }));
  wc.on("will-navigate", event => event.preventDefault());
  wc.on("will-attach-webview", event => event.preventDefault());
  wc.session.setPermissionRequestHandler((_wc, _permission, callback) => callback(false));
  wc.session.setPermissionCheckHandler(() => false);
  win.once("ready-to-show", () => win?.show());
  win.on("closed", () => { win = null; });
  win.loadFile(index).catch(() => app.quit());
}

if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on("second-instance", () => { if (win?.isMinimized()) win.restore(); win?.focus(); });
  app.whenReady().then(createWindow);
  app.on("window-all-closed", () => app.quit());
}
