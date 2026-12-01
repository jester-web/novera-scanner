(async () => {
  const { esc, api, fmt, ago, L, badge, say } = Novera;
  await Novera.shell('lookup', { title: '' });

  const form = document.getElementById('lookupForm');
  const input = document.getElementById('lookupInput');
  const msg = document.getElementById('lookupMsg');
  const out = document.getElementById('lookupResults');

  const threatLabels = {
    none: 'Kayıt yok',
    clean: 'Temiz',
    suspicious: 'Şüpheli',
    high: 'Tehlikeli'
  };

  function kindLabel(k) {
    if (k === 'steam') return 'Steam';
    if (k === 'discord') return 'Discord';
    return 'Arama';
  }

  function render(d) {
    const own = d.own_scans || [];
    const sh = d.shared || { total: 0, detected: 0, suspicious: 0, clean: 0 };
    const linkedDiscord = d.linked_discord || [];
    const linkedSteam = d.linked_steam || [];

    let bannerHtml = '';
    if (own.length === 0 && sh.total === 0) {
      bannerHtml = '<div class="lookup-banner">Bu hesap için kuruluşunun taramalarında ya da paylaşılan kayıtlarda bir şey bulunamadı. Raporlar 30 gün saklanır; daha eski taramalar görünmez.</div>';
    } else if (d.threat === 'high') {
      bannerHtml = `<div class="lookup-banner high">Bu hesapla ilişkili taramalarda yüksek riskli bulgu / hile tespit edildi (Kuruluşunda ${own.length}, diğer ekiplerde ${sh.total} kayıt).</div>`;
    } else if (d.threat === 'suspicious') {
      bannerHtml = `<div class="lookup-banner">Bu hesapla ilişkili şüpheli tarama kayıtları mevcut (Kuruluşunda ${own.length}, diğer ekiplerde ${sh.total} kayıt).</div>`;
    } else {
      bannerHtml = `<div class="lookup-banner clean">Bu hesap için temiz tarama geçmişi bulundu (Kuruluşunda ${own.length}, diğer ekiplerde ${sh.total} kayıt).</div>`;
    }

    const ownTable = own.length ? `
      <div class="table-wrap" style="border-top:1px solid var(--line)">
        <table>
          <thead><tr><th>PIN</th><th>Oyuncu</th><th>Sonuç</th><th>Bilgisayar</th><th>Zaman</th><th></th></tr></thead>
          <tbody>
            ${own.map(r => `
              <tr>
                <td class="pin-cell">${esc(r.pin)}</td>
                <td>${r.player_avatar_url || r.player_discord_id ? `<div class="user-mini">${r.player_avatar_url ? `<span class="mini-avatar sm"><img src="${esc(r.player_avatar_url)}" alt=""></span>` : ''}<div><b>${esc(r.player_name || r.label || '—')}</b>${r.player_discord_id ? `<small class="dim mono" style="display:block;font-size:11.5px">${esc(r.player_discord_id)}</small>` : ''}</div></div>` : esc(r.label || '—')}</td>
                <td>${badge(r.verdict, L.verdict[r.verdict] || r.verdict)}</td>
                <td>${r.machine ? `${esc(r.machine)}<span class="dim" style="display:block;font-size:12px">${esc(r.win_user || '')}</span>` : '<span class="dim">—</span>'}</td>
                <td class="muted" title="${esc(fmt(r.received_at))}">${esc(ago(r.received_at))}</td>
                <td class="actions"><a class="btn sm" href="/panel/scan.html?id=${encodeURIComponent(r.id)}">Rapor</a></td>
              </tr>`).join('')}
          </tbody>
        </table>
      </div>` : '';

    const sharedText = sh.total > 0
      ? `<p>Diğer ekiplerde bu hesapla eşleşen toplam <b>${esc(sh.total)}</b> tarama kaydı bulundu: ${sh.detected} hile tespitli, ${sh.suspicious} şüpheli, ${sh.clean} temiz.${sh.last_seen ? ` Son tarama: ${esc(fmt(sh.last_seen))}` : ''}</p>`
      : '<p>Başka bir ekip bu hesap için kayıt paylaşmamış.</p>';

    const chipList = (items) => items.length
      ? `<div class="lookup-chips">${items.map(id => `<button type="button" class="lookup-chip" data-q="${esc(id)}">${esc(id)}</button>`).join('')}</div>`
      : '<p>Aynı raporlarda başka hesap bulunmadı.</p>';

    out.innerHTML = `
      <section class="card">
        <div class="lookup-res-head">
          <div class="lookup-res-top">
            <div class="lookup-res-id">
              <small>${esc(kindLabel(d.kind))}</small>
              <div class="user-mini">
                ${d.avatar_url ? `<span class="mini-avatar"><img src="${esc(d.avatar_url)}" alt=""></span>` : ''}
                <div>
                  <b>${esc(d.target)}</b>
                  ${d.display_name ? `<span>${esc(d.display_name)}</span>` : ''}
                </div>
              </div>
            </div>
            <div class="lookup-threat">
              <small>Tehlike seviyesi</small>
              <span class="lookup-pill ${esc(d.threat)}">● ${esc(threatLabels[d.threat] || d.threat)}</span>
            </div>
          </div>
          ${bannerHtml}
        </div>
        ${ownTable}
      </section>

      <section class="card lookup-card-pad">
        <h3>Diğer ekiplerin kayıtları</h3>
        ${sharedText}
        <small>Bildiren ekip ve kanıt gösterilmez. Kayıtlar karar değildir, 12 ay sonra silinir.</small>
      </section>

      <div class="lookup-linked">
        <section class="card lookup-card-pad">
          <h3>Bağlantılı Discord hesapları</h3>
          ${chipList(linkedDiscord)}
        </section>
        <section class="card lookup-card-pad">
          <h3>Bağlantılı Steam hesapları</h3>
          ${chipList(linkedSteam)}
        </section>
      </div>
      <p class="lb-note">Bu hesapla aynı bilgisayardan gelen taramalarda görülen diğer hesaplar.</p>`;
  }

  async function search(query) {
    const q = (query || '').trim();
    if (!q) return;
    const btn = document.getElementById('lookupBtn');
    btn.disabled = true;
    say(msg, '');
    try {
      const data = await api(`/api/lookup?q=${encodeURIComponent(q)}`);
      history.replaceState(null, '', `/panel/lookup.html?q=${encodeURIComponent(q)}`);
      render(data);
    } catch (err) {
      say(msg, err.message, 'err');
      out.innerHTML = '';
    } finally {
      btn.disabled = false;
    }
  }

  form.addEventListener('submit', e => {
    e.preventDefault();
    search(input.value);
  });

  out.addEventListener('click', e => {
    const chip = e.target.closest('[data-q]');
    if (!chip) return;
    input.value = chip.dataset.q;
    search(chip.dataset.q);
  });

  const initial = new URLSearchParams(location.search).get('q');
  if (initial) {
    input.value = initial;
    search(initial);
  }
})();
