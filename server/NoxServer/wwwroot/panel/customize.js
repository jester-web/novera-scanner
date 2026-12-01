(async () => {
  const { esc, api, toast, say, contrastOn } = Nox;
  const me = await Nox.shell('custom');
  if (!(me.role === 'super' || me.team_role === 'owner' || me.team_role === 'staff')) { location.href = '/panel/'; return; }

  const T = {
    en: { pin: 'Enter your PIN', sub: '6 digits, from your server administrator', start: 'Start Scan', scan: 'Scanning', stage: 'Scanning process memory traces…', done: 'Scan complete', close: 'You may now close this window.', foot: 'Only download this tool from noxscanner.com — other sources cannot be trusted.' },
    tr: { pin: "PIN'ini gir", sub: '6 haneli, sunucu yöneticinden', start: 'Taramayı başlat', scan: 'Scanning', stage: 'Bellek izleri taranıyor…', done: 'Tarama tamamlandı', close: 'Bu pencereyi kapatabilirsin.', foot: "Bu aracı yalnızca noxscanner.com'dan indir — başka kaynaklara güvenilemez." }
  };

  const b = await api('/api/team/branding');
  let pick, pv;
  const state = {
    name: b.brand_name || '',
    color: b.brand_color || '#f4f4f5',
    lang: b.scan_lang || 'en',
    logo: b.brand_logo || null, background: b.background_image || null,
    logoChanged: false, removeLogo: false, backgroundChanged: false, removeBackground: false,
    view: 'pin',
    texts: JSON.parse(localStorage.getItem('nox_design_texts') || '{}'),
    bgOpacity: +(localStorage.getItem('nox_bg_opacity') ?? .35),
    bgBlur: +(localStorage.getItem('nox_bg_blur') || 0)
  };
  ['brandTag','warning','pinTitle','pinDesc','pinButton','loadTitle','scanTitle','doneTitle','doneDesc'].forEach(k => { const v = b[{brandTag:'brand_tag',warning:'warning_text',pinTitle:'pin_title',pinDesc:'pin_desc',pinButton:'pin_button',loadTitle:'load_title',scanTitle:'scan_title',doneTitle:'done_title',doneDesc:'done_desc'}[k]]; if (v) state.texts[k] = v; });
  if (state.texts.scanTitle === 'Analyzing your system' || state.texts.scanTitle === 'Sistem analiz ediliyor' || state.texts.scanTitle === 'Scanning') state.texts.scanTitle = 'Scanning your system';

  const designerTabs = document.querySelector('.designer-tabs');
  const palettePanel = document.querySelector('.designer-panel');
  const extraPanel = document.createElement('section');
  extraPanel.className = 'card card-pad designer-extra';
  extraPanel.innerHTML = `<div data-extra="texts" hidden><div class="card-eyebrow">TEXTS</div><div class="tx-grid">
    <label class="field">Brand name<input class="input" data-tx="brandName" maxlength="40"></label><label class="field">Brand tag<input class="input" data-tx="brandTag" maxlength="40"></label><label class="field">Warning line<textarea class="input" data-tx="warning"></textarea></label><label class="field">PIN title<input class="input" data-tx="pinTitle"></label><label class="field">Hint under the boxes<input class="input" data-tx="pinDesc"></label><label class="field">Button label<input class="input" data-tx="pinButton"></label><label class="field">Loading title<input class="input" data-tx="loadTitle"></label><label class="field">Scanning title<input class="input" data-tx="scanTitle"></label><label class="field">Finish title<input class="input" data-tx="doneTitle"></label><label class="field">Finish hint<input class="input" data-tx="doneDesc"></label></div></div><div data-extra="brand" hidden><div class="card-eyebrow">BRAND</div><p class="muted">Logo, renk ve araç dili ayarlarını Palette bölümündeki alanlardan yönetebilirsin.</p></div><div data-extra="options" hidden><div class="card-eyebrow">BACKGROUND TUNING</div><label class="range-label">Opacity <output id="bgOpacityOut"></output></label><input type="range" id="bgOpacity" min="0" max="100"><label class="range-label">Blur <output id="bgBlurOut"></output></label><input type="range" id="bgBlur" min="0" max="24"><p class="hint">Düşük opacity ve hafif blur metinlerin okunabilirliğini artırır.</p></div>`;
  extraPanel.querySelector('[data-tx="loadTitle"]')?.closest('label')?.remove();
  extraPanel.querySelector('[data-tx="doneDesc"]')?.closest('label')?.remove();
  extraPanel.querySelector('[data-extra="brand"]').innerHTML += '<label class="field" style="margin-top:16px">Background image<input type="file" id="backgroundFile" accept="image/png,image/jpeg,image/webp"></label><button class="btn sm ghost" type="button" id="backgroundRemove">Remove background</button>';
  designerTabs.after(extraPanel);
  const nameEl = document.getElementById('brandName');
  const defaults={brandName:state.name,brandTag:'Scanner',warning:'Only download this tool from noxscanner.com — other sources cannot be trusted.',pinTitle:'Enter your PIN',pinDesc:'6 digits, from your server administrator',pinButton:'Start Scan',loadTitle:'Finalizing report…',scanTitle:'Scanning your system',doneTitle:'Scan complete',doneDesc:'You may now close this window.'};
  state.texts.brandName = state.name;
  Object.entries(defaults).forEach(([k,v])=>{state.texts[k]=k==='brandName'?state.name:(state.texts[k]||v);const el=extraPanel.querySelector(`[data-tx="${k}"]`);if(el){el.value=state.texts[k];el.addEventListener('input',()=>{state.texts[k]=el.value;if(k==='brandName'){state.name=el.value.trim();nameEl.value=el.value}localStorage.setItem('nox_design_texts',JSON.stringify(state.texts));draw()})}});
  const opacity=extraPanel.querySelector('#bgOpacity'),blur=extraPanel.querySelector('#bgBlur');opacity.value=state.bgOpacity*100;blur.value=state.bgBlur;const updateOptions=()=>{state.bgOpacity=opacity.value/100;state.bgBlur=+blur.value;localStorage.setItem('nox_bg_opacity',state.bgOpacity);localStorage.setItem('nox_bg_blur',state.bgBlur);extraPanel.querySelector('#bgOpacityOut').textContent=Math.round(state.bgOpacity*100)+'%';extraPanel.querySelector('#bgBlurOut').textContent=state.bgBlur+'px';if(pick&&pv)draw()};opacity.oninput=updateOptions;blur.oninput=updateOptions;updateOptions();
  const showDesignerTab = tab => { palettePanel.hidden = tab !== 'palette'; extraPanel.hidden = tab === 'palette'; extraPanel.querySelectorAll('[data-extra]').forEach(x => x.hidden = x.dataset.extra !== tab); };
  showDesignerTab('palette');
  designerTabs.addEventListener('click',e=>{const b=e.target.closest('button');if(!b)return;designerTabs.querySelectorAll('button').forEach(x=>x.classList.toggle('active',x===b));showDesignerTab(['palette','texts','brand','options'][[...designerTabs.children].indexOf(b)])});

  pick = document.getElementById('colorPick');
  nameEl.value = state.name;

  pv = document.getElementById('pv');
  function draw() {
    const base = T[state.lang];
    const t = { pin: state.texts.pinTitle || base.pin, sub: state.texts.pinDesc || base.sub, start: state.texts.pinButton || base.start, scan: state.texts.scanTitle || base.scan, stage: state.texts.loadTitle || base.stage, done: state.texts.doneTitle || base.done, close: state.texts.doneDesc || base.close, foot: state.texts.warning || base.foot };
    const scanning = state.view === 'scan';
    pv.style.setProperty('--accent', state.color);
    pv.style.setProperty('--on-accent', contrastOn(state.color));
    pv.classList.toggle('named', !!state.name);
    pv.classList.toggle('scanning', scanning);
    const card = {
      pin: `<h4>${esc(t.pin)}</h4><div class="dg">${'482913'.split('').map((d, i) => `<i class="${i === 5 ? 'f' : ''}">${i < 5 ? d : ''}</i>`).join('')}</div><p>${esc(t.sub)}</p><div class="bt">${esc(t.start)}</div>`,
      scan: '',
      done: `<div class="ck"><svg viewBox="0 0 58 58" width="62%"><path d="M19 30 L26 37 L40 22"/></svg></div><h4>${esc(t.done)}</h4><p>${esc(t.close)}</p>`
    }[state.view];
    pv.innerHTML = `${state.background ? `<img class="preview-background" src="${state.background}" alt="">` : ''}<div class="wb"><i></i><i></i></div>
      ${scanning
        ? `<div class="scan-preview"><div class="scan-brand"><i></i><span>${esc(state.name ? `${state.name}${state.texts.brandTag ? ` ${state.texts.brandTag}` : ''}` : 'Nox Scanner')}</span></div><div class="scan-progress"><div class="scan-head"><span>${esc(t.scan)}</span><b>50%</b></div><div class="scanbar"><i style="width:50%"></i></div></div></div>`
        : `<div class="lg"><img alt="">${state.name ? '<span></span>' : ''}</div><div class="cd">${card}</div><div class="ft">${esc(t.foot)}</div>`}`;
    const previewBg = pv.querySelector('.preview-background');
    if (previewBg) { previewBg.style.opacity = state.bgOpacity; previewBg.style.filter = `blur(${state.bgBlur}px)`; }
    const logoImage = pv.querySelector('.lg img');
    if (logoImage) logoImage.src = state.logo || '/shared/logo.svg';
    const logoName = pv.querySelector('.lg span');
    if (logoName && state.name) logoName.textContent = state.name;
    const logoThumb = document.getElementById('logoThumb')?.querySelector('img');
    if (logoThumb) logoThumb.src = state.logo || '/shared/logo.svg';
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
  nameEl.addEventListener('input', () => { state.name = nameEl.value.trim(); state.texts.brandName = nameEl.value; const tx = extraPanel.querySelector('[data-tx="brandName"]'); if (tx) tx.value = nameEl.value; draw(); });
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
  document.getElementById('backgroundFile').addEventListener('change', async e => { const file=e.target.files[0]; if(!file)return; let url; try { url=URL.createObjectURL(file); const img=await new Promise((ok,no)=>{const i=new Image();i.onload=()=>ok(i);i.onerror=no;i.src=url}); const c=document.createElement('canvas'); const s=Math.min(1,1600/Math.max(img.width,img.height)); c.width=Math.round(img.width*s); c.height=Math.round(img.height*s); c.getContext('2d').drawImage(img,0,0,c.width,c.height); state.background=c.toDataURL('image/jpeg',.82); state.backgroundChanged=true; state.removeBackground=false; draw(); } catch { toast('Arka plan görseli okunamadı.', true); } finally { if(url) URL.revokeObjectURL(url); e.target.value=''; } });
  document.getElementById('backgroundRemove').addEventListener('click',()=>{state.background=null;state.backgroundChanged=false;state.removeBackground=true;draw()});

  document.getElementById('save').addEventListener('click', async ev => {
    const btn = ev.currentTarget;
    btn.disabled = true;
    try {
      await api('/api/team/branding', {
        body: {
          brandName: state.name, brandColor: state.color, scanLang: state.lang, webhookUrl: null,
          logo: state.logoChanged ? state.logo : null, removeLogo: state.removeLogo,
          background: state.backgroundChanged ? state.background : null, removeBackground: state.removeBackground, bgOpacity: state.bgOpacity, bgBlur: state.bgBlur,
          brandTag: state.texts.brandTag, warning: state.texts.warning, pinTitle: state.texts.pinTitle, pinDesc: state.texts.pinDesc,
          pinButton: state.texts.pinButton, loadTitle: state.texts.loadTitle, scanTitle: state.texts.scanTitle, doneTitle: state.texts.doneTitle, doneDesc: state.texts.doneDesc
        }
      });
      state.logoChanged = false; state.removeLogo = false; state.backgroundChanged = false; state.removeBackground = false;
      say(document.getElementById('saveMsg'), '');
      toast('Kaydedildi. Yeni indirilen tarayıcılarda geçerli.');
    } catch (err) { say(document.getElementById('saveMsg'), err.message, 'err'); }
    finally { btn.disabled = false; }
  });

  draw();
})();
