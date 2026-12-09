// Detale wizualne w stylu CS2: animowane liczniki, parallax panoramy mapy, skrzynka z oceną tygodnia
// i dźwięk sukcesu przy osiągniętych celach. Bez zależności; każdy efekt degraduje się do statycznej strony.
(() => {
  'use strict';

  const reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  const ui = (name, gain) => window.AimDnaAudio?.playUi?.(name, gain);

  // ---------------------------------------------------------------------------------------------
  // Animowane liczniki: element z [data-count] (wartość końcowa jako tekst). Animujemy ten sam węzeł
  // tekstowy, który ustawia Blazor, więc po animacji tekst jest dokładnie taki, jak wyrenderował serwer.
  const NUM = /-?\d+(?:[.,]\d+)?/;
  const shown = new WeakMap();
  const byKey = new Map();

  function textNodeWithNumber(el) {
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
    for (let n = walker.nextNode(); n; n = walker.nextNode()) {
      if (NUM.test(n.nodeValue)) return n;
    }
    return null;
  }

  function animateCount(el) {
    const node = textNodeWithNumber(el);
    if (!node) return;
    const finalText = node.nodeValue;
    const m = finalText.match(NUM);
    const to = parseFloat(m[0].replace(',', '.'));
    const decimals = (m[0].split(/[.,]/)[1] || '').length;
    // data-count-key: ten sam licznik po podmianie DOM (prerender → obwód interaktywny) nie liczy od zera drugi raz.
    const key = el.getAttribute('data-count-key');
    const prev = shown.has(el) ? shown.get(el) : key && byKey.has(key) ? byKey.get(key) : undefined;
    shown.set(el, to);
    if (key) byKey.set(key, to);
    // Przy zmianie meczu liczby „dobijają” od zera; ta sama wartość po podmianie DOM nie liczy się drugi raz.
    if (reduceMotion || prev === to || !isFinite(to)) return;
    const from = 0;
    const prefix = finalText.slice(0, m.index);
    const suffix = finalText.slice(m.index + m[0].length);
    const sep = m[0].includes(',') ? ',' : '.';
    const start = performance.now();
    const dur = 400; // easeOutCubic, krótko — nie opóźnia pracy
    el.classList.add('is-counting');
    const step = (now) => {
      // Blazor mógł w międzyczasie podmienić wartość: wtedy kończy nowa animacja.
      if (shown.get(el) !== to || !node.isConnected) return;
      const k = Math.min(1, (now - start) / dur);
      const eased = 1 - Math.pow(1 - k, 3);
      const v = from + (to - from) * eased;
      node.nodeValue = k < 1 ? prefix + v.toFixed(decimals).replace('.', sep) + suffix : finalText;
      if (k < 1) requestAnimationFrame(step);
      else el.classList.remove('is-counting');
    };
    requestAnimationFrame(step);
  }

  function scanCounters(root) {
    if (root.nodeType !== 1) return;
    if (root.hasAttribute('data-count')) animateCount(root);
    root.querySelectorAll?.('[data-count]').forEach(animateCount);
  }

  // ---------------------------------------------------------------------------------------------
  // Dźwięk sukcesu: element z [data-sfx="success"][data-sfx-key] gra raz na sesję przeglądarki.
  function scanSfx(root) {
    if (root.nodeType !== 1) return;
    const list = root.matches?.('[data-sfx]') ? [root] : [];
    root.querySelectorAll?.('[data-sfx]').forEach((x) => list.push(x));
    list.forEach((el) => {
      const key = 'aimdna.sfx.' + (el.getAttribute('data-sfx-key') || '');
      try {
        if (sessionStorage.getItem(key)) return;
        sessionStorage.setItem(key, '1');
      } catch {
        // bez sessionStorage zagramy, ale tylko raz na element
        if (el.dataset.sfxPlayed) return;
        el.dataset.sfxPlayed = '1';
      }
      setTimeout(() => ui(el.getAttribute('data-sfx') || 'success', 0.8), 250);
    });
  }

  const observer = new MutationObserver((records) => {
    for (const r of records) {
      if (r.type === 'attributes') {
        if (r.attributeName === 'data-count') animateCount(r.target);
        continue;
      }
      r.addedNodes.forEach((n) => { scanCounters(n); scanSfx(n); });
    }
  });

  function boot() {
    scanCounters(document.body);
    scanSfx(document.body);
    observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-count'] });
  }

  // Parallax panoramy usunięty: zmienna CSS na <html> ustawiana co klatkę przewijania wymuszała
  // przeliczenie stylów całej strony (lagi). Panorama jest statyczna.

  // ---------------------------------------------------------------------------------------------
  // Skrzynka z oceną tygodnia.
  const SKIP_ALL = 'aimdna.case.skip';

  function seenKey(el) { return 'aimdna.case.seen.' + (el.getAttribute('data-case-key') || ''); }
  function wasSeen(el) {
    try {
      return !!localStorage.getItem(seenKey(el)) || !!sessionStorage.getItem(SKIP_ALL);
    } catch {
      return false;
    }
  }
  function markSeen(el) {
    try { localStorage.setItem(seenKey(el), '1'); } catch { /* prywatne okno */ }
  }

  function finish(el, withSound) {
    if (el.classList.contains('is-done')) return;
    el.classList.remove('is-rolling');
    el.classList.add('is-done');
    markSeen(el);
    if (withSound) ui('reveal', 0.9);
  }

  function caseReveal(el) {
    if (!el || !el.isConnected) return;
    el.classList.remove('is-done', 'is-rolling');
    el.classList.add('is-armed');
    if (reduceMotion || wasSeen(el)) {
      finish(el, false);
      return;
    }

    const tape = el.querySelector('.case-tape');
    const win = el.querySelector('.case-window');
    const target = tape?.children[Number(el.getAttribute('data-target')) || 0];
    if (!tape || !win || !target) {
      finish(el, false);
      return;
    }

    el.querySelector('.case-skip')?.addEventListener('click', (e) => {
      e.stopPropagation();
      try { sessionStorage.setItem(SKIP_ALL, '1'); } catch { /* ignore */ }
      tape.style.transition = 'none';
      finish(el, false);
    }, { once: true });

    // Zatrzymanie w losowym miejscu kafelka, jak w grze (nie zawsze idealnie na środku).
    const jitter = (Math.random() - 0.5) * target.offsetWidth * 0.7;
    const distance = target.offsetLeft + target.offsetWidth / 2 - win.clientWidth / 2 + jitter;
    const duration = 5200;
    tape.style.transition = 'none';
    tape.style.transform = 'translate3d(0,0,0)';
    void tape.offsetWidth;
    el.classList.add('is-rolling');
    tape.style.transition = `transform ${duration}ms cubic-bezier(0.08, 0.6, 0.12, 1)`;
    tape.style.transform = `translate3d(${-distance}px,0,0)`;

    // Tyknięcie przy każdym kafelku mijającym znacznik.
    const tileW = target.offsetWidth + parseFloat(getComputedStyle(tape).columnGap || '0');
    let lastIdx = -1;
    const tick = () => {
      if (!el.classList.contains('is-rolling')) return;
      const x = -new DOMMatrixReadOnly(getComputedStyle(tape).transform).m41;
      const idx = Math.floor((x + win.clientWidth / 2) / tileW);
      if (idx !== lastIdx) {
        lastIdx = idx;
        ui('tick', 0.5);
      }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
    tape.addEventListener('transitionend', () => finish(el, true), { once: true });
    setTimeout(() => finish(el, true), duration + 400);
  }

  window.AimDnaFx = { caseReveal, animateCount };

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
