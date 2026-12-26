"use strict";
const { contextBridge, ipcRenderer } = require("electron");

// Expose individual operations, never the Electron IPC object or the pipe token.
const methods = [
  "connect", "machines.list", "machines.get", "machines.create", "machines.update", "machines.delete",
  "machines.export", "machines.start", "machines.stop", "machines.pause", "machines.apps",
  "machines.launch", "machines.install", "machines.screenshot", "machines.snapshots",
  "guest.key", "guest.rotate", "guest.uninstall", "images.list", "settings.get",
  "settings.set", "setup.open", "native.open", "diagnostics",
];
const operations = {};
for (const name of methods)
  operations[name] = (...args) => ipcRenderer.invoke("andremu:request", name, args);
contextBridge.exposeInMainWorld("andremu", Object.freeze(operations));
