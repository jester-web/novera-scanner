(async () => {
  const { esc, api, fmt, L, badge, isUnlimitedSub, toast, say } = Novera;
  const me = await Novera.shell('super', { title: 'Yönetim', subtitle: 'Sunucular, imzalar ve satış ayarları.' });
  if (me.role !== 'super') { location.href = '/'; return; }

  // tabs
  const panes = document.querySelectorAll('[data-p]');
  document.getElementById('tabs').addEventListener('click', e => {
    const b = e.target.closest('button'); if (!b) return;
    document.querySelectorAll('#tabs button').forEach(x => x.classList.toggle('active', x === b));
    panes.forEach(p => { p.hidden = p.dataset.p !== b.dataset.t; });
  });

  // modals
  const openModal = id => { document.getElementById(id).hidden = false; };
  const closeModal = id => { document.getElementById(id).hidden = true; };
  document.querySelectorAll('[data-close-modal]').forEach(b => b.addEventListener('click', () => closeModal(b.dataset.closeModal)));
  document.querySelectorAll('.modal-backdrop').forEach(m => m.addEventListener('click', e => { if (e.target === m) closeModal(m.id); }));
  document.addEventListener('keydown', e => { if (e.key === 'Escape') document.querySelectorAll('.modal-backdrop').forEach(m => { m.hidden = true; }); });

  // ---------- servers ----------
  let users = [];
  let activeSubUser = null;
  let activeDiscordUser = null;
  let activeToggleUser = null;
  const userRows = document.getElementById('userRows');
  const userSearch = document.getElementById('userSearch');

  function formatSub(u) {
    if (u.role === 'super') return badge('ok', u.subscription_plan || 'Sınırsız', true);
    const seatMeta = u.max_members ? `<span class="dim" style="display:block;font-size:11.5px;margin-top:2px">${esc(u.max_members)} kişilik paket</span>` : '';
    if (isUnlimitedSub(u.expires_at)) {
      return `${badge('ok', u.subscription_plan || 'Sınırsız', true)}${seatMeta}`;
    }
    if (!u.expires_at) return '<span class="dim">Abonelik yok</span>';
    const active = new Date(u.expires_at).getTime() > Date.now();
    const planText = u.subscription_plan ? `<b style="display:block;font-size:12.5px">${esc(u.subscription_plan)}</b>` : '';
    return active
      ? `${planText}<span class="mono dim" style="font-size:12px">${esc(fmt(u.expires_at))}</span>${seatMeta}`
      : `${badge('expired', 'Süresi doldu')}<span class="dim mono" style="display:block;font-size:11.5px;margin-top:2px">${esc(fmt(u.expires_at))}</span>`;
  }

  function serverCell(u) {
    const name = u.server_name || '—';
    const av = u.server_icon
      ? `<span class="mini-avatar"><img src="${esc(u.server_icon)}" alt=""></span>`
      : u.role === 'super'
        ? `<span class="mini-avatar"><img src="/shared/logo.svg" alt=""></span>`
        : `<span class="mini-avatar">${esc(name.slice(0, 2).toUpperCase())}</span>`;
    const sub = u.server_invite
      ? `<small class="dim mono" style="display:block;font-size:11.5px">${esc(u.server_invite.replace(/^https?:\/\//, ''))}</small>`
      : '';
    return `<div class="user-mini">${av}<div><b>${esc(name)}</b>${sub}</div></div>`;
  }

  function ownerCell(u) {
    if (!u.discord_id) return `<span class="dim">Discord ID bağlı değil</span>${u.role === 'super' ? ' ' + badge('info', 'süper') : ''}`;
    const name = u.discord_username || u.username || u.discord_id;
    const av = u.avatar_url
      ? `<span class="mini-avatar sm"><img src="${esc(u.avatar_url)}" alt=""></span>`
      : `<span class="mini-avatar sm">${esc(String(name).slice(0, 2).toUpperCase())}</span>`;
    return `<div class="user-mini">${av}<div><b>${esc(name)}${u.role === 'super' ? ' ' + badge('info', 'süper') : ''}</b><small class="dim mono" style="display:block;font-size:11.5px">${esc(u.discord_id)}</small></div></div>`;
  }

  function drawUsers() {
    const q = userSearch.value.trim().toLowerCase();
    const list = q ? users.filter(u => `${u.server_name} ${u.username} ${u.discord_username || ''} ${u.discord_id || ''} ${u.server_invite || ''}`.toLowerCase().includes(q)) : users;
    userRows.innerHTML = list.map(u => `
      <tr>
        <td>${serverCell(u)}</td>
        <td>${ownerCell(u)}</td>
        <td>${formatSub(u)}</td>
        <td class="mono">${u.role === 'super' ? `${esc(u.member_count)} üye` : `${esc(u.member_count)} / ${esc(u.max_members || 15)} üye`}</td>
        <td>${esc(u.pin_count)} / ${esc(u.scan_count)}</td>
        <td>${u.disabled ? badge('expired', 'Devre dışı', true) : badge('ok', 'Aktif', true)}</td>
        <td class="actions">${u.role === 'super' ? '' : `
          <button class="btn sm ghost" data-discord="${esc(u.id)}">Discord ID</button>
          <button class="btn sm" data-sub="${esc(u.id)}">Abonelik</button>
          <button class="btn sm ghost" data-toggle="${esc(u.id)}">${u.disabled ? 'Etkinleştir' : 'Durdur'}</button>
          <button class="btn sm ghost danger" data-del-user="${esc(u.id)}">Sil</button>`}</td>
      </tr>`).join('');
  }
  async function loadUsers() { users = await api('/api/super/users'); drawUsers(); }
  userSearch.addEventListener('input', drawUsers);

  const discordModalInput = document.getElementById('discordModalInput');
  const discordModalPreview = document.getElementById('discordModalPreview');
  let discordModalTimer;
  async function updateDiscordModalPreview(val) {
    const clean = (val || '').trim();
    if (!/^[0-9]{15,22}$/.test(clean)) { discordModalPreview.hidden = true; discordModalPreview.innerHTML = ''; return; }
    try {
      const u = await api(`/api/discord-user?id=${encodeURIComponent(clean)}`);
      const sub = u.username && u.username !== u.display_name ? `@${u.username} · ` : '';
      discordModalPreview.innerHTML = `<div class="user-mini"><span class="mini-avatar sm"><img src="${esc(u.avatar_url)}" alt=""></span><div><b>${esc(u.display_name)}</b><small class="dim mono" style="display:block;font-size:11.5px">${esc(sub)}${esc(u.id)}</small></div></div>`;
      discordModalPreview.hidden = false;
    } catch (err) {
      discordModalPreview.innerHTML = `<span class="msg err">${esc(err.message)}</span>`;
      discordModalPreview.hidden = false;
    }
  }
  discordModalInput.addEventListener('input', () => {
    clearTimeout(discordModalTimer);
    discordModalTimer = setTimeout(() => updateDiscordModalPreview(discordModalInput.value), 300);
  });

  const subMaxMembers = document.getElementById('subMaxMembers');
  function syncSeatPresets(val) {
    document.querySelectorAll('[data-seat-preset]').forEach(b => b.classList.toggle('active', String(val) === b.dataset.seatPreset));
  }
  document.querySelectorAll('[data-seat-preset]').forEach(btn => btn.addEventListener('click', () => {
    subMaxMembers.value = btn.dataset.seatPreset;
    syncSeatPresets(subMaxMembers.value);
  }));
  subMaxMembers.addEventListener('input', () => syncSeatPresets(subMaxMembers.value.trim()));

  userRows.addEventListener('click', e => {
    const t = e.target.closest('button'); if (!t) return;
    if (t.dataset.sub) {
      const u = users.find(x => String(x.id) === t.dataset.sub); if (!u) return;
      activeSubUser = u;
      const seats = u.max_members || 5;
      document.getElementById('subModalTitle').textContent = `${u.server_name || u.username} · Abonelik`;
      document.getElementById('subModalCurrent').textContent = isUnlimitedSub(u.expires_at)
        ? `Mevcut plan: ${u.subscription_plan || 'Sınırsız'} · ${seats} kişilik ekip`
        : u.expires_at
          ? `Mevcut plan: ${u.subscription_plan || 'Aktif'} · ${seats} kişilik ekip · Bitiş: ${fmt(u.expires_at)}`
          : 'Mevcut abonelik: Yok';
      subMaxMembers.value = String(seats);
      syncSeatPresets(seats);
      document.getElementById('subCustomDays').value = '30';
      document.getElementById('subRevokeBtn').hidden = !u.expires_at;
      openModal('subModal');
    }
    if (t.dataset.discord) {
      const u = users.find(x => String(x.id) === t.dataset.discord); if (!u) return;
      activeDiscordUser = u;
      document.getElementById('discordModalTitle').textContent = `${u.server_name || 'Sunucu'} · Discord ID`;
      discordModalInput.value = u.discord_id || '';
      updateDiscordModalPreview(u.discord_id || '');
      openModal('discordModal');
    }
    if (t.dataset.toggle) {
      const u = users.find(x => String(x.id) === t.dataset.toggle); if (!u) return;
      activeToggleUser = { user: u, mode: 'toggle' };
      const disabling = !u.disabled;
      document.getElementById('toggleModalTitle').textContent = disabling ? 'Sunucuyu durdur' : 'Sunucuyu etkinleştir';
      document.getElementById('toggleModalText').textContent = disabling
        ? `${u.server_name || u.username} ve tüm ekip üyeleri giriş yapamayacak, oyuncular PIN indiremeyecek. Devam edilsin mi?`
        : `${u.server_name || u.username} tekrar etkinleştirilsin mi?`;
      const btn = document.getElementById('toggleModalConfirm');
      btn.className = 'btn primary';
      btn.textContent = disabling ? 'Durdur' : 'Etkinleştir';
      openModal('toggleModal');
    }
    if (t.dataset.delUser) {
      const u = users.find(x => String(x.id) === t.dataset.delUser); if (!u) return;
      activeToggleUser = { user: u, mode: 'delete' };
      document.getElementById('toggleModalTitle').textContent = 'Sunucuyu sil';
      document.getElementById('toggleModalText').textContent =
        `${u.server_name || u.username} sunucusu, tüm ekip üyeleri, PIN'ler ve tarama raporları kalıcı olarak silinecek. Bu işlem geri alınamaz. Devam edilsin mi?`;
      const btn = document.getElementById('toggleModalConfirm');
      btn.className = 'btn danger';
      btn.textContent = 'Sil';
      openModal('toggleModal');
    }
  });

  async function applySubscription(body, successText) {
    if (!activeSubUser) return;
    try {
      const payload = { ...body };
      if (!payload.revoke) {
        const seats = parseInt(subMaxMembers.value, 10);
        if (!seats || seats < 1 || seats > 500) { toast('Ekip kişi limiti 1-500 arası olmalı.', true); return; }
        payload.maxMembers = seats;
      }
      await api(`/api/super/users/${activeSubUser.id}/subscription`, { body: payload });
      closeModal('subModal');
      toast(successText);
      loadUsers();
    } catch (err) { toast(err.message, true); }
  }
  document.querySelectorAll('[data-sub-preset]').forEach(btn => btn.addEventListener('click', () => {
    const preset = btn.dataset.subPreset;
    if (preset === 'unlimited') applySubscription({ unlimited: true, plan: 'Sınırsız' }, 'Sınırsız abonelik verildi.');
    else if (preset === '90') applySubscription({ days: 90, plan: '3 Aylık' }, '3 aylık (90 gün) abonelik verildi.');
    else applySubscription({ days: 30, plan: '1 Aylık' }, '1 aylık (30 gün) abonelik verildi.');
  }));
  document.getElementById('subCustomForm').addEventListener('submit', e => {
    e.preventDefault();
    const days = parseInt(document.getElementById('subCustomDays').value, 10);
    if (!days || days < 1) return;
    const plan = days === 30 ? '1 Aylık' : days === 90 ? '3 Aylık' : `${days} Günlük`;
    applySubscription({ days, plan }, `${days} günlük abonelik verildi.`);
  });
  document.getElementById('subRevokeBtn').addEventListener('click', () => applySubscription({ revoke: true }, 'Abonelik kaldırıldı.'));

  document.getElementById('discordModalForm').addEventListener('submit', async e => {
    e.preventDefault();
    if (!activeDiscordUser) return;
    try {
      const discordId = document.getElementById('discordModalInput').value.trim();
      await api(`/api/super/users/${activeDiscordUser.id}`, { body: { discordId } });
      closeModal('discordModal');
      toast('Discord erişimi güncellendi.');
      loadUsers();
    } catch (err) { toast(err.message, true); }
  });

  document.getElementById('toggleModalConfirm').addEventListener('click', async () => {
    if (!activeToggleUser) return;
    const { user: u, mode } = activeToggleUser;
    try {
      if (mode === 'delete') {
        await api(`/api/super/users/${u.id}`, { method: 'DELETE' });
        closeModal('toggleModal');
        toast('Sunucu silindi.');
      } else {
        const dis = !u.disabled;
        await api(`/api/super/users/${u.id}`, { body: { disabled: dis } });
        closeModal('toggleModal');
        toast(dis ? 'Sunucu durduruldu.' : 'Sunucu etkinleştirildi.');
      }
      loadUsers();
    } catch (err) { toast(err.message, true); }
  });

  const userForm = document.getElementById('userForm');
  const invitePreview = document.getElementById('invitePreview');
  let inviteState = { key: '', html: '' };
  let ownerState = { key: '', html: '' };
  let inviteTimer, ownerTimer;

  function renderCreatePreview() {
    const parts = [inviteState.html, ownerState.html].filter(Boolean);
    invitePreview.innerHTML = parts.join('');
    invitePreview.hidden = parts.length === 0;
  }

  userForm.inviteUrl.addEventListener('input', () => {
    clearTimeout(inviteTimer);
    const val = userForm.inviteUrl.value.trim();
    if (!val || val.length < 4) { inviteState = { key: '', html: '' }; renderCreatePreview(); return; }
    inviteTimer = setTimeout(async () => {
      try {
        const info = await api(`/api/super/discord-invite?url=${encodeURIComponent(val)}`);
        if (userForm.inviteUrl.value.trim() !== val) return;
        const av = info.icon_url
          ? `<span class="mini-avatar"><img src="${esc(info.icon_url)}" alt=""></span>`
          : `<span class="mini-avatar">${esc((info.name || '?').slice(0, 2).toUpperCase())}</span>`;
        inviteState = { key: val, html: `<div class="user-mini">${av}<div><b>${esc(info.name)}</b><small class="dim mono" style="display:block">${esc(info.invite_url)}</small></div></div>` };
        renderCreatePreview();
      } catch (err) {
        if (userForm.inviteUrl.value.trim() !== val) return;
        inviteState = { key: val, html: `<span class="msg err">${esc(err.message)}</span>` };
        renderCreatePreview();
      }
    }, 350);
  });

  userForm.discordId.addEventListener('input', () => {
    clearTimeout(ownerTimer);
    const val = userForm.discordId.value.trim();
    if (!/^[0-9]{15,22}$/.test(val)) {
      ownerState = { key: val, html: val ? '<span class="dim" style="font-size:12px">Discord ID 15-22 rakam olmalıdır.</span>' : '' };
      renderCreatePreview();
      return;
    }
    ownerTimer = setTimeout(async () => {
      try {
        const u = await api(`/api/discord-user?id=${encodeURIComponent(val)}`);
        if (userForm.discordId.value.trim() !== val) return;
        const sub = u.username && u.username !== u.display_name ? `@${u.username} · ` : '';
        ownerState = { key: val, html: `<div class="user-mini"><span class="mini-avatar"><img src="${esc(u.avatar_url)}" alt=""></span><div><b>${esc(u.display_name)}</b><small class="dim mono" style="display:block;font-size:11.5px">${esc(sub)}${esc(u.id)}</small></div></div>` };
        renderCreatePreview();
      } catch (err) {
        if (userForm.discordId.value.trim() !== val) return;
        ownerState = { key: val, html: `<span class="msg err">${esc(err.message)}</span>` };
        renderCreatePreview();
      }
    }, 300);
  });

  userForm.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      const f = Object.fromEntries(new FormData(userForm));
      await api('/api/super/users', { body: { discordId: f.discordId, inviteUrl: f.inviteUrl, credits: 0 } });
      userForm.reset();
      inviteState = { key: '', html: '' };
      ownerState = { key: '', html: '' };
      renderCreatePreview();
      toast('Sunucu hesabı oluşturuldu.');
      loadUsers();
    } catch (err) { toast(err.message, true); }
  });

  // ---------- signatures ----------
  let sigs = [];
  const sigRows = document.getElementById('sigRows');
  const sigSearch = document.getElementById('sigSearch');
  function drawSigs() {
    const q = sigSearch.value.trim().toLowerCase();
    const list = q ? sigs.filter(s => `${s.type} ${s.value} ${s.label}`.toLowerCase().includes(q)) : sigs;
    sigRows.innerHTML = list.length ? list.map(s => `<tr>
      <td class="mono">${esc(s.type)}</td><td class="mono" style="overflow-wrap:anywhere">${esc(s.value)}</td><td>${esc(s.label || '—')}</td>
      <td>${badge(s.severity, L.sev[s.severity] || s.severity)}</td>
      <td>${s.enabled ? badge('ok', 'Aktif', true) : badge('expired', 'Kapalı', true)}</td>
      <td class="actions"><button class="btn sm" data-tog="${esc(s.id)}">${s.enabled ? 'Kapat' : 'Aç'}</button> <button class="btn sm ghost" data-del="${esc(s.id)}">Sil</button></td></tr>`).join('')
      : '<tr><td colspan="6" class="empty">İmza yok.</td></tr>';
  }
  async function loadSigs() { sigs = await api('/api/super/signatures'); drawSigs(); }
  sigSearch.addEventListener('input', drawSigs);
  sigRows.addEventListener('click', async e => {
    const t = e.target.closest('button'); if (!t) return;
    try {
      if (t.dataset.tog) await api(`/api/super/signatures/${t.dataset.tog}/toggle`, { body: {} });
      if (t.dataset.del) { if (!confirm('İmza silinsin mi?')) return; await api(`/api/super/signatures/${t.dataset.del}`, { method: 'DELETE' }); }
      loadSigs();
    } catch (err) { toast(err.message, true); }
  });
  const sigForm = document.getElementById('sigForm');
  sigForm.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await api('/api/super/signatures', { body: Object.fromEntries(new FormData(sigForm)) });
      sigForm.value.value = ''; sigForm.label.value = '';
      toast('İmza eklendi.');
      loadSigs();
    } catch (err) { toast(err.message, true); }
  });

  // ---------- settings ----------
  const setForm = document.getElementById('setForm');
  api('/api/super/settings').then(s => { setForm.discordUrl.value = s.discord_url || ''; });
  setForm.addEventListener('submit', async e => {
    e.preventDefault();
    try { await api('/api/super/settings', { body: { discordUrl: setForm.discordUrl.value } }); say(document.getElementById('setMsg'), ''); toast('Ayarlar kaydedildi.'); }
    catch (err) { say(document.getElementById('setMsg'), err.message, 'err'); }
  });

  loadUsers(); loadSigs();
})();
