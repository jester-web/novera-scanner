(() => {
  const motionPreference = window.matchMedia('(prefers-reduced-motion: reduce)');
  if (motionPreference.matches || !window.requestAnimationFrame || document.getElementById('winter-snow')) return;

  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d', { alpha: true });
  if (!context) return;

  canvas.id = 'winter-snow';
  canvas.setAttribute('aria-hidden', 'true');
  canvas.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;pointer-events:none;z-index:22;opacity:.9;';
  document.body.append(canvas);

  let width = 0;
  let height = 0;
  let scale = 1;
  let lastFrame = 0;
  let active = true;
  let flakes = [];
  const random = (min, max) => min + Math.random() * (max - min);

  function resize() {
    scale = Math.min(window.devicePixelRatio || 1, 1.5);
    width = window.innerWidth;
    height = window.innerHeight;
    canvas.width = Math.round(width * scale);
    canvas.height = Math.round(height * scale);
    context.setTransform(scale, 0, 0, scale, 0, 0);
    const count = window.matchMedia('(max-width: 700px)').matches ? 40 : 72;
    flakes = Array.from({ length: count }, () => ({
      x: random(0, width), y: random(0, height), radius: random(.9, 2.35),
      speed: random(42, 78), drift: random(-7, 7), phase: random(0, Math.PI * 2),
      opacity: random(.3, .68)
    }));
  }

  function animate(time) {
    if (!active) return;
    if (document.hidden || time - lastFrame < 32) {
      window.requestAnimationFrame(animate);
      return;
    }
    const delta = lastFrame ? Math.min((time - lastFrame) / 1000, .08) : .032;
    lastFrame = time;
    context.clearRect(0, 0, width, height);
    flakes.forEach(flake => {
      flake.y += flake.speed * delta;
      flake.x += (flake.drift + Math.sin(time * .0003 + flake.phase) * 3) * delta;
      if (flake.y > height + 3) { flake.y = -3; flake.x = random(0, width); }
      if (flake.x < -3) flake.x = width + 3;
      else if (flake.x > width + 3) flake.x = -3;
      context.beginPath();
      context.arc(flake.x, flake.y, flake.radius, 0, Math.PI * 2);
      context.fillStyle = 'rgba(245,250,255,' + flake.opacity + ')';
      context.fill();
    });
    window.requestAnimationFrame(animate);
  }

  resize();
  window.addEventListener('resize', resize, { passive: true });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) lastFrame = 0; });
  motionPreference.addEventListener?.('change', event => {
    if (event.matches) { active = false; canvas.remove(); }
  }, { once: true });
  window.requestAnimationFrame(animate);
})();
