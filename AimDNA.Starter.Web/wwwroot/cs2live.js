// AimDNA — lekkie „żywe” detale CS2: przejście slide między zakładkami i dynamiczny favicon.
// Wszystko obserwuje tylko bezpośrednie dzieci .app-frame (bez subtree), więc nie reaguje na każdy render Blazora.
(() => {
  'use strict';

  const reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  // ------------------------------------------------------------------ slide między zakładkami
  // Kierunek z kolejności linków w pasku (Dashboard → Mecze → Cele → Raport → Ustawienia): dalej = wjazd z prawej.
  let lastIndex = null;
  let lastTopbar = null;
  let slideTimer = 0;

  function activeIndex() {
    const links = Array.from(document.querySelectorAll('.topbar .nav-link'));
    return links.findIndex((a) => a.classList.contains('nav-link-active'));
  }

  function slide(frame, dir) {
    if (reduceMotion) return;
    frame.classList.remove('page-in-left', 'page-in-right', 'page-in-fade');
    void frame.offsetWidth; // restart animacji przy szybkim przełączaniu
    frame.classList.add(dir > 0 ? 'page-in-right' : dir < 0 ? 'page-in-left' : 'page-in-fade');
    clearTimeout(slideTimer);
    slideTimer = setTimeout(() => frame.classList.remove('page-in-left', 'page-in-right', 'page-in-fade'), 420);
  }

  function onPageMaybeChanged(frame) {
    const topbar = frame.querySelector(':scope > .topbar');
    const idx = activeIndex();
    if (topbar === lastTopbar && idx === lastIndex) return;
    const first = lastTopbar === null && lastIndex === null;
    const prev = lastIndex;
    lastTopbar = topbar;
    lastIndex = idx;
    if (!first) {
      slide(frame, idx >= 0 && prev !== null && prev >= 0 ? Math.sign(idx - prev) : 0);
    }
    updateFavicon(frame);
  }

  // ------------------------------------------------------------------ dynamiczny favicon
  // Strona oznacza element [data-favicon]: data-fav-icon = herb oglądanej mapy, data-fav-sync = trwa import/synchronizacja
  // (mała zielona kropka). Bez mapy — znak marki (celownik).
  let favLink = null;
  let favKey = '';
  let favTarget = null;
  const favObserver = new MutationObserver(() => updateFavicon(document.querySelector('.app-frame')));
  const icons = new Map(); // url -> HTMLImageElement (załadowany) | null (błąd)

  function updateFavicon(frame) {
    const el = frame?.querySelector(':scope > [data-favicon]') || null;
    if (el !== favTarget) {
      favObserver.disconnect();
      favTarget = el;
      if (el) favObserver.observe(el, { attributes: true, attributeFilter: ['data-fav-icon', 'data-fav-sync'] });
    }
    const icon = el?.getAttribute('data-fav-icon') || '';
    const sync = el?.getAttribute('data-fav-sync') === '1';
    const key = icon + '|' + sync;
    if (key === favKey) return;
    favKey = key;
    if (icon && !icons.has(icon)) {
      const img = new Image();
      img.onload = () => { icons.set(icon, img); favKey = ''; updateFavicon(document.querySelector('.app-frame')); };
      img.onerror = () => { icons.set(icon, null); };
      icons.set(icon, undefined);
      img.src = icon;
    }
    const url = drawFavicon(icons.get(icon) || null, sync);
    if (!url) return;
    if (!favLink) {
      favLink = document.querySelector('link[rel~="icon"]') || document.createElement('link');
      favLink.rel = 'icon';
      favLink.type = 'image/png';
      if (!favLink.isConnected) document.head.appendChild(favLink);
    }
    favLink.href = url;
  }

  function drawFavicon(img, sync) {
    const c = document.createElement('canvas');
    c.width = 64;
    c.height = 64;
    const g = c.getContext('2d');
    if (!g) return null;
    if (img) {
      // Herb mapy wpisany w kwadrat (zachowane proporcje).
      const k = Math.min(64 / img.naturalWidth, 64 / img.naturalHeight);
      const w = img.naturalWidth * k;
      const h = img.naturalHeight * k;
      g.drawImage(img, (64 - w) / 2, (64 - h) / 2, w, h);
    } else {
      const accent = '#bff25a';
      g.fillStyle = '#0d1410';
      roundRect(g, 2, 2, 60, 60, 14);
      g.fill();
      g.strokeStyle = accent;
      g.lineWidth = 5;
      g.lineCap = 'round';
      [[32, 12, 32, 24], [32, 40, 32, 52], [12, 32, 24, 32], [40, 32, 52, 32]].forEach(([a, b, x, y]) => {
        g.beginPath();
        g.moveTo(a, b);
        g.lineTo(x, y);
        g.stroke();
      });
      g.fillStyle = accent;
      g.fillRect(30, 30, 4, 4);
    }
    if (sync) {
      // Zielona kropka statusu: trwa synchronizacja / import meczu.
      g.fillStyle = '#0d1410';
      g.beginPath();
      g.arc(51, 51, 12, 0, Math.PI * 2);
      g.fill();
      g.fillStyle = '#4ade80';
      g.beginPath();
      g.arc(51, 51, 8.5, 0, Math.PI * 2);
      g.fill();
    }
    try { return c.toDataURL('image/png'); } catch { return null; }
  }

  function roundRect(g, x, y, w, h, r) {
    g.beginPath();
    g.moveTo(x + r, y);
    g.arcTo(x + w, y, x + w, y + h, r);
    g.arcTo(x + w, y + h, x, y + h, r);
    g.arcTo(x, y + h, x, y, r);
    g.arcTo(x, y, x + w, y, r);
    g.closePath();
  }

  // ------------------------------------------------------------------ clutch: winieta wokół osi czasu
  // Oś rundy z clutchem ma data-clutch-t (sekunda, od której gracz był sam). Kliknięcie znacznika 1vX albo
  // zdarzenia po tej sekundzie zapala na chwilę ciemno-bursztynową pulsację obramowania osi.
  document.addEventListener('click', (e) => {
    const tl = e.target.closest && e.target.closest('.tl[data-clutch-t]');
    if (!tl) return;
    const t0 = parseFloat(tl.getAttribute('data-clutch-t'));
    const dur = parseFloat(tl.getAttribute('data-clutch-dur')) || 1;
    if (!isFinite(t0)) return;
    let hit = !!e.target.closest('[data-clutch-moment]');
    if (!hit) {
      const ev = e.target.closest('.ev');
      const left = ev ? parseFloat(ev.style.left) : NaN; // procent osi
      hit = isFinite(left) && left / 100 * dur >= t0 - 0.05;
    }
    if (!hit) return;
    tl.classList.remove('clutch-pulse');
    void tl.offsetWidth;
    tl.classList.add('clutch-pulse');
    window.AimDnaAudio?.playUi?.('clutch', 0.15);
    clearTimeout(tl._clutchTimer);
    tl._clutchTimer = setTimeout(() => tl.classList.remove('clutch-pulse'), 4200);
  });

  // ------------------------------------------------------------------ start
  let frameObserver = null;
  let observedFrame = null;

  function attach() {
    const frame = document.querySelector('.app-frame');
    if (!frame || frame === observedFrame) return;
    observedFrame = frame;
    frameObserver?.disconnect();
    frameObserver = new MutationObserver(() => onPageMaybeChanged(frame));
    frameObserver.observe(frame, { childList: true });
    onPageMaybeChanged(frame);
  }

  // .app-frame powstaje dopiero po starcie Blazora; czekamy na nie obserwując tylko dzieci <body>.
  const bodyObserver = new MutationObserver(attach);
  function boot() {
    attach();
    bodyObserver.observe(document.body, { childList: true });
    // Nawigacja wewnątrz obwodu może podmienić cały layout; sprawdzamy po każdej zmianie adresu.
    window.addEventListener('popstate', () => setTimeout(attach, 0));
    document.addEventListener('click', (e) => {
      if (e.target.closest && e.target.closest('a[href]')) setTimeout(attach, 50);
    }, true);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
