// AimDNA — gęstość panelu. Tryb kompaktowy (domyślny) to klasa body.density-compact; tryb „Pełny”
// to luźniejszy układ (np. do zrzutów ekranu do pracy). Wybór w localStorage: aimdna.density.
(() => {
  'use strict';

  const KEY = 'aimdna.density';
  const read = () => { try { return localStorage.getItem(KEY); } catch { return null; } };
  const write = (v) => { try { localStorage.setItem(KEY, v); } catch { /* brak pamięci przeglądarki */ } };

  const isCompact = () => read() !== 'full';

  function apply() {
    if (!document.body) return;
    const compact = isCompact();
    document.body.classList.toggle('density-compact', compact);
  }

  function set(mode) {
    write(mode === 'full' ? 'full' : 'compact');
    apply();
    // Canvasy (heatmapa, replay) liczą rozmiar z układu — niech przeliczą po zmianie odstępów.
    window.dispatchEvent(new Event('resize'));
  }

  window.AimDnaDensity = {
    isCompact,
    set,
    toggle() { set(isCompact() ? 'full' : 'compact'); }
  };

  // Kliknięcie w przełącznik (UserMenu) — delegacja, bo menu renderuje Blazor i może się przerysować.
  document.addEventListener('click', (e) => {
    const b = e.target.closest && e.target.closest('[data-density-toggle]');
    if (!b) return;
    e.preventDefault();
    window.AimDnaDensity.toggle();
  });

  apply();
  document.addEventListener('DOMContentLoaded', apply);
  // Nawigacja Blazora (enhanced) może podmienić atrybuty <body> — wtedy przywracamy klasę.
  if (window.Blazor && typeof window.Blazor.addEventListener === 'function') {
    window.Blazor.addEventListener('enhancedload', apply);
  }
  if (document.body) {
    new MutationObserver(() => {
      if (document.body.classList.contains('density-compact') !== isCompact()) apply();
    }).observe(document.body, { attributes: true, attributeFilter: ['class'] });
  }
})();
