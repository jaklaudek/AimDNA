// AimDNA — drobne usprawnienia panelu: zapamiętywanie (localStorage), zakładki dashboardu
// (data-tab), podpowiedzi „i” dostępne z klawiatury. Bez zależności; działa obok dash.js.
(() => {
  'use strict';

  const PREFIX = 'aimdna.';

  // localStorage bywa niedostępny (tryb prywatny, zablokowane dane strony) — wtedy po prostu nic nie pamiętamy.
  const prefs = {
    get(key) {
      try { return localStorage.getItem(PREFIX + key); } catch { return null; }
    },
    set(key, value) {
      try {
        if (value === null || value === undefined || value === '') localStorage.removeItem(PREFIX + key);
        else localStorage.setItem(PREFIX + key, String(value));
      } catch { /* brak pamięci przeglądarki */ }
    }
  };
  window.AimDnaPrefs = prefs;

  // ------------------------------------------------------------------ zakładki dashboardu
  // Sekcje oznaczone data-tab="klucz" tworzą zakładki paska .dash-nav. Widoczna jest tylko grupa aktywnej
  // zakładki (reguła CSS na body[data-dash-tab], więc rerender Blazora niczego nie odkrywa). Aktywna zakładka
  // trafia do AimDnaPrefs.section i do hasha (#rundy). Element bez data-tab jest widoczny zawsze.
  // Nowa sekcja: wystarczy data-tab z kluczem poniżej (albo nowy klucz + data-tab-label).
  const TABS = [
    ['przeglad', 'Przegląd'],
    ['profil', 'Profil'],
    ['celowanie', 'Celowanie'],
    ['rundy', 'Rundy'],
    ['mecz', 'Mecz']
  ];
  const DEFAULT_TAB = 'przeglad';
  let navObserver = null;
  let current = null;
  let rebuildTimer = 0;
  let backFrom = null;

  function tabElements() {
    return Array.from(document.querySelectorAll('[data-tab]')).filter((el) => !el.closest('.dash-nav'));
  }

  function keysOf(el) {
    return (el.getAttribute('data-tab') || '').split(/\s+/).filter(Boolean);
  }

  /** Zakładki obecne na stronie, w stałej kolejności; nieznane klucze na końcu z etykietą z data-tab-label. */
  function presentTabs() {
    const found = new Map();
    for (const el of tabElements()) {
      for (const k of keysOf(el)) if (!found.has(k)) found.set(k, el.getAttribute('data-tab-label') || k);
    }
    const list = TABS.filter(([k]) => found.has(k));
    for (const [k, label] of found) if (!TABS.some(([t]) => t === k)) list.push([k, label]);
    return list;
  }

  function ensureStyle(keys) {
    let style = document.getElementById('dash-tab-style');
    const css = keys.map((k) => {
      const v = CSS.escape(k);
      return `body[data-dash-tab="${v}"] [data-tab]:not([data-tab~="${v}"]) { display: none !important; }`;
    }).join('\n');
    if (style && style.textContent === css) return;
    if (!style) {
      style = document.createElement('style');
      style.id = 'dash-tab-style';
      document.head.appendChild(style);
    }
    style.textContent = css;
  }

  function tabOf(el) {
    const host = el && el.closest ? el.closest('[data-tab]') : null;
    return host ? keysOf(host)[0] || null : null;
  }

  /** Klucz zakładki z hasha: sam klucz (#rundy) albo id elementu w zakładce (#scoreboard, #sync). */
  function tabFromHash(hash) {
    const id = decodeURIComponent((hash || '').replace(/^#/, ''));
    if (!id) return null;
    if (presentTabs().some(([k]) => k === id)) return { tab: id, el: null };
    const el = document.getElementById(id);
    const tab = tabOf(el);
    return tab ? { tab, el } : null;
  }

  function writeHash(key) {
    const url = location.pathname + location.search + '#' + encodeURIComponent(key);
    try { history.replaceState(history.state, '', url); } catch { /* np. sandbox */ }
  }

  /** Krótkie wejście treści nowej zakładki: fade + przesunięcie w stronę zgodną z kierunkiem (CSS .tab-enter). */
  function animateIn(key, prev) {
    if (window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const order = presentTabs().map(([k]) => k);
    const dir = prev && order.indexOf(key) < order.indexOf(prev) ? -1 : 1;
    let i = 0;
    for (const el of tabElements()) {
      if (!keysOf(el).includes(key)) continue;
      el.style.setProperty('--tab-dx', (dir * 28) + 'px');
      el.style.setProperty('--tab-i', String(Math.min(i++, 6)));
      el.classList.remove('tab-enter');
      void el.offsetWidth; // restart animacji przy szybkim przeklikiwaniu
      el.classList.add('tab-enter');
      el.addEventListener('animationend', () => el.classList.remove('tab-enter'), { once: true });
    }
  }

  function activate(key, opts) {
    const o = opts || {};
    const nav = document.querySelector('.dash-nav');
    if (!nav || !key) return false;
    const prev = current;
    const changed = key !== current;
    current = key;
    document.body.setAttribute('data-dash-tab', key);
    for (const a of nav.querySelectorAll('[data-target]')) {
      const on = a.dataset.target === key;
      a.classList.toggle('active', on);
      a.setAttribute('aria-selected', on ? 'true' : 'false');
      a.tabIndex = on ? 0 : -1;
      if (on) {
        const row = a.parentElement;
        if (row && row.scrollWidth > row.clientWidth) {
          row.scrollTo({ left: a.offsetLeft - row.clientWidth / 2 + a.offsetWidth / 2, behavior: 'smooth' });
        }
      }
    }
    if (o.remember) prefs.set('section', key);
    if (o.hash !== false) writeHash(key);
    if (changed) {
      if (!o.keepBack) setBack(null);
      // Nowa zakładka zaczyna się od swojej góry, jeśli pasek był już przyklejony.
      if (o.scroll !== false) {
        const top = nav.getBoundingClientRect().top + window.scrollY - 8;
        if (window.scrollY > top) window.scrollTo({ top: Math.max(0, top), behavior: 'auto' });
      }
      if (prev && o.animate !== false) animateIn(key, prev);
      // Canvasy/odtwarzacz i wykresy liczące rozmiar przy pierwszym pokazaniu.
      window.dispatchEvent(new CustomEvent('aimdna:tab', { detail: { tab: key } }));
      window.dispatchEvent(new Event('resize'));
    }
    return changed;
  }

  function setBack(from) {
    backFrom = from;
    const nav = document.querySelector('.dash-nav');
    const btn = nav && nav.querySelector('.dash-back');
    if (!btn) return;
    const tab = from ? tabOf(from) : null;
    const label = tab ? (presentTabs().find(([k]) => k === tab) || [])[1] : null;
    btn.hidden = !label;
    if (label) btn.textContent = '← ' + label;
  }

  function buildNav() {
    const nav = document.querySelector('.dash-nav');
    if (!nav) {
      if (document.body.hasAttribute('data-dash-tab')) document.body.removeAttribute('data-dash-tab');
      current = null;
      return;
    }
    const row = nav.querySelector('.dash-nav-row');
    const list = presentTabs();
    ensureStyle(list.map(([k]) => k));
    const sig = list.map(([k, l]) => k + ':' + l).join('|');
    if (row.dataset.sig !== sig) {
      row.dataset.sig = sig;
      row.innerHTML = '';
      row.setAttribute('role', 'tablist');
      for (const [key, label] of list) {
        const a = document.createElement('a');
        a.href = '#' + key;
        a.dataset.target = key;
        a.className = 'dash-tab';
        a.setAttribute('role', 'tab');
        a.textContent = label;
        a.addEventListener('click', (e) => {
          e.preventDefault();
          activate(key, { remember: true });
        });
        row.appendChild(a);
      }
      if (!nav.querySelector('.dash-back')) {
        const back = document.createElement('button');
        back.type = 'button';
        back.className = 'dash-back';
        back.hidden = true;
        back.title = 'Wróć tam, skąd przeniósł Cię klik';
        back.addEventListener('click', () => {
          const from = backFrom;
          if (!from) return;
          activate(tabOf(from), { remember: true });
          if (from.isConnected) from.scrollIntoView({ behavior: 'smooth', block: 'center' });
        });
        nav.appendChild(back);
      }
    }
    nav.hidden = list.length < 2;
    if (!list.length) {
      document.body.removeAttribute('data-dash-tab');
      current = null;
      return;
    }
    // Zakładka zniknęła (np. zmiana meczu bez rund) — wracamy do pierwszej dostępnej.
    const want = current && list.some(([k]) => k === current) ? current : list[0][0];
    if (want !== current) activate(want, { hash: false, scroll: false, animate: false });
    else activate(current, { hash: false, scroll: false, animate: false });
  }

  /** Przełącza na zakładkę z elementem el. from = skąd przyszedł klik (przycisk „← Wróć”). */
  function reveal(el, from) {
    const tab = tabOf(el);
    if (!tab || tab === current) return false;
    activate(tab, { remember: false, keepBack: true });
    setBack(from && tabOf(from) && tabOf(from) !== tab ? from : null);
    return true;
  }

  function jump(id, remember) {
    const target = document.getElementById(id);
    if (!target) return false;
    const tab = tabOf(target);
    if (tab) activate(tab, { remember: !!remember });
    const navH = (document.querySelector('.dash-nav')?.offsetHeight || 0) + 16;
    const top = target.getBoundingClientRect().top + window.scrollY - navH;
    window.scrollTo({ top: Math.max(0, top), behavior: remember ? 'smooth' : 'auto' });
    return true;
  }

  function watchDashboard() {
    if (navObserver) navObserver.disconnect();
    navObserver = new MutationObserver((muts) => {
      // Odtwarzacz i tooltip zmieniają DOM co klatkę — to nie wpływa na listę zakładek.
      if (muts.every((m) => m.target.nodeType === 1 && m.target.closest('.replay, .tt, .dash-nav, .hm-stage'))) return;
      clearTimeout(rebuildTimer);
      rebuildTimer = setTimeout(buildNav, 120);
    });
    navObserver.observe(document.body, { childList: true, subtree: true });
    buildNav();
  }

  // Linki wewnątrz strony (#sync z baneru synchronizacji, #scoreboard…) — najpierw pokaż zakładkę celu.
  document.addEventListener('click', (e) => {
    const a = e.target.closest && e.target.closest('a[href^="#"]');
    if (!a || a.closest('.dash-nav') || !document.querySelector('.dash-nav')) return;
    const hit = tabFromHash(a.getAttribute('href'));
    if (!hit) return;
    e.preventDefault();
    if (hit.el) jump(hit.el.id, true);
    else activate(hit.tab, { remember: true });
  }, true);

  window.addEventListener('hashchange', () => {
    const hit = tabFromHash(location.hash);
    if (!hit) return;
    if (hit.el) jump(hit.el.id, false);
    else activate(hit.tab, { remember: true, hash: false });
  });

  // Strzałki ←/→ na pasku zakładek (wzorzec WAI-ARIA tablist).
  document.addEventListener('keydown', (e) => {
    const tab = e.target.closest && e.target.closest('.dash-nav [role="tab"]');
    if (!tab || (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft' && e.key !== 'Home' && e.key !== 'End')) return;
    const all = Array.from(tab.parentElement.querySelectorAll('[role="tab"]'));
    let i = all.indexOf(tab);
    if (e.key === 'ArrowRight') i = (i + 1) % all.length;
    else if (e.key === 'ArrowLeft') i = (i - 1 + all.length) % all.length;
    else if (e.key === 'Home') i = 0;
    else i = all.length - 1;
    e.preventDefault();
    e.stopPropagation();
    all[i].focus();
    activate(all[i].dataset.target, { remember: true });
  }, true);

  window.AimDnaPanel = {
    /**
     * Wywoływane przez dashboard po pierwszym renderze. Kolejność: hash w adresie (#rundy, #scoreboard),
     * potem zapamiętana zakładka (restore = true), inaczej Przegląd. Zakładka nie przewija strony.
     */
    initNav(restore) {
      watchDashboard();
      const fromHash = tabFromHash(location.hash);
      if (fromHash) {
        activate(fromHash.tab, { remember: true, hash: false, scroll: false });
        if (fromHash.el) setTimeout(() => jump(fromHash.el.id, false), 350);
        return;
      }
      let key = restore ? prefs.get('section') : null;
      // Starsze wersje zapisywały id sekcji (np. „scoreboard”) — tłumaczymy na zakładkę.
      if (key && !presentTabs().some(([k]) => k === key)) key = tabOf(document.getElementById(key));
      activate(key || (presentTabs()[0] || [DEFAULT_TAB])[0], { hash: false, scroll: false });
    },
    activate: (key) => activate(key, { remember: true }),
    current: () => current,
    reveal,
    jump
  };

  // ------------------------------------------------------------------ podpowiedzi z klawiatury
  // dash.js pokazuje tooltip na mouseover; fokus (Tab) na elemencie z data-tt udaje ten sam event.
  document.addEventListener('focusin', (e) => {
    const el = e.target.closest && e.target.closest('.mi[data-tt]');
    if (!el) return;
    const r = el.getBoundingClientRect();
    el.dispatchEvent(new MouseEvent('mouseover', { bubbles: true, clientX: r.right, clientY: r.bottom }));
  });
  document.addEventListener('focusout', (e) => {
    if (e.target.closest && e.target.closest('.mi[data-tt]')) {
      document.body.dispatchEvent(new MouseEvent('mouseover', { bubbles: true, clientX: 0, clientY: 0 }));
    }
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && document.activeElement && document.activeElement.closest('.mi[data-tt]')) {
      document.activeElement.blur();
    }
  });
})();
