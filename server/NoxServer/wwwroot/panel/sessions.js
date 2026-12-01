(async () => {
  const { esc, api, fmt, isUnlimitedSub, subscribe, toast, say } = Nox;
  const me = await Nox.shell('sessions');

  const actionLabels = {
    'pin.created': 'PIN oluşturuldu',
    'pin.deleted': 'PIN silindi',
    'code.redeemed': 'Abonelik kodu kullanıldı',
    'team.member.created': 'Ekip üyesi eklendi',
    'team.member.updated': 'Ekip üyesi güncellendi',
    'team.member.deleted': 'Ekip üyesi kaldırıldı',
    'team.branding.updated': 'Görünüm özelleştirildi',
    'team.webhook.tested': 'Webhook test edildi',
    'team.string.created': 'Özel imza eklendi',
    'team.strings.bulk_created': 'Toplu imza eklendi',
    'team.string.deleted': 'Özel imza silindi'
  };

  function remainingText(iso) {
    if (!iso) return 'Aktif abonelik bulunmuyor.';
    if (isUnlimitedSub(iso)) return 'Bitiş tarihi: Sınırsız';
    const ms = new Date(iso).getTime() - Date.now();
    if (Number.isNaN(ms) || ms <= 0) return `Süresi doldu (${fmt(iso)})`;
    const days = Math.ceil(ms / 86400000);
    return `Bitiş: ${fmt(iso)} (${days} gün kaldı)`;
  }

  async function load() {
    const d = await api('/api/team/sessions');
    const isUnlimited = !!d.subscription_unlimited || isUnlimitedSub(d.subscription_expires_at) || me.role === 'super';
    const isActive = !!d.subscription_active;

    const statusBox = document.getElementById('licenseStatusBox');
    statusBox.classList.toggle('ok', isActive);
    document.getElementById('licenseIcon').textContent = isActive ? '✓' : '⚠';
    const planText = d.subscription_plan || (isUnlimited ? 'Sınırsız' : 'Aktif Abonelik');
    document.getElementById('licenseStatus').textContent = isActive
      ? `${planText} aktif · Sınırsız oturum`
      : 'Aktif abonelik yok.';

    document.getElementById('credits').textContent = isActive ? planText : 'Pasif';
    document.getElementById('subExpiry').textContent = isUnlimited
      ? 'Bitiş tarihi: Sınırsız'
      : remainingText(d.subscription_expires_at);
    document.getElementById('used').textContent = `Bugüne kadar ${d.used} tarama tamamlandı.`;

    if (!d.can_manage) document.getElementById('redeemCard').hidden = true;

    const rows = d.recent || [];
    document.getElementById('log').innerHTML = rows.length ? rows.map(r => `
      <tr>
        <td class="muted">${esc(fmt(r.created_at))}</td>
        <td>${esc(actionLabels[r.action] || r.action)}</td>
        <td class="mono">${esc(r.target || '—')}</td>
        <td>${esc(r.actor || '—')}</td>
      </tr>`).join('') : '<tr><td colspan="4" class="empty">Henüz işlem kaydı yok.</td></tr>';
  }

  const tiers = [
    { name: '1 Aylık', duration: '30 gün', desc: 'Sınırsız oturum · Ekip ve özelleştirme', badge: '' },
    { name: '3 Aylık', duration: '90 gün', desc: 'Sınırsız oturum · Ekip ve özelleştirme', badge: 'Popüler' },
    { name: 'Sınırsız', duration: 'Ömür boyu', desc: 'Sınırsız oturum · Süresiz tam erişim', badge: 'VIP' }
  ];
  document.getElementById('plans').innerHTML = tiers.map(t => `
    <div class="plan ${t.badge === 'Popüler' ? 'hl' : ''}">
      <small>${t.badge ? esc(t.badge) : '&nbsp;'}</small>
      <strong>${esc(t.name)}</strong>
      <span class="muted">${esc(t.duration)}</span>
      <span class="dim" style="font-size:12.5px;margin-top:6px">${esc(t.desc)}</span>
    </div>`).join('');

  fetch('/api/public/info', { cache: 'no-store' })
    .then(r => r.json())
    .then(info => {
      if (info && info.discord_url) {
        const a = document.getElementById('buy');
        a.href = info.discord_url;
        a.hidden = false;
      }
    })
    .catch(() => {});

  const form = document.getElementById('redeem');
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const msg = document.getElementById('redeemMsg');
    try {
      await api('/api/team/redeem', { body: { code: form.code.value } });
      form.reset();
      say(msg, '');
      toast('Kod kullanıldı, abonelik süresi eklendi.');
      await Nox.refreshCredits();
      load();
    } catch (err) { say(msg, err.message, 'err'); }
  });

  subscribe(load);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) load(); });
  load();
})();
