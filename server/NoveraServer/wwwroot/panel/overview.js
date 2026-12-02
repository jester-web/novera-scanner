(async () => {
  const { api, esc, fmt, ago, L, badge, toast } = Novera;
  const me = await Novera.shell('overview', { title: '' });
  const canOperate = me.can_operate ?? (me.subscription_active && (me.role === 'super' || me.team_role !== 'viewer'));
  const latestRows = document.getElementById('latestRows');
  let rows = [];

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

  function render() {
    const done = rows.filter(x => x.verdict);
    const detected = rows.filter(x => x.verdict === 'detected' || x.decision === 'cheat').length;
    const clean = rows.filter(x => x.verdict === 'clean').length;
    const week = rows.filter(x => x.verdict && Date.now() - new Date(x.created_at) < 7 * 864e5).length;
    const set = (id, v) => { const el = document.getElementById(id); if (el) el.textContent = v; };
    set('total', done.length);
    set('detected', detected);
    set('clean', clean);
    set('rate', done.length ? Math.round(detected / done.length * 100) + '%' : '0%');
    set('week', `${week} this week`);
    set('activityTotal', done.length);
    set('donutTotal', done.length);
    set('lClean', clean);
    set('lDetected', detected);
    set('lSuspicious', rows.filter(x => x.verdict === 'suspicious').length);
    set('lPending', rows.filter(x => !x.verdict).length);

    const max = Math.max(1, ...Array.from({ length: 30 }, (_, i) => rows.filter(x => x.verdict && Date.now() - new Date(x.created_at) < (i + 1) * 864e5 && Date.now() - new Date(x.created_at) >= i * 864e5).length));
    document.getElementById('chart').innerHTML = Array.from({ length: 30 }, (_, i) => {
      const n = rows.filter(x => x.verdict && Date.now() - new Date(x.created_at) < (i + 1) * 864e5 && Date.now() - new Date(x.created_at) >= i * 864e5).length;
      return `<i style="height:${Math.max(4, n / max * 100)}%" title="${n}"></i>`;
    }).reverse().join('');

    const recent = rows.slice(0, 8);
    if (!recent.length) {
      latestRows.innerHTML = '<tr><td colspan="8" class="empty">Henüz tarama yok. Başlamak için Taramalar sayfasından PIN oluştur.</td></tr>';
      return;
    }
    latestRows.innerHTML = recent.map(r => `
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

  let timer;
  async function load() {
    clearTimeout(timer);
    try {
      rows = await api('/api/pins');
      render();
    } catch (err) {
      latestRows.innerHTML = `<tr><td colspan="8" class="empty">Veri yüklenemedi: ${esc(err.message || 'Bilinmeyen hata')}</td></tr>`;
    }
    timer = setTimeout(load, rows.some(r => r.status === 'scanning' || r.status === 'downloaded') ? 2500 : 8000);
  }

  latestRows.addEventListener('click', async e => {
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

  load();
})();
