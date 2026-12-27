// Use the original menu films in the local, silent WebView cache. The embedded client
// videos already have a cyan overlay baked into their pixels.
(() => {
  'use strict';
  const root = document.documentElement;
  const selector = 'main.stage > .left > .viewport > video.mm-video';
  const cache = new URL('cache/', document.currentScript.src);
  const films = new Map([['oreo-ra2', 'ra2.mp4'], ['oreo-yr', 'yr.mp4']]);
  const originals = new WeakMap();
  // Remap only dominant reds. Work in display RGB so the threshold is also
  // meaningful for dim radar trails. Preserve the underlying videos and SHPs.
  function installVioletFilter() {
    if (document.getElementById('oreo-yr-violet')) return;
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('aria-hidden', 'true');
    svg.style.cssText = 'position:absolute;width:0;height:0;pointer-events:none';
    // A soft mask for warm regions keeps eyes, lips and darker skin tones
    // together. Only blur the mask, never the film or the lettering.
    svg.innerHTML = `<defs>
      <filter id="oreo-yr-violet" x="0" y="0" width="100%" height="100%" primitiveUnits="objectBoundingBox"
              color-interpolation-filters="sRGB">
        <feColorMatrix in="SourceGraphic" type="matrix" values="
            0  0   0 0 0
            0  0   0 0 0
            0  0   0 0 0
            -1.35  16 -16 0 -.28"/>
        <feGaussianBlur stdDeviation=".015 .017"/>
        <feComponentTransfer result="warm">
          <feFuncA type="linear" slope="3.6" intercept="-.16"/>
        </feComponentTransfer>
        <!-- Strong red beacons and red lettering remain violet beside warm areas. -->
        <feColorMatrix in="SourceGraphic" type="matrix" result="strongRed" values="
            0   0 0 0 0
            0   0 0 0 0
            0   0 0 0 0
            5  -7.5 0 0 -1.78"/>
        <feComposite in="warm" in2="strongRed" operator="out" result="protected"/>
        <feColorMatrix in="SourceGraphic" type="matrix" values="
            1 -1  0 0 0
            0  1 -1 0 0
            0 -1  1 0 0
            0  0  0 1 0"/>
        <feColorMatrix type="matrix" values="
            0  0  0 0 0
            0  0  0 0 0
            0  0  0 0 0
           9 -20 -9 0 -.06"/>
        <feComposite in2="protected" operator="out" result="redMask"/>
        <feColorMatrix in="SourceGraphic" type="matrix" values="
            .70  .18  .12 0 0
            .23  .72  .05 0 0
            .93 -.03  .10 0 0
            0    0    0   1 0"/>
        <feComposite in2="redMask" operator="in" result="violet"/>
        <feMerge><feMergeNode in="SourceGraphic"/><feMergeNode in="violet"/></feMerge>
      </filter>
      <filter id="oreo-yr-signal" x="0" y="0" width="100%" height="100%"
              color-interpolation-filters="sRGB">
        <feColorMatrix type="matrix" values="
            .45 .36 .19 0 0
            .06 .42 .52 0 0
            .63 .36 .01 0 0
            0   0   0   1 0"/>
      </filter>
    </defs>`;
    document.body.appendChild(svg);
  }

  function missing(event) {
    const video = event.currentTarget;
    if (originals.has(video)) video.parentElement?.setAttribute('data-missing', '');
  }
  function sync(video) {
    const film = films.get(root.dataset.theme);
    video.parentElement?.removeAttribute('data-missing');
    if (!film) {
      if (originals.has(video)) {
        const { src, muted } = originals.get(video);
        video.removeEventListener('error', missing);
        originals.delete(video);
        video.muted = muted;
        video.setAttribute('src', src);
      }
      return;
    }
    if (!originals.has(video)) {
      originals.set(video, { src: video.getAttribute('src'), muted: video.muted });
      video.addEventListener('error', missing);
    }
    video.muted = true;
    const target = new URL(film, cache).href;
    if (video.src !== target) video.src = target;
  }
  // The settings dialog replaces the main menu; the theme can stay unchanged.
  const pages = new MutationObserver(records => {
    for (const { addedNodes } of records) {
      for (const node of addedNodes) {
        if (node.nodeType !== 1) continue;
        const video = node.matches(selector) ? node : node.querySelector(selector);
        if (video) sync(video);
      }
    }
  });
  function changeTheme() {
    pages.disconnect();
    if (root.dataset.theme === 'oreo-yr') installVioletFilter();
    if (films.has(root.dataset.theme)) pages.observe(document.body, {childList:true, subtree:true});
    document.querySelectorAll(selector).forEach(sync);
  }
  new MutationObserver(changeTheme).observe(root, {attributes:true, attributeFilter:['data-theme']});
  changeTheme();
})();
