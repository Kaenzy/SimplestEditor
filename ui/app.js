'use strict';
const $ = id => document.getElementById(id);
const HEAD = 84, ROW = 56, TOP = 22, RULER = 24, SNAP = 8, MIN = 0.02;
const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
const copy = o => JSON.parse(JSON.stringify(o));
const uid = () => Math.random().toString(36).slice(2, 10);
const api = async (name, body) => {
  const r = await (await fetch('api/' + name, { method: 'POST', body: JSON.stringify(body ?? null) })).json();
  if (r && r.error && name !== 'status' && name !== 'import') throw new Error(r.error);
  return r;
};

/* ---------- state ---------- */
// tracks[0] is the topmost. Clip: x, y, w place the uncropped picture on the canvas (height follows); crop = fractions cut off [left, top, right, bottom].
const blank = () => ({ w: 1920, h: 1080, fps: 30, fresh: true, tracks: [{ id: uid(), clips: [] }, { id: uid(), clips: [] }] });
let P = blank(), bin = [], media = new Map(), ports = [];
let sel = null, cropping = false, now = 0, playing = false, pps = 40;
let undo = [], redo = [];

const allClips = () => P.tracks.flatMap(t => t.clips);
const find = id => { for (const t of P.tracks) for (const c of t.clips) if (c.id === id) return c; };
const trackOf = id => P.tracks.find(t => t.clips.some(c => c.id === id));
const end = c => c.start + c.dur;
const length = () => allClips().reduce((m, c) => Math.max(m, end(c)), 0);
const q = t => Math.round(t * P.fps) / P.fps;
const picH = c => { const m = media.get(c.src); return m && m.w ? c.w * m.h / m.w : c.w; };
const esc = s => s.replace(/[&<>"]/g, x => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[x]);

function changed(before) {
  undo.push(before); if (undo.length > 200) undo.shift();
  redo = []; refresh();
}
function edit(fn) { const b = JSON.stringify(P); fn(); if (JSON.stringify(P) !== b) changed(b); else refresh(); }
function step(from, to) {
  if (!from.length || drag) return;
  to.push(JSON.stringify(P)); P = JSON.parse(from.pop());
  if (sel && !find(sel)) select(null);
  refresh();
}
let saveTimer, saving = Promise.resolve(); // one save at a time, newest last
function refresh() {
  if (now > length()) now = length();
  drawTimeline(); drawStage(); drawControls();
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => saving = saving.then(() => api('save', { project: P, bin })).catch(e => toast('Could not save the session: ' + e.message)), 300);
}
function select(id) { if (id !== sel) cropping = false; sel = id; drawTimeline(); drawStage(); drawControls(); }

let toastTimer;
function toast(t) { $('toast').textContent = t; $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 6000); }

/* ---------- media ---------- */
async function importPaths(paths) {
  const got = [], bad = [], slow = setTimeout(() => toast('Reading files'), 500);
  for (const p of paths) {
    const m = await api('import', p);
    if (m.error) { bad.push(p.split('\\').pop() + ': ' + m.error); continue; }
    media.set(m.path, m); got.push(m);
    if (!bin.includes(m.path)) bin.push(m.path);
    drawBin();
  }
  clearTimeout(slow); if ($('toast').textContent === 'Reading files') $('toast').hidden = true;
  if (bad.length) toast(bad.join('\n'));
  poll(); refresh();
  return got;
}
let polling = false;
async function poll() {
  if (polling) return; polling = true;
  let extra = 40; // pictures arrive a little after the media is ready
  while (true) {
    const open = [...media.values()].filter(m => !m.missing && (m.status === 'busy' || (m.status === 'ready' && (m.kind !== 'audio' && !m.thumb || m.hasAudio && !m.wave))));
    if (!open.length || (!open.some(m => m.status === 'busy') && !extra--)) break;
    await new Promise(r => setTimeout(r, 300));
    let dirty = false;
    try {
      for (const m of await api('media', open.map(m => m.path))) {
        const o = media.get(m.path);
        if (o.status !== m.status || o.thumb !== m.thumb || o.wave !== m.wave) dirty = true;
        if (o.status !== m.status && m.status === 'error') toast(m.name + ': ' + m.error);
        media.set(m.path, m);
      }
    } catch { break; }
    drawBin(); if (dirty && !drag) { drawTimeline(); drawStage(); }
  }
  polling = false;
}
const fmt = (t, frames) => {
  const f = Math.round(t * P.fps), s = Math.floor(f / P.fps), p = n => String(n).padStart(2, '0');
  return (s >= 3600 ? Math.floor(s / 3600) + ':' : '') + p(Math.floor(s / 60) % 60) + ':' + p(s % 60) + (frames ? '.' + p(f % P.fps) : '');
};
function drawBin() {
  $('media').innerHTML = bin.map((p, i) => {
    const m = media.get(p); if (!m) return '';
    const info = m.missing ? 'File not found' : m.status === 'error' ? 'Cannot be shown' : m.status === 'busy' ? 'Preparing preview' : m.kind === 'image' ? `${m.w}×${m.h}` : fmt(m.dur);
    const pic = m.kind === 'audio' ? m.wave && 'wave/' : m.thumb && 'thumb/';
    return `<div class="item" data-i="${i}" title="${esc(p)}\nDrag to the timeline, or double-click to add"><div class="pic ${m.kind || ''}" ${pic ? `style="background-image:url(${pic}${m.id})"` : ''}></div>` +
      `<div><b>${esc(m.name)}</b><small class="${m.missing || m.status === 'error' ? 'bad' : ''}">${info}</small></div>${m.status === 'busy' ? `<progress max="1" value="${m.progress}"></progress>` : ''}</div>`;
  }).join('');
}

/* ---------- editing ---------- */
function placeFit(c, cover) {
  const m = media.get(c.src), [l, t, r, b] = c.crop, vw = 1 - l - r, vh = 1 - t - b;
  const k = Math[cover ? 'max' : 'min'](P.w / (m.w * vw), P.h / (m.h * vh));
  c.w = m.w * k; c.x = (P.w - c.w * vw) / 2 - l * c.w; c.y = (P.h - m.h * k * vh) / 2 - t * m.h * k;
}
function makeClip(m) {
  const c = { id: uid(), src: m.path, start: 0, in: 0, dur: m.kind === 'image' ? 5 : Math.max(1 / P.fps, Math.floor(m.dur * P.fps + 0.01) / P.fps), vol: 1, x: 0, y: 0, w: 0, crop: [0, 0, 0, 0] };
  if (m.kind !== 'audio') placeFit(c);
  return c;
}
// The first video decides the canvas, so nothing has to be set up by hand.
function adopt(m) {
  if (!P.fresh || m.kind !== 'video') return;
  P.fresh = false;
  if (allClips().some(c => media.get(c.src)?.kind !== 'audio')) return;
  const k = Math.min(1, 3840 / Math.max(m.w, m.h)), ev = v => Math.max(16, Math.round(v * k / 2) * 2);
  P.w = ev(m.w); P.h = ev(m.h);
  const f = [24, 25, 30, 50, 60].reduce((a, b) => Math.abs(b - m.fps) < Math.abs(a - m.fps) ? b : a, 30);
  if (m.fps > 0) setFps(f);
}
function setFps(f) {
  P.fps = f;
  for (const c of allClips()) { const e = q(end(c)); c.start = q(c.start); c.dur = Math.max(1 / f, e - c.start); }
}
function resize(w, h) {
  const k = Math.min(w / P.w, h / P.h), ow = P.w, oh = P.h, clips = allClips().filter(c => c.w);
  const mode = clips.map(c => [false, true].find(cover => { const t = copy(c); placeFit(t, cover); return Math.abs(t.w - c.w) < 1 && Math.abs(t.x - c.x) < 1 && Math.abs(t.y - c.y) < 1; }));
  P.w = w; P.h = h; P.fresh = false;
  clips.forEach((c, i) => {
    if (mode[i] !== undefined) return placeFit(c, mode[i]);
    c.x = w / 2 + (c.x - ow / 2) * k; c.y = h / 2 + (c.y - oh / 2) * k; c.w *= k;
  });
}
/** Puts clip c on a track. Landing on another clip goes before or after it, and later clips move over. */
function insert(track, c) {
  const others = track.clips.filter(o => o.id !== c.id).sort((a, b) => a.start - b.start);
  const eps = 0.5 / P.fps, hit = others.find(o => o.start < c.start - eps && end(o) > c.start + eps);
  if (hit) c.start = c.start < hit.start + hit.dur / 2 ? hit.start : end(hit);
  let edge = end(c);
  for (const o of others) if (o.start >= c.start - eps) { if (o.start < edge - eps) o.start = q(edge); else break; edge = end(o); }
  track.clips = [...others, c].sort((a, b) => a.start - b.start);
}
function split() {
  const t = q(now), under = allClips().filter(c => c.start < t - MIN / 2 && end(c) > t + MIN / 2);
  const s = under.find(c => c.id === sel), list = s ? [s] : under;
  if (!list.length) return toast('Move the playhead over a clip to cut it');
  edit(() => list.forEach(c => {
    const b = copy(c); b.id = uid();
    b.start = t; b.in = media.get(c.src)?.kind === 'image' ? 0 : c.in + (t - c.start); b.dur = q(end(c)) - t;
    c.dur = t - c.start;
    const tr = trackOf(c.id); tr.clips.splice(tr.clips.indexOf(c) + 1, 0, b);
    if (sel === c.id) sel = b.id;
  }));
}
function remove(close) {
  const c = find(sel); if (!c) return;
  edit(() => {
    const t = trackOf(c.id); t.clips = t.clips.filter(o => o !== c);
    if (close) t.clips.forEach(o => { if (o.start >= c.start) o.start = q(o.start - c.dur); });
    sel = null; cropping = false;
  });
}
function addAtEnd(list) { // double-click: visuals follow each other on the lowest picture track, sound gets its own
  edit(() => list.forEach(m => {
    adopt(m);
    const sound = m.kind === 'audio', is = t => t.clips.length && t.clips.every(c => (media.get(c.src)?.kind === 'audio') === sound);
    let t = [...P.tracks].reverse().find(is) || (sound ? [...P.tracks].reverse() : P.tracks).find(t => !t.clips.length);
    if (!t) { t = { id: uid(), clips: [] }; sound ? P.tracks.push(t) : P.tracks.unshift(t); }
    const c = makeClip(m); c.start = q(t.clips.reduce((e, o) => Math.max(e, end(o)), 0));
    t.clips.push(c); sel = c.id;
  }));
}

/* ---------- timeline ---------- */
const X = t => HEAD + t * pps;
function drawTimeline(movingId) {
  const width = Math.max($('scroll').clientWidth, X(length()) + 400);
  $('inner').style.width = width + 'px';
  $('tracks').innerHTML = P.tracks.map((t, i) => `<div class="track" data-t="${i}"><div class="head" title="Drag to change the order. Higher tracks are shown on top."><svg><use href="#i-grip"/></svg><span>${P.tracks.length - i}</span><button data-rm="${i}" title="Remove this track"><svg><use href="#i-x"/></svg></button></div>` +
    t.clips.map(c => {
      const m = media.get(c.src) || {}, wpx = c.dur * pps;
      const wave = m.wave && m.dur ? `<img class="wv" draggable="false" src="wave/${m.id}" style="left:${-c.in * pps}px;width:${m.dur * pps}px">` : '';
      return `<div class="clip ${m.missing ? 'lost' : m.kind || ''} ${c.id === sel ? 'sel' : ''} ${c.id === movingId ? 'moving' : ''}" data-c="${c.id}" style="left:${X(c.start)}px;width:${Math.max(3, wpx)}px">` +
        (m.thumb ? `<div class="tn" style="background-image:url(thumb/${m.id})"></div>` : '') + wave +
        `<em>${esc(m.name || c.src)}</em>${wpx > 24 ? '<u data-e="l"></u><u data-e="r"></u>' : ''}</div>`;
    }).join('') + '</div>').join('');
  drawRuler(); drawPlayhead();
}
function drawRuler() {
  const cv = $('ruler'), s = $('scroll'), w = s.clientWidth, d = devicePixelRatio;
  if (cv.width !== Math.round(w * d)) { cv.width = Math.round(w * d); cv.height = Math.round(RULER * d); cv.style.width = w + 'px'; cv.style.height = RULER + 'px'; }
  const g = cv.getContext('2d'); g.setTransform(d, 0, 0, d, 0, 0); g.clearRect(0, 0, w, RULER);
  const steps = [1 / P.fps, 5 / P.fps, 10 / P.fps, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600], st = steps.find(x => x * pps >= 70) || 7200;
  g.font = '11px Segoe UI'; g.fillStyle = '#8b90a0'; g.strokeStyle = '#3d414d'; g.beginPath();
  for (let i = Math.max(0, Math.floor((s.scrollLeft - HEAD) / pps / st)); X(i * st) - s.scrollLeft < w; i++) {
    const x = Math.round(X(i * st) - s.scrollLeft) + .5;
    if (x < HEAD) continue;
    g.moveTo(x, 13); g.lineTo(x, RULER); g.fillText(fmt(i * st, st < 1), x + 4, 14);
  }
  g.stroke();
}
function drawPlayhead() {
  $('playhead').style.transform = `translateX(${X(now)}px)`;
  $('playhead').style.visibility = X(now) - $('scroll').scrollLeft < HEAD ? 'hidden' : '';
  $('time').innerHTML = `<b>${fmt(now, true)}</b> / ${fmt(length(), true)}`;
}
function setZoom(v, anchor) {
  const s = $('scroll'), ax = anchor ?? clamp(X(now) - s.scrollLeft, HEAD, s.clientWidth), t = (s.scrollLeft + ax - HEAD) / pps;
  pps = clamp(v, 0.5, 600); $('zoom').value = Math.log(pps / 0.5) / Math.log(1200);
  drawTimeline(); s.scrollLeft = t * pps + HEAD - ax; drawRuler(); drawPlayhead();
}
$('zoom').oninput = e => setZoom(0.5 * 1200 ** e.target.value);
$('zoomfit').onclick = () => { setZoom(($('scroll').clientWidth - HEAD - 40) / Math.max(1, length())); $('scroll').scrollLeft = 0; };
$('scroll').onscroll = () => { drawRuler(); drawPlayhead(); };
$('scroll').addEventListener('wheel', e => {
  if (e.ctrlKey) { e.preventDefault(); setZoom(pps * Math.exp(-e.deltaY * 0.0015), Math.max(HEAD, e.clientX - $('scroll').getBoundingClientRect().left)); }
}, { passive: false });

/** Where on the timeline is this point? row -1 = new track on top, row = tracks.length = new track below. */
function locate(e, rows) {
  const s = $('scroll'), r = s.getBoundingClientRect();
  if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) return null;
  const y = e.clientY - r.top + s.scrollTop - RULER - TOP;
  return { t: (e.clientX - r.left + s.scrollLeft - HEAD) / pps, row: clamp(Math.floor(y / ROW), -1, rows) };
}
function snap(t, dur, skip, tracks) { // returns snapped start
  const pts = [0, now]; tracks.forEach(k => k.clips.forEach(c => { if (c.id !== skip) pts.push(c.start, end(c)); }));
  let best = SNAP / pps, res = t, line = null;
  for (const p of pts) for (const o of dur ? [0, dur] : [0]) { const d = Math.abs(t + o - p); if (d < best) { best = d; res = p - o; line = p; } }
  $('snapline').hidden = line === null; if (line !== null) $('snapline').style.transform = `translateX(${X(line)}px)`;
  return res;
}
/** Rebuilds P from the untouched state with the clips dropped at a point. */
function dropAt(base, clips, at, grab) {
  P = JSON.parse(base);
  const id = clips[0].id;
  P.tracks.forEach(t => t.clips = t.clips.filter(c => !clips.some(k => k.id === c.id)));
  let track = P.tracks[at.row], made = false;
  if (!track) { track = { id: 'new' + id, clips: [] }; made = true; at.row < 0 ? P.tracks.unshift(track) : P.tracks.push(track); }
  let t = q(Math.max(0, snap(at.t - grab, clips[0].dur, id, P.tracks)));
  for (const k of clips) { const c = copy(k); c.start = t; insert(track, c); t = end(c); }
  return made;
}

let drag = null;
/** Pointer-drag helper: move() runs at most once per frame, done(cancelled) once at the end. */
function dragging(e, move, done) {
  const x0 = e.clientX, y0 = e.clientY; let last = e, live = false, raf = 0, timer;
  drag = true;
  const run = () => { raf = 0; if (live) move(last); };
  const onMove = ev => { last = ev; if (!live && Math.hypot(ev.clientX - x0, ev.clientY - y0) > 3) live = true; if (live && !raf) raf = requestAnimationFrame(run); };
  // keep scrolling while held near the edge
  timer = setInterval(() => {
    if (!live || !e.scrolls) return;
    const s = $('scroll'), r = s.getBoundingClientRect(); if (last.clientY < r.top) return;
    const dx = last.clientX > r.right - 30 ? 14 : last.clientX < r.left + HEAD ? -14 : 0;
    if (dx) { s.scrollLeft += dx; move(last); }
  }, 30);
  const stop = cancelled => {
    removeEventListener('pointermove', onMove); removeEventListener('pointerup', up); removeEventListener('pointercancel', esc2); removeEventListener('keydown', key, true); removeEventListener('blur', esc2);
    cancelAnimationFrame(raf); clearInterval(timer);
    if (live && !cancelled) move(last);
    drag = null; $('snapline').hidden = true;
    done(cancelled || !live, live);
  };
  const up = ev => { last = ev; stop(false); }, esc2 = () => stop(true), key = ev => { ev.stopPropagation(); ev.preventDefault(); if (ev.key === 'Escape') stop(true); };
  addEventListener('pointermove', onMove); addEventListener('pointerup', up); addEventListener('pointercancel', esc2); addEventListener('keydown', key, true); addEventListener('blur', esc2);
}

$('tracks').addEventListener('pointerdown', e => {
  if (e.button) return;
  const rm = e.target.closest('[data-rm]');
  if (rm) return;
  const head = e.target.closest('.head'), el = e.target.closest('.clip');
  if (head) return dragTrack(e, +head.parentNode.dataset.t);
  if (!el) { select(null); return scrub(e); }
  const base = JSON.stringify(P), c = find(el.dataset.c), edge = e.target.dataset.e;
  select(c.id); e.scrolls = true;
  if (edge) return trim(e, base, c.id, edge);
  const grab = locate(e, P.tracks.length).t - c.start, rows = P.tracks.length;
  let made = false; const from = P.tracks.indexOf(trackOf(c.id));
  dragging(e, ev => {
    const at = locate(ev, rows); if (!at) return;
    made = dropAt(base, [c], at, grab); drawTimeline(c.id); drawStage();
  }, cancelled => {
    if (cancelled) { P = JSON.parse(base); return refresh(); }
    if (made) { // moving a lone clip to a new track should not leave an empty one behind
      const old = JSON.parse(base).tracks[from].id, i = P.tracks.findIndex(t => t.id === old);
      if (!P.tracks[i].clips.length) P.tracks.splice(i, 1);
    }
    if (JSON.stringify(P) !== base) changed(base); else refresh();
  });
});
$('tracks').addEventListener('click', e => {
  const rm = e.target.closest('[data-rm]'); if (!rm) return;
  edit(() => { P.tracks.splice(+rm.dataset.rm, 1); if (!P.tracks.length) P.tracks.push({ id: uid(), clips: [] }); if (sel && !find(sel)) { sel = null; cropping = false; } });
});
function trim(e, base, id, edge) {
  const o = JSON.parse(base), old = o.tracks.flatMap(t => t.clips).find(c => c.id === id), tr = o.tracks.find(t => t.clips.some(c => c.id === id));
  const m = media.get(old.src) || {}, free = m.kind === 'image' || !m.dur, f = 1 / P.fps;
  const prev = tr.clips.filter(c => c.start < old.start).reduce((a, c) => Math.max(a, end(c)), 0), next = tr.clips.filter(c => c.start > old.start).reduce((a, c) => Math.min(a, c.start), Infinity);
  const off = locate(e, 1).t - (edge === 'l' ? old.start : end(old));
  dragging(e, ev => {
    const at = locate({ clientX: ev.clientX, clientY: e.clientY }, 1) || { t: ev.clientX < innerWidth / 2 ? 0 : (edge === 'l' ? old.start : end(old)) };
    const c = find(id); let t = q(snap(at.t - off, 0, id, P.tracks));
    if (edge === 'l') {
      t = clamp(t, Math.max(prev, free ? 0 : Math.ceil((old.start - old.in) * P.fps - 0.01) / P.fps), end(old) - f);
      c.start = t; c.dur = end(old) - t; c.in = free ? 0 : Math.max(0, old.in + t - old.start);
    } else c.dur = clamp(t, old.start + f, Math.min(next, free ? Infinity : old.start + Math.max(f, Math.floor((m.dur - old.in) * P.fps + 0.01) / P.fps))) - old.start;
    preview = edge === 'l' ? c.start : end(c) - f; drawTimeline(); drawStage();
  }, cancelled => { preview = null; if (cancelled) { P = JSON.parse(base); refresh(); } else if (JSON.stringify(P) !== base) changed(base); else refresh(); });
}
function dragTrack(e, i) {
  const base = JSON.stringify(P), id = P.tracks[i].id;
  dragging(e, ev => {
    P = JSON.parse(base);
    const s = $('scroll').getBoundingClientRect(), to = clamp(Math.floor((ev.clientY - s.top + $('scroll').scrollTop - RULER - TOP) / ROW), 0, P.tracks.length - 1);
    const [t] = P.tracks.splice(i, 1); P.tracks.splice(to, 0, t);
    drawTimeline(); $('tracks').children[P.tracks.findIndex(t => t.id === id)].classList.add('target'); drawStage();
  }, cancelled => { if (cancelled) P = JSON.parse(base); if (JSON.stringify(P) !== base) changed(base); else refresh(); });
}
function seek(t) { now = clamp(q(t), 0, length()); clock = performance.now(); drawPlayhead(); drawStage(); }
function scrub(e) {
  const go = ev => { const r = $('scroll').getBoundingClientRect(); seek((ev.clientX - r.left + $('scroll').scrollLeft - HEAD) / pps); };
  if (e.clientX - $('scroll').getBoundingClientRect().left < HEAD) return;
  const was = playing; if (was) pause(); go(e); e.scrolls = true;
  dragging(e, go, () => { if (was) play(); });
}
$('ruler').addEventListener('pointerdown', e => { if (!e.button) scrub(e); });

/* ---------- from the media list and from Explorer ---------- */
$('media').addEventListener('pointerdown', e => {
  const el = e.target.closest('.item'); if (!el || e.button) return;
  const m = media.get(bin[+el.dataset.i]); if (m.missing || m.status === 'error') return;
  const base = JSON.stringify(P); let on = false, clip = null, ready = base;
  dragging(Object.assign(e, { scrolls: true }), ev => {
    $('ghost').hidden = false; $('ghost').textContent = m.name; $('ghost').style.left = ev.clientX + 12 + 'px'; $('ghost').style.top = ev.clientY + 14 + 'px';
    if (!clip) { adopt(m); clip = makeClip(m); ready = JSON.stringify(P); P = JSON.parse(base); }
    const at = locate(ev, JSON.parse(base).tracks.length); on = !!at;
    if (at) dropAt(ready, [clip], at, 0); else P = JSON.parse(base);
    drawTimeline(clip.id); drawStage();
  }, cancelled => {
    $('ghost').hidden = true;
    if (cancelled || !on) { P = JSON.parse(base); return refresh(); }
    sel = clip.id; cropping = false; changed(base);
  });
});
$('media').addEventListener('dblclick', e => { const el = e.target.closest('.item'); if (!el) return; const m = media.get(bin[+el.dataset.i]); if (!m.missing && m.status !== 'error') addAtEnd([m]); });

const drops = new Map(); let dropId = 0;
addEventListener('dragover', e => {
  e.preventDefault(); e.dataTransfer.dropEffect = 'copy';
  const at = locate(e, P.tracks.length); [...document.querySelectorAll('.track')].forEach((t, i) => t.classList.toggle('target', !!at && at.row === i));
});
addEventListener('dragleave', e => { if (!e.relatedTarget) document.querySelectorAll('.target').forEach(t => t.classList.remove('target')); });
addEventListener('drop', e => {
  e.preventDefault(); if (!e.dataTransfer.files.length) return;
  drops.set(++dropId, { at: locate(e, P.tracks.length), monitor: $('view').contains(e.target) });
  chrome.webview.postMessageWithAdditionalObjects({ drop: dropId }, e.dataTransfer.files);
});
window.chrome?.webview?.addEventListener('message', async e => {
  const d = drops.get(e.data.drop); drops.delete(e.data.drop);
  const got = await importPaths(e.data.paths); if (!got.length) return;
  if (d.at) {
    const base = JSON.stringify(P); got.forEach(adopt);
    const clips = got.map(makeClip); d.at.row = Math.min(d.at.row, P.tracks.length);
    dropAt(JSON.stringify(P), clips, d.at, 0); $('snapline').hidden = true; sel = clips[0].id; changed(base);
  } else if (d.monitor) addAtEnd(got);
});

/* ---------- stage ---------- */
const live = new Map(); // clip id -> { box, el, url }
let view = { k: 1, l: 0, t: 0 }, clock = 0, portN = 0, preview = null;
function layout() {
  const m = $('monitor'), c = cropping && find(sel); let x0 = 0, y0 = 0, x1 = P.w, y1 = P.h;
  if (c) { x0 = Math.min(0, c.x); y0 = Math.min(0, c.y); x1 = Math.max(x1, c.x + c.w); y1 = Math.max(y1, c.y + picH(c)); } // cropping shows the whole picture, even what hangs off the canvas
  const bw = x1 - x0, bh = y1 - y0, k = Math.min((m.clientWidth - 48) / bw, (m.clientHeight - 40) / bh), w = P.w * k, h = P.h * k;
  view = { k, l: (m.clientWidth - bw * k) / 2 - x0 * k, t: (m.clientHeight - bh * k) / 2 - y0 * k };
  $('stage').classList.toggle('open', !!c);
  Object.assign($('stage').style, { width: w + 'px', height: h + 'px', left: view.l + 'px', top: view.t + 'px' });
}
const rect = c => { const h = picH(c), [l, t, r, b] = c.crop; return { x: c.x + l * c.w, y: c.y + t * h, w: c.w * (1 - l - r), h: h * (1 - t - b) }; };
const setBox = (el, x, y, w, h) => { el.style.left = x + 'px'; el.style.top = y + 'px'; el.style.width = w + 'px'; el.style.height = h + 'px'; };

function dispose(id) {
  const L = live.get(id); if (!L) return;
  live.delete(id); L.box.remove();
  if (L.el.pause) { L.el.pause(); L.el.removeAttribute('src'); L.el.load(); }
}
function mount(c, m) {
  const url = m.status === 'ready' && !m.missing ? `http://127.0.0.1:${ports[portN++ % ports.length]}${location.pathname}media/${m.id}` : '';
  const box = document.createElement('div'); box.className = 'layer';
  const el = document.createElement(!url ? 'div' : m.kind === 'image' ? 'img' : m.kind);
  if (!url) { el.className = 'wait'; el.textContent = m.missing ? 'File not found' : m.status === 'error' ? 'Cannot be shown' : 'Preparing preview'; }
  else {
    el.draggable = false;
    if (m.kind !== 'image') {
      el.preload = 'auto'; el.disablePictureInPicture = true;
      el.onseeked = el.onloadeddata = () => { if (!playing) drawStage(); };
      el.onerror = () => { // a file this machine cannot decode directly: make a preview copy
        if (!el.getAttribute('src') || m.retried) return;
        m.retried = true; m.status = 'busy'; dispose(c.id);
        api('proxy', m.path).then(poll); drawStage();
      };
    }
    el.src = url;
  }
  box.append(el); $('stage').append(box);
  const L = { box, el, ready: !!url, src: c.src }; live.set(c.id, L); return L;
}
/** Makes the stage show the timeline at `now`. Returns true while something on screen is still loading. */
function drawStage() {
  layout();
  const T = preview ?? now, seen = new Set(); let waiting = false, dimmed = false;
  const last = !playing && T >= length() - 1e-6 && T > 0 ? T - 0.5 / P.fps : T; // parked at the very end: show the last frame
  P.tracks.forEach((track, i) => track.clips.forEach(c => {
    const m = media.get(c.src); if (!m) return;
    const active = c.start <= last + 1e-6 && end(c) > last + 1e-6;
    if (!active && !(c.start > last && c.start < last + 2)) return;
    if (m.kind === 'audio' && (!m.id || m.status !== 'ready')) return;
    seen.add(c.id);
    let L = live.get(c.id);
    if (L && (L.ready !== (m.status === 'ready' && !m.missing) || L.src !== c.src)) { dispose(c.id); L = null; }
    L ||= mount(c, m);
    const crop = cropping && c.id === sel && active, k = view.k;
    L.box.style.visibility = active ? '' : 'hidden'; L.box.style.zIndex = crop ? 9999 : P.tracks.length - i;
    L.box.style.clipPath = '';
    if (cropping && !crop && c.w) { const v = rect(c), px = n => Math.max(0, n * k) + 'px'; L.box.style.clipPath = `inset(${px(-v.y)} ${px(v.x + v.w - P.w)} ${px(v.y + v.h - P.h)} ${px(-v.x)})`; }
    if (m.kind !== 'audio' && L.ready) {
      const h = picH(c), r = crop ? { x: c.x, y: c.y, w: c.w, h } : rect(c);
      setBox(L.box, r.x * k, r.y * k, r.w * k, r.h * k); setBox(L.el, (c.x - r.x) * k, (c.y - r.y) * k, c.w * k, h * k);
      let dim = L.box.querySelector('.dim');
      if (crop) { if (!dim) { dim = document.createElement('div'); dim.className = 'dim'; L.box.append(dim); } const v = rect(c); setBox(dim, (v.x - r.x) * k, (v.y - r.y) * k, v.w * k, v.h * k); }
      else dim?.remove();
    } else if (m.kind !== 'audio') { const r = c.w ? rect(c) : { x: 0, y: 0, w: P.w, h: P.h }; setBox(L.box, r.x * k, r.y * k, r.w * k, r.h * k); }
    if (L.ready && m.kind !== 'image' && syncMedia(L.el, c, active, last)) waiting = true;
  }));
  for (const id of [...live.keys()]) if (!seen.has(id)) dispose(id);
  drawBox(last);
  $('hint').hidden = allClips().length > 0;
  return waiting;
}
function syncMedia(el, c, active, T) {
  const f = 1 / P.fps, max = Number.isFinite(el.duration) ? Math.max(0, el.duration - 0.001) : Infinity;
  const want = active ? c.in + (T - c.start) : c.in;
  if (!playing || !active) {
    if (!el.paused) el.pause();
    if (el.readyState < 1) return active;
    const to = Math.min(want + f * 0.25, max); // a hair inside the frame, never on its edge
    if (!el.seeking && Math.abs(el.currentTime - to) > f * 0.2) el.currentTime = to;
    return active && (el.seeking || el.readyState < 2);
  }
  el.volume = clamp(c.vol, 0, 1);
  if (el.readyState < 1) return true;
  if (want >= max - 0.03) { if (!el.paused) el.pause(); return false; } // the source ran out: hold its last frame
  if (el.seeking) return true;
  const drift = el.currentTime - want;
  if (Math.abs(drift) > 0.2) { el.currentTime = want; return true; }
  el.playbackRate = Math.abs(drift) > 0.045 ? (drift > 0 ? 0.95 : 1.05) : Math.abs(drift) < 0.015 || el.playbackRate === 1 ? 1 : el.playbackRate;
  if (el.paused) el.play().catch(() => { });
  return el.readyState < 3;
}
let stalled = 0;
function tick(t) {
  if (!playing) return;
  // The clock waits for media that is still loading, so picture and sound never run apart.
  const dt = Math.min(0.25, (t - clock) / 1000); clock = t;
  if (!stalled || t - stalled > 4000) now += Math.max(0, dt);
  if (now >= length()) { now = length(); pause(); follow(); return; }
  if (drawStage()) { stalled ||= t; if (t - stalled > 60) for (const L of live.values()) if (L.el.pause && !L.el.seeking && L.el.readyState >= 3) L.el.pause(); }
  else stalled = 0;
  drawPlayhead(); follow(); requestAnimationFrame(tick);
}
function follow() {
  const s = $('scroll'), x = X(now) - s.scrollLeft; if (drag) return;
  if (x > s.clientWidth - 20) s.scrollLeft = X(now) - HEAD - 40; else if (x < HEAD) s.scrollLeft = Math.max(0, X(now) - HEAD - 40);
}
const playIcon = () => $('play').innerHTML = `<svg><use href="#${playing ? 'i-pause' : 'i-play'}"/></svg>`;
function play() {
  if (!length() || playing) return;
  if (now >= length() - 1 / P.fps) now = 0;
  playing = true; stalled = 0; clock = performance.now(); playIcon(); requestAnimationFrame(tick);
}
function pause() { playing = false; now = Math.min(q(now), length()); playIcon(); drawPlayhead(); drawStage(); }

function drawBox(T) {
  const c = find(sel), b = $('box'), m = c && media.get(c.src);
  const show = c && c.w && c.start <= T + 1e-6 && end(c) > T + 1e-6 && !playing;
  b.hidden = !show; if (!show) return;
  const r = rect(c), k = view.k; setBox(b, view.l + r.x * k, view.t + r.y * k, r.w * k, r.h * k);
  const mode = cropping ? 'crop' : 'move';
  if (b.className !== mode) {
    b.className = mode;
    b.innerHTML = (cropping ? ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'] : ['nw', 'ne', 'se', 'sw']).map(h =>
      `<i data-h="${h}" style="left:${h.includes('w') ? 0 : h.includes('e') ? 100 : 50}%;top:${h.includes('n') ? 0 : h.includes('s') ? 100 : 50}%;cursor:${{ n: 'ns', s: 'ns', e: 'ew', w: 'ew', nw: 'nwse', se: 'nwse', ne: 'nesw', sw: 'nesw' }[h]}-resize"></i>`).join('');
  }
  if (!cropping) for (const i of b.children) { // corners outside the window stay reachable at its edge
    const mon = $('monitor'), x = view.l + (r.x + (i.dataset.h.includes('e') ? r.w : 0)) * k, y = view.t + (r.y + (i.dataset.h.includes('s') ? r.h : 0)) * k;
    i.style.left = clamp(x, 9, mon.clientWidth - 9) - view.l - r.x * k + 'px'; i.style.top = clamp(y, 9, mon.clientHeight - 9) - view.t - r.y * k + 'px';
  }
}
function clipAt(e) {
  const s = $('stage').getBoundingClientRect(), x = (e.clientX - s.left) / view.k, y = (e.clientY - s.top) / view.k;
  if (x < 0 || y < 0 || x > P.w || y > P.h) return null;
  for (const t of P.tracks) for (const c of t.clips) if (c.w && c.start <= now + 1e-6 && end(c) > now + 1e-6) { const r = rect(c); if (x >= r.x && x <= r.x + r.w && y >= r.y && y <= r.y + r.h) return c; }
  return null;
}
$('monitor').addEventListener('pointerdown', e => {
  if (e.button) return;
  if (playing) pause();
  const h = e.target.dataset.h, onBox = e.target.closest('#box');
  if (!onBox) { const hit = clipAt(e); if (!hit) return select(null); if (cropping && hit.id === sel) return; select(hit.id); }
  const base = JSON.stringify(P), id = sel, o = copy(find(id)), H = picH(o), r = rect(o), k = view.k;
  dragging(e, ev => {
    const c = find(id), dx = (ev.clientX - e.clientX) / k, dy = (ev.clientY - e.clientY) / k;
    if (cropping) {
      let [l, t, rr, b] = o.crop; const mx = Math.min(8 / o.w, 0.5), my = Math.min(8 / H, 0.5), fx = dx / o.w, fy = dy / H;
      if (!h) { const sx = clamp(fx, -l, rr), sy = clamp(fy, -t, b); l += sx; rr -= sx; t += sy; b -= sy; }
      else {
        if (h.includes('w')) l = clamp(l + fx, 0, 1 - rr - mx); if (h.includes('e')) rr = clamp(rr - fx, 0, 1 - l - mx);
        if (h.includes('n')) t = clamp(t + fy, 0, 1 - b - my); if (h.includes('s')) b = clamp(b - fy, 0, 1 - t - my);
      }
      c.crop = [l, t, rr, b];
    } else if (h) { // scale from the opposite corner
      const sx = h.includes('w') ? -1 : 1, sy = h.includes('n') ? -1 : 1;
      const f = Math.max(16 / Math.min(r.w, r.h), 1 + (sx * dx * r.w + sy * dy * r.h) / (r.w * r.w + r.h * r.h)), ax = sx > 0 ? r.x : r.x + r.w, ay = sy > 0 ? r.y : r.y + r.h;
      c.w = o.w * f; c.x = ax + (o.x - ax) * f; c.y = ay + (o.y - ay) * f;
    } else {
      const near = (p, s, S) => { for (const v of [-p, S - p - s, (S - s) / 2 - p]) if (Math.abs(v) * k < 7) return v; return 0; };
      const x = r.x + dx, y = r.y + dy;
      c.x = o.x + dx + near(x, r.w, P.w); c.y = o.y + dy + near(y, r.h, P.h);
    }
    drawStage();
  }, cancelled => { if (cancelled) P = JSON.parse(base); if (JSON.stringify(P) !== base) changed(base); else refresh(); });
});
$('monitor').addEventListener('dblclick', () => { if (find(sel)?.w) toggleCrop(); });
function toggleCrop() {
  const c = find(sel); if (!c || !c.w) return;
  if (playing) pause();
  cropping = !cropping;
  if (cropping && !(c.start <= now && end(c) > now)) now = c.start;
  drawPlayhead(); drawStage(); drawControls();
}

/* ---------- controls ---------- */
const SIZES = [[1920, 1080, '16:9'], [1280, 720, '16:9'], [2560, 1440, '16:9'], [3840, 2160, '16:9'], [1080, 1920, '9:16'], [1080, 1080, '1:1'], [1080, 1350, '4:5'], [1440, 1080, '4:3']];
function drawControls() {
  const c = find(sel), m = c && media.get(c.src);
  $('cliptools').hidden = !c;
  if (c) {
    $('picture').hidden = !c.w; $('sound').hidden = !m?.hasAudio;
    $('crop').classList.toggle('on', cropping); $('crop').lastElementChild.textContent = cropping ? 'Done' : 'Crop';
    $('vol').value = c.vol; $('volout').textContent = Math.round(c.vol * 100) + '%';
  }
  const list = SIZES.some(s => s[0] === P.w && s[1] === P.h) ? SIZES : [[P.w, P.h, 'from clip'], ...SIZES], html = list.map(([w, h, n]) => `<option value="${w}x${h}">${w}×${h}  ${n}</option>`).join('');
  if ($('size').dataset.v !== html) { $('size').innerHTML = html; $('size').dataset.v = html; }
  $('size').value = P.w + 'x' + P.h; $('fps').value = P.fps;
  $('undo').disabled = !undo.length; $('redo').disabled = !redo.length; $('del').disabled = !c; $('export').disabled = !length();
}
let volBase = null;
$('vol').oninput = e => { volBase ??= JSON.stringify(P); const c = find(sel); c.vol = +e.target.value; $('volout').textContent = Math.round(c.vol * 100) + '%'; };
$('vol').onchange = () => { if (volBase && volBase !== JSON.stringify(P)) changed(volBase); volBase = null; $('vol').blur(); };
$('size').onchange = e => { const [w, h] = e.target.value.split('x').map(Number); edit(() => resize(w, h)); e.target.blur(); };
$('fps').onchange = e => { edit(() => { P.fresh = false; setFps(+e.target.value); }); e.target.blur(); };
$('play').onclick = () => playing ? pause() : play();
$('crop').onclick = toggleCrop;
$('fit').onclick = () => edit(() => placeFit(find(sel)));
$('fill').onclick = () => edit(() => placeFit(find(sel), true));
$('split').onclick = split; $('del').onclick = () => remove(false);
$('undo').onclick = () => step(undo, redo); $('redo').onclick = () => step(redo, undo);
$('addtrack').onclick = () => edit(() => P.tracks.unshift({ id: uid(), clips: [] }));
$('import').onclick = async () => importPaths(await api('pick'));
$('new').onclick = () => { if (playing) pause(); edit(() => { P = blank(); sel = null; cropping = false; }); if (undo.length) toast('Started a new timeline. Undo brings the old one back.'); };
document.addEventListener('click', e => { e.target.closest('button')?.blur(); }); // so Space always means play

addEventListener('keydown', e => {
  if (!$('modal').hidden || e.target.tagName === 'SELECT') return;
  const k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey; let used = true;
  if (ctrl && e.code === 'KeyZ') e.shiftKey ? step(redo, undo) : step(undo, redo);
  else if (ctrl && e.code === 'KeyY') step(redo, undo);
  else if (ctrl) return;
  else if (k === ' ') playing ? pause() : play();
  else if (e.code === 'KeyS') split();
  else if (e.code === 'KeyC') toggleCrop();
  else if (k === 'delete' || k === 'backspace') remove(e.shiftKey);
  else if (k === 'arrowleft' || k === 'arrowright') { if (playing) pause(); seek(now + (k === 'arrowleft' ? -1 : 1) * (e.shiftKey ? 1 : 1 / P.fps)); follow(); }
  else if (k === 'home') { seek(0); follow(); } else if (k === 'end') { seek(length()); follow(); }
  else if (k === 'escape' || k === 'enter') { if (cropping) toggleCrop(); else if (k === 'escape') select(null); }
  else used = false;
  if (used) e.preventDefault();
});

/* ---------- export ---------- */
async function exportTo(path) {
  await api('export', { project: { w: P.w, h: P.h, fps: P.fps, tracks: P.tracks }, path });
  $('modal').hidden = false; $('mshow').hidden = true; $('mbar').hidden = false; $('mcancel').textContent = 'Cancel';
  const name = path.split('\\').pop(); let s;
  do {
    s = await api('status'); $('mbar').value = s.progress;
    $('mtext').textContent = `Exporting ${name}  ${Math.floor(s.progress * 100)}%`;
    if (s.running) await new Promise(r => setTimeout(r, 200));
  } while (s.running);
  $('mbar').hidden = true; $('mcancel').textContent = 'Close';
  $('mtext').textContent = s.error === 'cancelled' ? 'Export cancelled.' : s.error ? 'Export failed.\n' + s.error : 'Saved ' + s.output;
  $('mshow').hidden = !!s.error; exporting = false;
}
let exporting = false;
$('export').onclick = async () => {
  if (exporting) return; exporting = true; if (playing) pause();
  try { const { path } = await api('savedialog'); if (path) await exportTo(path); } catch (e) { toast(e.message); }
  exporting = false;
};
$('mcancel').onclick = () => { if (exporting) api('cancel'); else $('modal').hidden = true; };
$('mshow').onclick = () => api('reveal');

/* ---------- start ---------- */
new ResizeObserver(() => { drawStage(); drawTimeline(); }).observe(document.body);
(async () => {
  const h = await api('hello'); ports = h.ports;
  if (h.session) try {
    const s = JSON.parse(h.session), used = new Set([...s.bin, ...s.project.tracks.flatMap(t => t.clips.map(c => c.src))]);
    for (const p of used) { const m = await api('import', p); media.set(p, m.error ? { path: p, name: p.split('\\').pop(), missing: true, status: 'error' } : m); }
    P = s.project; bin = s.bin;
  } catch (e) { toast('The last session could not be restored: ' + e.message); }
  drawBin(); setZoom(length() ? clamp(($('scroll').clientWidth - HEAD - 40) / length(), 0.5, 40) : 40); refresh(); poll();
})();
