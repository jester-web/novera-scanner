(async () => {
  const { esc, api, fmt, toast, say } = Nox;
  await Nox.shell('sessions', { title: 'Oturumlar', subtitle: 'Bir oturum, bir oyuncunun bir taraması.' });

  async function load() {
    const d = await api('/api/team/sessions');
    document.getElementById('credits').textContent = d.unlimited ? '∞' : d.credits;
    document.getElementById('licenseStatus').textContent = d.unlimited || d.credits > 0 ? 'Aktif lisans / oturum hakkı mevcut.' : 'Aktif lisans yok.';
    document.getElementById('used').textContent = `Bugüne kadar ${d.used} tarama tamamlandı.`;
    if (!d.can_manage) document.getElementById('redeem').closest('section').hidden = true;
    document.getElementById('log').innerHTML = d.log.length ? d.log.map(l => `
      <tr>
        <td class="muted">${esc(fmt(l.created_at))}</td>
        <td>${esc(l.reason)}</td>
        <td class="mono">${esc(l.pin || '—')}</td>
        <td>${esc(l.username || '—')}</td>
        <td style="text-align:right" class="${l.delta > 0 ? 'delta-pos' : 'delta-neg'}">${l.delta > 0 ? '+' : ''}${esc(l.delta)}</td>
      </tr>`).join('') : '<tr><td colspan="5" class="empty">Henüz hareket yok.</td></tr>';
  }

  const info = await fetch('/api/public/info').then(r => r.json()).catch(() => ({ plans: [] }));
  if (info.discord_url) { const a = document.getElementById('buy'); a.href = info.discord_url; a.hidden = false; }
  document.getElementById('plans').innerHTML = info.plans.map(p => `
    <div class="plan ${p.badge ? 'hl' : ''}">
      <small>${p.badge ? esc(p.badge) : '&nbsp;'}</small>
      <strong>${esc(p.sessions)}</strong>
      <span class="muted">oturum</span>
      <span style="margin-top:8px;font-weight:600">${p.price ? esc(p.price) : '<span class="dim" style="font-weight:400">Fiyat Discord\'da</span>'}</span>
    </div>`).join('');

  const form = document.getElementById('redeem');
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const msg = document.getElementById('redeemMsg');
    try {
      await api('/api/team/redeem', { body: { code: form.code.value } });
      form.reset();
      say(msg, '');
      toast('Kod kullanıldı, oturumlar eklendi.');
      await Nox.refreshCredits();
      load();
    } catch (err) { say(msg, err.message, 'err'); }
  });

  load();
})();
