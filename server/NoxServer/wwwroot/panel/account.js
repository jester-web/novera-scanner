(async () => {
  const me = await Nox.shell('account', { title: 'Ayarlar', subtitle: 'Hesabın ve Discord bildirimlerin.' });
  const settings = await Nox.api('/api/account/settings');
  const role = Nox.L.role[me.role === 'super' ? 'super' : me.team_role] || me.team_role;
  let created = '—';
  try { if (me.discord_id) created = new Date(Number((BigInt(me.discord_id) >> 22n)) + 1420070400000).toLocaleDateString('tr-TR', { day:'numeric', month:'long', year:'numeric' }); } catch { }
  const avatar = me.avatar_url ? `<img class="account-avatar" src="${Nox.esc(me.avatar_url)}" alt="">` : `<div class="account-avatar initials">${Nox.esc((me.display_name || me.username).slice(0,2).toUpperCase())}</div>`;
  document.getElementById('accountPage').innerHTML = `<div class="account-grid"><section class="card account-profile">${avatar}<h2>${Nox.esc(me.display_name || me.username)}</h2><p>${Nox.esc(role)}</p><div class="account-badges"><span>● Abonelik yok</span><span>${Nox.esc(role)}</span></div></section><div class="account-facts"><div class="card"><small>Discord ID</small><b>${Nox.esc(me.discord_id || 'Bağlanmadı')}</b></div><div class="card"><small>Discord hesabı oluşturuldu</small><b>${created}</b></div><div class="card"><small>Rol</small><b>${Nox.esc(role)}</b></div><div class="card"><small>Plan</small><b>Abonelik yok</b></div><div class="card"><small>Durum</small><b>Abonelik yok</b></div><div class="card"><small>Abonelik bitişi</small><b>—</b></div></div></div><section class="card account-notice"><h2>Abonelik gerekli</h2><p>Organizasyonunun etkin bir aboneliği yok. Panel açık, ancak yeni tarama oluşturma ve plan özellikleri abonelik etkinleşene kadar kapalı.</p><a class="btn primary" href="/panel/sessions.html">Abonelik seçeneklerini gör →</a></section><section class="card account-webhook"><div class="card-head"><h2>Discord bildirimleri</h2><p>Tarama tamamlandığında kanala özet gönderilir.</p></div><form id="webhookForm" class="card-pad"><label class="field">Webhook URL<input class="input mono" name="webhook" value="${Nox.esc(settings.webhook_url || '')}" placeholder="https://discord.com/api/webhooks/..." ${settings.can_edit ? '' : 'disabled'}></label><div class="row"><button class="btn primary" ${settings.can_edit ? '' : 'disabled'}>Webhook'u kaydet</button><span class="msg" id="webhookMsg"></span></div></form></section>`;
  const form = document.getElementById('webhookForm');
  form.addEventListener('submit', async e => { e.preventDefault(); try { await Nox.api('/api/account/settings', { body: { webhookUrl: form.webhook.value } }); Nox.toast('Ayarlar kaydedildi.'); } catch (err) { Nox.say(document.getElementById('webhookMsg'), err.message, 'err'); } });
  return;
  const head = document.querySelector('.page-head p') || document.createElement('p');
  head.textContent = `${me.username} · ${Nox.L.role[me.role === 'super' ? 'super' : me.team_role]}`;
  if (!head.parentNode) document.querySelector('.page-head h1').after(head);

  const form = document.getElementById('pw');
  form.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await Nox.api('/api/auth/password', { body: { current: form.current.value, new: form.new.value } });
      form.reset();
      Nox.say(document.getElementById('pwMsg'), '');
      Nox.toast('Şifre güncellendi.');
    } catch (err) { Nox.say(document.getElementById('pwMsg'), err.message, 'err'); }
  });
})();
