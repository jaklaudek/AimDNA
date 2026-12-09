(() => {
  'use strict';

  const tip = document.createElement('div');
  tip.className = 'tt';
  tip.setAttribute('role', 'tooltip');
  document.body.appendChild(tip);

  let activeEl = null;
  let mx = 0;
  let my = 0;
  let frame = 0;
  let visible = false;

  function place() {
    frame = 0;
    if (!visible) return;
    const w = tip.offsetWidth;
    const h = tip.offsetHeight;
    const vw = document.documentElement.clientWidth;
    const vh = document.documentElement.clientHeight;
    let x = mx + 18;
    let y = my + 20;
    if (x + w > vw - 8) x = mx - w - 18;
    if (y + h > vh - 8) y = my - h - 14;
    x = Math.max(8, Math.min(x, vw - w - 8));
    y = Math.max(8, Math.min(y, vh - h - 8));
    tip.style.transform = 'translate3d(' + Math.round(x) + 'px,' + Math.round(y) + 'px,0)';
  }

  function schedule() {
    if (!frame) frame = requestAnimationFrame(place);
  }

  function showHtml(html) {
    tip.innerHTML = html;
    visible = true;
    tip.classList.add('on');
    place();
  }

  function hideTip() {
    visible = false;
    activeEl = null;
    tip.classList.remove('on');
  }

  function sourceFor(el) {
    const id = el.getAttribute('data-tt');
    const src = id ? document.getElementById(id) : el.querySelector(':scope > .tt-src');
    return src ? src.innerHTML : '';
  }

  function setDim(index) {
    document.querySelectorAll('.is-hover[data-dim]').forEach((n) => n.classList.remove('is-hover'));
    if (index !== null) {
      document.querySelectorAll('[data-dim="' + index + '"]').forEach((n) => n.classList.add('is-hover'));
    }
  }

  document.addEventListener('mouseover', (e) => {
    if (e.target.closest && e.target.closest('[data-tt-custom]')) return;
    const el = e.target.closest ? e.target.closest('[data-tt]') : null;
    if (el === activeEl) return;
    activeEl = el;
    const dimEl = e.target.closest ? e.target.closest('[data-dim]') : null;
    setDim(dimEl ? dimEl.getAttribute('data-dim') : null);
    if (!el) {
      hideTip();
      return;
    }
    mx = e.clientX;
    my = e.clientY;
    const html = sourceFor(el);
    if (html) showHtml(html);
    else hideTip();
  });

  document.addEventListener('mousemove', (e) => {
    mx = e.clientX;
    my = e.clientY;
    if (visible) schedule();
  }, { passive: true });

  document.addEventListener('mouseleave', () => {
    hideTip();
    setDim(null);
  });
  window.addEventListener('blur', hideTip);
  window.addEventListener('scroll', hideTip, { passive: true });

  // ---------------------------------------------------------------- heatmap

  const SIZE = 1024;
  const KIND = {
    kill: { color: '#bff25a', label: 'Zabójstwo' },
    death: { color: '#ff5d6c', label: 'Śmierć' },
    target: { color: '#f58a3a', label: 'Trafiony przeciwnik' },
    flash: { color: '#7eb6ff', label: 'Flash', stroke: 'rgba(126,182,255,0.85)' },
    smoke: { color: '#c5c9d0', label: 'Smoke', stroke: 'rgba(197,201,208,0.8)' },
    he: { color: '#bff25a', label: 'HE', stroke: 'rgba(191,242,90,0.85)' },
    molotov: { color: '#f58a3a', label: 'Molotov', stroke: 'rgba(245,138,58,0.9)' }
  };
  const lut = (() => {
    const c = document.createElement('canvas');
    c.width = 256;
    c.height = 1;
    const g = c.getContext('2d');
    const grad = g.createLinearGradient(0, 0, 256, 0);
    grad.addColorStop(0, 'rgba(120,90,255,0)');
    grad.addColorStop(0.2, 'rgba(120,90,255,0.55)');
    grad.addColorStop(0.55, 'rgba(245,138,58,0.85)');
    grad.addColorStop(1, 'rgba(233,255,122,1)');
    g.fillStyle = grad;
    g.fillRect(0, 0, 256, 1);
    return g.getImageData(0, 0, 256, 1).data;
  })();

  function parseJsonAttr(el, name) {
    try {
      return JSON.parse(el.getAttribute(name) || '[]');
    } catch (err) {
      return [];
    }
  }

  function parseCropAttr(el) {
    const raw = (el.getAttribute('data-wingman-crop') || '').trim();
    if (!raw) return null;
    const parts = raw.split(',').map((v) => parseFloat(v));
    if (parts.length < 4 || parts.some((n) => Number.isNaN(n))) return null;
    const [x, y, w, h] = parts;
    if (!(w > 1) || !(h > 1)) return null;
    return { x, y, w, h };
  }

  function heatmapRaw(el) {
    return (el.getAttribute('data-points') || '') + '|' +
      (el.getAttribute('data-trajectories') || '') + '|' +
      (el.getAttribute('data-flashes') || '') + '|' +
      (el.getAttribute('data-wingman-crop') || '') + '|' +
      (el.getAttribute('data-game-mode') || '') + '|' +
      (el.getAttribute('data-radar') || '') + '|' +
      (el.getAttribute('data-radar-lower') || '');
  }

  function applyRadarCrop(el, crop) {
    const radar = el.querySelector('.hm-radar');
    const stage = el.querySelector('.hm-stage');
    const clip = el.querySelector('.hm-radar-clip');
    if (!radar || !stage) return;
    if (!crop) {
      stage.classList.remove('hm-stage-wingman');
      stage.style.overflow = '';
      if (clip) clip.style.overflow = '';
      radar.style.width = '';
      radar.style.height = '';
      radar.style.left = '';
      radar.style.top = '';
      return;
    }
    stage.classList.add('hm-stage-wingman');
    // Hard clip: stage + .hm-radar-clip — highlight markers must not unlock overflow.
    stage.style.overflow = 'hidden';
    if (clip) clip.style.overflow = 'hidden';
    // Uniform cover scale — same math as worldToStage (markers stay locked to radar).
    const cover = cropCover(crop);
    const { ox, oy } = cropOrigin(crop, cover);
    const disp = cover * 100; // 1024px source → stage %
    radar.style.width = disp + '%';
    radar.style.height = disp + '%';
    radar.style.left = (-ox / SIZE * 100) + '%';
    radar.style.top = (-oy / SIZE * 100) + '%';
  }

  function initHeatmap(el) {
    const points = parseJsonAttr(el, 'data-points');
    const trajectories = parseJsonAttr(el, 'data-trajectories');
    const flashes = parseJsonAttr(el, 'data-flashes');
    const prev = el._hm;
    const crop = parseCropAttr(el);
    const st = {
      raw: heatmapRaw(el),
      points,
      trajectories,
      flashes,
      layers: prev ? prev.layers : new Set(['kill', 'death', 'shot', 'flash', 'smoke', 'he', 'molotov']),
      callouts: parseJsonAttr(el, 'data-callouts'),
      round: prev ? prev.round : 0,
      level: prev ? prev.level : 0,
      posX: parseFloat(el.getAttribute('data-pos-x')),
      posY: parseFloat(el.getAttribute('data-pos-y')),
      scale: parseFloat(el.getAttribute('data-scale')),
      lowerBelow: el.hasAttribute('data-lower-below') ? parseFloat(el.getAttribute('data-lower-below')) : null,
      crop,
      markers: [],
      lastMarker: null,
      highlight: prev ? prev.highlight : null
    };
    el._hm = st;
    applyRadarCrop(el, crop);
    syncControls(el);
    draw(el);
    renderHighlight(el);
  }

  function syncControls(el) {
    const st = el._hm;
    el.querySelectorAll('.hm-layer').forEach((b) => {
      b.classList.toggle('on', st.layers.has(b.getAttribute('data-layer')));
    });
    el.querySelectorAll('.hm-level').forEach((b) => {
      b.classList.toggle('on', parseInt(b.getAttribute('data-level'), 10) === st.level);
    });
    const radar = el.querySelector('.hm-radar');
    if (radar) {
      const next = st.level === 1 ? el.getAttribute('data-radar-lower') : el.getAttribute('data-radar');
      if (next && radar.getAttribute('src') !== next) radar.setAttribute('src', next);
    }
  }

  function inScope(st, p) {
    if (st.round && p.r !== st.round) return false;
    if (st.lowerBelow !== null && st.level !== undefined) {
      const lower = p.z < st.lowerBelow;
      if ((st.level === 1) !== lower) return false;
    }
    return true;
  }

  function pathInScope(st, path) {
    if (st.round && path.r !== st.round) return false;
    if (!path.p || path.p.length < 2) return false;
    if (st.lowerBelow === null || st.level === undefined) return true;
    const midZ = path.p.reduce((s, pt) => s + pt.z, 0) / path.p.length;
    const lower = midZ < st.lowerBelow;
    return (st.level === 1) === lower;
  }

  function drawPolyline(ctx, st, path) {
    const style = KIND[path.k] || KIND.he;
    ctx.beginPath();
    ctx.lineWidth = 2.5;
    ctx.strokeStyle = style.stroke || style.color;
    ctx.lineJoin = 'round';
    ctx.lineCap = 'round';
    path.p.forEach((pt, i) => {
      const [x, y] = worldToStage(st, pt.x, pt.y);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    });
    ctx.stroke();
    const last = path.p[path.p.length - 1];
    const [lx, ly] = worldToStage(st, last.x, last.y);
    ctx.beginPath();
    ctx.fillStyle = style.color;
    ctx.arc(lx, ly, 4.5, 0, Math.PI * 2);
    ctx.fill();
    return { x: lx, y: ly, p: { k: path.k, t: path.t } };
  }

  function drawFlashMarker(ctx, st, f) {
    const [x, y] = worldToStage(st, f.x, f.y);
    const hit = !!f.hit;
    ctx.beginPath();
    ctx.fillStyle = hit ? 'rgba(126,182,255,0.55)' : 'rgba(255,93,108,0.35)';
    ctx.strokeStyle = hit ? '#7eb6ff' : '#ff5d6c';
    ctx.lineWidth = 2;
    ctx.arc(x, y, hit ? 11 : 8, 0, Math.PI * 2);
    ctx.fill();
    ctx.stroke();
    if (hit && f.enemies > 0) {
      ctx.fillStyle = '#0b110e';
      ctx.font = '700 11px ui-sans-serif, system-ui, sans-serif';
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillText(String(f.enemies), x, y + 0.5);
    }
    return { x, y, p: { k: 'flash', t: f.t } };
  }

  function draw(el) {
    const st = el._hm;
    const cv = el.querySelector('.hm-canvas');
    if (!cv || !st) return;
    const ctx = cv.getContext('2d');
    ctx.clearRect(0, 0, SIZE, SIZE);
    const px = (p) => worldToStage(st, p.x, p.y);
    const pts = st.points.filter((p) => inScope(st, p));
    const counts = { kill: 0, death: 0, shot: 0, flash: 0, smoke: 0, he: 0, molotov: 0 };
    for (const p of pts) if (p.k in counts) counts[p.k]++;
    const paths = (st.trajectories || []).filter((t) => st.layers.has(t.k) && pathInScope(st, t));
    for (const t of paths) if (t.k in counts) counts[t.k]++;
    const flashes = (st.flashes || []).filter((f) => st.layers.has('flash') && inScope(st, f));
    const info = el.querySelector('.hm-count');
    if (info) {
      info.textContent = (st.round ? 'Runda ' + st.round : 'Wszystkie rundy') + ' · zabójstwa: ' + counts.kill +
        ' · śmierci: ' + counts.death + ' · strzały: ' + counts.shot +
        ' · nades: F' + counts.flash + '/S' + counts.smoke + '/HE' + counts.he + '/M' + counts.molotov +
        (flashes.length ? ' · flash bangi: ' + flashes.length : '');
    }

    if (st.layers.has('shot')) {
      const off = document.createElement('canvas');
      off.width = SIZE;
      off.height = SIZE;
      const og = off.getContext('2d');
      const r = 26;
      for (const p of pts) {
        if (p.k !== 'shot') continue;
        const [x, y] = px(p);
        const g = og.createRadialGradient(x, y, 0, x, y, r);
        g.addColorStop(0, 'rgba(0,0,0,0.2)');
        g.addColorStop(1, 'rgba(0,0,0,0)');
        og.fillStyle = g;
        og.fillRect(x - r, y - r, r * 2, r * 2);
      }
      const img = og.getImageData(0, 0, SIZE, SIZE);
      const d = img.data;
      let max = 0;
      for (let i = 3; i < d.length; i += 4) if (d[i] > max) max = d[i];
      if (max > 0) {
        const k = 255 / max;
        for (let i = 0; i < d.length; i += 4) {
          const a = d[i + 3];
          if (!a) continue;
          const idx = Math.min(255, Math.round(a * k)) * 4;
          d[i] = lut[idx];
          d[i + 1] = lut[idx + 1];
          d[i + 2] = lut[idx + 2];
          d[i + 3] = Math.round(lut[idx + 3] * 0.9);
        }
        og.putImageData(img, 0, 0);
        ctx.drawImage(off, 0, 0);
      }
    }

    // Callouty (np. Dust II) pod znacznikami: tylko górny poziom, przeliczone tym samym przycięciem co radar.
    if (st.layers.has('callouts') && st.callouts && st.callouts.length && !st.level) {
      drawCallouts(ctx, st);
    }

    st.markers = [];
    for (const path of paths) {
      st.markers.push(drawPolyline(ctx, st, path));
    }
    for (const f of flashes) {
      st.markers.push(drawFlashMarker(ctx, st, f));
    }
    for (const kind of ['target', 'death', 'kill']) {
      if (!st.layers.has(kind)) continue;
      for (const p of pts) {
        if (p.k !== kind) continue;
        const [x, y] = px(p);
        st.markers.push({ x, y, p });
        marker(ctx, kind, x, y);
      }
    }
  }

  // Nazwa miejsca (callout) dla punktu: najbliższy callout mapy w pikselach radaru, o ile leży w promieniu ~120 px.
  function calloutAt(st, p) {
    if (!st.callouts || !st.callouts.length || !p || !isFinite(p.x) || st.level) return null;
    const rx = (p.x - st.posX) / st.scale;
    const ry = (st.posY - p.y) / st.scale;
    let best = null;
    let bestD = 120 * 120;
    for (const c of st.callouts) {
      const d = (c[1] - rx) * (c[1] - rx) + (c[2] - ry) * (c[2] - ry);
      if (d < bestD) { bestD = d; best = c[0]; }
    }
    return best;
  }

  function drawCallouts(ctx, st) {
    const cover = st.crop ? cropCover(st.crop) : 1;
    const o = st.crop ? cropOrigin(st.crop, cover) : { ox: 0, oy: 0 };
    ctx.save();
    ctx.font = '600 ' + Math.round(17 * Math.min(1.6, cover)) + 'px "Barlow Condensed", "Arial Narrow", sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.lineJoin = 'round';
    for (const c of st.callouts) {
      const x = c[1] * cover - o.ox;
      const y = c[2] * cover - o.oy;
      if (x < -40 || y < -20 || x > SIZE + 40 || y > SIZE + 20) continue;
      const label = String(c[0]).toUpperCase();
      ctx.lineWidth = 4;
      ctx.strokeStyle = 'rgba(8,12,10,0.85)';
      ctx.strokeText(label, x, y);
      ctx.fillStyle = 'rgba(236,240,232,0.78)';
      ctx.fillText(label, x, y);
    }
    ctx.restore();
  }

  function marker(ctx, kind, x, y) {
    ctx.lineWidth = 3;
    ctx.strokeStyle = 'rgba(8,12,10,0.9)';
    ctx.fillStyle = KIND[kind].color;
    ctx.beginPath();
    if (kind === 'kill') {
      ctx.arc(x, y, 9, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
    } else if (kind === 'death') {
      ctx.moveTo(x - 8, y - 8);
      ctx.lineTo(x + 8, y + 8);
      ctx.moveTo(x + 8, y - 8);
      ctx.lineTo(x - 8, y + 8);
      ctx.lineWidth = 7;
      ctx.strokeStyle = 'rgba(8,12,10,0.9)';
      ctx.stroke();
      ctx.lineWidth = 3.5;
      ctx.strokeStyle = KIND.death.color;
      ctx.stroke();
    } else {
      ctx.moveTo(x, y - 8);
      ctx.lineTo(x + 8, y);
      ctx.lineTo(x, y + 8);
      ctx.lineTo(x - 8, y);
      ctx.closePath();
      ctx.fill();
      ctx.stroke();
    }
  }

  function esc(s) {
    return String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  }

  function cropCover(crop) {
    return Math.max(SIZE / crop.w, SIZE / crop.h);
  }

  function cropOrigin(crop, cover) {
    return {
      ox: (crop.x + crop.w / 2) * cover - SIZE / 2,
      oy: (crop.y + crop.h / 2) * cover - SIZE / 2
    };
  }

  function worldToStage(st, x, y) {
    let px = (x - st.posX) / st.scale;
    let py = (st.posY - y) / st.scale;
    if (st.crop) {
      const cover = cropCover(st.crop);
      const { ox, oy } = cropOrigin(st.crop, cover);
      px = px * cover - ox;
      py = py * cover - oy;
    }
    return [px, py];
  }

  function clearHighlight(el) {
    if (!el || !el._hm) return;
    el._hm.highlight = null;
    const stage = el.querySelector('.hm-stage');
    if (stage) stage.querySelectorAll('.hm-hl-killer, .hm-hl-victim').forEach((n) => n.remove());
    document.querySelectorAll('.ev-clickable.is-hl').forEach((n) => n.classList.remove('is-hl'));
  }

  function renderHighlight(el) {
    const st = el && el._hm;
    const stage = el && el.querySelector('.hm-stage');
    if (!st || !stage) return;
    stage.querySelectorAll('.hm-hl-killer, .hm-hl-victim').forEach((n) => n.remove());
    if (!st.highlight) return;
    const hl = st.highlight;
    const place = (cls, label, wx, wy) => {
      if (wx == null || wy == null || Number.isNaN(wx) || Number.isNaN(wy)) return;
      const [sx, sy] = worldToStage(st, wx, wy);
      const node = document.createElement('div');
      node.className = cls;
      node.style.left = ((sx / SIZE) * 100) + '%';
      node.style.top = ((sy / SIZE) * 100) + '%';
      const lab = document.createElement('span');
      lab.className = 'hm-hl-label';
      lab.textContent = label;
      node.appendChild(lab);
      stage.appendChild(node);
    };
    place('hm-hl-killer', 'Zabójca', hl.kx, hl.ky);
    place('hm-hl-victim', 'Ofiara', hl.vx, hl.vy);
  }

  function highlightFromTimeline(ev) {
    const root = document.querySelector('.heatmap');
    if (!root || !root._hm) return;
    const round = parseInt(ev.getAttribute('data-hl-round'), 10) || 0;
    const kx = parseFloat(ev.getAttribute('data-hl-kx'));
    const ky = parseFloat(ev.getAttribute('data-hl-ky'));
    const kz = parseFloat(ev.getAttribute('data-hl-kz'));
    const vx = parseFloat(ev.getAttribute('data-hl-vx'));
    const vy = parseFloat(ev.getAttribute('data-hl-vy'));
    const vz = parseFloat(ev.getAttribute('data-hl-vz'));
    if (Number.isNaN(kx) || Number.isNaN(ky) || Number.isNaN(vx) || Number.isNaN(vy)) return;

    document.querySelectorAll('.ev-clickable.is-hl').forEach((n) => n.classList.remove('is-hl'));
    ev.classList.add('is-hl');

    if (round) {
      root._hm.round = round;
      const sel = document.querySelector('.hm-round');
      if (sel) sel.value = String(round);
    }
    if (root._hm.lowerBelow !== null) {
      const z = Number.isNaN(kz) ? 0 : kz;
      root._hm.level = z < root._hm.lowerBelow ? 1 : 0;
    }
    root._hm.highlight = { kx, ky, vx, vy };
    // Re-assert crop clip before markers; highlight must not unlock overflow on Wingman.
    applyRadarCrop(root, root._hm.crop);
    syncControls(root);
    draw(root);
    renderHighlight(root);
    const card = root.closest('.map-card');
    // Mapa jest w zakładce Celowanie, oś czasu w Rundach: przełącz zakładkę (z przyciskiem „← Rundy”).
    if (card && window.AimDnaPanel && window.AimDnaPanel.reveal) window.AimDnaPanel.reveal(card, ev);
    if (card) card.scrollIntoView({ behavior: 'smooth', block: 'center' });
  }

  document.addEventListener('click', (e) => {
    const timelineEv = e.target.closest ? e.target.closest('.ev-clickable[data-hl-kx]') : null;
    if (timelineEv) {
      e.preventDefault();
      highlightFromTimeline(timelineEv);
      return;
    }

    const root = e.target.closest ? e.target.closest('.heatmap') : null;
    if (!root || !root._hm) return;
    const layer = e.target.closest('.hm-layer');
    const level = e.target.closest('.hm-level');
    if (layer) {
      const k = layer.getAttribute('data-layer');
      if (root._hm.layers.has(k)) root._hm.layers.delete(k);
      else root._hm.layers.add(k);
    } else if (level) {
      root._hm.level = parseInt(level.getAttribute('data-level'), 10);
    } else {
      return;
    }
    clearHighlight(root);
    syncControls(root);
    draw(root);
  });

  document.addEventListener('change', (e) => {
    const sel = e.target;
    if (!sel.matches || !sel.matches('.hm-round')) return;
    // The select lives in the card header, outside the .heatmap element it controls.
    const root = (sel.closest('.map-card') || document).querySelector('.heatmap');
    if (!root || !root._hm) return;
    root._hm.round = parseInt(sel.value, 10) || 0;
    clearHighlight(root);
    draw(root);
  });

  document.addEventListener('mousemove', (e) => {
    const cv = e.target.closest ? e.target.closest('.hm-canvas') : null;
    if (!cv) return;
    const root = cv.closest('.heatmap');
    const st = root && root._hm;
    if (!st) return;
    const rect = cv.getBoundingClientRect();
    const sx = ((e.clientX - rect.left) * SIZE) / rect.width;
    const sy = ((e.clientY - rect.top) * SIZE) / rect.height;
    let best = null;
    let bestD = 14 * 14;
    for (const m of st.markers) {
      const d = (m.x - sx) * (m.x - sx) + (m.y - sy) * (m.y - sy);
      if (d < bestD) {
        bestD = d;
        best = m;
      }
    }
    if (best === st.lastMarker) return;
    st.lastMarker = best;
    if (!best) {
      hideTip();
      return;
    }
    mx = e.clientX;
    my = e.clientY;
    const meta = KIND[best.p.k] || { color: '#fff', label: best.p.k };
    const place = calloutAt(st, best.p);
    showHtml('<div class="tt-title"><span class="tt-dot" style="background:' + meta.color + '"></span>' +
      esc(meta.label) + (place ? ' <span class="tt-callout">' + esc(place) + '</span>' : '') +
      '</div><div class="tt-text">' + esc(best.p.t || '') + '</div>');
  }, { passive: true });

  document.addEventListener('mouseout', (e) => {
    if (e.target.closest && e.target.closest('.hm-canvas')) {
      const root = e.target.closest('.heatmap');
      if (root && root._hm) root._hm.lastMarker = null;
      hideTip();
    }
  });

  let scanQueued = false;
  function scan() {
    scanQueued = false;
    document.querySelectorAll('.heatmap').forEach((el) => {
      // Same fingerprint as initHeatmap — highlight DOM inserts must NOT re-init
      // (that used to fight wingmanCrop styles every frame).
      const raw = heatmapRaw(el);
      if (!el._hm || el._hm.raw !== raw) initHeatmap(el);
    });
  }

  function queueScan() {
    if (scanQueued) return;
    scanQueued = true;
    requestAnimationFrame(scan);
  }

  // Skan tylko wtedy, gdy mutacja może dotyczyć heatmapy. Wcześniej każdy tooltip (innerHTML w .tt), klatka
  // odtwarzacza czy licznik odpalały skan, a ten sklejał wielokilobajtowe atrybuty data-points/… każdej heatmapy
  // — przy ruchu myszą nad mapą to były setki KB napisów na klatkę (lagi).
  function touchesHeatmap(node) {
    return node.nodeType === 1 && (node.classList.contains('heatmap') || !!node.querySelector('.heatmap'));
  }

  function relevant(records) {
    for (const r of records) {
      const t = r.target;
      if (r.type === 'attributes') {
        if (t.classList && t.classList.contains('heatmap')) return true;
        continue;
      }
      if (t.nodeType === 1 && t.closest('.tt, .replay, .dash-nav, .hm-stage')) continue;
      for (const n of r.addedNodes) if (touchesHeatmap(n)) return true;
      for (const n of r.removedNodes) if (touchesHeatmap(n)) return true;
    }
    return false;
  }

  new MutationObserver((records) => { if (relevant(records)) queueScan(); }).observe(document.body, {
    childList: true,
    subtree: true,
    attributes: true,
    attributeFilter: ['data-points', 'data-trajectories', 'data-flashes', 'data-wingman-crop', 'data-game-mode']
  });
  queueScan();
})();

// Phone-style press-and-drag horizontal scrolling for any ".drag-scroll" row (round chips, pro
// crosshair names, …). Delegated at the document so it keeps working across Blazor re-renders.
(() => {
  'use strict';

  let dragEl = null;
  let startX = 0;
  let startScroll = 0;
  let dragged = false;
  const THRESHOLD = 6;

  document.addEventListener('pointerdown', (e) => {
    const el = e.target.closest('.drag-scroll');
    if (!el || e.button !== 0) return;
    dragEl = el;
    startX = e.clientX;
    startScroll = el.scrollLeft;
    dragged = false;
  });

  document.addEventListener('pointermove', (e) => {
    if (!dragEl) return;
    const dx = e.clientX - startX;
    if (!dragged && Math.abs(dx) > THRESHOLD) {
      dragged = true;
      dragEl.classList.add('dragging');
    }

    if (dragged) {
      dragEl.scrollLeft = startScroll - dx;
    }
  });

  function endDrag() {
    if (dragEl) dragEl.classList.remove('dragging');
    dragEl = null;
  }

  document.addEventListener('pointerup', endDrag);
  document.addEventListener('pointercancel', endDrag);

  // A drag that ends on a button underneath shouldn't also "click" it — swallow that one click,
  // in the capture phase so it never reaches Blazor's own click handling.
  document.addEventListener('click', (e) => {
    if (dragged && e.target.closest('.drag-scroll')) {
      e.stopPropagation();
      e.preventDefault();
    }

    dragged = false;
  }, true);
})();
