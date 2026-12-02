(() => {
  const { esc, api, toast, say, contrastOn } = Novera;

  const text = {
    en: { pin: 'Enter your PIN', sub: '6 digits, from your server administrator', start: 'Start Scan', scan: 'Scanning', done: 'Scan complete' },
    tr: { pin: "PIN'ini gir", sub: '6 haneli, sunucu yöneticinden', start: 'Taramayı başlat', scan: 'Tarama sürüyor', done: 'Tarama tamamlandı' }
  };
  const maxUploadBytes = 12 * 1024 * 1024;
  const maxDataUrlLength = 850000;

  const byId = id => document.getElementById(id);
  const clamp = (value, min, max) => Math.min(max, Math.max(min, value));
  const numberOr = (value, fallback) => {
    if (value === null || value === undefined || value === '') return fallback;
    const number = Number(value);
    return Number.isFinite(number) ? number : fallback;
  };

  async function init() {
    const me = await Novera.shell('custom');
    if (!(me.role === 'super' || me.team_role === 'owner')) {
      location.href = '/panel/';
      return;
    }

    const b = await api('/api/team/branding');
    const state = {
      tag: b.brand_tag || '',
      color: /^#[0-9a-f]{6}$/i.test(b.brand_color || '') ? b.brand_color : '#f4f4f5',
      background: b.background_image || null,
      backgroundChanged: false,
      removeBackground: false,
      bgOpacity: clamp(numberOr(b.bg_opacity, .35), 0, 1),
      bgBlur: clamp(numberOr(b.bg_blur, 0), 0, 24),
      lang: b.scan_lang === 'tr' ? 'tr' : 'en',
      view: 'pin',
      saving: false
    };
    const original = {};

    const tagInput = byId('brandTag');
    const colorPick = byId('colorPick');
    const preview = byId('pv');
    const opacity = byId('bgOpacity');
    const blur = byId('bgBlur');
    const opacityOut = byId('bgOpacityOut');
    const blurOut = byId('bgBlurOut');
    const fileInput = byId('backgroundFile');
    const backgroundStatus = byId('backgroundStatus');
    const removeBackground = byId('backgroundRemove');
    const saveButton = byId('save');
    const saveStatus = byId('saveStatus');
    const saveMessage = byId('saveMsg');

    tagInput.value = state.tag;
    opacity.value = String(Math.round(state.bgOpacity * 100));
    blur.value = String(state.bgBlur);
    original.tag = state.tag;
    original.color = state.color;
    original.lang = state.lang;
    original.background = state.background;
    original.bgOpacity = state.bgOpacity;
    original.bgBlur = state.bgBlur;

    function isDirty() {
      return state.tag !== original.tag || state.color !== original.color || state.lang !== original.lang ||
        state.backgroundChanged || state.removeBackground || state.bgOpacity !== original.bgOpacity || state.bgBlur !== original.bgBlur;
    }

    function updateSaveState() {
      const dirty = isDirty();
      saveButton.disabled = !dirty || state.saving;
      saveButton.classList.toggle('is-dirty', dirty);
      saveStatus.textContent = state.saving ? 'Kaydediliyor…' : dirty ? 'Kaydedilmemiş değişiklikler' : 'Değişiklik yok';
      saveStatus.dataset.state = state.saving ? 'saving' : dirty ? 'dirty' : 'clean';
    }

    function updateBackgroundState() {
      if (scanning && state.background && !state.removeBackground) {
        backgroundStatus.textContent = state.backgroundChanged ? 'Yeni görsel hazır' : 'Kayıtlı arka plan görseli';
        removeBackground.disabled = false;
      } else {
        backgroundStatus.textContent = 'Henüz arka plan seçilmedi';
        removeBackground.disabled = !state.background || state.removeBackground;
      }
    }

    function draw() {
      const t = text[state.lang] || text.en;
      const scanning = state.view === 'scan';
      const subtitle = state.tag ? `<span>${esc(state.tag)}</span>` : '';
      preview.style.setProperty('--accent', state.color);
      preview.style.setProperty('--on-accent', contrastOn(state.color));
      preview.classList.toggle('scanning', scanning);
      preview.classList.toggle('named', Boolean(state.tag));

      const card = state.view === 'pin'
        ? `<h4>${esc(t.pin)}</h4><div class="dg">${'482913'.split('').map((digit, index) => `<i class="${index === 5 ? 'f' : ''}">${index < 5 ? digit : ''}</i>`).join('')}</div><p>${esc(t.sub)}</p><div class="bt">${esc(t.start)}</div>`
        : state.view === 'done'
          ? `<div class="ck"><svg viewBox="0 0 58 58" width="62%" aria-hidden="true"><path d="M19 30 L26 37 L40 22"/></svg></div><h4>${esc(t.done)}</h4>`
          : '';

      preview.innerHTML = `${scanning
        ? `<div class="scan-preview"><div class="scan-brand"><i aria-hidden="true"></i><div><strong>Novera Scanner</strong>${subtitle}</div></div><div class="scan-progress"><div class="scan-head"><span>${esc(t.scan)}</span><b>50%</b></div><div class="scanbar"><i style="width:50%"></i></div></div></div>`
        : `<div class="lg"><img src="/shared/logo.png" alt=""><strong>Novera Scanner</strong>${subtitle}</div><div class="cd">${card}</div>`}`;

      if (state.background && !state.removeBackground) {
        const image = document.createElement('img');
        image.className = 'preview-background';
        image.alt = '';
        image.setAttribute('aria-hidden', 'true');
        image.src = state.background;
        image.style.opacity = String(state.bgOpacity);
        image.style.filter = `blur(${state.bgBlur}px)`;
        preview.prepend(image);
      }

      document.querySelectorAll('#colors button[data-c]').forEach(button => {
        button.setAttribute('aria-pressed', String(button.dataset.c.toLowerCase() === state.color.toLowerCase()));
      });
      colorPick.value = state.color;
      byId('colorHex').textContent = state.color.toUpperCase();
      opacityOut.textContent = `${Math.round(state.bgOpacity * 100)}%`;
      blurOut.textContent = `${state.bgBlur}px`;
      opacity.style.setProperty('--range-progress', `${Math.round(state.bgOpacity * 100)}%`);
      blur.style.setProperty('--range-progress', `${Math.round((state.bgBlur / 24) * 100)}%`);

      document.querySelectorAll('[data-scan-lang]').forEach(button => {
        button.setAttribute('aria-pressed', String(button.dataset.scanLang === state.lang));
      });
      document.querySelectorAll('#pvTabs [data-v]').forEach(button => {
        const active = button.dataset.v === state.view;
        button.classList.toggle('active', active);
        button.setAttribute('aria-selected', String(active));
        button.tabIndex = active ? 0 : -1;
      });
      updateBackgroundState();
      updateSaveState();
    }

    document.querySelectorAll('#colors button[data-c]').forEach(button => {
      button.style.background = button.dataset.c;
      button.addEventListener('click', () => {
        state.color = button.dataset.c;
        say(saveMessage, '');
        draw();
      });
    });
    colorPick.addEventListener('input', () => {
      state.color = colorPick.value;
      say(saveMessage, '');
      draw();
    });
    tagInput.addEventListener('input', () => {
      state.tag = tagInput.value;
      say(saveMessage, '');
      draw();
    });
    opacity.addEventListener('input', () => {
      state.bgOpacity = Number(opacity.value) / 100;
      draw();
    });
    blur.addEventListener('input', () => {
      state.bgBlur = Number(blur.value);
      draw();
    });
    document.querySelectorAll('[data-scan-lang]').forEach(button => {
      button.addEventListener('click', () => {
        state.lang = button.dataset.scanLang === 'tr' ? 'tr' : 'en';
        say(saveMessage, '');
        draw();
      });
    });
    byId('pvTabs').addEventListener('click', event => {
      const button = event.target.closest('[data-v]');
      if (!button) return;
      state.view = button.dataset.v;
      draw();
    });
    byId('pvTabs').addEventListener('keydown', event => {
      if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
      const tabs = [...byId('pvTabs').querySelectorAll('[data-v]')];
      const current = tabs.findIndex(tab => tab.getAttribute('aria-selected') === 'true');
      const next = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : (current + (event.key === 'ArrowRight' ? 1 : tabs.length - 1)) % tabs.length;
      event.preventDefault();
      tabs[next].focus();
      tabs[next].click();
    });

    byId('backgroundChoose').addEventListener('click', () => fileInput.click());
    fileInput.addEventListener('change', async event => {
      const file = event.target.files && event.target.files[0];
      if (!file) return;
      if (!['image/png', 'image/jpeg', 'image/webp'].includes(file.type)) {
        toast('PNG, JPG veya WEBP biçiminde bir görsel seç.', true);
        fileInput.value = '';
        return;
      }
      if (file.size > maxUploadBytes) {
        toast('Görsel 12 MB sınırını aşıyor.', true);
        fileInput.value = '';
        return;
      }

      let objectUrl;
      try {
        objectUrl = URL.createObjectURL(file);
        const image = await new Promise((resolve, reject) => {
          const loaded = new Image();
          loaded.onload = () => resolve(loaded);
          loaded.onerror = () => reject(new Error('Görsel okunamadı.'));
          loaded.src = objectUrl;
        });
        if (!image.naturalWidth || !image.naturalHeight) throw new Error('Görsel boyutları okunamadı.');

        let compressed = null;
        for (const maxSide of [1600, 1350, 1100, 900, 720]) {
          const scale = Math.min(1, maxSide / Math.max(image.naturalWidth, image.naturalHeight));
          const canvas = document.createElement('canvas');
          canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
          canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
          const context = canvas.getContext('2d');
          if (!context) throw new Error('Görsel düzenleyici başlatılamadı.');
          context.fillStyle = '#101011';
          context.fillRect(0, 0, canvas.width, canvas.height);
          context.drawImage(image, 0, 0, canvas.width, canvas.height);

          for (const quality of [.84, .76, .68, .60, .52]) {
            const candidate = canvas.toDataURL('image/jpeg', quality);
            if (candidate.length <= maxDataUrlLength) {
              compressed = candidate;
              break;
            }
          }
          if (compressed) break;
        }
        if (!compressed) throw new Error('Bu görsel sunucu sınırının altına sıkıştırılamadı. Daha küçük bir görsel seç.');

        state.background = compressed;
        state.backgroundChanged = true;
        state.removeBackground = false;
        say(saveMessage, '');
        draw();
      } catch (error) {
        toast(error.message || 'Arka plan görseli hazırlanamadı.', true);
      } finally {
        if (objectUrl) URL.revokeObjectURL(objectUrl);
        fileInput.value = '';
      }
    });
    removeBackground.addEventListener('click', () => {
      state.background = null;
      state.backgroundChanged = false;
      state.removeBackground = Boolean(original.background);
      say(saveMessage, '');
      draw();
    });

    saveButton.addEventListener('click', async () => {
      if (!isDirty() || state.saving) return;
      state.saving = true;
      saveButton.disabled = true;
      say(saveMessage, '');
      updateSaveState();
      try {
        await api('/api/team/branding', {
          body: {
            brandName: b.brand_name || 'Novera Scanner',
            brandColor: state.color,
            scanLang: state.lang,
            brandTag: state.tag,
            // This endpoint writes all customization text fields; pass their current values through unchanged.
            warning: b.warning_text ?? null,
            pinTitle: b.pin_title ?? null,
            pinDesc: b.pin_desc ?? null,
            pinButton: b.pin_button ?? null,
            loadTitle: b.load_title ?? null,
            scanTitle: b.scan_title ?? null,
            doneTitle: b.done_title ?? null,
            doneDesc: b.done_desc ?? null,
            background: state.backgroundChanged ? state.background : null,
            removeBackground: state.removeBackground,
            bgOpacity: state.bgOpacity,
            bgBlur: state.bgBlur
          }
        });
        original.tag = state.tag;
        original.color = state.color;
        original.lang = state.lang;
        original.background = state.removeBackground ? null : state.background;
        original.bgOpacity = state.bgOpacity;
        original.bgBlur = state.bgBlur;
        state.backgroundChanged = false;
        state.removeBackground = false;
        b.brand_name = b.brand_name || 'Novera Scanner';
        b.brand_tag = state.tag;
        b.brand_color = state.color;
        b.scan_lang = state.lang;
        b.background_image = state.background;
        say(saveMessage, 'Ayarlar kaydedildi. Yeni indirilen araçlarda kullanılır.');
        toast('Özelleştirme ayarları kaydedildi.');
      } catch (error) {
        say(saveMessage, error.message || 'Ayarlar kaydedilemedi.', 'err');
      } finally {
        state.saving = false;
        draw();
      }
    });

    draw();
  }

  init().catch(error => {
    const status = byId('saveStatus');
    const message = byId('saveMsg');
    if (status) {
      status.textContent = 'Ayarlar yüklenemedi';
      status.dataset.state = 'error';
    }
    if (message) say(message, error.message || 'Özelleştirme ayarları yüklenemedi.', 'err');
    toast(error.message || 'Özelleştirme ayarları yüklenemedi.', true);
  });
})();
