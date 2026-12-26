/* The interactive PowerX window on the homepage: the app's pages rebuilt in HTML with sample data.
   It reads nothing from the visitor's PC, sends nothing and stores nothing. See site/README.md. */
(function () {
"use strict";
var D = window.PX_DATA, root = document.getElementById("playground");
if (!D || !root || !window.ResizeObserver || !window.IntersectionObserver) { document.documentElement.classList.remove("pg"); return; }

/* ---------- small helpers ---------- */
var esc = function (s) { return String(s).replace(/[&<>"']/g, function (c) { return "&#" + c.charCodeAt(0) + ";"; }); };
var $ = function (sel, el) { return (el || root).querySelector(sel); };
var $$ = function (sel, el) { return Array.prototype.slice.call((el || root).querySelectorAll(sel)); };
var clamp = function (v, a, b) { return Math.min(b, Math.max(a, v)); };
var sum = function (a, f) { return a.reduce(function (s, x) { return s + f(x); }, 0); };
var fb = function (b) {
  var u = ["B", "KB", "MB", "GB", "TB"], i = 0;
  while (b >= 1024 && i < 4) { b /= 1024; i++; }
  return (i ? b.toFixed(1) : Math.round(b)) + " " + u[i];
};
var rate = function (b) { return b < 1 ? "0/s" : b < 1048576 ? Math.round(b / 1024) + " KB/s" : (b / 1048576).toFixed(1) + " MB/s"; };
var num = function (n) { return Math.round(n).toLocaleString("en-US"); };
var s_ = function (n, w) { return num(n) + " " + w + (n === 1 ? "" : "s"); };
var MON = "Jan Feb Mar Apr May Jun Jul Aug Sep Oct Nov Dec".split(" ");
var p2 = function (n) { return ("0" + n).slice(-2); };
var hm = function (d) { return p2(d.getHours()) + ":" + p2(d.getMinutes()); };
var day = function (ago) { var d = new Date(Date.now() - ago * 864e5); return d.getDate() + " " + MON[d.getMonth()]; };
var calm = window.matchMedia("(prefers-reduced-motion:reduce)");

var svg = function (d) { return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="' + d + '"/></svg>'; };
var I = {
  home: "M4 11 12 4l8 7v8.5h-5.5V14h-5v5.5H4z", health: "M4 4v16h16M7.5 15l3.5-5 3.5 3L20 6.5",
  processes: "M4 4h16v16H4zM7 12.5h2.5l2-4 2 7 1.5-3h2", cpu: "M6.5 6.5h11v11h-11zM9.5 3.5v3m5-3v3m-5 11v3m5-3v3m-11-11h3m-3 5h3m11-5h3m-3 5h3",
  memory: "M3.5 7h17v8h-17zM7 10h2v2H7zM11 10h2v2h-2zM15 10h2v2h-2zM6 15v2.5m4-2.5v2.5m4-2.5v2.5m4-2.5v2.5", disk: "M4.5 17.5a9 9 0 1 1 15 0M12 14l4-5M12 12.500a1.500 1.500 0 1 0 0 3 1.500 1.500 0 0 0 0-3z", mapped: "M4 4.5h16v15H4zM12.500 4.5v15M12.500 11.500H20M4 14h8.500", more: "M6 12h.01M12 12h.01M18 12h.01", gpu: "M3.5 5v14M3.5 7h17v9h-17M8 16v2.5h5V16M7.5 10h4v3h-4zM15 10h2.5m-2.5 3h2.5",
  temps: "M10 13.5V5.5a2 2 0 0 1 4 0v8a3.5 3.5 0 1 1-4 0zM12 9v7", network: "M8 3.5h8v10H8zM12 13.5v6M5 19.5h14M11 7h2",
  reliability: "M6 3.5h8l4 4v13H6zM9.5 17v-3m2.5 3v-6m2.5 6v-4", crashes: "M12 4.5 3.5 19.5h17zM12 10v4.5m0 2.3v.2",
  events: "M6 3.5h8l4 4v13H6zM14 3.5v4h4", drivers: "M3.5 5h17v11h-17zM7 8.5h4m-4 4h4M15 8.5h2m-2 4h2M8 19.5h8",
  changes: "M4 6h16M8 10.5h12M4 15h16M8 19.5h12", startup: "M11 18.5H4.5v-13h15V11M17 20.5v-6m-2.5 2.5 2.5-2.5 2.5 2.5",
  tasks: "M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17zM12 7v5h4", services: "M6 5h12v15.5H6zM9.5 3.5h5V6h-5zM9 10h6m-6 3.5h6M9 17h4",
  tweaks: "M4 7h8m5 0h3M4 17h3m5 0h8M14.5 4.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5zM9.5 14.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5z",
  debloat: "M5 6.5h14M9.5 6.5V4h5v2.5M6.5 6.5l1 14h9l1-14M10.5 10v7m3-7v7", history: "M4 4.5v5h5M4.6 9.5A8 8 0 1 1 4 13M12 8.5V13l3 1.8",
  programs: "M4 4.5h16V9H4zM5.5 9v10.5h13V9M9.5 12.5h5", firewall: "M12 3.5c2.3 1.7 4.6 2.5 7 2.5v5.5c0 4.3-2.6 7.3-7 9-4.4-1.7-7-4.7-7-9V6c2.4 0 4.7-.8 7-2.5z",
  security: "M5 10.5h14v10H5zM8 10.5V8a4 4 0 0 1 8 0v2.5M12 14.5v2", tools: "M6 3.5v5l2 2v10M10 3.5v5l-2 2M8 3.5v3M16 3.5l-1.5 3v4H16v10h2v-10h1.5v-4z",
  cleanup: "m20 4-7.5 7.5M10 9.5l4.5 4.5-3.5 6.5L3.5 13z", storage: "M3.5 8h17v8h-17zM7 12h5m4.5 0h.2",
  repair: "M20 7.5a5 5 0 0 1-6.7 5.2L7 19a2 2 0 0 1-2.9-2.9l6.3-6.3A5 5 0 0 1 16.5 4L13.5 7l.8 2.7 2.7.8z",
  settings: "M12 8.8a3.2 3.2 0 1 0 0 6.4 3.2 3.2 0 0 0 0-6.4zM10.3 3.5h3.4l.6 2.5 1.7 1 2.5-.8 1.7 3-1.9 1.8v2l1.9 1.8-1.7 3-2.5-.8-1.7 1-.6 2.5h-3.4L9.7 18 8 17l-2.5.8-1.7-3L5.7 13v-2L3.8 9.2l1.7-3L8 7l1.7-1z",
  menu: "M4 6.5h16M4 12h16M4 17.5h16", search: "M10.5 4.5a6 6 0 1 0 0 12 6 6 0 0 0 0-12zM15 15l5 5", back: "M20 12H4m6.5-6.5L4 12l6.5 6.5", fwd: "M4 12h16m-6.5-6.5L20 12l-6.5 6.5",
  chev: "m9 5 7 7-7 7", down: "m6 9 6 6 6-6", x: "M6 6l12 12M18 6 6 18", min: "M5 12h14", max: "M6 6h12v12H6z", folder: "M3.5 6h6l2 2h9v10.5h-17z", file: "M6.5 3.5h7l4 4v13h-11zM13.5 3.5v4h4",
  info: "M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17zM12 11v5.5M12 7.5v.3", check: "m5 12.5 4.5 4.5L19 7.5", play: "M8 5.5v13l10.5-6.5z", pause: "M8.5 5.5v13m7-13v13",
  full: "M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5", up: "M12 20V4m-6.5 6.5L12 4l6.5 6.5", freeze: "M9 6v12m6-12v12", group: "M9 6.5h11M9 12h11M9 17.5h11M4.5 6.5h.5M4.5 12h.5M4.5 17.5h.5", bolt: "M13 3.5 5.5 13.5H11l-1 7 7.5-10H12z", clock: "M12 5a7.5 7.5 0 1 0 0 15 7.5 7.5 0 0 0 0-15zM12 9v3.5l2 1.5M10 3h4", plus: "M12 5v14M5 12h14", edit: "m5 19 1-4L16 5l3 3L9 18z", undo: "M4 4.5v5h5M4.6 9.5A8 8 0 1 1 4 13"
};
var ico = function (n) { return svg(I[n]); };

var NAV = [
  ["", [["home", "Home"], ["health", "Health check"]]],
  ["Monitor", [["processes", "Processes"], ["cpu", "CPU"], ["memory", "Memory"], ["disk", "Disk"], ["gpu", "GPU"], ["temps", "Temperatures"], ["network", "Network"]]],
  ["Diagnose", [["reliability", "Reliability"], ["crashes", "Crash insights"], ["events", "Event log"], ["drivers", "Drivers"], ["changes", "What changed"]]],
  ["Optimize", [["startup", "Startup"], ["tasks", "Scheduled tasks"], ["services", "Services"], ["tweaks", "Tweaks"], ["debloat", "Debloat"], ["history", "Change history"]]],
  ["Configure", [["programs", "Programs"], ["firewall", "Firewall"], ["security", "Security"], ["tools", "Tools"]]],
  ["Clean & repair", [["cleanup", "Cleanup"], ["storage", "Storage explorer"], ["repair", "Repair"]]]
];
var TITLES = { settings: "Settings" };
NAV.forEach(function (g) { g[1].forEach(function (p) { TITLES[p[0]] = p[1]; }); });

/* ---------- state ---------- */
var S, TW = {};
D.tweaks.forEach(function (t) { TW[t[0]] = { id: t[0], cat: t[1], name: t[2], what: t[3], down: t[4], risk: t[5], rec: t[6], restart: t[7] }; });
var ALL = D.tweaks.map(function (t) { return TW[t[0]]; });
var theme = "dark", every = 2, askEnd = true;

var fresh = function () {
  var pid = 380;
  S = {
    page: "home", back: [], fwd: [], q: {}, open: {}, range: "10",
    procs: D.procs.map(function (p, i) {
      return { id: i, name: p[0], sec: p[1], col: p[2], k: 1, kids: p[3].map(function (x) { pid += 4 * (3 + (pid * 7) % 23); return { exe: x[0], cpu: x[1], mb: x[2], th: x[3], pid: pid }; }) };
    }),
    sort: "cpu", desc: true, group: true, frozen: false, sel: null,
    startup: D.startup.map(function (e) { return { name: e[0], pub: e[1], cmd: e[2], all: e[3], on: !!e[4], ms: e[5], gone: !!e[6] }; }),
    tasks: D.tasks.map(function (t) { return { name: t[0], path: t[1], text: t[2], run: t[3], when: t[4], g: t[5], on: true }; }),
    services: D.services.map(function (x) { return { name: x[0], id: x[1], text: x[2], on: !!x[3], type: x[4] }; }),
    on: {}, log: [], recOnly: false,
    clean: D.cleanup.map(function (c) { return { id: c[0], name: c[1], size: c[2], files: c[3], rec: c[4], pick: !!c[4], label: c[5], g: c[6], text: c[7], note: c[8] }; }),
    free: 126701535232, cleaning: null, cleaned: null,
    moment: null, pmap: false, pmem: false, host: "1.1.1.1", closed: {}, menu: "", use: null, path: [], view: "folders", map: true, scan: 1,
    con: { tool: "", lines: [], state: "Idle", pct: 0 },
    adapter: true, ping: [], sec: "", apps: D.apps.map(function (a) { return { name: a[0], g: a[1], text: a[2], rec: a[3], pick: false }; }), plan: "Balanced", score: null
  };
  D.applied.forEach(function (id, i) { S.on[id] = true; S.log.push({ id: id, on: true, when: day(3) + ", " + (i ? "20:14" : "20:12"), who: "" }); });
};

/* ---------- live numbers ---------- */
var seed = 7, rnd = function () { seed = (seed * 16807) % 2147483647; return seed / 2147483647; };
var CORES = 16, cores = [], T0 = Date.now(), H = {}, HOUR = {}, NOW = {}, spike = 0, wob = 0, tickNo = 0;
var KEYS = ["cpu", "mem", "gpu", "disk", "down", "up", "act", "act0", "act1", "rd", "wr"], ACT = [], burst = 0;
var cpuSum = function () { return sum(S.procs, cpuOf); };
var memBytes = function () { return (1.05 * 1024 + 0.7 * sum(S.procs, function (p) { return sum(p.kids, function (c) { return c.mb; }); })) * 1048576; };
var step = function () {
  tickNo++;
  wob = wob * 0.9 + (rnd() - 0.5) * 0.24;
  if (rnd() < 0.035) spike = 0.35 + rnd() * 0.8;
  spike *= 0.72;
  S.procs.forEach(function (p, i) {
    var busy = i < 4 ? spike : 0;
    p.k = clamp((p.k || 1) * 0.55 + 0.45 * (1 + wob + busy + (rnd() - 0.5) * 0.5), 0.3, 2.6);
  });
  NOW.cpu = clamp(cpuSum(), 1, 99);
  NOW.mem = memBytes() / 17179869184 * 100 + Math.sin(tickNo / 21) * 0.5;
  var g = S.procs.some(function (p) { return p.name === "OBS Studio"; }) ? 15 : 6;
  NOW.gpu = clamp(g + wob * 12 + spike * 22 + rnd() * 4, 1, 99);
  NOW.act0 = clamp(7 + wob * 9 + spike * 26 + rnd() * 5 + burst, 1, 100);
  NOW.act1 = clamp(2.4 + Math.sin(tickNo / 17) * 2, 0, 100);
  NOW.act = Math.max(NOW.act0, NOW.act1);
  NOW.rd = NOW.act0 * 1350000 + NOW.act1 * 900000;
  NOW.wr = NOW.act0 * 610000;
  NOW.disk = NOW.rd + NOW.wr;
  NOW.down = S.adapter ? (330 + wob * 240 + spike * 900 + rnd() * 90) * 1024 : 0;
  NOW.up = S.adapter ? (82 + wob * 40 + rnd() * 24) * 1024 : 0;
  for (var c = 0; c < CORES; c++) cores[c] = clamp((cores[c] || 30) * 0.5 + 0.5 * NOW.cpu * (0.35 + rnd() * 1.35) * (c % 2 ? 0.75 : 1.2), 1, 100);
};
/* which programs were using the most, every ten seconds for the last hour */
var note = function (at) {
  var all = S.procs.map(function (p) { return [p.kids[0].exe, p.kids.length, cpuOf(p), mbOf(p), ioOf(p)]; });
  var top = function (i) { return all.slice().sort(function (a, b) { return b[i] - a[i]; }).slice(0, 6); };
  ACT.push({ at: at, cpu: NOW.cpu, mem: NOW.mem, byCpu: top(2), byMem: top(3) });
  while (ACT.length > 361) ACT.shift();
};
var push = function (at) {
  if (at - ACT[ACT.length - 1].at >= 1e4) note(at);
  KEYS.forEach(function (k) {
    H[k].push([at, NOW[k]]);
    while (H[k].length && at - H[k][0][0] > 602e3) H[k].shift();
    var h = HOUR[k];
    if (at - h[h.length - 1][0] >= 1e4) { h.push([at, NOW[k]]); h.shift(); }
  });
};
var backfill = function () {
  var now = Date.now(), i;
  KEYS.forEach(function (k) { H[k] = []; HOUR[k] = [[0, 0]]; });
  /* a heavy minute twenty minutes ago gives the hour view something to find */
  var heavy = S.procs.filter(function (p) { return p.kids[0].exe === "MsMpEng.exe"; })[0];
  ACT = [];
  for (i = 360; i > 0; i--) {
    burst = i <= 121 && i > 115 ? 48 + rnd() * 14 : 0;
    heavy.x = burst;
    step(); note(now - i * 1e4); KEYS.forEach(function (k) { HOUR[k].push([now - i * 1e4, NOW[k]]); });
  }
  burst = 0; heavy.x = 0;
  KEYS.forEach(function (k) { HOUR[k].shift(); });
  for (i = 300; i >= 0; i--) { step(); push(now - i * 2e3); }
};

var LIVE = {
  cpu: function () { return Math.round(NOW.cpu) + "%"; },
  mem: function () { return Math.round(NOW.mem) + "%"; },
  memgb: function () { return fb(NOW.mem / 100 * 17179869184) + " / 16.0 GB"; },
  memuse: function () { return fb(NOW.mem / 100 * 17179869184); },
  memfree: function () { return fb((1 - NOW.mem / 100) * 17179869184 - 2040109466); },
  memsub: function () { return Math.round(NOW.mem) + "% · commit " + Math.round(NOW.mem + 3) + "% · cached 1.9 GB"; },
  gpu: function () { return Math.round(NOW.gpu) + "%"; },
  disk: function () { return rate(NOW.disk); }, act: function () { return Math.round(NOW.act) + "%"; }, rd: function () { return rate(NOW.rd); }, wr: function () { return rate(NOW.wr); },
  act0: function () { return Math.round(NOW.act0) + "%"; }, rd0: function () { return rate(NOW.act0 * 1350000); }, ms0: function () { return (0.2 + NOW.act0 / 90).toFixed(1) + " ms"; }, qu0: function () { return String(Math.round(NOW.act0 / 25)); },
  act1: function () { return Math.round(NOW.act1) + "%"; }, rd1: function () { return rate(NOW.act1 * 900000); }, ms1: function () { return "0.4 ms"; }, zero: function () { return "0/s"; }, qu1: function () { return "0"; },
  io: function () { return rate(sum(S.procs, ioOf)); }, memof: function () { return fb(NOW.mem / 100 * 17179869184) + " of 16.0 GB"; },
  down: function () { return rate(NOW.down); }, up: function () { return rate(NOW.up); }, net: function () { return rate(NOW.down + NOW.up); },
  counts: function () { return s_(nProcs(), "process").replace("processs", "processes") + " · " + num(nThreads()) + " threads"; },
  kernel: function () { return "kernel " + (NOW.cpu * 0.28).toFixed(1) + "%"; },
  uptime: function () { var m = 384 + Math.floor((Date.now() - T0) / 6e4); return "Up " + Math.floor(m / 60) + "h " + m % 60 + "m"; }
};
["cpu", "mem", "gpu", "act"].forEach(function (k) {
  LIVE[k + "stat"] = function () {
    var v = (S.range === "60" ? HOUR : H)[k].map(function (p) { return p[1]; });
    return "min " + Math.round(Math.min.apply(0, v)) + "% · avg " + Math.round(sum(v, Number) / v.length) + "% · peak " + Math.round(Math.max.apply(0, v)) + "%";
  };
});
var nProcs = function () { return sum(S.procs, function (p) { return p.kids.length; }); };
var nThreads = function () { return sum(S.procs, function (p) { return sum(p.kids, function (c) { return c.th; }); }); };
var live = function (k) { return '<span data-l="' + k + '">' + esc(LIVE[k]()) + "</span>"; };

/* ---------- charts ---------- */
var chart = function (k, cls, label) { return '<div class="ch ' + (cls || "") + " c-" + k + '" data-c="' + k + '"' + (/pick/.test(cls) ? ' data-a="moment" data-v="' + k + '"' : "") + ' role="img" aria-label="' + label + ' over time"></div>'; };
var HUE = { mem: "mem", gpu: "gpu", down: "net", up: "net", disk: "disk", act: "disk", act0: "disk", act1: "disk", rd: "disk", wr: "disk" };
var series = function (el) { if (el.classList.contains("bg")) return [H[el.dataset.c].slice(-91), 18e4]; return el.matches(".big, .mid") && S.range === "60" ? [HOUR[el.dataset.c], 36e5] : [H[el.dataset.c], 6e5]; };
var topOf = function (k, pts) {
  if (/^(cpu|mem|gpu|act\d?)$/.test(k)) return 100;
  /* download and upload, and reads and writes, share a scale so they can be compared */
  var from = pts === HOUR[k] ? HOUR : H, peak = function (x) { return Math.max.apply(0, from[x].map(function (p) { return p[1]; })); };
  var m = 1.15 * (k === "down" || k === "up" ? Math.max(peak("down"), peak("up")) : k === "rd" || k === "wr" ? Math.max(peak("rd"), peak("wr")) : peak(k)), n = 65536;
  while (n < m) n *= 2;
  return n;
};
var draw = function (el) {
  var k = el.dataset.c, r = series(el), pts = r[0], now = pts[pts.length - 1][0], top = topOf(k, pts), d = "", x = 0, y = 0;
  if (!el.firstChild) el.innerHTML = '<svg viewBox="0 0 1000 100" preserveAspectRatio="none" aria-hidden="true"><path class="fill" fill="url(#pgg-' + (HUE[k] || "cpu") + ')"/><path class="line"/></svg><i class="dot" hidden></i><i class="hair" hidden></i><b class="tip" hidden></b>' + (el.classList.contains("big") ? '<small class="ymax"></small>' : "");
  pts.forEach(function (p, i) {
    x = 1000 * (1 - (now - p[0]) / r[1]);
    if (x < 0) return;
    y = 98 - 94 * p[1] / top;
    d += (d ? "L" : "M") + x.toFixed(1) + " " + y.toFixed(1);
  });
  $(".line", el).setAttribute("d", d);
  $(".fill", el).setAttribute("d", d + "L1000 100L" + (/M([\d.]+)/.exec(d) || [0, 0])[1] + " 100Z");
  var ym = $(".ymax", el);
  if (ym) ym.textContent = top === 100 ? "100%" : rate(top);
  if (hover && hover.el === el) tip();
};
var hover = null;
var tip = function () {
  var el = hover.el, r = series(el), pts = r[0], now = pts[pts.length - 1][0], at = now - (1 - hover.f) * r[1], best = pts[0];
  pts.forEach(function (p) { if (Math.abs(p[0] - at) < Math.abs(best[0] - at)) best = p; });
  var age = Math.round((now - best[0]) / 1000), f = clamp(1 - (now - best[0]) / r[1], 0, 1), t = $(".tip", el), h = $(".hair", el), o = $(".dot", el), top = topOf(el.dataset.c, pts);
  var v = top === 100 ? best[1].toFixed(0) + "%" : rate(best[1]);
  t.textContent = v + (age < 2 ? ", now" : ", " + (age < 60 ? age + " s" : Math.floor(age / 60) + " min" + (age % 60 && r[1] < 36e5 ? " " + age % 60 + " s" : "")) + " ago");
  t.hidden = h.hidden = o.hidden = false;
  o.style.left = f * 100 + "%"; o.style.top = 98 - 94 * best[1] / top + "%";
  h.style.left = f * 100 + "%";
  t.style.left = clamp(f * 100, 9, 91) + "%";
};
var unhover = function () {
  if (!hover) return;
  $$(".tip,.hair,.dot", hover.el).forEach(function (e) { e.hidden = true; });
  hover = null;
};
var gauge = function (k, words, sub) { return '<div class="gauge c-' + k + '" data-g="' + k + '"><svg viewBox="0 0 120 120" aria-hidden="true"><path class="g0" pathLength="100" d="M24.600 95.400a50 50 0 1 1 70.800 0"/><path class="g1" pathLength="100" d="M24.600 95.400a50 50 0 1 1 70.800 0"/></svg><b>' + live(k) + "</b><small>" + words + "</small>" + (sub ? "<p>" + sub + "</p>" : "") + "</div>"; };
/* a tile: the figure in front, the chart fading in behind it */
var tile = function (k, name, fig) { return '<div class="mt c-' + k + '"><small><i></i>' + name + '</small><b data-f="' + fig + '"></b>' + chart(k, "bg", name) + "</div>"; };
/* what was running at a moment picked on the CPU or memory chart */
var moment = function (k) {
  var m = S.moment && S.moment.k === k ? S.moment.m : null, mem = k === "mem", d = m && new Date(m.at);
  var peak = '<button type="button" class="lnk hl" data-a="peak" data-v="' + k + '">Show the peak</button>';
  if (!m) return '<div class="mo"><p><span>Click the chart to see what was running at that moment.</span>' + peak + "</p></div>";
  var t = hm(d) + ":" + p2(d.getSeconds());
  return '<div class="mo"><p><b>' + (mem ? "Using the most memory at " + t : "Using the most processor time at " + t + ", when programs used " + Math.round(m.cpu) + "% together") + "</b>" + peak + '<button type="button" class="lnk hl" data-a="unmoment" data-v="">Hide</button></p><div class="mg"><span>Program</span><span>CPU</span><span>Memory</span><span>Disk and other</span>' +
    (mem ? m.byMem : m.byCpu).map(function (r) { return "<b>" + esc(r[0]) + (r[1] > 1 ? " (" + r[1] + ")" : "") + "</b><b>" + pct(r[2]) + "</b><b>" + fb(r[3] * 1048576) + "</b><b>" + rate(r[4]) + "</b>"; }).join("") + "</div></div>";
};
var pct = function (v) { return v < 0.05 ? "—" : v.toFixed(1) + "%"; };

/* ---------- shared bits of a page ---------- */
var btn = function (a, v, label, cls, extra) { return '<button type="button" class="b ' + (cls || "") + '" data-a="' + a + '" data-v="' + esc(v) + '" ' + (extra || "") + ">" + label + "</button>"; };
var chip = function (t, tone) { return '<span class="chip ' + (tone || "") + '">' + esc(t) + "</span>"; };
var head = function (title, sub, right) { return '<div class="ph"><div><h3 tabindex="-1">' + title + "</h3><p>" + sub + "</p></div>" + (right ? '<div class="row">' + right + "</div>" : "") + "</div>"; };
var card = function (title, body, right, cls) { return '<section class="card ' + (cls || "") + '">' + (title ? '<div class="ct"><h4>' + title + "</h4>" + (right || "") + "</div>" : "") + body + "</section>"; };
var sw = function (a, v, on, name, words) { return '<button type="button" class="sw" role="switch" aria-checked="' + !!on + '" aria-label="' + esc(name) + '" data-a="' + a + '" data-v="' + esc(v) + '"><i></i><span>' + (words || ["Off", "On"])[on ? 1 : 0] + "</span></button>"; };
var box = function (page, ph) { return '<input class="in" type="search" data-q="' + page + '" placeholder="' + ph + '" aria-label="' + ph.replace("…", "") + '" value="' + esc(S.q[page] || "") + '" autocomplete="off" spellcheck="false">'; };
var hit = function (page, text) { return text.toLowerCase().indexOf((S.q[page] || "").trim().toLowerCase()) >= 0; };
var item = function (name, chips, lines, right, bar) { return '<div class="card it">' + (bar ? '<i class="bar ' + bar + '"></i>' : "") + '<div class="gr"><p><b>' + esc(name) + "</b> " + (chips || "") + "</p>" + lines.map(function (l) { return "<p>" + esc(l) + "</p>"; }).join("") + "</div>" + (right || "") + "</div>"; };
var none = function (t) { return '<p class="none">' + t + "</p>"; };
var info = function (t) { return '<div class="card note"><span class="ii">' + ico("info") + "</span><p>" + t + "</p></div>"; };
var sect = function (t) { return '<h4 class="sec">' + t + "</h4>"; };
var ranges = function (stat) { return '<div class="ax"><span>' + (S.range === "60" ? "1 hour ago" : "10 min ago") + '</span><span>now</span></div><div class="rng"><span>' + stat + '</span><div class="seg">' + btn("range", "10", "10 min", "", 'aria-pressed="' + (S.range === "10") + '"') + btn("range", "60", "1 hour", "", 'aria-pressed="' + (S.range === "60") + '"') + "</div></div>"; };
var dl = function (rows) { return "<dl>" + rows.map(function (r) { return "<div><dt>" + r[0] + "</dt><dd>" + r[1] + "</dd></div>"; }).join("") + "</dl>"; };

var openRec = function () { return ALL.filter(function (t) { return t.rec && !S.on[t.id]; }); };
var findings = function () {
  var out = [[2, "A restart is pending", "Restart", "Windows Update installed something that needs a restart.", "tools"],
    [1, "1 broad inbound rule worth a look", "Firewall", "An enabled rule allows any program in over the public network on a specific port.", "firewall"],
    [1, "1 critical event in the last 7 days", "Event log", "Often an unexpected shutdown or a serious driver fault.", "events"],
    [1, "1 unsigned driver", "Drivers", "Worth checking the vendor for a newer version.", "drivers"]];
  var slow = S.startup.filter(function (e) { return e.on && e.ms >= 1; }).length, gone = S.startup.filter(function (e) { return e.gone && e.on; }).length,
      tel = S.tasks.filter(function (t) { return !t.g && t.on; }).length, rec = openRec().length;
  if (slow) out.push([0, s_(slow, "startup app") + " measured as high boot impact", "Startup", "Consider disabling or delaying the slowest ones.", "startup"]);
  if (gone) out.push([0, "1 startup entry points at a missing program", "Startup", "Left behind by an app that was removed without cleaning up after itself.", "startup"]);
  if (tel) out.push([0, s_(tel, "telemetry task") + " enabled", "Scheduled tasks", "Reporting tasks you can safely turn off if you would rather they didn't run.", "tasks"]);
  if (rec) out.push([0, s_(rec, "recommended tweak") + (rec === 1 ? " is" : " are") + " not applied", "Tweaks", "Conservative, broadly safe changes you have not turned on yet.", "tweaks"]);
  return out;
};
var score = function () { return 100 - sum(findings(), function (f) { return [2, 6, 14][f[0]]; }); };

/* ---------- processes ---------- */
var COL = ["#4d86f0", "#b86f45", "#d9963a", "#2fa89a", "#9b5de5", "#36a853", "#6473dc", "#dc5a86"];
var cpuOf = function (p) { return p.k * sum(p.kids, function (c) { return c.cpu; }) + (p.x || 0); };
var mbOf = function (p) { return sum(p.kids, function (c) { return c.mb; }); };
var thOf = function (p) { return sum(p.kids, function (c) { return c.th; }); };
var ioOf = function (p) { var c = cpuOf(p); return c > 0.4 ? c * 550000 : 0; };
var GPU = { "obs64.exe": 0.46, "dwm.exe": 0.22, "chrome.exe": 0.14, "Code.exe": 0.05, "Discord.exe": 0.03 };
var gpuOf = function (p) { return (GPU[p.kids[0].exe] || 0) * NOW.gpu; };
/* a wash of the resource's colour behind the figure, from 5% up */
var heat = function (v) { var t = clamp((v - 5) / 95, 0, 1); return v < 5 ? "" : ' style="--h:' + ((14 + 126 * Math.pow(t, 0.7)) / 2.55).toFixed(1) + '%"'; };
var cell = function (cls, text, h) { return '<span role="cell" class="' + cls + (/^(—|0\/s)$/.test(text) ? " dim" : "") + '"' + heat(h) + ">" + text + "</span>"; };
var rowHtml = function (r) {
  var id = r.id, on = S.sel === id, hog = Math.max(r.cpu, r.mb / 163.84 * 2.2);
  return '<div class="pr' + (on ? " on" : "") + (r.kid ? " kid" : "") + (hog >= 15 ? " hog" : "") + '" role="row" data-a="sel" data-v="' + id + '"><span class="nm" role="cell">' +
    (r.n > 1 ? '<button type="button" class="tw' + (S.open["p" + id] ? " o" : "") + '" data-a="kids" data-v="' + id + '" aria-expanded="' + !!S.open["p" + id] + '" aria-label="Processes of ' + esc(r.name) + '">' + ico("chev") + "</button>" : '<i class="tw"></i>') +
    (r.kid ? "" : '<i class="pi" style="background:' + COL[r.col] + '">' + r.name[0] + "</i>") +
    '<button type="button" class="nb" data-a="sel" data-v="' + id + '" aria-pressed="' + on + '">' + (r.n > 1 ? "<b>" + esc(r.name) + "</b> (" + r.n + ")" : esc(r.name)) + (r.hung ? " <em>Not responding</em>" : "") + "</button></span>" +
    '<span class="pid" role="cell">' + (r.pid || "") + "</span>" + cell("hc", pct(r.cpu), r.cpu * 2) + cell("hm", fb(r.mb * 1048576), r.mb / 163.84 * 3.5) + cell("hd", rate(r.io), r.io / 524288) + cell("hg", pct(r.gpu), r.gpu * 2) + '<span role="cell" class="th">' + r.th + "</span></div>";
};
var procRows = function () {
  var q = (S.q.processes || "").trim().toLowerCase(), key = S.sort, dir = S.desc ? -1 : 1;
  var cmp = function (a, b) { var x = a[key], y = b[key]; return (typeof x === "string" ? x.localeCompare(y) : x - y) * dir || a.name.localeCompare(b.name); };
  var mk = function (p) { return { id: String(p.id), name: p.name, col: p.col, sec: p.sec, n: p.kids.length, pid: p.kids.length > 1 ? 0 : p.kids[0].pid, cpu: cpuOf(p), mb: mbOf(p), io: ioOf(p), gpu: gpuOf(p), th: thOf(p), hung: p.name === "Epic Games Launcher", p: p }; };
  var kid = function (p, c) { return { id: p.id + "-" + c.pid, kid: true, name: c.exe, col: p.col, sec: p.sec, n: 1, pid: c.pid, cpu: c.cpu * p.k, mb: c.mb, io: ioOf({ k: p.k, kids: [c] }), gpu: c === p.kids[0] ? gpuOf(p) : 0, th: c.th, hung: c.exe === "EpicGamesLauncher.exe" }; };
  var list = S.procs.filter(function (p) { return !q || p.name.toLowerCase().indexOf(q) >= 0 || p.kids.some(function (c) { return (c.exe + " " + c.pid).toLowerCase().indexOf(q) >= 0; }); });
  if (!list.length) return none("No process matches this filter.");
  if (!S.group) {
    var flat = [];
    list.forEach(function (p) { p.kids.forEach(function (c) { flat.push(kid(p, c)); }); });
    return flat.sort(cmp).map(function (r) { r.kid = false; return rowHtml(r); }).join("");
  }
  return ["Apps", "Background processes", "Windows processes"].map(function (t, s) {
    var rows = list.filter(function (p) { return p.sec === s; }).map(mk).sort(cmp);
    if (!rows.length) return "";
    return '<h4 class="sec">' + t + " (" + rows.length + ")</h4>" + rows.map(function (r) {
      return rowHtml(r) + (S.open["p" + r.id] && r.n > 1 ? r.p.kids.map(function (c) { return kid(r.p, c); }).sort(cmp).map(rowHtml).join("") : "");
    }).join("");
  }).join("");
};
var picked = function () {
  if (S.sel === null) return null;
  var a = S.sel.split("-"), p = S.procs.filter(function (x) { return String(x.id) === a[0]; })[0];
  if (!p) return null;
  var c = a[1] ? p.kids.filter(function (x) { return String(x.pid) === a[1]; })[0] : null;
  return a[1] && !c ? null : { p: p, c: c, name: c ? c.exe : p.name };
};
var procHead = function () {
  return [["name", "Name", ""], ["pid", "PID", ""], ["cpu", "CPU", live("cpu")], ["mb", "Memory", live("mem")], ["io", "I/O", live("io")], ["gpu", "GPU", live("gpu")], ["th", "Threads", num(nThreads())]].map(function (c) {
    var on = c[0] && S.sort === c[0];
    return '<span role="columnheader"' + (on ? ' aria-sort="' + (S.desc ? "descending" : "ascending") + '"' : "") + ">" + (c[0] ? '<button type="button" data-a="sort" data-v="' + c[0] + '">' + (c[2] ? "<b>" + c[2] + "</b>" : "") + (on ? (S.desc ? "▾ " : "▴ ") : "") + c[1] + "</button>" : "<em><b>" + c[2] + "</b>" + c[1] + "</em>") + "</span>";
  }).join("");
};
var procTools = function () {
  var off = picked() && !S.pmap ? "" : "disabled";
  return btn("end", "", ico("x") + "End task", "", off) + btn("details", "", ico("info") + "Details", "", off) +
    btn("group", "", ico("group") + "Group", "", 'aria-pressed="' + S.group + '"' + (S.pmap ? " disabled" : "")) + btn("pmap", "", ico("mapped") + "Map", "", 'aria-pressed="' + S.pmap + '" title="Show programs as areas"') + btn("freeze", "", ico("freeze") + "Freeze", "", 'aria-pressed="' + S.frozen + '"');
};

/* ---------- storage ---------- */
var TREE = (function build(n) {
  var o = { name: n[0], days: n[1], dir: true, kids: n[2].map(function (c) { return Array.isArray(c[2]) ? build(c) : { name: c[0], size: c[1] * 1048576, days: c[2], n: 1 }; }) };
  o.kids.sort(function (a, b) { return (b.size || 0) - (a.size || 0); });
  o.size = sum(o.kids, function (c) { return c.size; });
  o.n = sum(o.kids, function (c) { return c.n; });
  return o;
})(D.tree);
var here = function () { return S.path.reduce(function (n, name) { return n.kids.filter(function (k) { return k.name === name; })[0]; }, TREE); };
var files = [];
(function walk(n, path) { n.kids.forEach(function (k) { if (k.dir) walk(k, path + k.name + "\\"); else files.push({ name: k.name, size: k.size, days: k.days, path: path }); }); })(TREE, "C:\\");
files.sort(function (a, b) { return b.size - a.size; });
var treemap = function (items, W, Ht) {
  /* squarified: fill the short side with rows whose tiles stay as square as possible */
  var total = sum(items, function (i) { return i.size; }), k = W * Ht / total, x = 0, y = 0, w = W, h = Ht, out = [], i = 0;
  var worst = function (row, side) { var s = sum(row, function (r) { return r.size * k; }); return Math.max.apply(0, row.map(function (r) { var a = r.size * k; return Math.max(side * side * a / (s * s), s * s / (side * side * a)); })); };
  while (i < items.length) {
    var side = Math.min(w, h), row = [items[i++]];
    while (i < items.length && worst(row.concat(items[i]), side) <= worst(row, side)) row.push(items[i++]);
    var thick = sum(row, function (r) { return r.size * k; }) / side, at = 0;
    row.forEach(function (r) {
      var len = r.size * k / thick;
      out.push({ i: r, x: w >= h ? x : x + at, y: w >= h ? y + at : y, w: w >= h ? thick : len, h: w >= h ? len : thick });
      at += len;
    });
    if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
  }
  return out;
};
var kindOf = function (n) {
  var e = (/\.(\w+)$/.exec(n) || [0, ""])[1].toLowerCase();
  return /^(mp4|mov|mkv)$/.test(e) ? "Video" : /^(zip|7z|cab|tar|iso|msp|cat)$/.test(e) ? "Archives and images" : /^(dll|exe|sys|pdb|obj)$/.test(e) ? "Programs and system" : /^(heic|png|tif)$/.test(e) ? "Pictures" : /^(flac|mp3)$/.test(e) ? "Audio" : /^(pdf|docx|xlsx)$/.test(e) ? "Documents" : "Data and caches";
};
var fileRow = function (f, top) { return '<div class="fr"><div class="gr"><p>' + ico("file") + "<b>" + esc(f.name) + "</b></p><p>" + esc(f.path) + "</p>" + '<i class="ub"><i style="width:' + 100 * f.size / top + '%"></i></i></div><span class="mono">' + fb(f.size) + "</span></div>"; };
var storageBody = function () {
  if (S.scan < 1) return card("", '<p class="big">Scanning C:\\ … ' + Math.round(S.scan * 100) + '%</p><i class="ub ok"><i style="width:' + S.scan * 100 + '%"></i></i><p class="mut">' + num(files.length * S.scan) + " files, " + fb(TREE.size * S.scan) + " so far</p>");
  if (S.view === "files") return files.slice(0, 14).map(function (f) { return fileRow(f, files[0].size); }).join("");
  if (S.view === "old") { var old = files.filter(function (f) { return f.days > 365; }); return '<p class="mut">Not changed for a year or more: ' + fb(sum(old, function (f) { return f.size; })) + " in " + old.length + " files.</p>" + old.map(function (f) { return fileRow(f, old[0].size); }).join(""); }
  if (S.view === "types") {
    var by = {};
    files.forEach(function (f) { var k = kindOf(f.name); by[k] = by[k] || { name: k, size: 0, n: 0 }; by[k].size += f.size; by[k].n++; });
    var ts = Object.keys(by).map(function (k) { return by[k]; }).sort(function (a, b) { return b.size - a.size; });
    return ts.map(function (t) { return '<div class="fr"><div class="gr"><p><b>' + t.name + "</b> " + s_(t.n, "file") + '</p><i class="ub"><i style="width:' + 100 * t.size / ts[0].size + '%"></i></i></div><span class="mono">' + fb(t.size) + "</span></div>"; }).join("");
  }
  if (S.view === "dupes") return '<p class="mut">3 groups of identical files. ' + fb(sum(D.duplicates, function (d) { return d[0]; }) * 1048576) + " could be freed by keeping one of each.</p>" + D.duplicates.map(function (d) { return item(d[1][0].split("\\").pop(), chip("2 copies"), d[1], '<span class="mono">' + fb(d[0] * 1048576) + " each</span>"); }).join("");
  var n = here(), q = n.kids.filter(function (k) { return hit("storage", k.name); }), W = Math.max(280, ($(".pc").clientWidth || 800) - 40), Ht = small ? 220 : 210, html = "";
  if (S.map && q.length) html += '<div class="tm" style="height:' + Ht + 'px">' + treemap(q, W, Ht).map(function (t) {
    var tag = t.i.dir ? "button" : "div", show = t.w > 58 && t.h > 34;
    return "<" + tag + (t.i.dir ? ' type="button" data-a="into" data-v="' + esc(t.i.name) + '"' : ' class="f"') + ' title="' + esc(t.i.name) + ", " + fb(t.i.size) + '" style="left:' + 100 * t.x / W + "%;top:" + 100 * t.y / Ht + "%;width:" + 100 * t.w / W + "%;height:" + 100 * t.h / Ht + "%;--o:" + clamp(0.55 + t.i.size / n.size, 0.55, 1) + '"' + (show ? "" : ' aria-label="' + esc(t.i.name) + '"') + "><span>" + (show ? "<b>" + esc(t.i.name) + "</b>" + fb(t.i.size) + " · " + (100 * t.i.size / n.size).toFixed(0) + "%" : "") + "</span></" + tag + ">";
  }).join("") + "</div>";
  return html + (q.length ? "" : none("Nothing in this folder matches.")) + q.map(function (k) {
    var inner = '<div class="gr"><p>' + ico(k.dir ? "folder" : "file") + "<b>" + esc(k.name) + "</b>" + (k.dir ? " " + s_(k.n, "file") : "") + '</p><i class="ub' + (k.dir ? "" : " f") + '"><i style="width:' + 100 * k.size / n.kids[0].size + '%"></i></i></div><span class="mono">' + fb(k.size) + "<small>" + (100 * k.size / n.size).toFixed(1) + "%</small></span>";
    return k.dir ? '<button type="button" class="fr" data-a="into" data-v="' + esc(k.name) + '">' + inner + "</button>" : '<div class="fr">' + inner + "</div>";
  }).join("");
};

/* ---------- ports and connections ---------- */
var owner = function (exe) { return S.procs.filter(function (p) { return p.kids.some(function (c) { return c.exe === exe; }); })[0]; };
var alive = function (c) { return !!owner(c[0]); };
var pidOf = function (exe) { return owner(exe).kids.filter(function (c) { return c.exe === exe; })[0].pid; };
/* a number finds that exact port or process, not every address with it inside */
var netHit = function (c, port) {
  var q = (S.q.net || "").trim().toLowerCase();
  return !q || (/^\d+$/.test(q) ? q === String(port) || q === String(pidOf(c[0])) : (c[0] + " " + owner(c[0]).name + " " + c[1] + " " + c[2]).toLowerCase().indexOf(q) >= 0);
};
var rowMenu = function (id, c) {
  var o = S.menu === id, it = function (a, t) { return '<button type="button" role="menuitem" data-a="' + a + '" data-v="' + id + '">' + t + "</button>"; };
  return '<span class="rm"><button type="button" class="ib" data-a="menu" data-v="' + id + '" aria-haspopup="menu" aria-expanded="' + o + '" aria-label="More actions for ' + esc(c[0]) + '">' + ico("more") + "</button>" +
    (o ? '<span class="mn" role="menu">' + it("goproc", "Go to process") + it("copyrow", "Copy") + (id[0] === "c" ? it("closecon", "Close connection") : "") + it("endowner", "End task") + "</span>" : "") + "</span>";
};
var rowOf = function (id) { return (id[0] === "c" ? D.conns : D.ports)[+id.slice(1)]; };

/* ---------- the process map ---------- */
var mapAt = 0;
var procMap = function (force) {
  var el = $("[data-map]");
  if (!el || (!force && (S.frozen || el.matches(":hover, :focus-within") || Date.now() - mapAt < 4000))) return;
  mapAt = Date.now();
  var W = Math.max(280, el.clientWidth), Ht = el.clientHeight, val = S.pmem ? mbOf : cpuOf;
  var items = S.procs.map(function (p) { return { p: p, size: val(p) }; }).filter(function (i) { return i.size > 0.02; }).sort(function (a, b) { return b.size - a.size; });
  $("[data-mapnote]").textContent = S.pmem ? "Each area is the memory a program has to itself. Click one for its details." : Math.round(100 - NOW.cpu) + "% of the processor is idle. This is what the rest is busy with. Click an area for its details.";
  keep(el, treemap(items, W, Ht).map(function (t) {
    var p = t.i.p, show = t.w > 74 && t.h > 36, text = S.pmem ? fb(t.i.size * 1048576) : pct(t.i.size);
    return '<button type="button" data-a="mapsel" data-v="' + p.id + '" title="' + esc(p.name) + ", " + text + '" aria-label="' + esc(p.name) + ", " + text + '" style="left:' + 100 * t.x / W + "%;top:" + 100 * t.y / Ht + "%;width:" + 100 * t.w / W + "%;height:" + 100 * t.h / Ht + '%"><span class="' + (S.pmem ? "c-mem" : "c-cpu") + '" style="background:color-mix(in srgb,var(--c) ' + Math.ceil(Math.sqrt(t.i.size / items[0].size) * 8) * 12.5 + '%,#5a6470)">' + (show ? "<b>" + esc(p.name) + "</b>" + text + (p.kids.length > 1 ? " · " + p.kids.length + " processes" : "") : "") + "</span></button>";
  }).join(""));
};

/* ---------- pages ---------- */
var pickBytes = function (g) { return sum(S.clean.filter(function (c) { return c.pick && (g === undefined || c.g === g); }), function (c) { return c.size; }); };
var allBytes = function (g) { return sum(S.clean.filter(function (c) { return g === undefined || c.g === g; }), function (c) { return c.size; }); };
var DRIVE = 1000202039296;
var RISK = { Low: "Low risk", Moderate: "Moderate risk", Advanced: "Advanced", SecurityTradeoff: "Security trade-off" };
var RESTART = { Explorer: "Needs Explorer restart", SignOut: "Needs sign-out", Reboot: "Needs restart", Application: "Needs app restart" };
var simple = function (page, title, sub, ph, rows, right) {
  var shown = rows.filter(function (r) { return hit(page, r[0]); });
  return head(title, sub) + '<div class="row tl">' + box(page, ph) + (right || "") + "</div>" + (shown.map(function (r) { return r[1]; }).join("") || none("Nothing matches this search."));
};
var P = {
  home: function () {
    var recs = openRec();
    return head("Home", "Windows 11 Pro · build 26200.7462 · AMD Ryzen 7 9800X3D 8-Core Processor · 16.0 GB RAM<br>" + live("uptime") + " · C: " + fb(S.free) + " free of " + fb(DRIVE)) +
      card("CPU", '<div class="gc">' + gauge("cpu", "load") + chart("cpu", "big", "CPU load") + '</div><p class="mut">' + live("counts") + " · " + live("kernel") + "</p>") +
      card("Quick actions", '<div class="row wrapx">' + btn("say", "Explorer restarts in the app. Nothing happens to your PC here.", "Restart Explorer") + btn("say", "DNS cache flushed (sample).", "Flush DNS") + btn("nav", "cleanup", "Cleanup") + btn("nav", "startup", "Startup apps") + btn("nav", "health", "Health check") + btn("say", "The app copies a short description of the PC here.", "Copy system info") + "</div>") +
      '<div class="two">' + [["mem", "Memory", live("memgb"), live("memsub"), "memory"], ["gpu", "GPU", live("gpu"), "3D · VRAM 4.4 GB", "gpu"]].map(function (m) {
        return '<button type="button" class="card tile" data-a="nav" data-v="' + m[4] + '"><span><b>' + m[1] + "</b><em>" + m[2] + "</em><small>" + m[3] + "</small></span>" + chart(m[0], "", m[1]) + "</button>";
      }).join("") + "</div>" +
      '<div class="two">' + card("Top processes by CPU", '<div class="top5" data-top></div>') +
      card("Recommendations", recs.length ? recs.slice(0, 5).map(function (t) { return '<button type="button" class="lnk" data-a="totweak" data-v="' + t.id + '">' + ico("chev") + esc(t.name) + "</button>"; }).join("") + '<button type="button" class="lnk hl" data-a="nav" data-v="tweaks">Review all ' + recs.length + " in Tweaks →</button>" : none("Every recommended tweak is applied.")) + "</div>";
  },
  health: function () {
    var f = findings(), sc = score(), c = [0, 0, 0];
    f.forEach(function (x) { c[x[0]]++; });
    return head("Health check", "Runs the checks PowerX already knows how to make and lists what is worth doing, most impactful first. Nothing here changes anything by itself.") +
      '<section class="card hs"><p class="score ' + (sc >= 80 ? "ok" : "") + '"><b>' + (S.score === null ? sc : "…") + "</b><small>out of 100</small></p><div class=\"gr\"><p><b>" + (S.score === null ? s_(f.length, "item") + " worth a look (" + c[2] + " high, " + c[1] + " medium, " + c[0] + " low impact)" : "Scanning: " + S.score) + "</b></p><p class=\"mut\">The score moves when you act on an item: try the startup, task and tweak ones.</p></div>" + btn("scan", "", "Scan again", "ac", S.score === null ? "" : "disabled") + "</section>" +
      ["Minor", "Worth a look", "Worth doing soon"].map(function (t, lv) {
        var g = f.filter(function (x) { return x[0] === lv; });
        return g.length ? sect(t + " (" + g.length + ")") + g.map(function (x) { return item(x[1], chip(x[2]), [x[3]], btn("nav", x[4], "Open " + TITLES[x[4]]), ["lo", "mid", "hi"][lv]); }).join("") : "";
      }).reverse().join("");
  },
  processes: function () {
    return head("Processes", live("counts")) + '<div class="strip">' + tile("cpu", "CPU", "cpu") + tile("mem", "Memory", "mem") + tile("disk", "Disk", "disk") + tile("gpu", "GPU", "gpu") + tile("down", "Network", "net") + "</div>" +
      '<div class="row tl">' + box("processes", "Filter by name or PID…").replace(">", S.pmap ? " disabled>" : ">") + '<span class="row" data-tools>' + procTools() + "</span></div>" +
      (S.pmap ? '<div class="row"><p class="mut gr" data-mapnote></p>' + btn("pmem", "", "CPU", "", 'aria-pressed="' + !S.pmem + '"') + btn("pmem", "1", "Memory", "", 'aria-pressed="' + S.pmem + '"') + '</div><div class="tm" data-map style="height:' + (small ? 380 : 340) + 'px"></div>' :
      '<div class="tbl" role="table" aria-label="Processes"><div class="pr hd" role="row" data-phead>' + procHead() + "</div><div data-rows>" + procRows() + "</div></div>");
  },
  cpu: function () {
    return head("CPU", "AMD Ryzen 7 9800X3D 8-Core Processor") + card("", '<div class="gc">' + gauge("cpu", "load", live("kernel")) + '<div class="gr">' + chart("cpu", "big pick", "CPU load") + ranges(live("cpustat")) + moment("cpu") + '<p class="mut">' + live("counts") + "</p></div></div>") +
      '<div class="two">' + card("Specification", dl([["Vendor", "AMD"], ["Base speed", "4.70 GHz"], ["Max speed", "5.20 GHz"], ["Sockets", "1"], ["Cores", "8"], ["Logical processors", "16"], ["SMT (Hyper-Threading)", "On"], ["Hybrid cores", "No"], ["Virtualization", "Enabled in firmware"], ["Cache", "L1 640 KB · L2 8.0 MB · L3 96.0 MB"]])) +
      card("Logical processors", '<div class="cores" data-cores>' + cores.map(function (v, i) { return "<p><span>CPU " + i + '</span><i class="ub"><i></i></i><b></b></p>'; }).join("") + "</div>") + "</div>";
  },
  memory: function () {
    return head("Memory", "16.0 GB · 2 of 2 slots used") + card("", '<div class="gc">' + gauge("mem", "in use", live("memof")) + '<div class="gr">' + chart("mem", "big pick", "Memory use") + ranges(live("memstat")) + moment("mem") + "</div></div>") +
      card("Usage", '<div class="mb" data-mem><i class="a"></i><i class="c"></i></div><p class="leg"><i class="m"></i>In use<i class="m c"></i>Cached<i class="f"></i>Free</p>' + dl([["In use", live("memuse")], ["Cached", "1.9 GB"], ["Free", live("memfree")]])) +
      card("About your memory", '<p class="tx">Cached memory is standby pages backing the file cache. It can be reclaimed and is already counted as available. High in-use with plenty cached is a healthy state.</p><p class="tx">If committed keeps getting close to the limit, more RAM or a larger page file helps. Freeing cached memory does not.</p>');
  },
  disk: function () {
    return head("Disk", "How busy each disk is right now. For what fills them, see Storage explorer.") +
      card("", '<div class="gc">' + gauge("act", "active", "busiest: Disk 0 (C:)") + '<div class="gr"><p class="mut">Active time</p>' + chart("act", "big", "Active time") + ranges(live("actstat")) + "</div></div>") +
      card("", [["rd", "Read"], ["wr", "Write"]].map(function (d) { return '<div class="nt"><p>' + d[1] + "<b>" + live(d[0]) + "</b></p>" + chart(d[0], "big", d[1]) + "</div>"; }).join("")) +
      [["Disk 0 (C:)", "Samsung SSD 990 PRO 1TB · NVMe SSD · 931.5 GB", "act0", ["act0", "rd0", "wr", "ms0", "qu0"]], ["Disk 1 (D:)", "WD Blue SN580 2TB · NVMe SSD · 1.8 TB", "act1", ["act1", "rd1", "zero", "ms1", "qu1"]]].map(function (d) {
        return card("", "<p><b>" + d[0] + '</b></p><p class="mut">' + d[1] + "</p>" + chart(d[2], "mid", d[0] + " active time") + '<div class="five">' + ["Active", "Read", "Write", "Response", "Queue"].map(function (n, i) { return "<p>" + n + "<b>" + live(d[3][i]) + "</b></p>"; }).join("") + "</div>");
      }).join("");
  },
  gpu: function () {
    return head("GPU", "NVIDIA GeForce RTX 4070") + card("", '<p class="big">' + live("gpu") + "</p>" + chart("gpu", "big", "GPU load") + ranges(live("gpustat"))) +
      '<div class="two">' + card("Engines", '<div class="cores one" data-eng>' + ["3D", "Copy", "Video Decode", "Compute"].map(function (n) { return "<p><span>" + n + '</span><i class="ub g"><i></i></i><b></b></p>'; }).join("") + "</div>") + card("Video memory", dl([["Dedicated", "4.4 GB of 12.0 GB"], ["Shared", "0.8 GB"]]) + '<p class="mut">Temperature, power and clock speeds are not shown, because no built-in Windows API reports them.</p>') + "</div>";
  },
  temps: function () {
    return head("Temperatures", "Only what Windows itself reports.") + card("Readings", dl([["Samsung SSD 990 PRO (C:)", '<span class="mono">41 °C</span>'], ["WD Blue SN580 (D:)", '<span class="mono">33 °C</span>']])) + info("Windows does not expose a CPU or system temperature sensor on this sample machine. PowerX says so instead of showing a made-up number.");
  },
  network: function () {
    return head("Network", "Live throughput, adapters and connections, with ping, trace and DNS lookups for any host.") +
      card("", '<div class="nt"><p>Download<b>' + live("down") + "</b></p>" + chart("down", "big", "Download") + '</div><div class="nt"><p>Upload<b>' + live("up") + "</b></p>" + chart("up", "big", "Upload") + "</div>" + ranges("Point at a chart to read any moment")) +
      card("Diagnostics", '<div class="row tl"><input class="in" id="pgHost" aria-label="Host" value="' + esc(S.host) + '" autocomplete="off" spellcheck="false">' + btn("ping", "", "Ping") + "</div>" + (S.ping.length ? '<pre class="out">' + S.ping.map(esc).join("\n") + "</pre>" : '<p class="mut">Ping, trace or look up a host. In this demo the answer is made up and nothing leaves your browser.</p>')) +
      card("Network adapters", '<div class="ln"><div class="gr"><p><b>Ethernet</b> ' + (S.adapter ? chip("Connected", "good") : chip("Disabled")) + "</p><p>192.0.2.24 · 2,500 Mbps</p></div>" + sw("adapter", "", S.adapter, "Ethernet", ["Disabled", "Enabled"]) + "</div>") +
      box("net", "Search ports and connections: a port, program, address or PID") +
      card("Listening ports", '<p class="mut">' + D.ports.filter(alive).length + " listening · " + D.ports.filter(function (c) { return alive(c) && c[4]; }).length + ' reachable from the network</p><div class="nw po"><p class="nh"><span>Port</span><span>Process</span><span>Bound to</span><span>Reach</span><i></i></p>' + (D.ports.map(function (c, i) {
        return !alive(c) || !netHit(c, c[1]) ? "" : '<p><b>' + c[1] + "</b><span>" + esc(c[0]) + '</span><span class="cod">' + c[2] + '</span><span class="' + (c[4] ? "wa" : "mut") + '">' + (c[4] ? "Network" : "This PC") + "</span>" + rowMenu("p" + i, c) + "</p>";
      }).join("") || none("No port matches this search.")) + "</div>") +
      card("Active connections", '<div class="nw"><p class="nh"><span>Process</span><span>Remote</span><span>State</span><i></i></p>' + (D.conns.map(function (c, i) {
        return !S.adapter || S.closed[i] || !alive(c) || !netHit(c, c[1].split(":")[1]) ? "" : "<p><b>" + esc(c[0]) + '</b><span class="cod">' + c[1] + '</span><span class="go">Established</span>' + rowMenu("c" + i, c) + "</p>";
      }).join("") || none(S.adapter ? "No connection matches this search." : "The adapter is disabled.")) + "</div>");
  },
  reliability: function () {
    return head("Reliability", "In the last 30 days: 1 unexpected shutdown, 1 app failure, 1 Windows failure and 1 failed update.") +
      '<div class="tiles">' + [["Up for", "2 d 4 h", "since " + day(2)], ["Stability", "9.4 / 10", "Reliability Monitor"], ["Unexpected shutdowns", "1", "last 30 days"], ["App failures", "1", "crashes and hangs"]].map(function (t) { return '<div class="card st"><small>' + t[0] + "</small><b>" + t[1] + "</b><small>" + t[2] + "</small></div>"; }).join("") + "</div>" +
      card("Stability index", '<div class="ch big c-gpu"><svg viewBox="0 0 1000 100" preserveAspectRatio="none" role="img" aria-label="Stability over 30 days: near 10, a dip to 6.6, then 9.4 now"><path class="fill" d="M0 6H350L385 34L480 26L510 6H820L860 11H1000V100H0Z"/><path class="line" d="M0 6H350L385 34L480 26L510 6H820L860 11H1000"/></svg></div><p class="mut">Now 9.4. Lowest 6.6 on ' + day(17) + ".</p>") +
      card("Starts, shutdowns and restarts", [["ok", 2, "Windows started"], ["", 2, "Clean shutdown"], ["", 2, "Restart requested by TrustedInstaller.exe (Operating System: Upgrade (Planned))"], ["bad", 17, "The previous shutdown was unexpected"], ["ok", 17, "Windows started"]].map(function (r) { return '<p class="ev"><i class="' + r[0] + '"></i><span class="mono">' + day(r[1]) + "</span><span>" + r[2] + "</span></p>"; }).join(""));
  },
  crashes: function () {
    return head("Crash insights", "3 events in the last 30 days · 1 stop error · 1 hang · 1 .NET crash") + D.crashes.map(function (c, i) {
      var o = S.open["c" + i] === undefined ? i === 0 : S.open["c" + i], ul = function (t, a) { return "<h5>" + t + "</h5><ul>" + a.map(function (x) { return "<li>" + esc(x) + "</li>"; }).join("") + "</ul>"; };
      return '<section class="card ex"><button type="button" data-a="crash" data-v="' + i + '" aria-expanded="' + o + '"><span><b>' + esc(c[0]) + "</b> " + chip(c[1], i ? "warn" : "bad") + " " + chip(c[2]) + " <small>" + day(c[3]) + "</small></span>" + ico("down") + "</button>" + (o ? "<div>" + ul("Observed facts", c[4]) + ul("Likely cause", [c[5]]) + ul("What you can try", c[6]) + (c[7] ? ul("Still missing", [c[7]]) : "") + "</div>" : "") + "</section>";
    }).join("");
  },
  events: function () { return simple("events", "Event log", "5 distinct entries: 1 critical, 2 errors. Grouped by source and ID, critical ones first, then the most frequent.", "Search source, message…", D.events.map(function (e) { return [e.join(" "), item(e[0], chip(e[1], e[1] === "warning" ? "warn" : "bad"), [e[2], e[3]])]; })); },
  drivers: function () { return simple("drivers", "Drivers", "9 drivers, 7 from a third party. PowerX never installs a driver; check the vendor if one is flagged.", "Search devices, vendors…", D.drivers.filter(function (d) { return !S.old || d[3]; }).map(function (d) { return [d.join(" "), item(d[0], d[3] ? chip(d[3], d[3] === "unsigned" ? "bad" : "warn") : "", [d[1]], '<span class="mono">' + d[2] + "</span>")]; }), btn("old", "", "Flagged only", "", 'aria-pressed="' + !!S.old + '"')); },
  changes: function () {
    var last = "", mine = S.log.filter(function (l) { return !l.gone; });
    return head("What changed", "Comparing " + day(7) + " with today.") + D.changes.map(function (c) { var h = c[0] !== last ? sect(c[0]) : ""; last = c[0]; return h + item(c[1], "", [c[2]], chip(c[3], { added: "good", removed: "bad", changed: "info" }[c[3]])); }).join("") +
      sect("PowerX tweaks") + mine.map(function (l) { return item(TW[l.id].name, "", [l.on ? "now applied" : "back to the Windows default"], chip("changed", "info")); }).join("");
  },
  startup: function () {
    var on = S.startup.filter(function (e) { return e.on; }).length, last = null, off = sum(S.startup, function (e, i) { return 0; });
    S.startup.forEach(function (e, i) { if (!e.on && D.startup[i][4]) off += e.ms; });
    return head("Startup", s_(S.startup.length, "startup entry").replace("entrys", "entries") + " · " + on + " enabled") +
      '<section class="card bt"><div class="gr"><p><b>Last boot took 41.6 s (28.4 s to the desktop)</b></p><p>6.7 s slower than your recent average. Windows flagged this boot as slower than usual.' + (off ? " The entries you switched off measured " + off.toFixed(1) + " s." : "") + '</p></div><div class="bars" role="img" aria-label="Last 12 boots, 30.7 to 41.6 seconds">' + D.boots.map(function (b) { return '<i class="' + (b > 40 ? "w" : b < 31 ? "g" : "") + '" style="height:' + b * 1.1 + 'px"></i>'; }).join("") + "</div></section>" +
      info("Disabling keeps the entry and you can turn it back on any time. This is the same mechanism Task Manager uses.") + '<div class="row tl">' + box("startup", "Search startup entries…") + "</div>" +
      (S.startup.map(function (e, i) {
        if (!hit("startup", e.name + e.pub + e.cmd)) return "";
        var h = e.all !== last ? sect(e.all ? "Registry · all users" : "Registry · this user") : ""; last = e.all;
        return h + item(e.name, "<small>" + esc(e.pub) + "</small> " + (e.gone ? chip("Program is missing", "bad") : e.ms >= 1 ? chip("High impact · +" + e.ms + " s at boot", "warn") : e.ms ? chip("Low impact · +" + e.ms + " s at boot") : ""), [e.cmd], sw("boot", i, e.on, e.name));
      }).join("") || none("No startup entry matches."));
  },
  tasks: function () {
    var tel = S.tasks.filter(function (t) { return !t.g && t.on; }).length;
    return head("Scheduled tasks", S.tasks.length + " tasks, " + S.tasks.filter(function (t) { return t.on; }).length + " enabled. " + (tel ? s_(tel, "enabled telemetry task") + " you can turn off." : "No telemetry task is enabled.")) + info("Switching a task off never deletes it, and you can switch it back on at any time.") +
      ["Telemetry and reporting", "Third-party updaters and helpers"].map(function (g, gi) { return sect(g) + S.tasks.map(function (t, i) { return t.g !== gi ? "" : item(t.name, (t.path ? "<small>" + esc(t.path) + "</small> " : "") + chip(gi ? "Optional" : "Telemetry", gi ? "" : "warn"), [t.text, t.run + " · " + t.when], sw("task", i, t.on, t.name)); }).join(""); }).join("");
  },
  services: function () { return simple("services", "Services", S.services.length + " sample services, " + S.services.filter(function (x) { return x.on; }).length + " running.", "Search services…", S.services.map(function (x, i) { return [x.name + x.id + x.text, item(x.name, "<small>" + x.id + "</small> " + chip(x.on ? "Running" : "Stopped", x.on ? "good" : ""), [x.text, "Start type: " + x.type], btn("svc", i, x.on ? "Stop" : "Start", "", x.type === "Disabled" ? "disabled" : ""))]; })); },
  tweaks: function () {
    var n = ALL.filter(function (t) { return S.on[t.id]; }).length, last = "";
    var list = ALL.filter(function (t) { return (!S.recOnly || t.rec) && hit("tweaks", t.name + " " + t.what + " " + t.cat); });
    return head("Tweaks", ALL.length + " tweaks · " + n + " applied") + sect("Profiles") + '<p class="mut">One click applies a named set. You see exactly what changes and confirm first, and every item stays individually reversible.</p><div class="profs">' +
      D.profiles.map(function (p, i) { return '<section class="card"><h4><i class="t-' + p[2] + '">' + ico(["security", "tweaks", "bolt", "tweaks"][i]) + "</i><span>" + p[1] + '<small class="t-' + p[2] + '">' + p[2] + "</small></span></h4><p>" + p[3] + "</p><small>" + p[4].length + " tweaks · all reversible</small>" + btn("profile", p[0], "Preview &amp; apply", i ? "" : "ac", 'aria-label="Preview and apply ' + esc(p[1]) + '"') + "</section>"; }).join("") + "</div>" +
      '<section class="card it"><div class="gr"><p><b>Restore Windows defaults</b></p><p>Puts every tweak PowerX has applied back to how Windows ships.</p></div>' + btn("restore", "", "Preview &amp; restore", "", n ? "" : "disabled") + "</section>" +
      '<div class="row tl">' + box("tweaks", "Search tweaks…") + btn("reconly", "", "Recommended only", "", 'aria-pressed="' + S.recOnly + '"') + "</div>" +
      (list.map(function (t) {
        var h = t.cat !== last ? sect(t.cat) : ""; last = t.cat;
        return h + '<div class="card it tk"><div class="gr"><p><b>' + esc(t.name) + "</b> " + (t.rec ? chip("Recommended", "good") + " " : "") + chip(RISK[t.risk], t.risk === "SecurityTradeoff" ? "bad" : t.risk === "Low" ? "" : "warn") + " " + (RESTART[t.restart] ? chip(RESTART[t.restart]) : "") + "</p><p>" + esc(t.what) + "</p><p><small>Downside: " + esc(t.down) + "</small></p></div>" + sw("tweak", t.id, S.on[t.id], t.name) + "</div>";
      }).join("") || none("No tweak matches."));
  },
  debloat: function () {
    var n = S.apps.filter(function (a) { return a.pick; }).length;
    return head("Debloat", s_(S.apps.length, "removable app") + " in this sample. The app knows about 150.", btn("debloat", "", n ? "Remove selected (" + n + ")" : "Remove selected", n ? "ac" : "", n ? "" : "disabled")) + info("Removing an app removes it for every user account on this PC. Nothing is selected by default. Most can be reinstalled from the Microsoft Store.") +
      (S.apps.map(function (a, i) { return '<label class="card it"><input type="checkbox" data-a="app" data-v="' + i + '"' + (a.pick ? " checked" : "") + '><div class="gr"><p><b>' + a.name + "</b> " + chip(a.g) + " " + (a.rec ? chip("Safe to remove", "good") : chip("Optional")) + "</p><p>" + a.text + "</p></div></label>"; }).join("") || none("All sample apps are removed. Reset the demo to get them back."));
  },
  history: function () {
    var seen = {};
    return head("Change history", "Every tweak PowerX has applied or restored on this PC, newest first, with the state before and after.") + (S.log.slice().reverse().map(function (l) {
      var undo = !seen[l.id] && l.on && S.on[l.id]; seen[l.id] = 1;
      return '<div class="card it"><span class="mono when">' + l.when + '</span><div class="gr"><p><b>' + esc(TW[l.id].name) + "</b> " + (l.on ? chip("Applied", "good") : chip("Restored", "info")) + "</p><p>From " + (l.on ? "the Windows default to applied" : "applied to the Windows default") + '</p><p><small class="mono">' + l.id + "</small></p></div>" + (undo ? btn("undo", l.id, "Undo", "", 'aria-label="Undo ' + esc(TW[l.id].name) + '"') : "") + "</div>";
    }).join("") || none("No changes yet."));
  },
  programs: function () { return simple("programs", "Installed programs", D.programs.length + " sample programs, " + fb(sum(D.programs, function (p) { return p[3]; }) * 1048576) + ".", "Search programs…", D.programs.map(function (p) { return [p[0] + p[1], item(p[0], "", [p[1] + " · " + p[2]], '<span class="mono">' + fb(p[3] * 1048576) + "</span>" + btn("say", "The app opens the program's own uninstaller here.", "Uninstall"))]; })); },
  firewall: function () { return simple("firewall", "Firewall", "7 rules, 6 enabled. 1 lets any program in and is worth a look. PowerX shows rules but never changes them.", "Search rules, programs, ports…", D.firewall.map(function (r) { return [r.join(" "), item(r[0], r[3] ? chip(r[3], r[3] === "Off" ? "" : "warn") : "", [r[1]], '<span class="mut">' + r[2] + "</span>")]; })); },
  security: function () {
    return head("Security", "Defender's own status and history. PowerX is not an antivirus.") + card("Microsoft Defender", '<p class="tx">Microsoft Defender is the active antivirus</p><p class="chips">' + ["Real-time protection", "Cloud protection", "Behavior monitor", "Tamper protection", "Network inspection", "Unwanted app blocking"].map(function (c) { return chip(c + ": on", "good"); }).join(" ") + '</p><p class="mut">Definitions 1.421.88.0 · 2 exclusions configured</p>') +
      card("Scan", '<p class="tx">Defender does the scanning. A quick scan checks the places malware usually sits.</p><div class="row wrapx">' + btn("defscan", "", "Quick scan", "", /^Scanning/.test(S.sec) ? "disabled" : "") + '<span class="mut">' + S.sec + "</span></div>") +
      card("Threats Defender has caught", [["Trojan:Win32/Wacatac.B!ml", "Severe", "Removed", 19, "C:\\Users\\user\\Downloads\\setup_x64_1042.exe"], ["PUA:Win32/Presenoker", "Low", "Quarantined", 41, "C:\\Users\\user\\AppData\\Local\\Temp\\driver-booster-setup.exe"]].map(function (t) { return item(t[0], chip(t[1], t[1] === "Severe" ? "bad" : "") + " " + chip(t[2], "good"), [day(t[3]) + " · " + t[4]]); }).join(""));
  },
  tools: function () {
    return head("Tools", "Find files in use, manage power and updates, and open Windows tools.") +
      '<div class="card note pend"><span class="ii">' + ico("info") + '</span><div class="gr"><p><b>A restart is pending</b></p><p>Windows Update installed something that needs a restart.</p></div>' + btn("say", "The app asks first, then restarts the PC. Nothing restarts here.", "Restart now") + "</div>" +
      '<div class="tool-grid">' +
      card("What is using this file?", '<div class="row wrapx"><input class="in" id="pgFile" aria-label="Path of the file or folder" placeholder="Path of a file or folder" value="' + esc(S.use ? S.use.path : "") + '" autocomplete="off" spellcheck="false">' + btn("usefind", "", "Find") + btn("usefile", "", "Choose file") + "</div>" +
        '<p class="mut" role="status">' + (!S.use ? "Find out which program keeps a file or folder from being deleted, moved or renamed." : S.use.busy ? "Looking…" : S.use.who.length ? s_(S.use.who.length, "program") + (S.use.who.length === 1 ? " has" : " have") + " this file open." : "No sample program has this path open. This demo cannot check files on your PC.") + "</p>" +
        (S.use && !S.use.busy ? S.use.who.map(function (w, i) { return '<div class="card it"><div class="gr"><p><b>' + w[0] + "</b></p><p>" + w[1] + "</p></div>" + (w[2] ? btn("nav", "services", "Open Services") : btn("useend", i, "End task", "", 'aria-label="End ' + w[0] + '"')) + "</div>"; }).join("") : "")) +
      card("System protection", '<p class="mut">System Protection is on for this PC.</p><div class="row wrapx">' + btn("say", "The app creates a Windows restore point here.", "Create restore point") + btn("say", "The app lists the restore points saved by Windows.", "View restore points") + "</div>") +
      card("Power plan", '<div class="row wrapx" role="group" aria-label="Power plan">' + ["Balanced", "High performance", "Ultimate performance", "Power saver"].map(function (p) { return btn("plan", p, p, "", 'aria-pressed="' + (S.plan === p) + '"'); }).join("") + '</div><p class="mut">High and Ultimate performance can use more power and shorten battery life.</p>') +
      card("Windows Update", '<div class="row wrapx">' + btn("say", "Updates pause for 7 days in the app.", "Pause 7 days") + btn("say", "Updates pause for 35 days in the app. Windows allows no more.", "Pause 35 days (max)") + "</div>") +
      "</div>" + card("Battery health", dl([["Full charge", "51.2 of 60.0 Wh (85%)"], ["Charge cycles", "214"], ["Charge now", "74%"]]));
  },
  cleanup: function () {
    var sel = pickBytes(), all = allBytes(), n = S.clean.filter(function (c) { return c.pick && c.size; }).length, w = function (b) { return 100 * b / DRIVE + "%"; }, busy = S.cleaning;
    return head("Cleanup", "Temporary files, caches and leftovers, grouped by kind and labelled by how safe they are to remove.") +
      card("", '<div class="ln"><div class="gr"><p><b>System drive (C:)</b></p><p>' + fb(S.free) + " free of " + fb(DRIVE) + "." + (sel ? " Cleaning the selection frees about " + fb(sel) + ", leaving " + fb(S.free + sel) + " free." : "") + '</p></div><button type="button" class="lnk hl" data-a="nav" data-v="storage">Find big files yourself →</button></div><div class="drv"><i style="width:' + w(DRIVE - S.free - sel) + '"></i><i class="g" style="width:max(' + w(sel) + ',' + (sel ? 3 : 0) + 'px)"></i></div><p class="leg"><i></i>Used<i class="g"></i>Freed by the selection<i class="f"></i>Free</p>') +
      '<section class="card"><div class="ln"><div class="gr"><p class="big">' + (busy ? "Cleaning: " + esc(busy.name) : fb(all) + " can be reclaimed") + "</p><p>" + (busy ? fb(busy.done) + " freed so far" : S.cleaned && !n ? "Last cleanup freed " + fb(S.cleaned) + "." : fb(sel) + " selected in " + s_(n, "location")) + "</p></div>" + btn("cleanrec", "", "Select recommended", "", busy ? "disabled" : "") + btn("clean", "", "Clean selected", "ac", busy || !n ? "disabled" : "") + '</div><div class="sb">' + S.clean.map(function (c, i) { return c.size ? '<i style="flex:' + c.size + ";background:" + COL[i % 8] + ";opacity:" + (c.pick ? 1 : 0.4) + '"></i>' : ""; }).join("") + "</div></section>" +
      [["Temporary files", "Scratch files programs left behind, and what you already deleted."], ["Windows", "Update downloads, caches and upgrade leftovers Windows rebuilds or no longer needs."], ["Apps and tools", "Caches of installed programs. Settings and your own files stay."]].map(function (g, gi) {
        return card(g[0] + "<small>" + g[1] + "</small>", S.clean.map(function (c, i) {
          if (c.g !== gi) return "";
          var o = S.open["k" + c.id];
          return '<div class="cl"><input type="checkbox" data-a="pick" data-v="' + i + '" aria-label="' + esc(c.name) + '"' + (c.pick && c.size ? " checked" : "") + (c.size && !busy ? "" : " disabled") + '><i class="dt" style="background:' + COL[i % 8] + '"></i><div class="gr"><p><b>' + esc(c.name) + "</b> " + chip(c.label, c.label === "Safe to remove" ? "good" : "") + "</p><p>" + (c.size ? s_(c.files, "file") + (c.note ? " · " + c.note : "") : "Clean") + "</p>" + (o ? '<p class="more2">' + esc(c.text) + "</p>" : "") + '</div><span class="mono">' + (c.size ? fb(c.size) : "0 B") + '</span><button type="button" class="ib' + (o ? " o" : "") + '" data-a="cinfo" data-v="' + c.id + '" aria-expanded="' + !!o + '" aria-label="About ' + esc(c.name) + '">' + ico("down") + "</button></div>";
        }).join(""), '<span class="mut">' + fb(pickBytes(gi)) + " of " + fb(allBytes(gi)) + " selected</span>");
      }).join("");
  },
  storage: function () {
    var crumbs = ['<button type="button" data-a="crumb" data-v="0">C:\\</button>'].concat(S.path.map(function (p, i) { return '<button type="button" data-a="crumb" data-v="' + (i + 1) + '">' + esc(p) + "</button>"; })).join("<i>›</i>");
    return head("Storage explorer", S.scan < 1 ? "Reading the drive…" : fb(TREE.size) + " in " + TREE.n + " sample files, scanned just now.", btn("rescan", "", ico("search") + "Rescan", "", S.scan < 1 ? "disabled" : "")) +
      '<div class="row wrapx" role="group" aria-label="View">' + [["folders", "Folders"], ["files", "Largest files"], ["types", "File types"], ["old", "Old files"], ["dupes", "Duplicates"]].map(function (v) { return btn("view", v[0], v[1], "", 'aria-pressed="' + (S.view === v[0]) + '"'); }).join("") + '<span class="gr"></span>' + (S.view === "folders" ? btn("map", "", "Map", "", 'aria-pressed="' + S.map + '"') : "") + "</div>" +
      (S.view === "folders" && S.scan === 1 ? '<div class="crumb"><button type="button" class="ib" data-a="crumb" data-v="' + (S.path.length - 1) + '" aria-label="Up one folder"' + (S.path.length ? "" : " disabled") + ">" + ico("up") + "</button>" + crumbs + '</div><div class="row tl">' + box("storage", "Search this folder") + "</div>" : "") + storageBody();
  },
  repair: function () {
    var busy = S.con.state === "Running";
    return head("Repair", "Standard Windows repair tools. Output streams live in the console. One job runs at a time, and keeps running if you switch pages.") +
      '<section class="card it"><span class="rc">' + ico("repair") + '</span><div class="gr"><p><b>Recommended repair</b></p><p>Repairs the Windows image with DISM RestoreHealth, then the system files with SFC. Needs internet.</p><p><small>15 to 40 min on a real PC, seconds here</small></p></div>' + btn("fix", "all", "Run recommended repair", "ac", busy ? "disabled" : "") + '</section><div class="rp"><section class="card"><div class="ct"><h4>Integrity</h4></div>' +
      D.repair.map(function (r, i) { return '<div class="ln"><div class="gr"><p><b>' + esc(r[0]) + "</b></p><p>" + esc(r[1]) + "</p><p><small>" + r[2] + "</small></p></div>" + btn("fix", i, "Run", "", (busy ? "disabled " : "") + 'aria-label="Run ' + esc(r[0]) + '"') + "</div>"; }).join("") + '</section><section class="term2" data-con></section></div>';
  },
  settings: function () {
    var seg = function (a, list, cur, name) { return '<div class="seg" role="group" aria-label="' + name + '">' + list.map(function (x) { return btn(a, x[0], x[1], "", 'aria-pressed="' + (String(cur) === String(x[0])) + '"'); }).join("") + "</div>"; };
    var ln = function (t, d, c) { return '<div class="ln"><div class="gr"><p><b>' + t + "</b></p><p>" + d + "</p></div>" + c + "</div>"; };
    return head("Settings", "How PowerX looks and behaves. In this demo nothing is saved.") + card("Appearance", ln("Theme", "Changes this window, like the app does.", seg("theme", [["light", "Light"], ["dark", "Dark"]], theme, "Theme"))) +
      card("Monitoring", ln("Sampling interval", "How often PowerX queries Windows.", seg("every", [[0.5, "0.5 s"], [1, "1 s"], [2, "2 s"], [5, "5 s"]], every, "Sampling interval")) + ln("Confirm before ending processes", "Ending a critical Windows process always asks.", sw("askend", "", askEnd, "Confirm before ending processes")));
  }
};

/* ---------- the window ---------- */
root.innerHTML = '<div class="pgw" data-theme="dark"><svg class="defs" aria-hidden="true"><defs>' + ["cpu", "mem", "disk", "gpu", "net"].map(function (k) { return '<linearGradient id="pgg-' + k + '" x1="0" y1="0" x2="0" y2="1" style="--c:var(--' + k + ')"><stop offset="0" stop-color="var(--c)" stop-opacity=".22"/><stop offset="1" stop-color="var(--c)" stop-opacity="0"/></linearGradient>'; }).join("") + '</defs></svg><div class="tb"><button type="button" class="ib burger2" data-a="burger" aria-label="Menu">' + ico("menu") + '</button><img src="assets/mark-180.png" alt="" width="20" height="20"><span>PowerX</span><em>sample data</em><i class="gr"></i>' +
  '<button type="button" data-a="hide" aria-label="Minimize">' + ico("min") + '</button><button type="button" data-a="full" aria-label="Full screen">' + ico("max") + '</button><button type="button" data-a="hide" data-v="x" aria-label="Close">' + ico("x") + "</button></div>" +
  '<nav class="nv" aria-label="PowerX pages in the demo"><div class="nr"><button type="button" class="ib" data-a="burger" aria-label="Menu">' + ico("menu") + '</button><button type="button" class="ib" data-a="back" aria-label="Back">' + ico("back") + '</button><button type="button" class="ib" data-a="fwd" aria-label="Forward">' + ico("fwd") + '</button></div><button type="button" class="sr2" data-a="palette"><span>Search <kbd>Ctrl+K</kbd></span>' + ico("search") + '</button><div class="nl">' +
  NAV.map(function (g) { return (g[0] ? "<p>" + esc(g[0]) + "</p>" : "") + g[1].map(function (p) { return '<button type="button" class="ni" data-a="nav" data-v="' + p[0] + '">' + ico(p[0]) + "<span>" + p[1] + "</span></button>"; }).join(""); }).join("") +
  '</div><div class="nf"><small>PowerX <span data-version>' + esc((document.querySelector("[data-version]") || {}).textContent || "") + '</span><br>Administrator</small><button type="button" class="ni" data-a="nav" data-v="settings">' + ico("settings") + '<span>Settings</span></button></div></nav><div class="pane" data-a="burger"></div>' +
  '<div class="pc" tabindex="-1"></div><div class="ov" hidden></div><div class="toast" role="status" hidden></div><div class="gone" hidden><img src="assets/mark-180.png" alt="" width="72" height="72"><p>PowerX is closed. Nothing on this PC was changed.</p><button type="button" class="b ac" data-a="show">Open PowerX again</button></div>' +
  '<svg class="cur" viewBox="0 0 24 24" aria-hidden="true"><path d="M5 2.500v17l4.500-4.200 2.800 6.200 2.900-1.300-2.800-6.100h6.100z"/></svg></div>' +
  '<div class="ctl"><div class="cap"><i></i><span></span><button type="button" data-a="tour"></button></div><div class="chs" role="group" aria-label="Parts of the demo"></div><button type="button" class="fs" data-a="full">' + ico("full") + "<span>Full screen</span></button></div>";
var win = $(".pgw"), pc = $(".pc"), ov = $(".ov"), toastEl = $(".toast"), cur = $(".cur"), small = false, held = false, narrowNav = false, shownPage = "";

var tick = function () {
  $$("[data-l]", win).forEach(function (e) { var t = LIVE[e.dataset.l](); if (e.textContent !== t) e.textContent = t; });
  $$("[data-c]", win).forEach(draw);
  $$("[data-g]", win).forEach(function (g) { var v = NOW[g.dataset.g]; $(".g1", g).style.strokeDasharray = v + " 200"; g.classList.toggle("w", v >= 75 && v < 90); g.classList.toggle("r", v >= 90); });
  $$("[data-f]", win).forEach(function (e) { var m = /^([\d.,]+)(.*)$/.exec(LIVE[e.dataset.f]()); e.innerHTML = m[1] + "<small>" + m[2].trim() + "</small>"; });
  var e = $("[data-cores]");
  if (e) $$("p", e).forEach(function (p, i) { var v = Math.round(cores[i]); $("i i", p).style.width = v + "%"; $(".ub", p).className = "ub" + (v >= 90 ? " r" : v >= 75 ? " w" : ""); $("b", p).textContent = v + "%"; });
  if ((e = $("[data-eng]"))) $$("p", e).forEach(function (p, i) { var v = Math.round(NOW.gpu * [1, 0.2, 0.3, 0.4][i]); $("i i", p).style.width = v + "%"; $("b", p).textContent = v + "%"; });
  if ((e = $("[data-mem]"))) { $(".a", e).style.width = NOW.mem + "%"; $(".c", e).style.width = "12%"; }
  if ((e = $("[data-top]"))) e.innerHTML = S.procs.slice().sort(function (a, b) { return cpuOf(b) - cpuOf(a); }).slice(0, 6).map(function (p) { return "<p><span>" + esc(p.name) + (p.kids.length > 1 ? " (" + p.kids.length + ")" : "") + '</span><b class="mono">' + cpuOf(p).toFixed(1) + '%</b><span class="mono">' + fb(mbOf(p) * 1048576) + "</span></p>"; }).join("");
  if (S.page === "processes" && S.pmap) procMap(); else if (S.page === "processes" && !S.frozen && !held) rows();
};
/* swap part of a page without losing the keyboard's place */
var keep = function (el, html) {
  var a = document.activeElement, sel = a && el.contains(a) ? (a.dataset.q !== undefined ? '[data-q="' + a.dataset.q + '"]' : a.dataset.a ? a.tagName + '[data-a="' + a.dataset.a + '"][data-v="' + CSS.escape(a.dataset.v || "") + '"]' : null) : null, at = sel && a.selectionStart;
  el.innerHTML = html;
  var map = el.matches(".tm") ? el : el === pc && $(".tm", el);
  if (map) $$("button", map).forEach(function (b, i) { b.tabIndex = i ? -1 : 0; });
  if (!sel) return;
  var b = $(sel, el);
  if (b && b.disabled) b = null;
  if (b) { b.focus({ preventScroll: true }); if (typeof at === "number") try { b.setSelectionRange(at, at); } catch (e) { /* not a text box */ } }
  else pc.focus({ preventScroll: true });
};
var rows = function () { var e = $("[data-rows]"); if (!e) return; keep(e, procRows()); keep($("[data-phead]"), procHead()); keep($("[data-tools]"), procTools()); };
var filePath = "C:\\Users\\user\\Documents\\Quarterly report.docx";
var console_ = function () {
  var e = $("[data-con]"); if (!e) return;
  var c = S.con;
  e.innerHTML = '<div class="ch2"><b>Console<small>' + esc(c.tool || "No tool running") + '</small></b><span class="pill ' + c.state + '">' + c.state + '</span></div><i class="pb"><i style="width:' + c.pct + '%"></i></i><div class="cb">' + (c.lines.length ? c.lines.map(function (l) { return '<p class="' + ({ ">": "cmd", "+": "ok" }[l[0]] || "") + '">' + esc(l.replace(/^\+/, "✔ ")) + "</p>"; }).join("") : '<div class="idle"><b>Nothing running</b>Pick a tool and press Run. Its output streams here line by line.</div>') + "</div>";
  var b = $(".cb", e); b.scrollTop = b.scrollHeight;
};
var paint = function () {
  var same = shownPage === S.page, top = same ? pc.scrollTop : 0;
  hover = null;
  keep(pc, '<div class="pg-page">' + P[S.page]() + "</div>");
  pc.scrollTop = top;
  if (!same) {
    shownPage = S.page;
    $$(".ni").forEach(function (b) { var on = b.dataset.v === S.page; b.classList.toggle("on", on); if (on) { b.setAttribute("aria-current", "page"); see(b, $(".nl")); } else b.removeAttribute("aria-current"); });
  }
  $('[data-a="back"]').disabled = !S.back.length;
  $('[data-a="fwd"]').disabled = !S.fwd.length;
  chapters();
  console_();
  procMap(true);
  tick();
};
/* scroll one box only, never the page around it */
var see = function (el, sc, smooth) {
  if (!sc || !sc.contains(el)) return false;
  var a = el.getBoundingClientRect(), b = sc.getBoundingClientRect();
  if (a.top >= b.top + 6 && a.bottom <= b.bottom - 6) return false;
  sc.scrollTo({ top: sc.scrollTop + a.top - b.top - Math.max(20, (b.height - a.height) / 2), behavior: smooth && !calm.matches ? "smooth" : "auto" });
  return true;
};
var go = function (page, how) {
  if (how !== "back" && how !== "fwd" && page !== S.page) { S.back.push(S.page); S.fwd = []; }
  S.page = page;
  win.classList.remove("nav");
  paint();
  if (!playing && how !== "quiet" && small) $("h3", pc).focus({ preventScroll: true });
};
var toastT;
var toast = function (t) { clearTimeout(toastT); toastEl.setAttribute("aria-live", playing ? "off" : "polite"); toastEl.textContent = t; toastEl.hidden = false; toastT = setTimeout(function () { toastEl.hidden = true; }, 4200); };

/* jobs that take a moment; a reset throws the running ones away */
var jobs = [];
var later = function (f, ms) { jobs.push(setTimeout(f, ms)); };
var reset = function () { jobs.forEach(clearTimeout); jobs = []; closeOv(true); toastEl.hidden = true; $(".gone").hidden = true; win.classList.remove("nav", "off"); fresh(); T0 = Date.now(); shownPage = ""; };

/* dialogs and the search box */
var opener = null, onOk = null;
var modal = function (on) { $$(".tb,.nv,.pc").forEach(function (e) { e.inert = on; }); };
var openOv = function (html, focus) {
  opener = document.activeElement && win.contains(document.activeElement) ? document.activeElement : null;
  var key = opener && opener.dataset.a ? '[data-a="' + opener.dataset.a + '"][data-v="' + CSS.escape(opener.dataset.v || "") + '"]' : null;
  opener = key;
  ov.innerHTML = html; ov.hidden = false; modal(true);
  if (!playing) { var f = $(focus, ov); if (f) f.focus({ preventScroll: true }); }
};
var closeOv = function (quiet) { if (ov.hidden) return; ov.hidden = true; ov.innerHTML = ""; onOk = null; modal(false); if (!quiet && !playing) { var b = opener && $(opener); (b && !b.disabled ? b : pc).focus({ preventScroll: true }); } };
var ask = function (title, body, ok, fn) {
  onOk = fn;
  openOv('<div class="dlg" role="dialog" aria-modal="true" aria-labelledby="pgT"><div class="db"><h4 id="pgT">' + esc(title) + "</h4>" + body + '</div><div class="df">' + (ok ? btn("ok", "", ok, "ac") : "") + btn("cancel", "", ok ? "Cancel" : "Close") + "</div></div>", '[data-a="cancel"]');
};
var COMMANDS = function () {
  var c = [];
  Object.keys(TITLES).forEach(function (p) { c.push(["Go to " + TITLES[p], "Page", p, function () { go(p); }]); });
  c.push(["Switch to the " + (theme === "dark" ? "light" : "dark") + " theme", "Action", "settings", function () { acts.theme(theme === "dark" ? "light" : "dark"); }]);
  ALL.filter(function (t) { return t.rec; }).forEach(function (t) { c.push([(S.on[t.id] ? "Revert: " : "Apply: ") + t.name, "Tweak", "tweaks", function () { setTweak(t.id, !S.on[t.id]); paint(); }]); });
  return c;
};
var pal = [], palAt = 0;
var palList = function () {
  var q = $(".plt input").value.trim().toLowerCase();
  pal = COMMANDS().filter(function (c) { return q.split(/\s+/).every(function (w) { return c[0].toLowerCase().indexOf(w) >= 0; }); }).slice(0, 8);
  palAt = clamp(palAt, 0, Math.max(0, pal.length - 1));
  $(".pl").innerHTML = pal.map(function (c, i) { return '<div role="option" id="pgo' + i + '" aria-selected="' + (i === palAt) + '" data-a="run" data-v="' + i + '">' + ico(c[2]) + "<span>" + esc(c[0]) + "</span><small>" + c[1] + "</small></div>"; }).join("") || none("Nothing found.");
  $(".plt input").setAttribute("aria-activedescendant", pal.length ? "pgo" + palAt : "");
};

/* ---------- actions ---------- */
var setTweak = function (id, on) {
  if (!!S.on[id] === on) return;
  S.on[id] = on;
  S.log.push({ id: id, on: on, when: "Today, " + hm(new Date()) });
  toast((on ? "Applied: " : "Restored: ") + TW[id].name);
};
var applyMany = function (ids, on, done) {
  var i = 0, next = function () { if (i < ids.length) { setTweak(ids[i++], on); paint(); later(next, 110); } else { toast(done); } };
  next();
};
var tweakList = function (ids) { return "<ul>" + ids.map(function (id) { return "<li>" + esc(TW[id].name) + "</li>"; }).join("") + "</ul>"; };
var runTool = function (list) {
  var c = S.con, i = 0, each;
  c.lines = []; c.state = "Running"; c.pct = 0;
  var tool = function () {
    if (i >= list.length) { c.state = "Succeeded"; c.pct = 100; paint(); toast("Repair finished. No problems found (sample output)."); return; }
    var r = D.repair[list[i++]], l = 0;
    c.tool = r[0]; paint();
    each = function () {
      if (l >= r[3].length) { c.lines.push(""); later(tool, 350); return; }
      var line = r[3][l++];
      if (line[0] !== "%") { c.lines.push(line); console_(); later(each, 420); return; }
      var n = 0, at = c.lines.push("") - 1;
      (function pct() { n = Math.min(100, n + 4 + Math.round(Math.random() * 7)); c.lines[at] = line.slice(1).replace("#", n + (line.indexOf("[") > 0 ? ".0%" : "%")); c.pct = n; console_(); later(n < 100 ? pct : each, 90); })();
    };
    each();
  };
  tool();
};
var endIt = function (p) {
  if (p.p.name === "PowerX") { toast("That is the window you are using. The demo keeps it open."); return; }
  var free = p.c ? p.c.mb : mbOf(p.p);
  if (p.c) p.p.kids = p.p.kids.filter(function (k) { return k !== p.c; });
  if (!p.c || !p.p.kids.length) S.procs = S.procs.filter(function (x) { return x !== p.p; });
  S.sel = null;
  NOW.cpu = clamp(cpuSum(), 1, 99); NOW.mem = memBytes() / 17179869184 * 100; push(Date.now());
  paint();
  toast("Ended " + p.name + ". " + fb(free * 1048576) + " of memory given back.");
};
var acts = {
  nav: function (v) { go(v); },
  back: function () { if (S.back.length) { S.fwd.push(S.page); go(S.back.pop(), "back"); } },
  fwd: function () { if (S.fwd.length) { S.back.push(S.page); go(S.fwd.pop(), "fwd"); } },
  burger: function () { if (small) win.classList.toggle("nav"); else { narrowNav = !narrowNav; win.classList.toggle("slim", narrowNav); } },
  say: function (v) { toast(v); },
  hide: function () { closeOv(true); win.classList.add("off"); $(".gone").hidden = false; if (!playing) $(".gone button").focus({ preventScroll: true }); },
  show: function () { win.classList.remove("off"); $(".gone").hidden = true; paint(); pc.focus({ preventScroll: true }); },
  moment: function (v, b, e) {
    var r = b.getBoundingClientRect(), f = e && e.clientX ? (e.clientX - r.left) / r.width : 0.6, at = Date.now() - (1 - f) * (S.range === "60" ? 36e5 : 6e5);
    S.moment = { k: v, m: ACT.reduce(function (a, m) { return Math.abs(m.at - at) < Math.abs(a.at - at) ? m : a; }) };
    paint();
  },
  peak: function (v) {
    var from = Date.now() - (S.range === "60" ? 36e5 : 6e5);
    S.moment = { k: v, m: ACT.filter(function (m) { return m.at >= from; }).reduce(function (a, m) { return m[v] > a[v] ? m : a; }) };
    paint();
  },
  unmoment: function () { S.moment = null; paint(); },
  pmap: function () { S.pmap = !S.pmap; paint(); },
  pmem: function (v) { S.pmem = !!v; paint(); },
  mapsel: function (v) { S.sel = v; acts.details(); },
  menu: function (v) { S.menu = S.menu === v ? "" : v; paint(); var m = $(".mn"); if (m) { see(m, pc); if (!playing) $("button", m).focus({ preventScroll: true }); } },
  goproc: function (v) { var o = owner(rowOf(v)[0]); S.pmap = false; S.q.processes = ""; S.group = true; S.sel = String(o.id); go("processes"); var e = $(".pr.on"); if (e) see(e, pc); },
  copyrow: function () { paint(); toast("The app copies this row here."); },
  closecon: function (v) { var c = rowOf(v); paint(); ask("Close this connection?", "<p>" + esc(c[0]) + " loses its connection to " + c[1] + ". A transfer over it is cut off. The program keeps running and may connect again.</p>", "Close connection", function () { S.closed[v.slice(1)] = 1; paint(); toast("Connection closed."); }); },
  endowner: function (v) { S.sel = String(owner(rowOf(v)[0]).id); paint(); acts.end(); },
  usefile: function () { $("#pgFile").value = filePath; acts.usefind(); },
  usefind: function () {
    var p = $("#pgFile").value.trim(), u;
    if (!p) { toast("Choose a file, or type a path first."); return; }
    u = S.use = { path: p, busy: true, who: p === filePath ? [["Microsoft Word", "PID 9312"], ["Windows Search", "Service WSearch · PID 5120", 1]] : [] };
    paint();
    later(function () { u.busy = false; if (S.page === "tools") paint(); }, 600);
  },
  useend: function (v) { var w = S.use.who[v]; ask("End " + w[0] + "?", "<p>Unsaved work in it is lost.</p>", "End task", function () { S.use.who.splice(v, 1); paint(); toast("Ended " + w[0] + "."); }); },
  range: function (v) { S.range = v; paint(); },
  totweak: function (v) { S.q.tweaks = TW[v].name; S.recOnly = false; go("tweaks"); },
  scan: function () {
    var n = 0, names = ["restarts", "firewall rules", "event log", "drivers", "startup", "scheduled tasks", "tweaks"];
    (function next() { if (n < names.length) { S.score = names[n++]; if (S.page === "health") paint(); later(next, 260); } else { S.score = null; if (S.page === "health") paint(); toast("Scan finished: " + score() + " out of 100."); } })();
  },
  sel: function (v) { S.sel = S.sel === v ? null : v; rows(); },
  kids: function (v) { S.open["p" + v] = !S.open["p" + v]; rows(); },
  sort: function (v) { if (S.sort === v) S.desc = !S.desc; else { S.sort = v; S.desc = v !== "name" && v !== "pid"; } rows(); },
  group: function () { S.group = !S.group; S.sel = null; rows(); },
  freeze: function () { S.frozen = !S.frozen; rows(); },
  end: function () {
    var p = picked(); if (!p) return;
    if (p.p.sec === 2) { ask("End a Windows process?", "<p>" + esc(p.name) + " belongs to Windows. Ending it can sign you out, stop your protection or restart the PC. PowerX always asks here, whatever the settings say.</p>", "End anyway", function () { toast("The demo keeps Windows processes running."); }); return; }
    if (!askEnd) { endIt(p); return; }
    ask("End " + p.name + "?", "<p>Unsaved work in it is lost." + (!p.c && p.p.kids.length > 1 ? " All " + p.p.kids.length + " of its processes end." : "") + "</p>", "End task", function () { endIt(p); });
  },
  details: function () {
    var p = picked(); if (!p) return;
    var k = p.c ? [p.c] : p.p.kids;
    ask(p.name, dl([["Program", esc(k[0].exe)], ["Process IDs", k.map(function (c) { return c.pid; }).join(", ")], ["CPU now", (p.p.k * sum(k, function (c) { return c.cpu; })).toFixed(1) + "%"], ["Memory", fb(sum(k, function (c) { return c.mb; }) * 1048576)], ["Threads", sum(k, function (c) { return c.th; })], ["Runs as", p.p.sec === 2 ? "SYSTEM" : "user"], ["Signature", p.p.sec === 2 ? "Signed by Microsoft" : "Trusted publisher"]]), "", null);
  },
  ping: function () {
    var h = ($("#pgHost").value.trim() || "1.1.1.1").slice(0, 60), n = 0;
    S.ping = ["Pinging " + h + " (sample answer)"];
    (function next() { if (n++ < 4) { S.ping.push("Reply " + n + ": time=" + (S.adapter ? 9 + Math.round(Math.random() * 5) + " ms" : "no answer, the adapter is disabled")); if (S.page === "network") paint(); later(next, 450); } })();
  },
  adapter: function () { S.adapter = !S.adapter; step(); push(Date.now()); paint(); toast(S.adapter ? "Ethernet is on again." : "Ethernet is off. The rates drop to zero."); },
  crash: function (v) { var o = S.open["c" + v]; S.open["c" + v] = !(o === undefined ? v === "0" : o); paint(); },
  old: function () { S.old = !S.old; paint(); },
  boot: function (v) { var e = S.startup[v]; e.on = !e.on; paint(); toast(e.name + (e.on ? " starts with Windows again." : " no longer starts with Windows.")); },
  task: function (v) { S.tasks[v].on = !S.tasks[v].on; paint(); },
  svc: function (v) { var x = S.services[v]; x.on = !x.on; paint(); toast(x.name + (x.on ? " started." : " stopped.")); },
  tweak: function (v) {
    var t = TW[v];
    if (S.on[v] || (t.risk !== "Advanced" && t.risk !== "SecurityTradeoff")) { setTweak(v, !S.on[v]); paint(); return; }
    ask(t.name, "<p>" + esc(t.what) + "</p><p><b>Downside:</b> " + esc(t.down) + "</p><p>" + chip(RISK[t.risk], "bad") + "</p>", "Apply", function () { setTweak(v, true); paint(); });
  },
  profile: function (v) {
    var p = D.profiles.filter(function (x) { return x[0] === v; })[0], todo = p[4].filter(function (id) { return !S.on[id]; }), had = p[4].length - todo.length;
    if (!todo.length) { toast(p[1] + ": every tweak in it is already applied."); return; }
    ask("Apply " + p[1], "<p>" + s_(todo.length, "tweak") + " will change" + (had ? ", " + had + " already applied" : "") + ":</p>" + tweakList(todo), "Apply", function () { applyMany(todo, true, p[1] + " applied: " + s_(todo.length, "tweak") + ". Undo any of them in Change history."); });
  },
  restore: function () {
    var ids = ALL.filter(function (t) { return S.on[t.id]; }).map(function (t) { return t.id; });
    ask("Restore Windows defaults", "<p>" + s_(ids.length, "tweak") + (ids.length === 1 ? " goes" : " go") + " back to the Windows default:</p>" + tweakList(ids), "Restore", function () { applyMany(ids, false, "Everything is back to the Windows defaults."); });
  },
  reconly: function () { S.recOnly = !S.recOnly; paint(); },
  undo: function (v) { ask("Undo this change?", "<p>" + esc(TW[v].name) + " goes back to the Windows default.</p>", "Undo", function () { setTweak(v, false); paint(); }); },
  app: function (v) { S.apps[v].pick = !S.apps[v].pick; paint(); },
  debloat: function () { var a = S.apps.filter(function (x) { return x.pick; }); ask(a.length === 1 ? "Remove app" : "Remove apps", "<p>These are removed for every user account on this PC:</p><ul>" + a.map(function (x) { return "<li>" + x.name + "</li>"; }).join("") + "</ul>", "Remove", function () { S.apps = S.apps.filter(function (x) { return !x.pick; }); paint(); toast(s_(a.length, "app") + " removed."); }); },
  defscan: function () { S.sec = "Scanning…"; paint(); later(function () { S.sec = "Finished. No threats found (sample result)."; if (S.page === "security") paint(); }, 2200); },
  plan: function (v) { S.plan = v; paint(); },
  pick: function (v) { S.clean[v].pick = !S.clean[v].pick; paint(); },
  cinfo: function (v) { S.open["k" + v] = !S.open["k" + v]; paint(); },
  cleanrec: function () { S.clean.forEach(function (c) { c.pick = !!c.rec && c.size > 0; }); paint(); },
  clean: function () {
    var list = S.clean.filter(function (c) { return c.pick && c.size; }), total = sum(list, function (c) { return c.size; });
    ask("Delete the selected files?", "<p>This permanently deletes about " + fb(total) + " in " + s_(list.length, "location") + ": " + esc(list.map(function (c) { return c.name; }).join(", ")) + ". Files still in use, and temp files changed in the last 24 hours, are left alone.</p>", "Delete", function () {
      var i = 0, done = 0;
      (function next() {
        if (i >= list.length) { S.cleaning = null; S.cleaned = done; if (S.page === "cleanup") paint(); toast("Freed " + fb(done) + ". Estimated " + fb(total) + "."); return; }
        var c = list[i++], freed = c.size * (c.id === "user-temp" ? 0.97 : 1);
        S.cleaning = { name: c.name, done: done };
        if (S.page === "cleanup") paint();
        later(function () { done += freed; S.free += freed; c.size = Math.round(c.size - freed); if (c.size < 1) c.files = 0; else c.files = 212; c.pick = false; next(); }, 520);
      })();
    });
  },
  into: function (v) { S.path.push(v); S.q.storage = ""; paint(); pc.scrollTop = 0; },
  crumb: function (v) { S.path = S.path.slice(0, +v); S.q.storage = ""; paint(); },
  view: function (v) { S.view = v; paint(); },
  map: function () { S.map = !S.map; paint(); },
  rescan: function () { S.scan = 0; S.path = []; (function next() { S.scan = Math.min(1, S.scan + 0.07); if (S.page === "storage") paint(); if (S.scan < 1) later(next, 90); })(); },
  fix: function (v) { runTool(v === "all" ? [4, 0] : [+v]); },
  theme: function (v) { theme = v; win.dataset.theme = v; paint(); },
  every: function (v) { every = +v; clock(); paint(); },
  askend: function () { askEnd = !askEnd; paint(); },
  palette: function () {
    palAt = 0;
    openOv('<div class="plt" role="dialog" aria-modal="true" aria-label="Search pages and actions"><input class="in" type="text" role="combobox" aria-expanded="true" aria-controls="pgl" aria-label="Type a command or page" placeholder="Type a command or page…" autocomplete="off" spellcheck="false"><div class="pl" id="pgl" role="listbox" aria-label="Results"></div></div>', "input");
    palList();
  },
  run: function (v) { var c = pal[v]; closeOv(true); if (c) c[3](); if (!playing) pc.focus({ preventScroll: true }); },
  ok: function () { var f = onOk; closeOv(); if (f) f(); },
  cancel: function () { closeOv(); },
  tour: function () { if (playing) stop(true); else start(chapter); },
  part: function (v) { start(+v); },
  full: function () { setFull(!root.classList.contains("full")); }
};

root.addEventListener("click", function (e) {
  if (e.target === ov) { closeOv(); return; }
  var b = e.target.closest("[data-a]");
  if (!b && S.menu) { S.menu = ""; paint(); return; }
  if (!b || b.disabled || !root.contains(b)) return;
  if (S.menu && b.dataset.a !== "menu") S.menu = "";
  if (acts[b.dataset.a]) acts[b.dataset.a](b.dataset.v, b, e);
});
root.addEventListener("input", function (e) {
  if (e.target.closest(".plt")) { palAt = 0; palList(); return; }
  if (e.target.id === "pgHost") S.host = e.target.value;
  var q = e.target.dataset.q;
  if (q === undefined) return;
  S.q[q] = e.target.value;
  if (q === "processes") rows(); else paint();
});
/* Tab enters a map once. Arrows choose the nearest block in that direction. */
win.addEventListener("focusin", function (e) {
  if (!e.target.matches(".tm button")) return;
  $$("button", e.target.parentElement).forEach(function (b) { b.tabIndex = b === e.target ? 0 : -1; });
});
win.addEventListener("keydown", function (e) {
  if (e.target.matches(".tm button") && /^Arrow(Up|Down|Left|Right)$/.test(e.key)) {
    e.preventDefault();
    var from = e.target.getBoundingClientRect(), best = Infinity, next;
    var horizontal = e.key === "ArrowLeft" || e.key === "ArrowRight";
    var sign = e.key === "ArrowLeft" || e.key === "ArrowUp" ? -1 : 1;
    $$("button", e.target.parentElement).forEach(function (b) {
      var r = b.getBoundingClientRect();
      var dx = r.left + r.width / 2 - from.left - from.width / 2;
      var dy = r.top + r.height / 2 - from.top - from.height / 2;
      var advance = sign * (horizontal ? dx : dy);
      var distance = advance + 2 * Math.abs(horizontal ? dy : dx);
      if (advance > 1 && distance < best) { next = b; best = distance; }
    });
    if (next) next.focus();
    return;
  }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") { e.preventDefault(); if (ov.hidden && !win.classList.contains("off")) acts.palette(); return; }
  if (e.key === "Escape") { if (!ov.hidden) { e.preventDefault(); e.stopPropagation(); closeOv(); } else if (S.menu) { var id = S.menu; e.preventDefault(); e.stopPropagation(); S.menu = ""; paint(); $('[data-a="menu"][data-v="' + id + '"]').focus({ preventScroll: true }); } else if (win.classList.contains("nav")) win.classList.remove("nav"); return; }
  if (e.target.id === "pgHost" && e.key === "Enter") { acts.ping(); return; }
  if (e.target.id === "pgFile" && e.key === "Enter") { acts.usefind(); return; }
  if (S.menu && (e.key === "ArrowDown" || e.key === "ArrowUp")) { var ms = $$(".mn button"), n = ms.indexOf(document.activeElement) + (e.key === "ArrowDown" ? 1 : -1); e.preventDefault(); ms[(n + ms.length) % ms.length].focus(); return; }
  if (ov.hidden) return;
  if ($(".plt")) {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); palAt = (palAt + (e.key === "ArrowDown" ? 1 : -1) + pal.length) % (pal.length || 1); palList(); }
    else if (e.key === "Enter") { e.preventDefault(); if (pal.length) acts.run(palAt); }
    else if (e.key === "Tab") e.preventDefault();
  } else if (e.key === "Tab") {
    var f = $$("button", ov), i = f.indexOf(document.activeElement);
    e.preventDefault();
    if (f.length) f[(i + (e.shiftKey ? -1 : 1) + f.length) % f.length].focus();
  }
});
win.addEventListener("pointerdown", function () { held = true; }, true);
["pointerup", "pointercancel"].forEach(function (t) { window.addEventListener(t, function () { setTimeout(function () { held = false; }, 0); }, true); });
win.addEventListener("pointermove", function (e) {
  var el = e.target.closest && e.target.closest(".ch.big[data-c]");
  if (!el) { if (e.isTrusted || !playing) unhover(); return; }
  if (hover && hover.el !== el) unhover();
  var r = el.getBoundingClientRect();
  hover = { el: el, f: clamp((e.clientX - r.left) / r.width, 0, 1) };
  tip();
});
win.addEventListener("pointerleave", function () { if (!playing) unhover(); });

/* ---------- full screen ---------- */
var before = null;
var setFull = function (on) {
  if (on === root.classList.contains("full")) return;
  root.classList.toggle("full", on);
  document.documentElement.classList.toggle("pg-lock", on);
  $$(".fs span").forEach(function (s) { s.textContent = on ? "Exit full screen" : "Full screen"; });
  $$('.tb [data-a="full"]').forEach(function (b) { b.setAttribute("aria-label", on ? "Exit full screen" : "Full screen"); });
  if (on && root.requestFullscreen) { var r = root.requestFullscreen(); if (r && r.catch) r.catch(function () { /* the page-sized version is already showing */ }); }
  else if (!on && document.fullscreenElement === root) document.exitFullscreen();
};
document.addEventListener("fullscreenchange", function () { if (!document.fullscreenElement) setFull(false); });
document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !e.defaultPrevented && root.classList.contains("full")) setFull(false); });

/* ---------- the guided tour ----------
   A step is [caption, target, action, pause in ms]. Actions press the real controls of the window. */
var N = function (p, cap) { return [cap, '.ni[data-v="' + p + '"]', "click", 900]; };
var TOUR = [
  ["Home", "home", [["The whole PC at a glance", ".gauge", "move", 1500], ["Point at a chart to read any moment", ".c-cpu.big", "sweep", 1200], ["Open recommendations are listed here", ".hl", "move", 1300], N("health", "Health check ranks what is worth doing"), ["Every finding opens the page that deals with it", '.pc [data-v="tools"]', "move", 1500]]],
  ["Processes", "processes", [["See where the weight actually is", '[data-a="kids"][data-v="1"]', "click", 1300], ["Sort by any column", '[data-a="sort"][data-v="mb"]', "click", 1300], ["Pick a program", '.nb[data-v="2"]', "click", 900], ["End it", '[data-a="end"]', "click", 1300], ["Nothing ends without your say-so", '[data-a="ok"]', "click", 1700], ["Or see the load as a map", '[data-a="pmap"]', "click", 2200]]],
  ["CPU", "cpu", [["Read any point on the chart", ".c-cpu.big", "sweep", 1100], ["Switch to the last hour", '[data-a="range"][data-v="60"]', "click", 1300], ["See what was busy at the peak", '[data-a="peak"]', "click", 2600], N("disk", "How busy each disk is, live"), ["Reads, writes and response time", ".five", "move", 1800]]],
  ["Network", "network", [["Which program is using a port?", '[data-q="net"]', "type:3000", 1500], ["Each row has its own menu", '[data-a="menu"]', "click", 1500], ["From the port straight to the program", '[data-a="goproc"]', "click", 2000]]],
  ["Startup", "startup", [["Boot time, as Windows measured it", ".bars", "move", 1500], ["Switch off what slows the boot", '[data-a="boot"][data-v="4"]', "click", 1700], ["It can be switched back on any time", '[data-a="boot"][data-v="4"]', "move", 1200]]],
  ["Tweaks", "tweaks", [["Profiles you can read before you apply", '[data-a="profile"][data-v="recommended"]', "click", 2600], ["Apply the list you just saw", '[data-a="ok"]', "click", 2400], N("history", "Every change lands in the history"), ["And can be undone on its own", '[data-a="undo"]', "click", 1400], ["Back to the Windows default", '[data-a="ok"]', "click", 1700]]],
  ["Cleanup", "cleanup", [["Each location says how safe it is to remove", '[data-a="cinfo"][data-v="user-temp"]', "click", 1900], ["Choose what goes", '[data-a="pick"][data-v="0"]', "click", 1100], ["Clean the selection", '[data-a="clean"]', "click", 1700], ["Confirm, and watch the space come back", '[data-a="ok"]', "click", 4600]]],
  ["Storage", "storage", [["Find where the space went", '.tm [data-v="Users"]', "click", 1200], ["Open a folder from the map", '.tm [data-v="user"]', "click", 1200], ["Or list the largest files", '[data-a="view"][data-v="files"]', "click", 1500], ["Duplicates too", '[data-a="view"][data-v="dupes"]', "click", 1700]]],
  ["Repair", "repair", [["The Windows repair tools, explained", '[data-a="fix"][data-v="0"]', "click", 4800], ["Output streams live, one job at a time", ".cb", "move", 1800]]],
  ["Search", "home", [["Everything is one search away", '[data-a="palette"]', "click", 700], ["Type what you want", ".plt input", "type:theme", 900], ["Press Enter", "#pgo1,#pgo0", "click", 2200]]]
];
var chapter = 0, playing = false, seen = false, asked = false, timers = [];
var wait = function (f, ms) { timers.push(setTimeout(f, ms)); };
var chs = $(".chs"), cap = $(".cap span"), tourBtn = $('[data-a="tour"]');
chs.innerHTML = TOUR.map(function (c, i) { return '<button type="button" data-a="part" data-v="' + i + '">' + c[0] + "<i></i></button>"; }).join("");
var chapters = function () {
  var on = -1;
  if (playing) on = chapter; else TOUR.forEach(function (c, i) { if (on < 0 && c[1] === S.page) on = i; });
  $$("button", chs).forEach(function (b, i) {
    if (b.classList.contains("on") === (i === on)) return;
    b.classList.toggle("on", i === on);
    if (i === on) { b.setAttribute("aria-current", "true"); if (chs.scrollWidth > chs.clientWidth) chs.scrollLeft = b.offsetLeft - (chs.clientWidth - b.offsetWidth) / 2; } else b.removeAttribute("aria-current");
  });
};
var say = function (t) { cap.textContent = t; };
var label = function () { tourBtn.innerHTML = playing ? ico("pause") + "Pause" : ico("play") + "Play demo"; root.classList.toggle("playing", playing); };
var moveTo = function (x, y) { cur.style.transform = "translate(" + x + "px," + y + "px)"; };
var press = function (x, y) { var r = document.createElement("i"); r.className = "rip"; r.style.left = x + "px"; r.style.top = y + "px"; win.appendChild(r); wait(function () { r.remove(); }, 500); };
var stop = function (byUser) {
  if (byUser) asked = true;
  if (!playing) return;
  playing = false;
  timers.forEach(clearTimeout); timers = [];
  $$(".rip").forEach(function (r) { r.remove(); });
  unhover();
  say(byUser ? "The window is yours: click anything" : "Demo paused");
  label(); chapters();
};
var start = function (n) {
  stop();
  asked = false; playing = true; chapter = n;
  var was = theme; reset(); theme = was; win.dataset.theme = theme;
  S.page = TOUR[n][1]; label(); say(TOUR[n][2][0][0]); paint();
  root.style.setProperty("--len", sum(TOUR[n][2], function (s) { return s[3] + 1150; }) + "ms");
  wait(function () { play(0); }, 500);
};
var play = function (i) {
  var steps = TOUR[chapter][2];
  if (i >= steps.length) { start((chapter + 1) % TOUR.length); return; }
  var st = steps[i], find = function () { return $$(st[1], win).filter(function (e) { return e.offsetWidth; })[0]; }, el = find();
  say(st[0]);
  /* the menu is folded away on a narrow window */
  if (small && /\.ni\[|palette/.test(st[1]) && !win.classList.contains("nav")) { var m = $(".burger2").getBoundingClientRect(), o = win.getBoundingClientRect(); moveTo(m.left - o.left + 14, m.top - o.top + 14); wait(function () { win.classList.add("nav"); wait(function () { run(); }, 350); }, 700); return; }
  run();
  function run() {
    el = find();
    if (!el) { wait(function () { play(i + 1); }, 400); return; }
    var sc = [pc, $(".nl"), $(".db")].filter(function (s) { return s && s.contains(el); })[0];
    wait(function () {
      el = find(); if (!el) { play(i + 1); return; }
      var a = el.getBoundingClientRect(), w = win.getBoundingClientRect(), wide = st[2] === "sweep";
      var x = a.left - w.left + (wide ? a.width * 0.3 : Math.min(a.width / 2, 170)), y = a.top - w.top + Math.min(a.height / 2, 120);
      moveTo(x, y);
      wait(function () {
        el = find(); if (!el) { play(i + 1); return; }
        if (st[2] === "click") { press(x, y); el.click(); }
        else if (wide) {
          var f = 0.3;
          (function glide() {
            f += 0.02; if (f > 0.82) return;
            var c = find(); if (!c) return;
            moveTo(a.left - w.left + a.width * f, y);
            hover = { el: c, f: f }; tip(); wait(glide, 60);
          })();
          wait(function () { unhover(); play(i + 1); }, 60 * 27 + st[3]);
          return;
        } else if (/^type:/.test(st[2])) {
          var t = st[2].slice(5), k = 0;
          (function key() { var c = find(); if (c && k < t.length) { c.value += t[k++]; c.dispatchEvent(new Event("input", { bubbles: true })); wait(key, 130); } })();
        }
        wait(function () { play(i + 1); }, st[3]);
      }, calm.matches ? 150 : 750);
    }, see(el, sc, true) ? 520 : 20);
  }
};
/* the moment someone uses the window, it is theirs */
win.addEventListener("pointerdown", function (e) { if (playing && e.isTrusted) { stop(true); } }, true);
win.addEventListener("keydown", function (e) { if (playing && e.isTrusted) stop(true); }, true);

/* ---------- run only while it can be seen ---------- */
var timer = null, visible = false;
var clock = function () {
  clearInterval(timer); timer = null;
  if (visible && !document.hidden) timer = setInterval(function () { step(); push(Date.now()); tick(); }, every * 1000);
};
var wake = function () {
  clock();
  if (visible && !document.hidden) { if (!playing && !asked && !calm.matches) { seen = true; start(chapter); } }
  else if (playing) stop(false);
};
new IntersectionObserver(function (es) { var v = es[es.length - 1].intersectionRatio >= 0.3; if (v !== visible) { visible = v; wake(); } }, { threshold: [0, 0.3, 0.6] }).observe(win);
document.addEventListener("visibilitychange", wake);
var lastW = 0;
new ResizeObserver(function () {
  var w = win.clientWidth;
  if (w === lastW) return;
  lastW = w; small = w < 760;
  win.classList.toggle("sm", small); win.classList.toggle("md", w < 980);
  if (!small) win.classList.remove("nav");
  if (S.page === "storage" || S.pmap) paint();
}).observe(win);

fresh(); backfill(); small = win.clientWidth < 760; win.classList.toggle("sm", small); label(); say("Sample data: click anything"); paint();
root.classList.add("ready");
(document.getElementById("pgTry") || root).hidden = false;
})();
