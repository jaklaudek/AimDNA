// AimDNA — report export helpers (PDF via print dialog, PNG via vendored html2canvas, loaded on demand).
(() => {
  'use strict';

  let loading = null;

  function loadHtml2Canvas() {
    if (window.html2canvas) return Promise.resolve(window.html2canvas);
    if (!loading) {
      loading = new Promise((resolve, reject) => {
        const s = document.createElement('script');
        s.src = '/lib/html2canvas/html2canvas.min.js';
        s.onload = () => resolve(window.html2canvas);
        s.onerror = () => { loading = null; reject(new Error('html2canvas not found')); };
        document.head.appendChild(s);
      });
    }
    return loading;
  }

  async function png(selector, fileName) {
    const node = document.querySelector(selector);
    if (!node) return false;
    try {
      const h2c = await loadHtml2Canvas();
      const bg = getComputedStyle(document.body).backgroundColor || '#090e0b';
      const canvas = await h2c(node, { backgroundColor: bg, scale: Math.max(2, window.devicePixelRatio || 1), useCORS: true, logging: false });
      const blob = await new Promise((r) => canvas.toBlob(r, 'image/png'));
      if (!blob) return false;
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = (fileName || 'aimdna_raport.png').replace(/[^\w.\-]+/g, '_');
      document.body.appendChild(a);
      a.click();
      setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
      return true;
    } catch (e) {
      console.error('[AimDNA] PNG export failed', e);
      return false;
    }
  }

  function print() {
    window.print();
    return true;
  }

  window.AimDnaExport = { png, print };
})();
