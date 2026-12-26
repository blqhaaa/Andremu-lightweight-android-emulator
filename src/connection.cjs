"use strict";

const net = require("node:net");
const { setTimeout: delay } = require("node:timers/promises");

const id = value => typeof value === "string" && /^am_[a-f0-9]{32}$/.test(value);
const oneOf = (...values) => value => values.includes(value);
const bool = value => typeof value === "boolean";
const integer = (min, max) => value => Number.isInteger(value) && value >= min && value <= max;
const clean = max => value => typeof value === "string" && value.length <= max && !/[\x00-\x1f\x7f]/.test(value);
const pkg = value => clean(255)(value) && /^[a-zA-Z]\w*(?:\.[a-zA-Z]\w*)*$/.test(value);
const snapshot = value => clean(64)(value) && /^[a-zA-Z0-9_][a-zA-Z0-9_-]*$/.test(value);
const object = (schema, partial = false) => value => {
  if (!value || typeof value !== "object" || Object.getPrototypeOf(value) !== Object.prototype) return false;
  const keys = Object.keys(value);
  return keys.length > 0 && (partial || keys.length === Object.keys(schema).length)
    && keys.every(k => Object.hasOwn(schema, k) && schema[k](value[k]));
};
const config = object({
  Id: id, Name: s => clean(48)(s) && !!s.trim(),
  Image: s => clean(100)(s) && /^system-images;android-[1-9][0-9](?:\.[0-9]{1,2})?;(default|google_apis|google_apis_playstore);x86_64$/.test(s),
  Profile: oneOf("Nano", "Lite", "Balanced", "Turbo", "Custom"),
  Ram: integer(512, 8192), Cores: integer(1, 8), Width: integer(320, 3840),
  Height: integer(320, 3840), Dpi: integer(120, 640), DiskGb: integer(2, 64),
  Gpu: oneOf("auto", "host", "software"), Audio: bool, SoftwareCpu: bool,
  Appearance: oneOf("", "Galaxy", "Minimal"),
  Dns: v => v === "" || (typeof v === "string" && net.isIPv4(v)),
});
const settings = object({
  Theme: oneOf("System", "Light", "Dark"), Scale: oneOf(90, 100, 110, 125),
  Compact: bool, Eco: bool, BatterySaver: bool,
  SdkRoot: s => clean(512)(s) && /^[a-zA-Z]:[\\/]/.test(s),
}, true);
const rules = {
  "machines.list": [], "machines.get": [id], "machines.create": [config], "machines.update": [config],
  "machines.delete": [id], "machines.start": [id, oneOf("quick", "cold", "safe")],
  "machines.stop": [id, oneOf("stop", "force", "power")], "machines.pause": [id, bool],
  "machines.apps": [id, bool], "machines.launch": [id, pkg],
  "machines.install": [id], "machines.screenshot": [id], "machines.export": [id],
  "machines.snapshots": [id, oneOf("save", "load", "delete"), snapshot],
  "guest.key": [id, oneOf(3, 4, 24, 25, 26, 164, 187)], "guest.rotate": [id],
  "guest.uninstall": [id, pkg], "images.list": [], "settings.get": [], "settings.set": [settings],
  "setup.open": [], diagnostics: [],
  "native.open": [oneOf("Instances", "Apps", "Player", "Performance", "Settings", "Diagnostics"), v => v === "" || id(v)],
};

function encode(method, args) {
  if (typeof method !== "string" || !Object.hasOwn(rules, method) || !Array.isArray(args))
    throw new Error("Unsupported companion operation.");
  const schema = method === "machines.snapshots" && args.length === 1 ? [id] : rules[method];
  if (args.length !== schema.length || !schema.every((valid, i) => valid(args[i])))
    throw new Error("Invalid arguments. Check device, package and configuration values.");
  const payload = Buffer.from(JSON.stringify({ method, args }), "utf8");
  if (payload.length > 8192) throw new Error("Request too large.");
  const header = Buffer.alloc(4);
  header.writeUInt32LE(payload.length);
  return Buffer.concat([header, payload]);
}

// Exactly one request per connection. Never replay a command after writing to the pipe.
function exchange(pipe, frame, timeoutMs) {
  return new Promise((resolve, reject) => {
    const socket = net.createConnection(pipe);
    const header = Buffer.alloc(4);
    let response, head = 0, size = 0, sent = false, done = false;
    const timer = setTimeout(() => finish(new Error("Native request timed out. Check ANDREMU before retrying.")), timeoutMs);
    function finish(error, result) {
      if (done) return;
      done = true;
      clearTimeout(timer);
      socket.destroy();
      if (error) reject(error);
      else resolve(result);
    }
    socket.once("connect", () => { sent = true; socket.write(frame); });
    socket.once("error", err => {
      const error = new Error(sent ? "Connection lost. Check ANDREMU before repeating the action." : "Cannot reach the native application.");
      error.retryable = !sent && ["ENOENT", "EBUSY", "ECONNREFUSED", "EAGAIN"].includes(err.code);
      finish(error);
    });
    socket.once("close", () => finish(new Error("The native application closed the connection.")));
    socket.on("data", chunk => {
      if (done) return;
      if (!response) {
        const used = chunk.copy(header, head, 0, Math.min(4 - head, chunk.length));
        head += used;
        if (head < 4) return;
        const length = header.readUInt32LE();
        if (length < 2 || length > 1024 * 1024) return finish(new Error("Invalid response size."));
        response = Buffer.alloc(length);
        chunk = chunk.subarray(used);
      }
      if (size + chunk.length > response.length) return finish(new Error("Unexpected data after response."));
      size += chunk.copy(response, size);
      if (size !== response.length) return;
      try {
        const reply = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(response));
        if (reply.error) return finish(new Error(String(reply.error).slice(0, 2048)));
        if (!Object.hasOwn(reply, "result")) throw new Error();
        finish(null, reply.result);
      } catch {
        finish(new Error("Malformed reply from ANDREMU."));
      }
    });
  });
}

async function request(pipe, method, args, startup = false) {
  const frame = encode(method, args);
  const connectUntil = Date.now() + (startup ? 18000 : 1500);
  const timeout = ["machines.list", "machines.get", "settings.get", "images.list"].includes(method) ? 30000 : 600000;
  for (;;) {
    try { return await exchange(pipe, frame, timeout); }
    catch (err) {
      if (!err.retryable || Date.now() >= connectUntil) throw err;
      await delay(120);
    }
  }
}

module.exports = { request, encode, exchange };
