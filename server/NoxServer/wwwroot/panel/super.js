(async () => {
  const { esc, api, fmt, L, badge, toast, say } = Nox;
  const me = await Nox.shell('super', { title: 'Yönetim', subtitle: 'Sunucular, oturum kodları, paketler ve imzalar.' });
  if (me.role !== 'super') { location.href = '/'; return; }

  // tabs
  const panes = document.querySelectorAll('[data-p]');
  document.getElementById('tabs').addEventListener('click', e => {
    const b = e.target.closest('button'); if (!b) return;
    document.querySelectorAll('#tabs button').forEach(x => x.classList.toggle('active', x === b));
    panes.forEach(p => { p.hidden = p.dataset.p !== b.dataset.t; });
  });

  // ---------- servers ----------
  let users = [];
  const userRows = document.getElementById('userRows');
  const userSearch = document.getElementById('userSearch');
  function drawUsers() {
    const q = userSearch.value.trim().toLowerCase();
    const list = q ? users.filter(u => `${u.server_name} ${u.username} ${u.discord_id || ''}`.toLowerCase().includes(q)) : users;
    userRows.innerHTML = list.map(u => `
      <tr>
        <td><b>${esc(u.server_name || '—')}</b></td>
        <td>${u.discord_id ? `<code class="mono">${esc(u.discord_id)}</code>` : '<span class="dim">Discord ID bağlı değil</span>'}${u.role === 'super' ? ' ' + badge('info', 'süper') : ''}</td>
        <td>${u.role === 'super' ? '<b>Sınırsız</b>' : (u.expires_at ? `<span class="mono">${esc(fmt(u.expires_at))}</span>` : '<span class="dim">Abonelik yok</span>')}</td>
        <td><b style="font-variant-numeric:tabular-nums">${u.role === 'super' ? '∞' : esc(u.credits)}</b></td>
        <td>${esc(u.member_count)} üye</td>
        <td>${esc(u.pin_count)} / ${esc(u.scan_count)}</td>
        <td>${u.disabled ? badge('expired', 'Devre dışı', true) : badge('ok', 'Aktif', true)}</td>
        <td class="actions">${u.role === 'super' ? '' : `
          <button class="btn sm ghost" data-discord="${esc(u.id)}" data-discord-id="${esc(u.discord_id || '')}" data-name="${esc(u.server_name || 'Sunucu')}">Discord ID</button>
          <button class="btn sm" data-credit="${esc(u.id)}" data-name="${esc(u.server_name || u.username)}">Oturum ±</button>
          <button class="btn sm" data-sub="${esc(u.id)}" data-name="${esc(u.server_name || u.username)}">Abonelik +gün</button>
          <button class="btn sm ghost" data-toggle="${esc(u.id)}" data-dis="${u.disabled ? 0 : 1}">${u.disabled ? 'Etkinleştir' : 'Durdur'}</button>`}</td>
      </tr>`).join('');
  }
  async function loadUsers() { users = await api('/api/super/users'); drawUsers(); }
  userSearch.addEventListener('input', drawUsers);
  userRows.addEventListener('click', async e => {
    const t = e.target.closest('button'); if (!t) return;
    try {
      if (t.dataset.credit) {
        const v = prompt(`${t.dataset.name} için eklenecek oturum (düşmek için eksi yaz, ör. -2):`, '1');
        const n = parseInt(v, 10);
        if (!n) return;
        await api(`/api/super/users/${t.dataset.credit}`, { body: { addCredits: n } });
        toast(n > 0 ? `${n} oturum eklendi.` : `${-n} oturum düşüldü.`);
      }
      if (t.dataset.sub) {
        const v = prompt(`${t.dataset.name} için kaç gün abonelik verilsin?`, '30');
        const n = parseInt(v, 10);
        if (!n) return;
        await api(`/api/super/users/${t.dataset.sub}/subscription`, { body: { days: n } });
        toast(`${n} günlük abonelik verildi.`);
      }
      if (t.dataset.discord) {
        const value = prompt(`${t.dataset.name} için Discord kullanıcı ID'si (15-22 rakam):`, t.dataset.discordId || '');
        if (value === null) return;
        await api(`/api/super/users/${t.dataset.discord}`, { body: { discordId: value.trim() } });
        toast('Discord erişimi güncellendi.');
      }
      if (t.dataset.toggle) {
        if (t.dataset.dis === '1' && !confirm('Bu sunucu ve tüm ekip üyeleri giriş yapamayacak, oyuncular PIN indiremeyecek. Devam?')) return;
        await api(`/api/super/users/${t.dataset.toggle}`, { body: { disabled: t.dataset.dis === '1' } });
      }
      loadUsers();
    } catch (err) { toast(err.message, true); }
  });
  const userForm = document.getElementById('userForm');
  userForm.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      const f = Object.fromEntries(new FormData(userForm));
      await api('/api/super/users', { body: { discordId: f.discordId, serverName: f.serverName, credits: +f.credits } });
      userForm.reset();
      toast('Sunucu hesabı oluşturuldu.');
      loadUsers();
    } catch (err) { toast(err.message, true); }
  });

  // ---------- codes ----------
  const codeForm = document.getElementById('codeForm');
  document.getElementById('quick').addEventListener('click', e => {
    const b = e.target.closest('button'); if (!b) return;
    codeForm.sessions.value = b.dataset.n;
    document.querySelectorAll('#quick button').forEach(x => x.setAttribute('aria-pressed', String(x === b)));
  });
  async function loadCodes() {
    const rows = await api('/api/super/codes');
    document.getElementById('codeRows').innerHTML = rows.length ? rows.map(c => {
      const st = c.revoked ? badge('expired', 'İptal') : c.used_by_name ? badge('ok', `Kullanıldı: ${c.used_by_name}`) : badge('downloaded', 'Boşta');
      return `<tr><td class="mono">${esc(c.code)}</td><td>${esc(c.sessions)}</td><td>${esc(c.note || '—')}</td><td>${st}</td>
        <td class="muted">${esc(fmt(c.created_at))}</td>
        <td class="actions">${!c.revoked && !c.used_by_name ? `<button class="btn sm" data-copy="${esc(c.code)}">Kopyala</button> <button class="btn sm ghost" data-revoke="${esc(c.id)}">İptal</button>` : ''}</td></tr>`;
    }).join('') : '<tr><td colspan="6" class="empty">Henüz kod yok.</td></tr>';
  }
  document.getElementById('codeRows').addEventListener('click', async e => {
    const t = e.target.closest('button'); if (!t) return;
    if (t.dataset.copy) { try { await navigator.clipboard.writeText(t.dataset.copy); toast('Kod kopyalandı.'); } catch { } }
    if (t.dataset.revoke && confirm('Kod iptal edilsin mi?')) {
      try { await api(`/api/super/codes/${t.dataset.revoke}`, { method: 'DELETE' }); loadCodes(); } catch (err) { toast(err.message, true); }
    }
  });
  codeForm.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      const r = await api('/api/super/codes', { body: { sessions: +codeForm.sessions.value, count: +codeForm.count.value, note: codeForm.note.value } });
      const box = document.getElementById('newCodes');
      box.hidden = false;
      box.innerHTML = `<span class="muted">${r.codes.length} kod oluşturuldu (${esc(codeForm.sessions.value)} oturum):</span>` +
        r.codes.map(c => `<code class="mono" style="background:#0e0e10;border:1px solid var(--line);border-radius:8px;padding:8px 12px">${esc(c)}</code>`).join('');
      loadCodes();
    } catch (err) { toast(err.message, true); }
  });

  // ---------- plans ----------
  const planRows = document.getElementById('planRows');
  async function loadPlans() {
    const rows = await api('/api/super/plans');
    planRows.innerHTML = rows.map(p => `
      <tr data-id="${esc(p.id)}">
        <td><input class="input" data-f="sessions" type="number" min="1" max="1000" value="${esc(p.sessions)}" style="width:90px;height:32px"></td>
        <td><input class="input" data-f="price" value="${esc(p.price || '')}" placeholder="Örn. 149 ₺" style="height:32px"></td>
        <td><input class="input" data-f="badge" value="${esc(p.badge || '')}" placeholder="—" style="width:130px;height:32px"></td>
        <td><input class="input" data-f="sort" type="number" value="${esc(p.sort)}" style="width:70px;height:32px"></td>
        <td><input type="checkbox" data-f="active" ${p.active ? 'checked' : ''}></td>
        <td class="actions"><button class="btn sm" data-save>Kaydet</button> <button class="btn sm ghost" data-del>Sil</button></td>
      </tr>`).join('');
  }
  const planBody = tr => ({
    sessions: +tr.querySelector('[data-f=sessions]').value, price: tr.querySelector('[data-f=price]').value,
    badge: tr.querySelector('[data-f=badge]').value, sort: +tr.querySelector('[data-f=sort]').value, active: tr.querySelector('[data-f=active]').checked
  });
  planRows.addEventListener('click', async e => {
    const t = e.target.closest('button'); if (!t) return;
    const tr = t.closest('tr');
    try {
      if (t.hasAttribute('data-save')) { await api(`/api/super/plans/${tr.dataset.id}`, { body: planBody(tr) }); toast('Paket kaydedildi.'); }
      if (t.hasAttribute('data-del') && confirm('Paket silinsin mi?')) { await api(`/api/super/plans/${tr.dataset.id}`, { method: 'DELETE' }); loadPlans(); }
    } catch (err) { toast(err.message, true); }
  });
  document.getElementById('addPlan').addEventListener('click', async () => {
    try { await api('/api/super/plans', { body: { sessions: 10, price: '', badge: '', sort: 99, active: false } }); loadPlans(); }
    catch (err) { toast(err.message, true); }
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

  loadUsers(); loadCodes(); loadPlans(); loadSigs();
})();
