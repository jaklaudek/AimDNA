// AimDNA — 2D round replay (radar + movement + mouse trace). Mounted by Components/Panel/RoundReplay.razor.
(() => {
  'use strict';

  const S = 1024;               // radar overview size in px
  const SCOPE_WINDOW_S = 2;     // crosshair trail length in the scope panel
  const PATH_FADE_S = 12;       // older path segments fade to this age
  const TELEPORT_UNITS = 450;   // jump between samples that is not drawn (respawn, missing frames)
  const SPEEDS = [0.25, 0.5, 1, 2, 4];
  const NADE_COLORS = { flash: '#ffe36b', smoke: '#c7d0d8', he: '#ff6b4a', molotov: '#ff9a2e', decoy: '#9aa7b0' };
  const images = new Map();
  const KEY_HELP = [
    ['Spacja / K', 'start / pauza'],
    ['← →', '∓ 2 s'],
    ['Shift + ← →', '∓ 10 s'],
    [', .', '∓ 0,25 s (klatka)'],
    ['Home / End', 'początek / koniec rundy'],
    ['0–9', 'skok do 0–90 % rundy'],
    ['+ / −', 'szybciej / wolniej'],
    ['[ ]', 'poprzednia / następna runda'],
    ['F', 'śledź gracza'],
    ['?', 'ta ściągawka']
  ];

  function img(src) {
    if (!src) return null;
    let i = images.get(src);
    if (!i) {
      i = new Image();
      i.src = src.startsWith('/') ? src : '/' + src;
      images.set(src, i);
    }
    return i;
  }

  function el(tag, cls, html) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (html !== undefined) e.innerHTML = html;
    return e;
  }

  function esc(s) {
    return String(s ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  }

  function fmt(t) {
    const s = Math.max(0, t);
    const m = Math.floor(s / 60);
    return m + ':' + (s - m * 60).toFixed(1).padStart(4, '0');
  }

  function lowerBound(arr, v) {
    let lo = 0, hi = arr.length;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (arr[mid] < v) lo = mid + 1; else hi = mid;
    }
    return lo;
  }

  function quantile(values, q) {
    const v = values.filter((x) => Number.isFinite(x)).sort((a, b) => a - b);
    if (!v.length) return 0;
    return v[Math.min(v.length - 1, Math.floor(q * (v.length - 1)))];
  }

  // Cool → hot ramp for mouse angular speed (0..1).
  function heat(u) {
    const k = Math.max(0, Math.min(1, u));
    const stops = [[91, 214, 255], [191, 242, 90], [255, 213, 79], [255, 93, 108]];
    const x = k * (stops.length - 1);
    const i = Math.min(stops.length - 2, Math.floor(x));
    const f = x - i;
    const c = stops[i].map((a, j) => Math.round(a + (stops[i + 1][j] - a) * f));
    return `rgb(${c[0]},${c[1]},${c[2]})`;
  }

  /** Normalises the server DTO into flat arrays the renderer uses. */
  function prepare(data) {
    const tr = data.track;
    const st = {
      data,
      duration: Math.max(1, data.durationSec || 1),
      hasTrack: !!(tr && tr.t && tr.t.length > 1),
      hasMouse: false,
      t: [], x: [], y: [], z: [], yaw: [], alive: [], speed: [], cy: [], cp: [], clicks: [],
      speedHi: 1
    };

    if (st.hasTrack) {
      const n = tr.t.length;
      let cy = 0, cp = 0, lastX = null, lastY = null, lastZ = null, lastYaw = null, mouseAbs = 0;
      for (let i = 0; i < n; i++) {
        // Carry the last known position forward over short gaps.
        if (tr.x[i] !== null && tr.y[i] !== null) { lastX = tr.x[i]; lastY = tr.y[i]; lastZ = tr.z[i]; }
        if (tr.yaw[i] !== null) lastYaw = tr.yaw[i];
        const my = tr.mouseYaw[i] || 0;
        const mp = tr.mousePitch[i] || 0;
        mouseAbs += Math.abs(my) + Math.abs(mp);
        cy += -my;   // screen right = negative Δyaw
        cp += mp;    // screen down = positive Δpitch
        const dt = i > 0 ? Math.max(1e-3, tr.t[i] - tr.t[i - 1]) : 1 / 16;
        st.t.push(tr.t[i]);
        st.x.push(lastX); st.y.push(lastY); st.z.push(lastZ);
        st.yaw.push(lastYaw);
        st.alive.push(tr.alive[i]);
        st.speed.push(Math.hypot(my, mp) / dt);
        st.cy.push(cy); st.cp.push(cp);
        st.clicks.push(tr.clicks[i] || 0);
      }
      st.hasMouse = mouseAbs > 0.5;
      st.speedHi = Math.max(30, quantile(st.speed, 0.95));
    } else {
      // No movement track: approximate the route from the player's own event positions.
      const pts = (data.events || [])
        .filter((e) => (e.kind === 'shot' || e.kind === 'kill' || e.kind === 'death') && e.x !== null && e.y !== null)
        .sort((a, b) => a.t - b.t);
      for (const e of pts) {
        st.t.push(e.t); st.x.push(e.x); st.y.push(e.y); st.z.push(e.z);
        st.yaw.push(null); st.alive.push(e.kind === 'death' ? 0 : 1); st.speed.push(0);
        st.cy.push(0); st.cp.push(0); st.clicks.push(0);
      }
    }

    st.events = (data.events || []).slice().sort((a, b) => a.t - b.t);
    st.nades = (data.nades || []).map((n) => ({ layer: n.layer, t: n.t, pts: n.points || [] }));
    return st;
  }

  function stateAt(st, now) {
    if (!st.t.length) return null;
    let i = lowerBound(st.t, now);
    if (i >= st.t.length || st.t[i] > now) i -= 1;
    i = Math.max(0, Math.min(st.t.length - 1, i));
    const j = Math.min(st.t.length - 1, i + 1);
    let x = st.x[i], y = st.y[i], z = st.z[i];
    if (st.hasTrack && j !== i && st.x[j] !== null && x !== null && st.t[j] > st.t[i]) {
      const f = Math.max(0, Math.min(1, (now - st.t[i]) / (st.t[j] - st.t[i])));
      if (Math.hypot(st.x[j] - x, st.y[j] - y) < TELEPORT_UNITS) {
        x += (st.x[j] - x) * f;
        y += (st.y[j] - y) * f;
      }
    }
    return { i, x, y, z, yaw: st.yaw[i], alive: st.alive[i], speed: st.speed[i] };
  }

  function build(host, data) {
    const st = prepare(data);
    const map = data.map || null;
    st.now = 0;
    st.playing = false;
    st.speedIdx = 2;
    st.follow = false;
    st.showMouse = true;
    st.showNades = true;
    st.showOthers = true;
    st.base = data.crop && data.crop.w > 1 ? { x: data.crop.x, y: data.crop.y, w: data.crop.w, h: data.crop.h } : { x: 0, y: 0, w: S, h: S };

    host.innerHTML = '';
    host.classList.add('rp');

    const stage = el('div', 'rp-stage');
    const mapWrap = el('div', 'rp-map-wrap');
    const canvas = el('canvas', 'rp-map');
    canvas.width = S; canvas.height = S;
    canvas.setAttribute('aria-label', 'Radar z odtwarzaniem rundy');
    mapWrap.appendChild(canvas);
    // Killfeed CS2 (pop-upy zabójstw) w prawym górnym rogu radaru: widoczne ~5 s po zgonie, także przy przewijaniu.
    const feedBox = el('ol', 'rp-killfeed');
    feedBox.setAttribute('aria-label', 'Killfeed rundy');
    feedBox.setAttribute('aria-live', 'polite');
    mapWrap.appendChild(feedBox);
    const feedEvents = st.events.filter((e) => e.kf && (e.kind === 'kill' || e.kind === 'death' || e.kind === 'other_death'));
    let feedSig = '';
    if (!map) mapWrap.appendChild(el('div', 'rp-nomap', 'Brak radaru dla tej mapy w wwwroot/maps — rysuję same ścieżki.'));

    const side = el('div', 'rp-side');
    const scopeBox = el('div', 'rp-scope-box');
    const scope = el('canvas', 'rp-scope');
    scope.width = 320; scope.height = 320;
    scopeBox.appendChild(scope);
    scopeBox.appendChild(el('div', 'rp-cap', st.hasMouse
      ? `Ruch celownika z myszy, ostatnie ${SCOPE_WINDOW_S} s (stopnie). Czerwone kropki = kliknięcia LPM.`
      : 'Brak logu myszy dla tej rundy — panel celownika jest pusty.'));
    const readout = el('div', 'rp-readout');
    const list = el('ol', 'rp-events');
    side.appendChild(scopeBox);
    side.appendChild(readout);
    side.appendChild(list);
    stage.appendChild(mapWrap);
    stage.appendChild(side);

    const controls = el('div', 'rp-controls');
    const play = el('button', 'btn btn-sm rp-play', '▶ Odtwórz');
    play.type = 'button';
    const range = el('input', 'rp-range');
    range.type = 'range'; range.min = '0'; range.max = String(st.duration); range.step = '0.05'; range.value = '0';
    range.setAttribute('aria-label', 'Czas rundy');
    const time = el('span', 'rp-time');
    const speed = el('button', 'btn btn-sm rp-speed', '1×');
    speed.type = 'button';
    speed.title = 'Prędkość odtwarzania';
    const toggles = el('div', 'rp-toggles');
    const mkToggle = (label, key, title) => {
      const b = el('button', 'btn btn-sm rp-toggle' + (st[key] ? ' on' : ''), label);
      b.type = 'button';
      b.title = title;
      b.addEventListener('click', () => { st[key] = !st[key]; b.classList.toggle('on', st[key]); draw(); });
      toggles.appendChild(b);
    };
    mkToggle('Śledź gracza', 'follow', 'Przybliżenie radaru wokół gracza');
    if (st.hasMouse) mkToggle('Ślad myszy', 'showMouse', 'Kolor ścieżki według prędkości obrotu celownika z logu myszy');
    if (st.nades.length) mkToggle('Granaty', 'showNades', 'Lot rzuconych granatów');
    mkToggle('Inne śmierci', 'showOthers', 'Śmierci pozostałych graczy w tej rundzie');
    controls.append(play, range, time, speed, toggles);

    const strip = el('canvas', 'rp-strip');
    strip.width = 1200; strip.height = 70;
    strip.setAttribute('aria-label', 'Prędkość ruchu myszy w czasie rundy');

    const legend = el('div', 'rp-legend',
      (st.hasMouse ? '<span><i class="rp-grad"></i>prędkość obrotu celownika (wolno → szybko)</span>' : '') +
      '<span><i class="rp-sw" style="background:#bff25a"></i>zabójstwo</span>' +
      '<span><i class="rp-sw" style="background:#ff5d6c"></i>śmierć</span>' +
      '<span><i class="rp-sw" style="background:#ffd54f"></i>strzał</span>' +
      '<span><i class="rp-sw" style="background:#8a998f"></i>inne śmierci</span>' +
      (st.hasTrack ? '' : '<span class="rp-warn">Trasa przybliżona z pozycji strzałów i zabójstw (brak śladu ruchu).</span>'));

    host.append(stage, controls, strip, legend);

    // Event list (shots summarised, everything else listed).
    const shots = st.events.filter((e) => e.kind === 'shot').length;
    const listed = st.events.filter((e) => e.kind !== 'shot');
    if (!listed.length) list.appendChild(el('li', 'rp-ev muted', 'Brak zabójstw ani śmierci w tej rundzie.'));
    for (const e of listed) {
      const li = el('li', 'rp-ev rp-ev-' + e.kind, `<span class="rp-ev-t">${fmt(e.t)}</span>${esc(e.label)}`);
      li.dataset.t = e.t;
      li.tabIndex = 0;
      li.addEventListener('click', () => seek(Math.max(0, e.t - 1.5)));
      li.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') seek(Math.max(0, e.t - 1.5)); });
      list.appendChild(li);
    }
    if (shots) list.appendChild(el('li', 'rp-ev muted', `${shots} strzałów w rundzie (żółte punkty).`));

    const radarUpper = map ? img(map.radar) : null;
    const radarLower = map && map.radarLower ? img(map.radarLower) : null;
    for (const i of [radarUpper, radarLower]) if (i && !i.complete) i.addEventListener('load', () => draw(), { once: true });

    function worldToRadar(x, y) {
      if (!map) return [x / 8 + S / 2, -y / 8 + S / 2];
      return [(x - map.posX) / map.scale, (map.posY - y) / map.scale];
    }

    function view(cur) {
      const b = st.base;
      if (!st.follow || !cur || cur.x === null) return b;
      const size = Math.min(b.w, b.h) / 2.6;
      const [px, py] = worldToRadar(cur.x, cur.y);
      const x = Math.max(b.x, Math.min(b.x + b.w - size, px - size / 2));
      const y = Math.max(b.y, Math.min(b.y + b.h - size, py - size / 2));
      return { x, y, w: size, h: size };
    }

    function seek(t) {
      st.now = Math.max(0, Math.min(st.duration, t));
      draw();
    }

    function draw() {
      const ctx = canvas.getContext('2d');
      const cur = stateAt(st, st.now);
      const v = view(cur);
      const k = S / Math.max(v.w, v.h);
      const ox = v.x + v.w / 2 - S / (2 * k);
      const oy = v.y + v.h / 2 - S / (2 * k);
      const P = (x, y) => { const [rx, ry] = worldToRadar(x, y); return [(rx - ox) * k, (ry - oy) * k]; };

      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.fillStyle = '#0d1410';
      ctx.fillRect(0, 0, S, S);
      const lower = map && radarLower && map.lowerBelow !== null && cur && cur.z !== null && cur.z < map.lowerBelow;
      const radar = lower ? radarLower : radarUpper;
      if (radar && radar.complete && radar.naturalWidth) {
        ctx.globalAlpha = 0.9;
        ctx.drawImage(radar, ox, oy, S / k, S / k, 0, 0, S, S);
        ctx.globalAlpha = 1;
      }
      const unit = Math.max(1, k * 0.9);

      // Callouty mapy (z maps.json, np. Dust II) — tylko na górnym poziomie radaru.
      if (!lower && map && Array.isArray(map.callouts) && map.callouts.length) {
        ctx.save();
        ctx.font = '600 ' + Math.round(Math.min(26, 11 * Math.max(1, k))) + 'px "Barlow Condensed", "Arial Narrow", sans-serif';
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.lineJoin = 'round';
        for (const c of map.callouts) {
          const sx = (c.x - ox) * k;
          const sy = (c.y - oy) * k;
          if (sx < -60 || sy < -20 || sx > S + 60 || sy > S + 20) continue;
          const label = String(c.name).toUpperCase();
          ctx.lineWidth = 3;
          ctx.strokeStyle = 'rgba(8,12,10,0.8)';
          ctx.strokeText(label, sx, sy);
          ctx.fillStyle = 'rgba(236,240,232,0.6)';
          ctx.fillText(label, sx, sy);
        }
        ctx.restore();
      }

      // Grenades.
      if (st.showNades) {
        for (const n of st.nades) {
          if (n.t > st.now || n.pts.length < 2) continue;
          ctx.strokeStyle = NADE_COLORS[n.layer] || '#ccc';
          ctx.lineWidth = 2.2 * unit;
          ctx.setLineDash([6 * unit, 5 * unit]);
          ctx.beginPath();
          let started = false, last = null;
          for (const p of n.pts) {
            if (p[0] > st.now) break;
            const [sx, sy] = P(p[1], p[2]);
            if (!started) { ctx.moveTo(sx, sy); started = true; } else ctx.lineTo(sx, sy);
            last = [sx, sy];
          }
          ctx.stroke();
          ctx.setLineDash([]);
          if (last && n.pts[n.pts.length - 1][0] <= st.now) {
            ctx.fillStyle = NADE_COLORS[n.layer] || '#ccc';
            ctx.beginPath(); ctx.arc(last[0], last[1], 5 * unit, 0, Math.PI * 2); ctx.fill();
          }
        }
      }

      // Path so far (coloured by mouse speed when available).
      const end = cur ? cur.i : -1;
      ctx.lineCap = 'round';
      for (let i = 1; i <= end; i++) {
        const a = i - 1;
        if (st.x[a] === null || st.x[i] === null) continue;
        if (Math.hypot(st.x[i] - st.x[a], st.y[i] - st.y[a]) > (st.hasTrack ? TELEPORT_UNITS : 4000)) continue;
        const age = st.now - st.t[i];
        const alpha = Math.max(0.28, 1 - age / PATH_FADE_S);
        const [x1, y1] = P(st.x[a], st.y[a]);
        const [x2, y2] = P(st.x[i], st.y[i]);
        ctx.globalAlpha = alpha;
        ctx.strokeStyle = st.hasMouse && st.showMouse ? heat(st.speed[i] / st.speedHi) : (st.hasTrack ? '#5bd6ff' : 'rgba(91,214,255,0.7)');
        ctx.lineWidth = (st.hasMouse && st.showMouse ? 2.2 + 3.2 * Math.min(1, st.speed[i] / st.speedHi) : 2.6) * unit;
        if (!st.hasTrack) ctx.setLineDash([4 * unit, 6 * unit]);
        ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
        ctx.setLineDash([]);
        if (st.showMouse && st.clicks[i] > 0) {
          ctx.fillStyle = '#ff5d6c';
          ctx.beginPath(); ctx.arc(x2, y2, 2.6 * unit, 0, Math.PI * 2); ctx.fill();
        }
      }
      ctx.globalAlpha = 1;

      // Events.
      for (const e of st.events) {
        if (e.t > st.now || e.x === null || e.y === null) continue;
        const [sx, sy] = P(e.x, e.y);
        const fresh = st.now - e.t < 1.2;
        if (e.kind === 'shot') {
          ctx.fillStyle = fresh ? '#ffd54f' : 'rgba(255,213,79,0.55)';
          ctx.beginPath(); ctx.arc(sx, sy, (fresh ? 3.2 : 2) * unit, 0, Math.PI * 2); ctx.fill();
        } else if (e.kind === 'kill') {
          if (e.x2 !== null && e.y2 !== null) {
            const [vx, vy] = P(e.x2, e.y2);
            ctx.strokeStyle = 'rgba(191,242,90,0.7)'; ctx.lineWidth = 1.6 * unit;
            ctx.beginPath(); ctx.moveTo(sx, sy); ctx.lineTo(vx, vy); ctx.stroke();
            cross(ctx, vx, vy, 7 * unit, '#bff25a', 3 * unit);
            if (fresh) ring(ctx, vx, vy, 16 * unit, '#bff25a', unit);
          }
        } else if (e.kind === 'death') {
          if (e.x2 !== null && e.y2 !== null) {
            const [ax, ay] = P(e.x2, e.y2);
            ctx.strokeStyle = 'rgba(255,93,108,0.7)'; ctx.lineWidth = 1.6 * unit;
            ctx.beginPath(); ctx.moveTo(ax, ay); ctx.lineTo(sx, sy); ctx.stroke();
            ctx.fillStyle = '#ff5d6c'; ctx.beginPath(); ctx.arc(ax, ay, 4 * unit, 0, Math.PI * 2); ctx.fill();
          }
          cross(ctx, sx, sy, 9 * unit, '#ff5d6c', 3.4 * unit);
          if (fresh) ring(ctx, sx, sy, 18 * unit, '#ff5d6c', unit);
        } else if (e.kind === 'other_death' && st.showOthers) {
          cross(ctx, sx, sy, 5 * unit, 'rgba(195,206,197,0.65)', 2 * unit);
        }
      }

      // Player marker + view direction.
      if (cur && cur.x !== null) {
        const [px, py] = P(cur.x, cur.y);
        const dead = cur.alive === 0;
        if (cur.yaw !== null && !dead) {
          const a = -cur.yaw * Math.PI / 180;
          const len = 70 * unit;
          const g = ctx.createRadialGradient(px, py, 0, px, py, len);
          g.addColorStop(0, 'rgba(238,244,238,0.45)');
          g.addColorStop(1, 'rgba(238,244,238,0)');
          ctx.fillStyle = g;
          ctx.beginPath(); ctx.moveTo(px, py); ctx.arc(px, py, len, a - 0.42, a + 0.42); ctx.closePath(); ctx.fill();
        }
        ctx.fillStyle = dead ? '#8a998f' : '#eef4ee';
        ctx.strokeStyle = '#090e0b';
        ctx.lineWidth = 2 * unit;
        ctx.beginPath(); ctx.arc(px, py, 7 * unit, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
      }

      drawKillfeed();
      drawScope(cur);
      drawStrip();
      updateReadout(cur);
      range.value = String(st.now);
      time.textContent = `${fmt(st.now)} / ${fmt(st.duration)}`;
    }

    function drawKillfeed() {
      // Ostatnie 5 zgonów z ostatnich 5 s czasu rundy; DOM zmieniamy tylko, gdy zmieni się zestaw wierszy.
      const vis = feedEvents.filter((e) => e.t <= st.now && st.now - e.t < 5).slice(-5);
      const sig = vis.map((e) => e.t).join('|');
      if (sig === feedSig) return;
      feedSig = sig;
      const side = (s) => (s === 'CT' ? ' kf-ct' : s === 'T' ? ' kf-t-side' : '');
      const ic = (on, cls, title) => (on ? `<i class="ci ${cls}" title="${title}"></i>` : '');
      feedBox.innerHTML = vis.map((e) => {
        const k = e.kf;
        const weapon = k.weaponSvg
          ? `<img class="kf-weapon" src="${esc(k.weaponSvg)}" alt="${esc(k.weapon)}" title="${esc(k.weapon)}" width="54" height="20">`
          : `<span class="kf-weapon-text">${esc(k.weapon)}</span>`;
        return `<li class="kf-row${k.local ? ' kf-local' : ''}" data-t="${e.t}">` +
          `<span class="kf-name${side(k.attackerSide)}">${esc(k.attacker)}</span>` +
          ic(k.blind, 'ic-dn-blind_kill', 'Oślepiony') + weapon +
          ic(k.noScope, 'ic-dn-noscope', 'No-scope') + ic(k.smoke, 'ic-dn-smoke_kill', 'Przez smoke') +
          ic(k.wallbang, 'ic-dn-penetrate', 'Przez ścianę') + ic(k.headshot, 'ic-dn-icon_headshot', 'Headshot') +
          `<span class="kf-name${side(k.victimSide)}">${esc(k.victim)}</span></li>`;
      }).join('');
    }

    function cross(ctx, x, y, r, color, w) {
      ctx.strokeStyle = color; ctx.lineWidth = w;
      ctx.beginPath(); ctx.moveTo(x - r, y - r); ctx.lineTo(x + r, y + r); ctx.moveTo(x + r, y - r); ctx.lineTo(x - r, y + r); ctx.stroke();
    }

    function ring(ctx, x, y, r, color, unit) {
      ctx.strokeStyle = color; ctx.lineWidth = 2 * unit; ctx.globalAlpha = 0.6;
      ctx.beginPath(); ctx.arc(x, y, r, 0, Math.PI * 2); ctx.stroke(); ctx.globalAlpha = 1;
    }

    function drawScope(cur) {
      const c = scope.getContext('2d');
      const W = scope.width, H = scope.height, cx = W / 2, cy = H / 2;
      c.clearRect(0, 0, W, H);
      c.fillStyle = '#0d1410'; c.fillRect(0, 0, W, H);
      if (!st.hasMouse || !cur) {
        c.fillStyle = '#8a998f'; c.font = '14px system-ui'; c.textAlign = 'center';
        c.fillText('brak danych myszy', cx, cy);
        return;
      }
      const i1 = cur.i;
      const i0 = Math.max(0, lowerBound(st.t, st.now - SCOPE_WINDOW_S));
      let span = 3;
      for (let i = i0; i <= i1; i++) span = Math.max(span, Math.abs(st.cy[i] - st.cy[i1]), Math.abs(st.cp[i] - st.cp[i1]));
      const nice = [3, 5, 10, 20, 45, 90, 180].find((s) => s >= span * 1.1) || 180;
      const pxPerDeg = (W / 2 - 14) / nice;

      c.strokeStyle = 'rgba(255,255,255,0.07)'; c.lineWidth = 1;
      for (const f of [0.5, 1]) { c.beginPath(); c.arc(cx, cy, nice * f * pxPerDeg, 0, Math.PI * 2); c.stroke(); }
      c.beginPath(); c.moveTo(0, cy); c.lineTo(W, cy); c.moveTo(cx, 0); c.lineTo(cx, H); c.stroke();
      c.fillStyle = '#8a998f'; c.font = '11px system-ui'; c.textAlign = 'left';
      c.fillText(`±${nice}°`, 8, 16);

      c.lineCap = 'round';
      for (let i = Math.max(i0 + 1, 1); i <= i1; i++) {
        const u = 1 - (st.now - st.t[i]) / SCOPE_WINDOW_S;
        const x1 = cx + (st.cy[i - 1] - st.cy[i1]) * pxPerDeg, y1 = cy + (st.cp[i - 1] - st.cp[i1]) * pxPerDeg;
        const x2 = cx + (st.cy[i] - st.cy[i1]) * pxPerDeg, y2 = cy + (st.cp[i] - st.cp[i1]) * pxPerDeg;
        c.globalAlpha = Math.max(0.15, u);
        c.strokeStyle = heat(st.speed[i] / st.speedHi);
        c.lineWidth = 2.4;
        c.beginPath(); c.moveTo(x1, y1); c.lineTo(x2, y2); c.stroke();
        if (st.clicks[i] > 0) {
          c.fillStyle = '#ff5d6c';
          c.beginPath(); c.arc(x2, y2, 4, 0, Math.PI * 2); c.fill();
        }
      }
      c.globalAlpha = 1;
      c.strokeStyle = '#eef4ee'; c.lineWidth = 2;
      c.beginPath(); c.moveTo(cx - 9, cy); c.lineTo(cx - 3, cy); c.moveTo(cx + 3, cy); c.lineTo(cx + 9, cy);
      c.moveTo(cx, cy - 9); c.lineTo(cx, cy - 3); c.moveTo(cx, cy + 3); c.lineTo(cx, cy + 9); c.stroke();
    }

    function drawStrip() {
      const c = strip.getContext('2d');
      const W = strip.width, H = strip.height;
      c.clearRect(0, 0, W, H);
      c.fillStyle = '#0d1410'; c.fillRect(0, 0, W, H);
      const X = (t) => (t / st.duration) * W;
      if (st.hasMouse) {
        c.beginPath();
        c.moveTo(0, H);
        for (let i = 0; i < st.t.length; i++) c.lineTo(X(st.t[i]), H - 6 - Math.min(1, st.speed[i] / st.speedHi) * (H - 18));
        c.lineTo(X(st.t[st.t.length - 1]), H);
        c.closePath();
        c.fillStyle = 'rgba(91,214,255,0.22)'; c.fill();
        c.strokeStyle = 'rgba(91,214,255,0.8)'; c.lineWidth = 1.2; c.stroke();
      } else {
        c.fillStyle = '#8a998f'; c.font = '12px system-ui'; c.fillText('Brak logu myszy: wykres prędkości celownika niedostępny', 10, H / 2 + 4);
      }
      for (const e of st.events) {
        if (e.kind === 'other_death' && !st.showOthers) continue;
        const col = { kill: '#bff25a', death: '#ff5d6c', shot: 'rgba(255,213,79,0.6)', other_death: 'rgba(195,206,197,0.5)', bomb: '#f58a3a' }[e.kind] || '#ccc';
        c.fillStyle = col;
        const h = e.kind === 'shot' ? 6 : 14;
        c.fillRect(X(e.t) - (e.kind === 'shot' ? 0.5 : 1.5), 0, e.kind === 'shot' ? 1 : 3, h);
      }
      c.fillStyle = '#eef4ee';
      c.fillRect(X(st.now) - 1, 0, 2, H);
    }

    function updateReadout(cur) {
      const rows = [];
      if (cur && st.hasMouse) rows.push(`<div><span>Obrót celownika</span><b>${Math.round(cur.speed)}°/s</b></div>`);
      if (cur && cur.alive === 0) rows.push('<div><span>Stan</span><b class="fail">nie żyje</b></div>');
      const next = st.events.find((e) => e.kind !== 'shot' && e.t > st.now);
      if (next) rows.push(`<div><span>Następne</span><b>${fmt(next.t)} ${esc(next.label)}</b></div>`);
      readout.innerHTML = rows.join('');
      for (const li of list.querySelectorAll('.rp-ev[data-t]')) {
        const t = parseFloat(li.dataset.t);
        li.classList.toggle('past', t <= st.now);
        li.classList.toggle('now', t <= st.now && st.now - t < 1.5);
      }
    }

    let lastTs = 0;
    function tick(ts) {
      if (!st.playing) return;
      const dt = lastTs ? Math.min(0.1, (ts - lastTs) / 1000) : 0;
      lastTs = ts;
      st.now += dt * SPEEDS[st.speedIdx];
      if (st.now >= st.duration) { st.now = st.duration; setPlaying(false); }
      draw();
      if (st.playing) st.raf = requestAnimationFrame(tick);
    }

    function setPlaying(on) {
      st.playing = on;
      play.textContent = on ? '❚❚ Pauza' : '▶ Odtwórz';
      if (on) {
        if (st.now >= st.duration) st.now = 0;
        lastTs = 0;
        st.raf = requestAnimationFrame(tick);
      } else if (st.raf) {
        cancelAnimationFrame(st.raf);
      }
    }

    play.addEventListener('click', () => setPlaying(!st.playing));
    range.addEventListener('input', () => seek(parseFloat(range.value)));
    speed.addEventListener('click', () => {
      st.speedIdx = (st.speedIdx + 1) % SPEEDS.length;
      speed.textContent = SPEEDS[st.speedIdx] + '×';
    });
    const stripSeek = (ev) => {
      const r = strip.getBoundingClientRect();
      seek(((ev.clientX - r.left) / r.width) * st.duration);
    };
    strip.addEventListener('pointerdown', (ev) => { stripSeek(ev); strip.setPointerCapture(ev.pointerId); });
    strip.addEventListener('pointermove', (ev) => { if (ev.buttons) stripSeek(ev); });
    host.tabIndex = 0;
    // Skróty klawiszowe: obsługuje je globalny nasłuch na dole pliku (działa, gdy replay jest widoczny,
    // nie tylko po kliknięciu w niego). Tu tylko akcje, które ten nasłuch wywołuje.
    const setSpeed = (idx) => {
      st.speedIdx = Math.max(0, Math.min(SPEEDS.length - 1, idx));
      speed.textContent = SPEEDS[st.speedIdx] + '×';
      flash(speed.textContent);
    };
    const keysBtn = el('button', 'btn btn-sm rp-keys-btn', '⌨');
    keysBtn.type = 'button';
    keysBtn.title = 'Skróty klawiszowe (?)';
    keysBtn.setAttribute('aria-label', 'Pokaż skróty klawiszowe');
    const help = el('div', 'rp-help', KEY_HELP.map(([k, d]) => `<span><kbd>${k}</kbd>${d}</span>`).join(''));
    help.hidden = true;
    keysBtn.addEventListener('click', () => { help.hidden = !help.hidden; });
    controls.appendChild(keysBtn);
    host.insertBefore(help, strip);
    const osd = el('div', 'rp-osd');
    mapWrap.appendChild(osd);
    let osdTimer = 0;
    function flash(text) {
      osd.textContent = text;
      osd.classList.add('on');
      clearTimeout(osdTimer);
      osdTimer = setTimeout(() => osd.classList.remove('on'), 700);
    }
    st.keys = {
      toggle: () => { setPlaying(!st.playing); flash(st.playing ? '▶' : '❚❚'); },
      seekBy: (d) => { seek(Math.max(0, Math.min(st.duration, st.now + d))); flash((d > 0 ? '+' : '−') + Math.abs(d) + ' s'); },
      seekTo: (t) => { seek(Math.max(0, Math.min(st.duration, t))); flash(fmt(st.now)); },
      fraction: (f) => { seek(st.duration * f); flash(fmt(st.now)); },
      faster: () => setSpeed(st.speedIdx + 1),
      slower: () => setSpeed(st.speedIdx - 1),
      help: () => { help.hidden = !help.hidden; },
      toggleFollow: () => { const b = toggles.querySelector('.rp-toggle'); if (b) b.click(); },
      host
    };

    st.stop = () => setPlaying(false);
    draw();
    return st;
  }

  function mount(host, data) {
    if (!host) return;
    unmount(host);
    host._replay = build(host, data || {});
  }

  function unmount(host) {
    if (host && host._replay) {
      host._replay.stop();
      host.innerHTML = '';
      delete host._replay;
    }
  }

  // Globalne skróty: działają, gdy replay jest choć w części widoczny na ekranie, a fokus nie jest w polu tekstowym.
  function activeReplay() {
    const hosts = Array.from(document.querySelectorAll('.replay')).filter((h) => h._replay && h._replay.keys);
    let best = null, bestVis = 0;
    for (const h of hosts) {
      if (h.contains(document.activeElement)) return h._replay;
      const r = h.getBoundingClientRect();
      const vis = Math.max(0, Math.min(r.bottom, window.innerHeight) - Math.max(r.top, 0));
      if (vis > bestVis) { bestVis = vis; best = h._replay; }
    }
    return bestVis >= 120 ? best : null;
  }

  function stepRound(dir) {
    const sel = document.getElementById('replayRound');
    if (!sel) return;
    const i = sel.selectedIndex + dir;
    if (i < 0 || i >= sel.options.length) return;
    sel.selectedIndex = i;
    sel.dispatchEvent(new Event('change', { bubbles: true }));
  }

  document.addEventListener('keydown', (ev) => {
    if (ev.ctrlKey || ev.altKey || ev.metaKey || ev.defaultPrevented) return;
    const t = ev.target;
    if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
    // Spacja na przycisku ma go „kliknąć” — z wyjątkiem przycisków samego replaya.
    if (ev.key === ' ' && t && t.tagName === 'BUTTON' && !t.closest('.replay')) return;
    const rp = activeReplay();
    if (!rp) return;
    const k = rp.keys;
    let handled = true;
    switch (ev.key) {
      case ' ': case 'k': case 'K': k.toggle(); break;
      case 'ArrowRight': k.seekBy(ev.shiftKey ? 10 : 2); break;
      case 'ArrowLeft': k.seekBy(ev.shiftKey ? -10 : -2); break;
      case '.': k.seekBy(0.25); break;
      case ',': k.seekBy(-0.25); break;
      case 'Home': k.seekTo(0); break;
      case 'End': k.seekTo(Number.MAX_VALUE); break;
      case '+': case '=': k.faster(); break;
      case '-': case '_': k.slower(); break;
      case ']': stepRound(1); break;
      case '[': stepRound(-1); break;
      case 'f': case 'F': k.toggleFollow(); break;
      case '?': k.help(); break;
      default:
        if (/^[0-9]$/.test(ev.key)) k.fraction(parseInt(ev.key, 10) / 10);
        else handled = false;
    }
    if (handled) ev.preventDefault();
  });

  // Zakładki dashboardu (panel-ux.js): replay schowany w nieaktywnej zakładce nie gra dalej w tle.
  window.addEventListener('aimdna:tab', () => {
    document.querySelectorAll('.replay').forEach((h) => {
      if (h._replay && !h.getClientRects().length) h._replay.stop();
    });
  });

  window.AimDnaReplay = { mount, unmount };
})();
