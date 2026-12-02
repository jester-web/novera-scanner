(async () => {
  const { esc, api, fmt, ago, L, badge, toast } = Novera;
  const me = await Novera.shell('scans');
  const canOperate = me.can_operate ?? (me.subscription_active && (me.role === 'super' || me.team_role !== 'viewer'));
  if (canOperate) document.getElementById('createCard').hidden = false;

  const rowsEl = document.getElementById('rows');
  const search = document.getElementById('search');
  let rows = [], filter = 'all', timer;

  const live = r => ['waiting', 'downloaded', 'scanning', 'aborted'].includes(r.status);
  const done = r => !!r.verdict;

  function creatorCell(r) {
    if (!r.created_by_name) return '<span class="dim">—</span>';
    const av = r.created_by_avatar_url
      ? `<span class="mini-avatar sm"><img src="${esc(r.created_by_avatar_url)}" alt=""></span>`
      : `<span class="mini-avatar sm">${esc(String(r.created_by_name).slice(0, 2).toUpperCase())}</span>`;
    return `<div class="user-mini">${av}<span>${esc(r.created_by_name)}</span></div>`;
  }

  function playerCell(r) {
    const name = r.player_name || r.label || '—';
    const did = r.player_discord_id || '';
    const extra = r.hwid_seen ? `<span class="repeat">Bu bilgisayar ${esc(r.hwid_seen)} kez daha tarandı</span>` : '';
    if (!did && !r.player_avatar_url) return `${esc(name)}${extra}`;
    const av = r.player_avatar_url
      ? `<span class="mini-avatar sm"><img src="${esc(r.player_avatar_url)}" alt=""></span>`
      : `<span class="mini-avatar sm">${esc(String(name).slice(0, 2).toUpperCase())}</span>`;
    return `<div class="user-mini">${av}<div><b>${esc(name)}</b>${did ? `<small class="dim mono" style="display:block;font-size:11.5px">${esc(did)}</small>` : ''}${extra}</div></div>`;
  }

  function statusCell(r) {
    let status;
    if (r.status === 'scanning') {
      const p = r.progress || 0;
      status = `<div style="display:grid;gap:5px">${badge('scanning', `Taranıyor %${p}`, true)}<div class="progress"><i style="width:${Math.max(4, p)}%"></i></div></div>`;
    } else if (r.status === 'aborted') {
      const p = r.progress || 0;
      status = `<div style="display:grid;gap:5px">${badge('aborted', `Yarıda kesildi %${p}`, true)}<div class="progress aborted"><i style="width:${Math.max(4, p)}%"></i></div><span class="dim" style="font-size:12px">Görev sonlandırılmış olabilir</span></div>`;
    } else if (r.status === 'expired') status = badge('expired', L.status.expired);
    else status = badge(r.status, L.status[r.status] || r.status, true);
    const consent = r.consent_accepted_at
      ? `<small class="consent-status accepted">✓ Koşullar kabul edildi · ${esc(ago(r.consent_accepted_at))}</small>`
      : '<small class="consent-status pending">Koşullar henüz kabul edilmedi</small>';
    return `<div class="scan-status-cell">${status}${consent}</div>`;
  }
  function resultCell(r) {
    if (!r.verdict) return '<span class="dim">—</span>';
    const parts = [badge(r.verdict, L.verdict[r.verdict])];
    if (r.high) parts.push(badge('high', `${r.high} yüksek`));
    if (r.medium) parts.push(badge('medium', `${r.medium} orta`));
    return `<div class="counts">${parts.join('')}</div>`;
  }

  function render() {
    const q = search ? search.value.trim().toLowerCase() : '';
    const setCount = (id, value) => { const el = document.getElementById(id); if (el) el.textContent = value; };
    setCount('nAll', rows.length);
    setCount('nLive', rows.filter(live).length);
    setCount('nDone', rows.filter(done).length);

    let list = rows;
    if (filter === 'live') list = list.filter(live);
    if (filter === 'done') list = list.filter(done);
    if (q) list = list.filter(r => [r.pin, r.label, r.player_name, r.player_discord_id, r.machine, r.win_user, r.created_by_name, r.team].some(v => String(v || '').toLowerCase().includes(q)));

    if (!list.length) {
      rowsEl.innerHTML = rows.length
        ? `<tr><td colspan="8" class="empty">Bu filtrede kayıt yok.</td></tr>`
        : `<tr><td colspan="8" class="empty"><b>Henüz tarama yok</b>${canOperate ? 'Yukarıdan ilk PIN\'ini oluştur.' : 'Ekibin PIN oluşturduğunda burada görünür.'}</td></tr>`;
      return;
    }
    rowsEl.innerHTML = list.map(r => `
      <tr>
        <td class="pin-cell">${esc(r.pin)}</td>
        <td>${playerCell(r)}</td>
        <td>${statusCell(r)}</td>
        <td>${resultCell(r)}</td>
        <td>${r.machine ? `${esc(r.machine)}<span class="dim" style="display:block;font-size:12px">${esc(r.win_user || '')}</span>` : '<span class="dim">—</span>'}</td>
        <td>${creatorCell(r)}</td>
        <td title="${esc(fmt(r.created_at))}" class="muted">${esc(ago(r.created_at))}</td>
        <td class="actions">
          ${r.verdict || r.status === 'scanning' || r.status === 'aborted' ? `<a class="btn sm" href="/panel/scan.html?id=${encodeURIComponent(r.id)}">${r.verdict ? 'Rapor' : r.status === 'aborted' ? 'İncele' : 'İzle'}</a>` : ''}
          ${canOperate ? `<button class="btn sm ghost" data-del="${esc(r.id)}" title="Sil">Sil</button>` : ''}
        </td>
      </tr>`).join('');
  }

  function stats() {
    const week = Date.now() - 7 * 864e5;
    const recent = rows.filter(r => r.verdict && new Date(r.created_at) > week);
    const set = (id, value) => { const el = document.getElementById(id); if (el) el.textContent = value; };
    set('sWeek', recent.length);
    set('sHit', rows.filter(r => r.verdict === 'detected' || r.decision === 'cheat').length);
    set('sActive', rows.filter(live).length);
    set('sCredits', me.unlimited ? '∞' : me.credits);
  }

  async function load() {
    clearTimeout(timer);
try {
  rows = await api('/api/pins');
  render();
  stats();
} catch (err) {
  console.error('Novera API Hatası:', err);

  rowsEl.innerHTML = `
    <tr>
      <td colspan="8" class="empty">
        Veri yüklenemedi: ${esc(err.message || 'Bilinmeyen hata')}
      </td>
    </tr>
  `;
}
    // Poll quickly while a player is downloading or scanning, slowly otherwise.
    timer = setTimeout(load, rows.some(r => r.status === 'scanning' || r.status === 'downloaded') ? 2500 : 8000);
  }

  document.getElementById('filters')?.addEventListener('click', e => {
    const b = e.target.closest('button');
    if (!b) return;
    filter = b.dataset.f;
    document.querySelectorAll('#filters button').forEach(x => x.classList.toggle('active', x === b));
    render();
  });
  search?.addEventListener('input', render);

  document.getElementById('refreshScans')?.addEventListener('click', load);

  rowsEl.addEventListener('click', async e => {
    const id = e.target.getAttribute('data-del');
    if (!id) return;
    const r = rows.find(x => String(x.id) === id);
    const note = r && r.status === 'waiting' ? '' : ' Raporu da silinir, geri alınamaz.';
    if (!confirm(`${r ? r.pin : ''} PIN'i silinsin mi?${note}`)) return;
    try {
      await api(`/api/pins/${id}`, { method: 'DELETE' });
      toast('PIN silindi.');
      load();
    } catch (err) { toast(err.message, true); }
  });

  const create = document.getElementById('create');
  const playerPreview = document.getElementById('playerPreview');
  let playerTimer;
  create.discordId.addEventListener('input', () => {
    clearTimeout(playerTimer);
    const val = create.discordId.value.trim();
    if (!/^[0-9]{15,22}$/.test(val)) {
      playerPreview.hidden = !val;
      playerPreview.innerHTML = val ? '<span class="dim" style="font-size:12px">Discord ID 15-22 rakam olmalıdır.</span>' : '';
      return;
    }
    playerTimer = setTimeout(async () => {
      try {
        const u = await api(`/api/discord-user?id=${encodeURIComponent(val)}`);
        const av = `<span class="mini-avatar"><img src="${esc(u.avatar_url)}" alt=""></span>`;
        const sub = u.username && u.username !== u.display_name ? `@${u.username} · ` : '';
        playerPreview.innerHTML = `<div class="user-mini">${av}<div><b>${esc(u.display_name)}</b><small class="dim mono" style="display:block;font-size:11.5px">${esc(sub)}${esc(u.id)}</small></div></div>`;
        playerPreview.hidden = false;
      } catch (err) {
        playerPreview.innerHTML = `<span class="msg err">${esc(err.message)}</span>`;
        playerPreview.hidden = false;
      }
    }, 300);
  });

  create.addEventListener('submit', async e => {
    e.preventDefault();
    const btn = create.querySelector('button');
    btn.disabled = true;
    try {
      const r = await api('/api/pins', { body: { discordId: create.discordId.value.trim() } });
      document.getElementById('newPinValue').textContent = r.pin;
      document.getElementById('newPinExp').textContent = `Son indirme: ${fmt(r.expires_at)}`;
      document.getElementById('newPin').hidden = false;
      create.reset();
      playerPreview.hidden = true;
      playerPreview.innerHTML = '';
      await Novera.refreshCredits();
      me.credits = (await api('/api/auth/me')).credits;
      load();
    } catch (err) { toast(err.message, true); }
    finally { btn.disabled = false; }
  });

  const copy = async (text, btn, label) => {
    try { await navigator.clipboard.writeText(text); btn.textContent = 'Kopyalandı'; setTimeout(() => btn.textContent = label, 1400); }
    catch { toast('Kopyalanamadı.', true); }
  };
  document.getElementById('copyPin').addEventListener('click', e => copy(document.getElementById('newPinValue').textContent, e.currentTarget, "PIN'i kopyala"));
  document.getElementById('copyMsg').addEventListener('click', e => {
    const pin = document.getElementById('newPinValue').textContent;
    copy(`${location.origin}/d/${pin}`, e.currentTarget, 'Bağlantıyı kopyala');
  });

  load();
})();
