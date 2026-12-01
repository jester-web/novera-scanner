(async () => {
  const { esc, api } = Novera;
  await Novera.shell('leaderboard', { title: '' });

  let scope = 'global';
  let range = 'week';

  const trophySvg = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M8 21h8M12 17v4M7 4h10v4a5 5 0 0 1-10 0V4ZM4 5h3v3a3 3 0 0 1-3-3ZM20 5h-3v3a3 3 0 0 0 3-3Z"/></svg>';
  const shieldSvg = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9"><path d="M12 3l7 3v6c0 4.5-3 7.5-7 9-4-1.5-7-4.5-7-9V6Z"/></svg>';

  function fmtDateShort(iso) {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleDateString('tr-TR', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
  }

  function avatarHtml(row, cls) {
    if (row.avatar_url) return `<div class="${cls}"><img src="${esc(row.avatar_url)}" alt=""></div>`;
    return `<div class="${cls}">${esc(String(row.display_name || '?').slice(0, 2).toUpperCase())}</div>`;
  }

  function podiumCard(row, rankClass) {
    return `
      <article class="lb-pod ${rankClass}">
        <div class="lb-trophy">${trophySvg}</div>
        <div class="lb-av-wrap">
          ${avatarHtml(row, 'lb-av')}
          <span class="lb-rank-pill">#${esc(row.rank)}</span>
        </div>
        <div class="lb-name">${esc(row.display_name)}</div>
        <span class="lb-team">${shieldSvg}${esc(row.team_name)}</span>
        <div class="lb-score">${esc(row.detected)}</div>
        <span class="lb-pod-sub">Tespit edilen hile</span>
        <span class="lb-pod-scans">${esc(row.scans)} tarama</span>
      </article>`;
  }

  async function load() {
    const d = await api(`/api/leaderboard?scope=${encodeURIComponent(scope)}&range=${encodeURIComponent(range)}`);

    document.getElementById('periodDates').textContent = `${fmtDateShort(d.period_start)} - ${fmtDateShort(d.period_end)} (UTC)`;
    document.getElementById('myRank').textContent = d.my_rank ? `#${d.my_rank}` : '—';
    document.getElementById('myDetected').textContent = d.my_detected ?? 0;
    document.getElementById('myScans').textContent = d.my_scans ?? 0;
    document.getElementById('totalCompetitors').textContent = d.total_competitors ?? 0;

    const rows = d.rows || [];
    const podiumEl = document.getElementById('podium');
    const top = rows.slice(0, 3);
    if (top.length === 0) {
      podiumEl.innerHTML = '';
    } else {
      const order = [];
      if (top[1]) order.push(podiumCard(top[1], 'r2'));
      if (top[0]) order.push(podiumCard(top[0], 'r1'));
      if (top[2]) order.push(podiumCard(top[2], 'r3'));
      podiumEl.innerHTML = order.join('');
    }

    const rest = rows.slice(3);
    const body = document.getElementById('lbRows');
    if (rows.length === 0) {
      body.innerHTML = '<tr><td colspan="5" class="empty">Bu dönemde henüz tamamlanmış tarama yok.</td></tr>';
    } else if (rest.length === 0) {
      body.innerHTML = '<tr><td colspan="5" class="empty">İlk 3 dışındaki tüm kullanıcılar yukarıdaki podyumda yer alıyor.</td></tr>';
    } else {
      body.innerHTML = rest.map(r => `
        <tr class="${r.is_me ? 'me' : ''}">
          <td><b>${esc(r.rank)}</b></td>
          <td>
            <div class="lb-user">
              <span class="mini-avatar">${r.avatar_url ? `<img src="${esc(r.avatar_url)}" alt="">` : esc(String(r.display_name || '?').slice(0, 2).toUpperCase())}</span>
              <div>
                <b>${esc(r.display_name)}${r.is_me ? ' <span class="dim">(sen)</span>' : ''}</b>
                <span class="lb-team">${shieldSvg}${esc(r.team_name)}</span>
              </div>
            </div>
          </td>
          <td class="num"><b>${esc(r.detected)}</b></td>
          <td class="num">${esc(r.scans)}</td>
          <td class="num">${esc(r.rate)}%</td>
        </tr>`).join('');
    }
  }

  document.getElementById('scopePills').addEventListener('click', e => {
    const b = e.target.closest('button[data-scope]'); if (!b) return;
    scope = b.dataset.scope;
    document.querySelectorAll('#scopePills button').forEach(x => x.classList.toggle('active', x === b));
    load();
  });

  document.getElementById('rangePills').addEventListener('click', e => {
    const b = e.target.closest('button[data-range]'); if (!b) return;
    range = b.dataset.range;
    document.querySelectorAll('#rangePills button').forEach(x => x.classList.toggle('active', x === b));
    load();
  });

  load();
})();
