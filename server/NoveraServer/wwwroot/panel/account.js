(async () => {
  const { esc, api, fmt, L, isUnlimitedSub, subscribe, toast, say } = Novera;
  const page = document.getElementById('accountPage');
  let me = await Novera.shell('account', { title: 'Hesap', subtitle: 'Hesabın, abonelik durumun ve bildirimlerin.' });
  let settings = me.can_manage ? await api('/api/account/settings') : { webhook_url: null, can_edit: false };
  let lastSnapshot = '';

  function discordCreated(id) {
    try {
      if (!id) return '—';
      return new Date(Number((BigInt(id) >> 22n)) + 1420070400000).toLocaleDateString('tr-TR', { day: 'numeric', month: 'long', year: 'numeric' });
    } catch { return '—'; }
  }

  function render() {
    const role = L.role[me.role === 'super' ? 'super' : me.team_role] || me.team_role;
    const isUnlimited = !!me.subscription_unlimited || isUnlimitedSub(me.subscription_expires_at) || me.role === 'super';
    const isActive = !!me.subscription_active;
    const planLabel = !isActive ? 'Abonelik yok' : (me.subscription_plan || (isUnlimited ? 'Sınırsız' : 'Aktif Abonelik'));
    const statusLabel = !isActive ? 'Abonelik yok' : isUnlimited ? 'Sınırsız' : 'Aktif';
    const expiryLabel = !isActive ? '—' : isUnlimited ? 'Sınırsız' : fmt(me.subscription_expires_at);
    const sessionLabel = isActive ? 'Sınırsız oturum' : 'Pasif';

    const avatar = me.avatar_url
      ? `<img class="account-avatar" src="${esc(me.avatar_url)}" alt="">`
      : `<div class="account-avatar initials">${esc((me.display_name || me.username || '?').slice(0, 2).toUpperCase())}</div>`;

    const existingWebhookInput = document.querySelector('#webhookForm input[name="webhook"]');
    const isEditingWebhook = existingWebhookInput && document.activeElement === existingWebhookInput;
    const webhookValue = isEditingWebhook ? existingWebhookInput.value : (settings.webhook_url || '');

    page.innerHTML = `
      <div class="account-grid">
        <section class="card account-profile">
          ${avatar}
          <h2>${esc(me.display_name || me.username)}</h2>
          <p>${esc(me.team_name || 'Novera')} · ${esc(role)}</p>
          <div class="account-badges">
            <span class="${isActive ? 'ok' : ''}">● ${esc(statusLabel)}</span>
            <span>${esc(sessionLabel)}</span>
          </div>
        </section>
        <div class="account-facts">
          <div class="card"><small>Discord ID</small><b>${esc(me.discord_id || 'Bağlanmadı')}</b></div>
          <div class="card"><small>Discord hesabı oluşturuldu</small><b>${esc(discordCreated(me.discord_id))}</b></div>
          <div class="card"><small>Rol</small><b>${esc(role)}</b></div>
          <div class="card"><small>Oturum hakkı</small><b>${esc(sessionLabel)}</b></div>
          <div class="card"><small>Plan</small><b>${esc(planLabel)}</b></div>
          <div class="card"><small>Ekip paketi</small><b>${esc(me.member_count ?? 1)} / ${esc(me.max_members ?? 15)} kişi</b></div>
          <div class="card"><small>Abonelik bitişi</small><b>${esc(expiryLabel)}</b></div>
        </div>
      </div>
      ${isActive ? '' : `
      <section class="card account-notice">
        <h2>Abonelik gerekli</h2>
        <p>${me.can_manage
          ? 'Organizasyonunun etkin bir aboneliği yok. Yeni tarama oluşturmak ve tüm özellikleri açmak için aboneliği etkinleştir.'
          : 'Ekibinin etkin bir aboneliği yok. Hesap sahibinin aboneliği yenilemesi gerekiyor.'}</p>
        ${me.can_manage ? '<a class="btn primary" href="/panel/sessions.html">Abonelik seçeneklerini gör →</a>' : ''}
      </section>`}
      ${me.can_manage ? `
      <section class="card account-webhook">
        <div class="card-head"><h2>Discord bildirimleri</h2><p>Tarama tamamlandığında veya yarıda kesildiğinde kanala özet gönderilir.</p></div>
        <form id="webhookForm" class="card-pad">
          <label class="field">Webhook URL
            <input class="input mono" name="webhook" value="${esc(webhookValue)}" placeholder="https://discord.com/api/webhooks/...">
          </label>
          <div class="row">
            <button class="btn primary" type="submit">Webhook'u kaydet</button>
            <span class="msg" id="webhookMsg"></span>
          </div>
        </form>
      </section>` : ''}`;

    const form = document.getElementById('webhookForm');
    if (form) {
      form.addEventListener('submit', async e => {
        e.preventDefault();
        const msg = document.getElementById('webhookMsg');
        try {
          await api('/api/account/settings', { body: { webhookUrl: form.webhook.value } });
          say(msg, '');
          toast('Ayarlar kaydedildi.');
          await refresh(true);
        } catch (err) { say(msg, err.message, 'err'); }
      });
    }
  }

  let refreshing = false;
  async function refresh(force = false) {
    if (refreshing) return;
    refreshing = true;
    try {
      const nextMe = await api('/api/auth/me');
      const nextSettings = nextMe.can_manage ? await api('/api/account/settings') : { webhook_url: null, can_edit: false };
      const snap = JSON.stringify({ nextMe, nextSettings });
      if (force || snap !== lastSnapshot) {
        me = nextMe;
        settings = nextSettings;
        lastSnapshot = snap;
        render();
      }
    } catch { }
    finally { refreshing = false; }
  }

  lastSnapshot = JSON.stringify({ nextMe: me, nextSettings: settings });
  render();

  subscribe(() => refresh(true));
  document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
  window.addEventListener('focus', () => refresh());
  setInterval(() => { if (!document.hidden) refresh(); }, 3000);
})();
