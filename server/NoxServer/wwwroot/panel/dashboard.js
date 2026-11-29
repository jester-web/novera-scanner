(async () => {
  const { esc, api, fmt, ago, L, badge, toast } = Nox;
  const me = await Nox.shell('scans', { title: 'Taramalar', subtitle: 'PIN oluştur, oyuncuya ver, sonucu burada gör.' });
  const canOperate = me.role === 'super' || me.team_role !== 'viewer';
  if (canOperate) document.getElementById('createCard').hidden = false;

  const rowsEl = document.getElementById('rows');
  const search = document.getElementById('search');
  let rows = [], filter = 'all', timer;

  const live = r => ['waiting', 'downloaded', 'scanning'].includes(r.status);
  const done = r => !!r.verdict;
  const undecided = r => done(r) && !r.decision;

  function statusCell(r) {
    if (r.status === 'scanning') {
      const p = r.progress || 0;
      return `<div style="display:grid;gap:5px">${badge('scanning', `Taranıyor %${p}`, true)}<div class="progress"><i style="width:${Math.max(4, p)}%"></i></div></div>`;
    }
    if (r.status === 'expired' && r.refunded) return `${badge('expired', L.status.expired)}<span class="dim" style="font-size:12px;display:block;margin-top:3px">oturum iade edildi</span>`;
    return badge(r.status, L.status[r.status] || r.status, true);
  }
  function resultCell(r) {
    if (!r.verdict) return '<span class="dim">—</span>';
    const parts = [badge(r.verdict, L.verdict[r.verdict])];
    if (r.high) parts.push(badge('high', `${r.high} yüksek`));
    if (r.medium) parts.push(badge('medium', `${r.medium} orta`));
    return `<div class="counts">${parts.join('')}</div>`;
  }

  function render() {
    const q = search.value.trim().toLowerCase();
    document.getElementById('nAll').textContent = rows.length;
    document.getElementById('nLive').textContent = rows.filter(live).length;
    document.getElementById('nDone').textContent = rows.filter(done).length;
    document.getElementById('nUndecided').textContent = rows.filter(undecided).length;

    let list = rows;
    if (filter === 'live') list = list.filter(live);
    if (filter === 'done') list = list.filter(done);
    if (filter === 'undecided') list = list.filter(undecided);
    if (q) list = list.filter(r => [r.pin, r.label, r.machine, r.win_user, r.created_by_name, r.team].some(v => String(v || '').toLowerCase().includes(q)));

    if (!list.length) {
      rowsEl.innerHTML = rows.length
        ? `<tr><td colspan="9" class="empty">Bu filtrede kayıt yok.</td></tr>`
        : `<tr><td colspan="9" class="empty"><b>Henüz tarama yok</b>${canOperate ? 'Yukarıdan ilk PIN\'ini oluştur.' : 'Ekibin PIN oluşturduğunda burada görünür.'}</td></tr>`;
      return;
    }
    rowsEl.innerHTML = list.map(r => `
      <tr>
        <td class="pin-cell">${esc(r.pin)}</td>
        <td>${esc(r.label || '—')}${r.hwid_seen ? `<span class="repeat">Bu bilgisayar ${esc(r.hwid_seen)} kez daha tarandı</span>` : ''}${me.role === 'super' ? `<span class="dim" style="display:block;font-size:12px">${esc(r.team || '')}</span>` : ''}</td>
        <td>${statusCell(r)}</td>
        <td>${resultCell(r)}</td>
        <td>${r.decision ? badge(r.decision, L.decision[r.decision]) : (r.verdict ? '<span class="dim">Bekliyor</span>' : '<span class="dim">—</span>')}</td>
        <td>${r.machine ? `${esc(r.machine)}<span class="dim" style="display:block;font-size:12px">${esc(r.win_user || '')}</span>` : '<span class="dim">—</span>'}</td>
        <td>${esc(r.created_by_name || '—')}</td>
        <td title="${esc(fmt(r.created_at))}" class="muted">${esc(ago(r.created_at))}</td>
        <td class="actions">
          ${r.verdict || r.status === 'scanning' ? `<a class="btn sm" href="/panel/scan.html?id=${encodeURIComponent(r.id)}">${r.verdict ? 'Rapor' : 'İzle'}</a>` : ''}
          ${canOperate ? `<button class="btn sm ghost" data-del="${esc(r.id)}" title="Sil">Sil</button>` : ''}
        </td>
      </tr>`).join('');
  }

  function stats() {
    const week = Date.now() - 7 * 864e5;
    const recent = rows.filter(r => r.verdict && new Date(r.created_at) > week);
    document.getElementById('sWeek').textContent = recent.length;
    document.getElementById('sHit').textContent = rows.filter(r => r.verdict === 'detected' || r.decision === 'cheat').length;
    document.getElementById('sActive').textContent = rows.filter(live).length;
    document.getElementById('sCredits').textContent = me.unlimited ? '∞' : me.credits;
  }

  async function load() {
    clearTimeout(timer);
try {
  rows = await api('/api/pins');
  render();
  stats();
} catch (err) {
  console.error('NOX API Hatası:', err);

  rowsEl.innerHTML = `
    <tr>
      <td colspan="9" class="empty">
        Veri yüklenemedi: ${esc(err.message || 'Bilinmeyen hata')}
      </td>
    </tr>
  `;
}
    // Poll quickly while a player is downloading or scanning, slowly otherwise.
    timer = setTimeout(load, rows.some(r => r.status === 'scanning' || r.status === 'downloaded') ? 2500 : 8000);
  }

  document.getElementById('filters').addEventListener('click', e => {
    const b = e.target.closest('button');
    if (!b) return;
    filter = b.dataset.f;
    document.querySelectorAll('#filters button').forEach(x => x.classList.toggle('active', x === b));
    render();
  });
  search.addEventListener('input', render);

  rowsEl.addEventListener('click', async e => {
    const id = e.target.getAttribute('data-del');
    if (!id) return;
    const r = rows.find(x => String(x.id) === id);
    const refundNote = r && r.status === 'waiting' ? ' İndirilmediği için oturum iade edilecek.' : ' Raporu da silinir, geri alınamaz.';
    if (!confirm(`${r ? r.pin : ''} PIN'i silinsin mi?${refundNote}`)) return;
    try {
      const res = await api(`/api/pins/${id}`, { method: 'DELETE' });
      toast(res && res.refunded ? 'PIN silindi, oturum iade edildi.' : 'PIN silindi.');
      await Nox.refreshCredits(); me.credits = (await api('/api/auth/me')).credits; load();
    } catch (err) { toast(err.message, true); }
  });

  const create = document.getElementById('create');
  create.addEventListener('submit', async e => {
    e.preventDefault();
    const btn = create.querySelector('button');
    btn.disabled = true;
    try {
      const r = await api('/api/pins', { body: { label: create.label.value } });
      document.getElementById('newPinValue').textContent = r.pin;
      const link = `${location.origin}/d/${encodeURIComponent(r.pin)}`;
      const linkEl = document.getElementById('newPinLink');
      linkEl.href = link;
      linkEl.textContent = link;
      document.getElementById('newPinExp').textContent = `Son indirme: ${fmt(r.expires_at)}`;
      document.getElementById('newPin').hidden = false;
      create.reset();
      await Nox.refreshCredits();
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
    copy(`Screenshare için NOX Scanner'ı indirmek için bu linki aç: ${location.origin}/d/${pin} — inen dosyayı çalıştır ve Windows sorunca "Evet" de. Tarama 1-2 dakika sürer.`, e.currentTarget, 'Oyuncu mesajını kopyala');
  });

  load();
})();
