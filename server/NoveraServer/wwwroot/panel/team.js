(async () => {
  const { esc, api, fmt, L, badge, toast, say } = Novera;
  const me = await Novera.shell('team', { title: 'Ekip', subtitle: 'Screenshare yetkililerine kendi hesaplarını aç.' });
  if (!(me.role === 'super' || me.team_role === 'owner')) { location.href = '/'; return; }

  function avatar(m) {
    const label = m.discord_username || m.username || '?';
    if (m.avatar_url) return `<span class="mini-avatar"><img src="${esc(m.avatar_url)}" alt=""></span>`;
    return `<span class="mini-avatar">${esc(label.slice(0, 2).toUpperCase())}</span>`;
  }

  const rowsEl = document.getElementById('rows');
  async function load() {
    const d = await api('/api/team');
    const members = d.members;
    const sharing = document.getElementById('lookupSharing');
    sharing.checked = !!d.lookup_sharing_enabled;
    document.getElementById('limit').textContent = `${members.length} / ${d.max} üye · ${d.max} kişilik paket`;
    rowsEl.innerHTML = members.map(m => {
      const owner = m.role === 'owner';
      return `<tr>
      <td><div class="user-mini">${avatar(m)}<div><b>${esc(m.discord_username || m.username)}</b>${m.id === me.id ? ' <span class="dim">(sen)</span>' : ''}${m.discord_id ? `<small class="dim" style="display:block">${esc(m.discord_id)}</small>` : ''}</div></div></td>
        <td>${owner ? esc(L.role.owner) : `<select class="input" data-role="${esc(m.id)}" style="width:130px;height:32px">
              <option value="staff" ${m.role === 'staff' ? 'selected' : ''}>Yetkili</option>
              <option value="viewer" ${m.role === 'viewer' ? 'selected' : ''}>İzleyici</option></select>`}</td>
        <td>${esc(m.pin_count)}</td>
        <td>${m.disabled ? badge('expired', 'Devre dışı', true) : badge('ok', 'Aktif', true)}</td>
        <td class="muted">${esc(fmt(m.created_at))}</td>
        <td class="actions">${owner ? '' : `
          <button class="btn sm" data-toggle="${esc(m.id)}" data-dis="${m.disabled ? 0 : 1}">${m.disabled ? 'Etkinleştir' : 'Durdur'}</button>
          <button class="btn sm ghost" data-del="${esc(m.id)}" data-name="${esc(m.username)}">Kaldır</button>`}</td>
      </tr>`;
    }).join('');
  }

  document.getElementById('lookupSharing').addEventListener('change', async e => {
    const input = e.currentTarget;
    input.disabled = true;
    try {
      const result = await api('/api/team/lookup-sharing', { body: { enabled: input.checked } });
      input.checked = !!result.lookup_sharing_enabled;
      toast(input.checked ? 'Lookup paylaşımı açıldı.' : 'Lookup paylaşımı kapatıldı.');
    } catch (err) {
      toast(err.message, true);
      input.checked = !input.checked;
    } finally { input.disabled = false; }
  });

  rowsEl.addEventListener('change', async e => {
    const id = e.target.getAttribute('data-role');
    if (!id) return;
    try { await api(`/api/team/members/${id}`, { body: { role: e.target.value } }); toast('Rol güncellendi.'); }
    catch (err) { toast(err.message, true); load(); }
  });
  rowsEl.addEventListener('click', async e => {
    const t = e.target.closest('button'); if (!t) return;
    try {
      if (t.dataset.toggle) {
        await api(`/api/team/members/${t.dataset.toggle}`, { body: { disabled: t.dataset.dis === '1' } });
        toast(t.dataset.dis === '1' ? 'Üye durduruldu.' : 'Üye etkinleştirildi.');
      }
      if (t.dataset.del) {
        if (!confirm(`${t.dataset.name} ekipten kaldırılsın mı? Oluşturduğu PIN'ler ve raporlar ekipte kalır.`)) return;
        await api(`/api/team/members/${t.dataset.del}`, { method: 'DELETE' });
        toast('Üye kaldırıldı.');
      }
      load();
    } catch (err) { toast(err.message, true); }
  });

  const add = document.getElementById('add');
  add.addEventListener('submit', async e => {
    e.preventDefault();
    const msg = document.getElementById('addMsg');
    try {
      await api('/api/team/members', { body: Object.fromEntries(new FormData(add)) });
      add.reset();
      say(msg, 'Üye eklendi. Discord ile giriş yapması yeterli.', 'ok');
      load();
    } catch (err) { say(msg, err.message, 'err'); }
  });

  load();
})();
