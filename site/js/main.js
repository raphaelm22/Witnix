// Progressive enhancement only: without this file the page is complete and static.
// Loaded in <head> (tiny, same-origin) so the "js" class is set before first paint.
(function () {
  var root = document.documentElement;
  var reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  var reveal = 'IntersectionObserver' in window && !reduce;
  if (reveal) root.classList.add('js'); // only then does CSS hide [data-reveal] until it scrolls in

  document.addEventListener('DOMContentLoaded', function () {
    // Header gets a border and shadow once the page scrolls
    var header = document.querySelector('[data-header]');
    if (header) {
      var onScroll = function () { header.classList.toggle('is-scrolled', window.scrollY > 8); };
      onScroll();
      window.addEventListener('scroll', onScroll, { passive: true });
    }

    if (!reveal) return;
    // Scroll reveal, staggered within each group of siblings
    var items = document.querySelectorAll('[data-reveal]');
    var io = new IntersectionObserver(function (entries) {
      entries.forEach(function (e) {
        if (!e.isIntersecting) return;
        e.target.classList.add('is-visible');
        io.unobserve(e.target);
      });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
    items.forEach(function (el) {
      var siblings = el.parentElement.querySelectorAll(':scope > [data-reveal]');
      var i = Array.prototype.indexOf.call(siblings, el);
      if (i > 0) el.style.setProperty('--reveal-delay', Math.min(i, 5) * 70 + 'ms');
      io.observe(el);
    });
    // Never leave content hidden when printing
    window.addEventListener('beforeprint', function () {
      items.forEach(function (el) { el.classList.add('is-visible'); });
    });
  });
})();
