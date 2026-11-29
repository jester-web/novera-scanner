(async () => {
  const { esc, api, toast, say, contrastOn } = Nox;
  const me = await Nox.shell('custom', { title: 'Özelleştirme', subtitle: 'Tarama aracının görünüşü ve Discord bildirimi.' });
  if (!(me.role === 'super' || me.team_role === 'owner' || me.team_role === 'staff')) { location.href = '/panel/'; return; }

  const T = {
    en: { pin: 'Enter your PIN', sub: '6 digits, from your server administrator', start: 'Start Scan', scan: 'Analyzing your system', stage: 'Scanning process memory traces…', done: 'Scan complete', close: 'You may now close this window.', foot: 'Only download this tool from noxscanner.com — other sources cannot be trusted.' },
    tr: { pin: "PIN'ini gir", sub: '6 haneli, sunucu yöneticinden', start: 'Taramayı başlat', scan: 'Sistem analiz ediliyor', stage: 'Bellek izleri taranıyor…', done: 'Tarama tamamlandı', close: 'Bu pencereyi kapatabilirsin.', foot: "Bu aracı yalnızca noxscanner.com'dan indir — başka kaynaklara güvenilemez." }
  };

  const b = await api('/api/team/branding');
  const state = {
    name: b.brand_name || '',
    color: b.brand_color || '#f4f4f5',
    lang: b.scan_lang || 'en',
    logo: b.brand_logo || null,
    logoChanged: false, removeLogo: false,
    view: 'pin'
  };

  const nameEl = document.getElementById('brandName');
  const hookEl = document.getElementById('webhook');
  const pick = document.getElementById('colorPick');
  nameEl.value = state.name;
  hookEl.value = b.webhook_url || '';

  const pv = document.getElementById('pv');
  function draw() {
    const t = T[state.lang];
    pv.style.setProperty('--accent', state.color);
    pv.style.setProperty('--on-accent', contrastOn(state.color));
    pv.classList.toggle('named', !!state.name);
    const card = {
      pin: `<h4>${esc(t.pin)}</h4><div class="dg">${'482913'.split('').map((d, i) => `<i class="${i === 5 ? 'f' : ''}">${i < 5 ? d : ''}</i>`).join('')}</div><p>${esc(t.sub)}</p><div class="bt">${esc(t.start)}</div>`,
      scan: `<div class="rg"><svg viewBox="0 0 80 80"><circle class="tr" cx="40" cy="40" r="35"/><circle class="br" cx="40" cy="40" r="35"/></svg><span>63</span></div><h4>${esc(t.scan)}</h4><p>${esc(t.stage)}</p>`,
      done: `<div class="ck"><svg viewBox="0 0 58 58" width="62%"><path d="M19 30 L26 37 L40 22"/></svg></div><h4>${esc(t.done)}</h4><p>${esc(t.close)}</p>`
    }[state.view];
    pv.innerHTML = `<div class="wb"><i></i><i></i></div>
      <div class="lg"><img alt="">${state.name ? '<span></span>' : ''}</div>
      <div class="cd">${card}</div>
      <div class="ft">${esc(t.foot)}</div>`;
    pv.querySelector('.lg img').src = state.logo || '/shared/logo.svg';
    if (state.name) pv.querySelector('.lg span').textContent = state.name;
    document.getElementById('logoThumb').querySelector('img').src = state.logo || '/shared/logo.svg';
    document.querySelectorAll('#colors button').forEach(x => x.setAttribute('aria-pressed', String(x.dataset.c.toLowerCase() === state.color.toLowerCase())));
    pick.value = state.color;
    document.getElementById('colorHex').textContent = state.color.toUpperCase();
    document.querySelectorAll('#lang button').forEach(x => x.setAttribute('aria-pressed', String(x.dataset.l === state.lang)));
  }

  document.querySelectorAll('#colors button').forEach(x => {
    x.style.background = x.dataset.c;
    x.addEventListener('click', () => { state.color = x.dataset.c; draw(); });
  });
  pick.addEventListener('input', () => { state.color = pick.value; draw(); });
  nameEl.addEventListener('input', () => { state.name = nameEl.value.trim(); draw(); });
  document.querySelectorAll('#lang button').forEach(x => x.addEventListener('click', () => { state.lang = x.dataset.l; draw(); }));
  document.getElementById('pvTabs').addEventListener('click', e => {
    const t = e.target.closest('button'); if (!t) return;
    state.view = t.dataset.v;
    document.querySelectorAll('#pvTabs button').forEach(x => x.classList.toggle('active', x === t));
    draw();
  });

  // Logo: shrink to 256 px so the downloaded EXE stays small.
  document.getElementById('logoFile').addEventListener('change', async e => {
    const file = e.target.files[0];
    if (!file) return;
    try {
      const img = await new Promise((res, rej) => { const i = new Image(); i.onload = () => res(i); i.onerror = rej; i.src = URL.createObjectURL(file); });
      const s = Math.min(1, 256 / Math.max(img.width, img.height));
      const c = document.createElement('canvas');
      c.width = Math.round(img.width * s); c.height = Math.round(img.height * s);
      c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
      let data = c.toDataURL('image/png');
      if (data.length > 190000) data = c.toDataURL('image/jpeg', 0.88);
      state.logo = data; state.logoChanged = true; state.removeLogo = false;
      draw();
    } catch { toast('Görsel okunamadı.', true); }
    e.target.value = '';
  });
  document.getElementById('logoRemove').addEventListener('click', () => { state.logo = null; state.removeLogo = true; state.logoChanged = false; draw(); });

  document.getElementById('save').addEventListener('click', async ev => {
    const btn = ev.currentTarget;
    btn.disabled = true;
    try {
      await api('/api/team/branding', {
        body: {
          brandName: state.name, brandColor: state.color, scanLang: state.lang, webhookUrl: hookEl.value.trim(),
          logo: state.logoChanged ? state.logo : null, removeLogo: state.removeLogo
        }
      });
      state.logoChanged = false; state.removeLogo = false;
      say(document.getElementById('saveMsg'), '');
      toast('Kaydedildi. Yeni indirilen tarayıcılarda geçerli.');
    } catch (err) { say(document.getElementById('saveMsg'), err.message, 'err'); }
    finally { btn.disabled = false; }
  });

  document.getElementById('testHook').addEventListener('click', async () => {
    const msg = document.getElementById('hookMsg');
    say(msg, 'Gönderiliyor…');
    try { await api('/api/team/webhook-test', { body: {} }); say(msg, 'Mesaj gönderildi. Kanalı kontrol et.', 'ok'); }
    catch (err) { say(msg, err.message, 'err'); }
  });

  draw();
})();
