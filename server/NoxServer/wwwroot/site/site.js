(() => {
  const dict = window.NOX_I18N;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
  let lang = localStorage.getItem('nox_lang') || ((navigator.language || '').toLowerCase().startsWith('tr') ? 'tr' : 'en');
  const t = k => (dict[lang] && dict[lang][k]) ?? dict.tr[k] ?? k;

  // ---------- i18n ----------
  function applyLang() {
    document.documentElement.lang = lang;
    document.querySelectorAll('[data-i18n]').forEach(el => {
      const k = el.dataset.i18n;
      if (k.endsWith('_html')) el.innerHTML = t(k); else el.textContent = t(k);
    });
    document.querySelectorAll('[data-lang]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.lang === lang)));
    document.querySelectorAll('.lang-menu summary').forEach(s => { s.textContent = lang.toUpperCase(); });
    document.querySelectorAll('[data-only]').forEach(el => { el.hidden = el.dataset.only !== lang; });
    const title = document.querySelector('meta[name="nox-title"]');
    if (title) document.title = title.dataset[lang] || document.title;
    const sale = (lang === 'en')
      ? ['NEW YEAR SALE', '15% off every membership', 'ends December 31', 'See plans →']
      : ['YILBAŞI İNDİRİMİ', 'tüm aboneliklerde %15 indirim', '31 Aralık’a kadar', 'Paketleri gör →'];
    [document.querySelector('[data-sale-title]'), document.querySelector('[data-sale-offer]'), document.querySelector('[data-sale-until]'), document.querySelector('[data-sale-plans]')]
      .forEach((el, i) => { if (el) el.textContent = sale[i]; });
    renderPlans();
  }
  document.querySelectorAll('[data-lang]').forEach(b => b.addEventListener('click', () => {
    lang = b.dataset.lang;
    localStorage.setItem('nox_lang', lang);
    applyLang();
  }));

  const publicNav = document.querySelector('.nav');
  if (publicNav && !document.querySelector('.sale-banner')) {
    const sale = document.createElement('div');
    sale.className = 'sale-banner';
    sale.innerHTML = '<span class="sale-spark">✦</span><b data-sale-title></b><strong data-sale-offer></strong><span class="sale-until" data-sale-until></span><a href="#pricing" data-sale-plans></a>';
    publicNav.parentNode.insertBefore(sale, publicNav);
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
      <div class="alogo"><img src="/shared/logo.svg" alt="">${name ? `<span></span>` : ''}</div>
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
  function renderPlans() {
    const host = document.getElementById('plans');
    if (!host) return;
    if (!info) { host.innerHTML = `<p style="color:var(--dim)">${t('price.loading')}</p>`; return; }
    host.innerHTML = '';
    const plans = info.plans.slice(0, 3);
    const titles = ['Single', 'Enterprise 5', 'Enterprise 10'];
    const features = ['Unlimited scan PINs & results', 'Custom strings + VirusTotal', 'Full deleted-file forensics'];
    const estimatedPrices = [5, 15, 30];
    plans.forEach((p, i) => {
      const card = document.createElement('div');
      card.className = 'plan' + (i === 1 ? ' hl' : '');
      const badge = i === 1 ? '<span class="badge">MOST POPULAR</span>' : '';
      const seatText = i === 0 ? '1 scanner seat' : `Up to ${p.sessions} staff seats`;
      card.innerHTML = `${badge}<span class="plan-title">${titles[i] || 'Plan'}</span><span class="plan-sub">${seatText}</span><span class="price"></span><span class="per">Per seat, billed monthly</span><ul class="features">${features.map(x => `<li>${x}</li>`).join('')}</ul><a class="btn"></a>`;
      const price = card.querySelector('.price');
      const parsed = p.price && Number.parseFloat(String(p.price).replace(/[^0-9.]/g, ''));
      const base = Number.isFinite(parsed) ? parsed : estimatedPrices[i];
      const originalValue = billing === 'quarterly' ? base * 2.5 : billing === 'lifetime' ? base * 10 : base;
      const value = originalValue * 0.85;
      const money = n => `$${n % 1 ? n.toFixed(2) : n}`;
      price.innerHTML = `<del>${money(originalValue)}</del><b>${money(value)}</b>`;
      if (!Number.isFinite(parsed)) price.classList.add('ask');
      const period = card.querySelector('.per');
      period.textContent = lang === 'tr'
        ? (billing === 'lifetime' ? 'Tek seferlik ödeme' : billing === 'quarterly' ? '3 aylık toplam fiyat' : 'Aylık toplam fiyat')
        : (billing === 'lifetime' ? 'One-time payment' : billing === 'quarterly' ? '3-month total price' : 'Monthly total price');
      const a = card.querySelector('a');
      const salesUrl = info.discord_url || 'https://discord.gg/nvt7mWwCwR';
      a.href = salesUrl; a.target = '_blank'; a.rel = 'noopener'; a.textContent = t('price.buy');
      a.classList.add('primary');
      host.appendChild(card);
    });
  }
  document.querySelectorAll('[data-billing]').forEach(b => b.addEventListener('click', () => { billing = b.dataset.billing; document.querySelectorAll('[data-billing]').forEach(x => x.classList.toggle('active', x === b)); document.getElementById('billingNote').textContent = billing === 'lifetime' ? 'One-time payment. Lifetime access.' : billing === 'quarterly' ? 'Billed every 3 months. Save 40%.' : 'Billed monthly. Cancel anytime.'; renderPlans(); }));
  {
    fetch('/api/public/info').then(r => r.json()).then(d => {
      info = d;
      renderPlans();
      document.querySelectorAll('[data-panel-link]').forEach(a => { a.href = '/panel/'; });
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
        a.href = url; a.download = `NoxScanner_${pin}.exe`;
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
