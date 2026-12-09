// AimDNA — zamykanie popoverów <details data-popover> (pasek hero): klik poza, Escape, otwarcie innego.
(function () {
    function closeAll(except) {
        document.querySelectorAll('details[data-popover][open]').forEach(function (d) {
            if (d !== except && !d.contains(except)) d.removeAttribute('open');
        });
    }
    document.addEventListener('click', function (e) {
        var inside = e.target.closest && e.target.closest('details[data-popover]');
        closeAll(inside);
    });
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape') return;
        var open = document.querySelector('details[data-popover][open]');
        if (!open) return;
        closeAll(null);
        var s = open.querySelector('summary');
        if (s) s.focus();
    });
})();
