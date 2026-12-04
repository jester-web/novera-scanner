(() => {
  // Basic browser shortcut deterrent. This is not a security boundary.
  document.addEventListener('contextmenu', e => e.preventDefault());
  document.addEventListener('keydown', e => {
    const key = String(e.key || '').toLowerCase();
    if (e.key === 'F12' || (e.ctrlKey && e.shiftKey && ['i', 'j', 'c'].includes(key)) || (e.ctrlKey && key === 'u')) {
      e.preventDefault(); e.stopPropagation();
    }
  }, true);
  const dict = window.NOVERA_I18N;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
  function initWinterSnow() {
    const motionPreference = matchMedia('(prefers-reduced-motion: reduce)');
    if (motionPreference.matches || !window.requestAnimationFrame) return;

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
      const count = matchMedia('(max-width: 700px)').matches ? 40 : 72;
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
  }
  initWinterSnow();
  function initHeroLight() {
    const hero = document.querySelector('.hero');
    if (!hero || reduce || !matchMedia('(pointer: fine)').matches) return;
    let currentX = 50;
    let currentY = 0;
    let currentAngle = 0;
    let targetX = 50;
    let targetY = 0;
    let targetAngle = 0;
    let frame = 0;
    const paint = () => {
      currentX += (targetX - currentX) * .12;
      currentY += (targetY - currentY) * .12;
      currentAngle += (targetAngle - currentAngle) * .12;
      hero.style.setProperty('--hero-light-x', `${currentX.toFixed(2)}%`);
      hero.style.setProperty('--hero-light-y', `${currentY.toFixed(2)}%`);
      hero.style.setProperty('--hero-ray-angle', `${currentAngle.toFixed(2)}deg`);
      if (Math.abs(targetX - currentX) > .08 || Math.abs(targetY - currentY) > .08 || Math.abs(targetAngle - currentAngle) > .08) frame = requestAnimationFrame(paint);
      else {
        currentX = targetX;
        currentY = targetY;
        currentAngle = targetAngle;
        hero.style.setProperty('--hero-light-x', `${currentX.toFixed(2)}%`);
        hero.style.setProperty('--hero-light-y', `${currentY.toFixed(2)}%`);
        hero.style.setProperty('--hero-ray-angle', `${currentAngle.toFixed(2)}deg`);
        frame = 0;
      }
    };
    const move = event => {
      const bounds = hero.getBoundingClientRect();
      targetX = Math.max(0, Math.min(100, ((event.clientX - bounds.left) / bounds.width) * 100));
      targetY = Math.max(0, Math.min(100, ((event.clientY - bounds.top) / bounds.height) * 100));
      targetAngle = (targetX - 50) * .14;
      if (!frame) frame = requestAnimationFrame(paint);
    };
    const reset = () => {
      targetX = 50;
      targetY = 0;
      targetAngle = 0;
      if (!frame) frame = requestAnimationFrame(paint);
    };
    hero.addEventListener('pointermove', move, { passive: true });
    hero.addEventListener('pointerleave', reset, { passive: true });
  }
  initHeroLight();
  let lang = localStorage.getItem('novera_lang') || ((navigator.language || '').toLowerCase().startsWith('tr') ? 'tr' : 'en');
  const t = k => (dict[lang] && dict[lang][k]) ?? dict.tr[k] ?? k;
  const coverageGroups = [...document.querySelectorAll('[data-cover-group]')];
  function selectCoverage(button) {
    const group = button.closest('[data-cover-group]');
    if (!group) return;
    group.querySelectorAll('[data-cover-select]').forEach(item => {
      const active = item === button;
      item.classList.toggle('is-active', active);
      item.setAttribute('aria-pressed', String(active));
    });
    const title = group.querySelector('[data-cover-output-title]');
    const detail = group.querySelector('[data-cover-output-detail]');
    if (title) { title.dataset.i18n = button.dataset.coverTitle; title.textContent = t(button.dataset.coverTitle); }
    if (detail) { detail.dataset.i18n = button.dataset.coverDetail; detail.textContent = t(button.dataset.coverDetail); }
  }
  coverageGroups.forEach(group => {
    const buttons = [...group.querySelectorAll('[data-cover-select]')];
    buttons.forEach(button => {
      button.addEventListener('pointerenter', () => selectCoverage(button));
      button.addEventListener('focus', () => selectCoverage(button));
      button.addEventListener('click', () => selectCoverage(button));
    });
  });
  function refreshCoverage() {
    coverageGroups.forEach(group => selectCoverage(group.querySelector('[data-cover-select].is-active') || group.querySelector('[data-cover-select]')));
  }
  const footerText = {
    tr: { 'foot.tagline':'Bulunamayanı bulmak için.','foot.product':'Ürün','foot.legal':'Yasal','foot.support':'Destek','foot.features':'Özellikler','foot.how':'Nasıl çalışır','foot.prices':'Fiyatlar','foot.faq':'SSS','foot.tools':'Araçlar','foot.terms':'Şartlar','foot.refund':'İade','foot.dmca':'DMCA','foot.partner':'Partner','foot.security':'Güvenlik','foot.contact':'İletişim','foot.discord':'Discord','foot.privacy':'Gizlilik','foot.pin':'Oyuncu: PIN gir','foot.only':"Bu aracı yalnızca noverascanner.com'dan indir." },
    en: { 'foot.tagline':'Find what others miss.','foot.product':'Product','foot.legal':'Legal','foot.support':'Support','foot.features':'Features','foot.how':'How it works','foot.prices':'Pricing','foot.faq':'FAQ','foot.tools':'Tools','foot.terms':'Terms','foot.refund':'Refunds','foot.dmca':'DMCA','foot.partner':'Partners','foot.security':'Security','foot.contact':'Contact','foot.discord':'Discord','foot.privacy':'Privacy','foot.pin':'Players: enter PIN','foot.only':'Only download this tool from noverascanner.com.' }
  };
  function animateHeroTitle() {
    const title = document.querySelector('[data-hero-title]');
    if (!title) return;
    const words = title.textContent.trim().split(/\s+/);
    const label = words.join(' ');
    title.replaceChildren();
    title.setAttribute('aria-label', label);
    words.forEach((word, index) => {
      const span = document.createElement('span');
      span.className = 'hero-title-word';
      span.setAttribute('aria-hidden', 'true');
      span.textContent = word + (index === words.length - 1 ? '' : '\u00a0');
      span.style.animationDelay = `${index * 75}ms`;
      title.append(span);
    });
  }

  // ---------- i18n ----------
  function applyLang() {
    document.documentElement.lang = lang;
    document.querySelectorAll('[data-i18n]').forEach(el => {
      const k = el.dataset.i18n;
      if (k.endsWith('_html')) el.innerHTML = t(k);
      else el.textContent = (dict[lang]?.[k] ?? dict.tr[k]) ?? footerText[lang]?.[k] ?? k;
    });
    document.querySelectorAll('[data-lang]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.lang === lang)));
    document.querySelectorAll('[data-i18n-aria]').forEach(el => el.setAttribute('aria-label', t(el.dataset.i18nAria)));
    document.querySelectorAll('.lang-menu summary').forEach(s => { s.title = lang.toUpperCase(); });
    document.querySelectorAll('[data-current-lang]').forEach(el => { el.textContent = lang.toUpperCase(); });
    document.querySelectorAll('[data-only]').forEach(el => { el.hidden = el.dataset.only !== lang; });
    document.querySelector('[data-activation-close]')?.setAttribute('aria-label', t('activation.close'));
    const menuToggle = document.querySelector('.menu-toggle');
    if (menuToggle) menuToggle.setAttribute('aria-label', t(menuToggle.getAttribute('aria-expanded') === 'true' ? 'nav.menuClose' : 'nav.menuOpen'));
    animateHeroTitle();
    const title = document.querySelector('meta[name="novera-title"]');
    if (title) document.title = title.dataset[lang] || document.title;
    document.querySelectorAll('meta[data-tr][data-en][name="description"], meta[data-tr][data-en][property="og:title"], meta[data-tr][data-en][property="og:description"], meta[data-tr][data-en][name="twitter:title"], meta[data-tr][data-en][name="twitter:description"]')
      .forEach(meta => { meta.setAttribute('content', meta.dataset[lang] || meta.getAttribute('content') || ''); });
    const sale = (lang === 'en')
      ? ['NEW YEAR SALE', '15% off every subscription']
      : ['YILBAŞI İNDİRİMİ', 'Tüm aboneliklerde %15 indirim'];
    [document.querySelector('[data-sale-title]'), document.querySelector('[data-sale-offer]')]
      .forEach((el, i) => { if (el) el.textContent = sale[i]; });
    refreshCoverage();
    renderPlans();
  }
  document.querySelectorAll('[data-lang]').forEach(b => b.addEventListener('click', () => {
    lang = b.dataset.lang;
    localStorage.setItem('novera_lang', lang);
    b.closest('.lang-menu')?.removeAttribute('open');
    applyLang();
  }));

  const publicNav = document.querySelector('.nav');
  const menuToggle = document.querySelector('.menu-toggle');
  const setMenuOpen = open => {
    publicNav?.classList.toggle('menu-open', open);
    menuToggle?.setAttribute('aria-expanded', String(open));
    menuToggle?.setAttribute('aria-label', t(open ? 'nav.menuClose' : 'nav.menuOpen'));
  };
  menuToggle?.addEventListener('click', () => setMenuOpen(menuToggle.getAttribute('aria-expanded') !== 'true'));
  document.querySelectorAll('.nav-links a').forEach(link => link.addEventListener('click', () => setMenuOpen(false)));
  document.addEventListener('click', event => {
    if (publicNav?.classList.contains('menu-open') && !publicNav.contains(event.target)) setMenuOpen(false);
    document.querySelectorAll('.nav-legal[open]').forEach(menu => {
      if (!menu.contains(event.target)) menu.removeAttribute('open');
    });
  });
  document.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    const openLegal = document.querySelector('.nav-legal[open]');
    if (openLegal) {
      openLegal.removeAttribute('open');
      openLegal.querySelector('summary')?.focus();
    }
    if (publicNav?.classList.contains('menu-open')) {
      setMenuOpen(false);
      menuToggle?.focus();
    }
  });
  addEventListener('resize', () => { if (innerWidth > 1120) setMenuOpen(false); }, { passive: true });
  document.querySelectorAll('.socials').forEach(s => {
    s.innerHTML = '<a href="https://discord.gg/k9u7CRqNWe" target="_blank" rel="noopener" aria-label="Discord"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M19.5 5.2A16.7 16.7 0 0 0 15.4 4l-.5 1a15 15 0 0 0-5.8 0l-.5-1a16.7 16.7 0 0 0-4.1 1.2C1.9 9 1.2 12.7 1.5 16.4a16.5 16.5 0 0 0 5 2.5l1.2-1.7a10 10 0 0 1-1.8-.9l.4-.3a11.8 11.8 0 0 0 12.1 0l.4.3a10 10 0 0 1-1.8.9l1.2 1.7a16.5 16.5 0 0 0 5-2.5c.4-4.3-.7-8-2.7-11.2ZM8.5 14.1c-1.1 0-2-1-2-2.2s.9-2.2 2-2.2 2 1 2 2.2-.9 2.2-2 2.2Zm7 0c-1.1 0-2-1-2-2.2s.9-2.2 2-2.2 2 1 2 2.2-.9 2.2-2 2.2Z"/></svg></a><a href="https://www.youtube.com/@noverascanner" target="_blank" rel="noopener" aria-label="YouTube"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21.6 7.2a2.8 2.8 0 0 0-2-2C17.8 4.7 12 4.7 12 4.7s-5.8 0-7.6.5a2.8 2.8 0 0 0-2 2A29 29 0 0 0 2 12a29 29 0 0 0 .4 4.8 2.8 2.8 0 0 0 2 2c1.8.5 7.6.5 7.6.5s5.8 0 7.6-.5a2.8 2.8 0 0 0 2-2A29 29 0 0 0 22 12a29 29 0 0 0-.4-4.8ZM10 15.3V8.7l6 3.3-6 3.3Z"/></svg></a><a href="https://www.tiktok.com/@noverascanner" target="_blank" rel="noopener" aria-label="TikTok"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15.5 3h3a5.5 5.5 0 0 0 2.5 3v3a8.5 8.5 0 0 1-2.5-.7v6.5a6.2 6.2 0 1 1-6.2-6.2c.4 0 .8 0 1.2.1v3.2a3 3 0 1 0 1.8 2.9V3h.2Z"/></svg></a>';
  });
  if (publicNav && !document.querySelector('.sale-banner')) {
    const sale = document.createElement('div');
    sale.className = 'sale-banner';
    sale.innerHTML = '<span class="sale-spark" aria-hidden="true">✦</span><a data-sale-plans><b data-sale-title></b><span class="sale-separator">:</span><strong data-sale-offer></strong><span class="sale-arrow" aria-hidden="true">→</span></a>';
    sale.querySelector('[data-sale-plans]').href = location.pathname === '/' || location.pathname === '/index.html' ? '#pricing' : '/#pricing';
    const heroContent = document.querySelector('.hero .wrap');
    if ((location.pathname === '/' || location.pathname === '/index.html') && heroContent) heroContent.insertBefore(sale, heroContent.firstElementChild);
    else publicNav.parentNode.insertBefore(sale, publicNav);
  }

  // ---------- nav border on scroll ----------
  const nav = document.querySelector('.nav');
  const onScroll = () => nav && nav.classList.toggle('scrolled', scrollY > 8);
  addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  // ---------- reveal ----------
  const io = new IntersectionObserver(entries => entries.forEach(e => {
    if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); }
  }), { rootMargin: '0px 0px -80px 0px' });
  document.querySelectorAll('.reveal').forEach((el, i) => { el.style.transitionDelay = `${(i % 4) * 50}ms`; io.observe(el); });

  // ---------- scanner window replica ----------
  function buildApp(el) {
    const name = el.dataset.name;
    if (name) el.classList.add('named');
    el.innerHTML = `
      <div class="wbtns"><i></i><i></i></div>
      <div class="alogo"><img src="/shared/logo.png" alt="">${name ? `<span></span>` : ''}</div>
      <div class="acard">
        <div class="stage on" data-s="pin"><h4 data-i18n="app.pin"></h4><div class="digits">${'<i><b></b></i>'.repeat(6)}</div><p data-i18n="app.pinsub"></p><div class="abtn" data-i18n="app.start"></div></div>
        <div class="stage" data-s="scan"><div class="ring"><svg viewBox="0 0 80 80"><circle class="track" cx="40" cy="40" r="35"/><circle class="bar" cx="40" cy="40" r="35"/></svg><span>0</span></div><div class="gap"></div><h4 data-i18n="app.scan"></h4><p class="st"></p></div>
        <div class="stage" data-s="done"><div class="check"><svg viewBox="0 0 58 58" width="62%"><path d="M19 30 L26 37 L40 22"/></svg></div><div class="gap"></div><h4 data-i18n="app.done"></h4><p data-i18n="app.close"></p></div>
      </div>
      <div class="afoot" data-i18n="app.foot"></div>`;
    if (name) el.querySelector('.alogo span').textContent = name;
  }

  const sleep = ms => new Promise(r => setTimeout(r, ms));

  function show(el, s) {
    el.querySelectorAll('.stage').forEach(st => {
      if (st.dataset.s === s) { st.classList.remove('off'); st.classList.add('on'); }
      else if (st.classList.contains('on')) { st.classList.remove('on'); st.classList.add('off'); }
    });
  }

  async function demoLoop(el) {
    const cells = [...el.querySelectorAll('.digits i')];
    const bar = el.querySelector('.bar');
    const pct = el.querySelector('.ring span');
    const st = el.querySelector('.st');
    let visible = false;
    new IntersectionObserver(([e]) => { visible = e.isIntersecting; }).observe(el);

    const pins = ['482913', '730154', '519862'];
    for (let round = 0; ; round++) {
      while (!visible) await sleep(300);
      const pin = pins[round % pins.length];
      cells.forEach(c => { c.className = ''; c.querySelector('b').textContent = ''; });
      bar.style.strokeDashoffset = 220; pct.textContent = '0';
      show(el, 'pin');
      await sleep(900);
      for (let i = 0; i < 6; i++) {
        cells[i].classList.add('focus');
        await sleep(110);
        cells[i].querySelector('b').textContent = pin[i];
        cells[i].classList.add('filled');
        await sleep(190);
        cells[i].classList.remove('focus');
      }
      await sleep(320);
      const btn = el.querySelector('.abtn');
      btn.classList.add('press'); await sleep(110); btn.classList.remove('press'); await sleep(240);
      show(el, 'scan');
      const stages = ['app.s1', 'app.s2', 'app.s3', 'app.s4', 'app.s5'];
      const dur = 4600, t0 = performance.now();
      await new Promise(done => {
        const frame = now => {
          const p = Math.min(1, (now - t0) / dur);
          const eased = 1 - Math.pow(1 - p, 1.6);
          bar.style.strokeDashoffset = 220 - 220 * eased;
          pct.textContent = Math.round(eased * 100);
          st.textContent = t(stages[Math.min(stages.length - 1, Math.floor(p * stages.length))]);
          if (p < 1) requestAnimationFrame(frame); else done();
        };
        requestAnimationFrame(frame);
      });
      await sleep(300);
      show(el, 'done');
      await sleep(2600);
    }
  }

  function staticApp(el, pin) {
    el.querySelectorAll('.digits i').forEach((c, i) => { c.classList.add('filled'); c.querySelector('b').textContent = pin[i]; });
  }

  document.querySelectorAll('[data-app]').forEach(el => {
    buildApp(el);
    if (el.dataset.app === 'demo' && !reduce) demoLoop(el);
    else staticApp(el, '482913');
  });

  // accent swatches for the branding preview
  const contrast = hex => {
    const n = parseInt(hex.slice(1), 16), r = n >> 16, g = (n >> 8) & 255, b = n & 255;
    return (0.299 * r + 0.587 * g + 0.114 * b) > 150 ? '#18181a' : '#ffffff';
  };
  document.querySelectorAll('.swatches').forEach(group => {
    const target = document.getElementById(group.dataset.target);
    group.querySelectorAll('button').forEach(b => {
      b.style.background = b.dataset.color;
      b.addEventListener('click', () => {
        group.querySelectorAll('button').forEach(x => x.setAttribute('aria-pressed', String(x === b)));
        target.style.setProperty('--accent', b.dataset.color);
        target.querySelector('.abtn').style.color = contrast(b.dataset.color);
      });
    });
  });

  // ---------- pricing ----------
  let info = null;
  let billing = 'monthly';
  let usdPerTry = 0.02;
  const packageCatalog = [
    { name: 'Basic', seats: 1, products: {
      monthly: { id: '53749072', priceUsd: 5 }, quarterly: { id: '53749177', priceTry: 600 }, lifetime: { id: '53749220', priceTry: 2500 }
    } },
    { name: 'Professional', seats: 5, products: {
      monthly: { id: '53749374', priceUsd: 15 }, quarterly: { id: '53749412', priceTry: 1900 }, lifetime: { id: '53749466', priceTry: 7500 }
    } },
    { name: 'Enterprise', seats: 15, products: {
      monthly: { id: '53749487', priceUsd: 30 }, quarterly: { id: '53749511', priceTry: 3800 }, lifetime: { id: '53749528', priceTry: 15000 }
    } }
  ];
  const activationModal = document.getElementById('activationModal');
  const activationForm = document.getElementById('activationForm');
  const activationStatus = document.getElementById('activationStatus');
  function activationMessage(key, kind = '') {
    if (!activationStatus) return;
    activationStatus.textContent = t(key);
    activationStatus.className = 'activation-status' + (kind ? ` is-${kind}` : '');
    activationStatus.hidden = false;
  }
  function openActivationModal(plan, product, card) {
    if (!activationModal) return;
    activationForm?.reset();
    activationModal.dataset.productId = product.id;
    document.getElementById('activationPlanName').textContent = `${plan.name} · ${plan.seats} ${lang === 'tr' ? 'ekip koltuğu' : (plan.seats === 1 ? 'team seat' : 'team seats')} · ${t(`price.period.${billing}`)}`;
    const priceTarget = document.getElementById('activationPlanPrice');
    priceTarget.replaceChildren(...[...card.querySelector('.price').childNodes].map(node => node.cloneNode(true)));
    const shopierLink = document.getElementById('activationShopierLink');
    shopierLink.href = `https://www.shopier.com/noverascanner/${encodeURIComponent(product.id)}`;
    if (activationStatus) { activationStatus.hidden = true; activationStatus.textContent = ''; activationStatus.className = 'activation-status'; }
    activationModal.showModal();
    fetch('/api/auth/me', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
      .then(response => response.ok ? response.json() : null)
      .then(account => {
        const idField = document.getElementById('activationDiscordId');
        if (!idField) return;
        idField.readOnly = Boolean(account?.discord_id);
        if (account?.discord_id) idField.value = account.discord_id;
      }).catch(() => {});
  }
  document.querySelectorAll('[data-activation-close]').forEach(button => button.addEventListener('click', () => activationModal?.close()));
  document.querySelector('[data-activation-close]')?.setAttribute('aria-label', t('activation.close'));
  activationModal?.addEventListener('click', event => { if (event.target === activationModal) activationModal.close(); });
  activationForm?.addEventListener('submit', async event => {
    event.preventDefault();
    const button = document.getElementById('activationSubmit');
    if (!button || !activationModal?.dataset.productId) return;
    const form = new FormData(activationForm);
    button.disabled = true;
    button.textContent = t('activation.submitting');
    activationStatus.hidden = true;
    try {
      const response = await fetch('/api/shopier/activate', {
        method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify({
          orderId: form.get('orderId'), email: form.get('email'),
          productId: activationModal.dataset.productId, discordId: form.get('discordId'), serverInvite: form.get('serverInvite')
        })
      });
      const result = await response.json().catch(() => ({}));
      if (response.status === 503) throw new Error(t('activation.unavailable'));
      if (!response.ok) throw new Error(t('activation.failed'));
      if (result.authorization_required) {
        activationMessage('activation.redirecting');
        location.assign(result.redirect_url);
        return;
      }
      activationMessage('activation.success', 'success');
    } catch (error) {
      activationMessage(error instanceof TypeError ? t('activation.failed') : (error.message || t('activation.failed')), 'error');
    } finally {
      button.disabled = false;
      button.textContent = t('activation.submit');
    }
  });
  const activationReturn = new URLSearchParams(location.search).get('activation');
  if (activationReturn && activationModal) {
    const activationMessages = {
      success: ['activation.success', 'success'],
      expired: ['activation.expired', 'error'],
      'discord-mismatch': ['activation.discordMismatch', 'error'],
      failed: ['activation.failed', 'error']
    };
    const message = activationMessages[activationReturn];
    if (message) {
      activationModal.showModal();
      activationMessage(message[0], message[1]);
      history.replaceState(null, '', location.pathname + location.hash);
    }
  }
  function renderPlans() {
    const host = document.getElementById('plans');
    if (!host) return;
    host.innerHTML = '';
    packageCatalog.forEach((plan, i) => {
      const product = plan.products[billing];
      const card = document.createElement('div');
      card.className = 'plan' + (i === 1 ? ' hl' : '');
      card.innerHTML = '<h3 class="plan-title"></h3><span class="plan-sub"></span><span class="price"></span><span class="per"></span><ul class="features"><li></li><li></li></ul><div class="plan-actions"><button class="btn primary plan-select" type="button"></button><a class="btn plan-discord"></a></div>';
      card.querySelector('.plan-title').textContent = plan.name;
      card.querySelector('.plan-sub').textContent = lang === 'tr'
        ? `${plan.seats} ekip koltuğu`
        : `${plan.seats} ${plan.seats === 1 ? 'team seat' : 'team seats'}`;
      const currency = lang === 'tr' ? 'TRY' : 'USD';
      const locale = lang === 'tr' ? 'tr-TR' : 'en-US';
      const listedPrice = currency === 'TRY'
        ? (product.priceTry ?? product.priceUsd / usdPerTry)
        : (product.priceUsd ?? product.priceTry * usdPerTry);
      const money = new Intl.NumberFormat(locale, {
        style: 'currency', currency,
        minimumFractionDigits: currency === 'TRY' ? 0 : 2,
        maximumFractionDigits: currency === 'TRY' ? 0 : 2
      });
      const price = card.querySelector('.price');
      price.replaceChildren();
      const regularPrice = document.createElement('del');
      regularPrice.textContent = money.format(listedPrice);
      const discountedPrice = document.createElement('b');
      discountedPrice.textContent = money.format(listedPrice * 0.85);
      price.append(regularPrice, discountedPrice);
      card.querySelector('.per').textContent = t(`price.period.${billing}`);
      const features = card.querySelectorAll('.features li');
      features[0].textContent = t('price.feature.panel');
      features[1].textContent = t('price.feature.scans');
      const select = card.querySelector('.plan-select');
      select.textContent = t('price.select');
      select.addEventListener('click', () => openActivationModal(plan, product, card));
      const discord = card.querySelector('.plan-discord');
      const salesUrl = info?.discord_url || 'https://discord.gg/k9u7CRqNWe';
      discord.href = salesUrl; discord.target = '_blank'; discord.rel = 'noopener noreferrer'; discord.textContent = t('price.buy');
      host.appendChild(card);
    });
  }
  document.querySelectorAll('[data-billing]').forEach(b => b.addEventListener('click', () => { billing = b.dataset.billing; document.querySelectorAll('[data-billing]').forEach(x => x.classList.toggle('active', x === b)); document.getElementById('billingNote').textContent = t('price.shopierNote'); renderPlans(); }));
  {
    fetch('/api/public/info').then(r => r.json()).then(d => {
      info = d;
      renderPlans();
      document.querySelectorAll('[data-panel-link]').forEach(a => { a.href = '/panel/login.html'; });
    }).catch(() => { });
  }
  if (document.getElementById('plans')) {
    fetch('https://api.frankfurter.dev/v2/rate/try/usd').then(r => {
      if (!r.ok) throw new Error('Exchange rate unavailable');
      return r.json();
    }).then(data => {
      const rate = Number(data.rate);
      if (Number.isFinite(rate) && rate > 0) { usdPerTry = rate; renderPlans(); }
    }).catch(() => { });
  }

  // ---------- player PIN page ----------
  const form = document.getElementById('pinForm');
  if (form) {
    const boxes = [...form.querySelectorAll('.pinrow input')];
    const row = form.querySelector('.pinrow');
    const msg = document.getElementById('pinMsg');
    const go = form.querySelector('button[type=submit]');
    const say = (text, kind = '') => { msg.textContent = text; msg.className = 'pinmsg ' + kind; };
    boxes[0].focus();
    boxes.forEach((box, i) => {
      box.addEventListener('input', () => {
        box.value = box.value.replace(/\D/g, '').slice(-1);
        row.classList.remove('error');
        if (box.value && i < 5) boxes[i + 1].focus();
      });
      box.addEventListener('keydown', e => {
        if (e.key === 'Backspace' && !box.value && i > 0) { boxes[i - 1].focus(); boxes[i - 1].value = ''; e.preventDefault(); }
        if (e.key === 'ArrowLeft' && i > 0) boxes[i - 1].focus();
        if (e.key === 'ArrowRight' && i < 5) boxes[i + 1].focus();
      });
      box.addEventListener('paste', e => {
        const d = (e.clipboardData.getData('text') || '').replace(/\D/g, '').slice(0, 6);
        if (!d) return;
        e.preventDefault();
        d.split('').forEach((c, j) => { boxes[j].value = c; });
        boxes[Math.min(d.length, 5)].focus();
      });
    });
    form.addEventListener('submit', async e => {
      e.preventDefault();
      const pin = boxes.map(b => b.value).join('');
      if (!/^\d{6}$/.test(pin)) { row.classList.add('error'); say(t('pin.err.pin_format'), 'err'); return; }
      go.disabled = true;
      say(t('pin.preparing'));
      try {
        const res = await fetch('/api/download', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ pin }) });
        if (!res.ok) {
          let code = 'generic';
          if (res.status === 429) code = 'rate';
          else { try { code = (await res.json()).error || code; } catch { } }
          row.classList.add('error');
          say(dict[lang]['pin.err.' + code] ? t('pin.err.' + code) : t('pin.err.generic'), 'err');
          return;
        }
        const url = URL.createObjectURL(await res.blob());
        const a = document.createElement('a');
        a.href = url; a.download = `NoveraScanner_${pin}.exe`;
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 30000);
        say(t('pin.started'), 'ok');
      } catch { say(t('pin.err.network'), 'err'); }
      finally { go.disabled = false; }
    });

    // Short /d/{PIN} links arrive here with a prefilled PIN and start the
    // download automatically, while the normal /pin.html page stays manual.
    const preset = new URLSearchParams(location.search).get('pin') || '';
    if (/^\d{6}$/.test(preset)) {
      preset.split('').forEach((c, i) => { boxes[i].value = c; });
      setTimeout(() => form.requestSubmit(), 120);
    }
  }

  applyLang();
})();
