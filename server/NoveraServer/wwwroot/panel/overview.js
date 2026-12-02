(async () => {
  const { api, esc, fmt, ago, L, badge, toast } = Novera;
  const me = await Novera.shell('overview', { title: '' });
  const canOperate = me.can_operate ?? (me.subscription_active && (me.role === 'super' || me.team_role !== 'viewer'));
  const latestRows = document.getElementById('latestRows');
  const chart = document.getElementById('chart');
  const chartEmpty = document.getElementById('chartEmpty');
  const chartRangeLabel = document.getElementById('chartRangeLabel');
  const chartRanges = document.getElementById('chartRanges');
  let rows = [];
  let chartDays = 30;
  const activeStatuses = new Set(['waiting', 'downloaded', 'scanning']);

  const completed = row => !!row.verdict;
  const isDetected = row => row.verdict === 'detected' || row.decision === 'cheat';
  const isActive = row => activeStatuses.has(row.status);
  function outcome(row) {
    if (isDetected(row)) return 'detected';
    if (row.verdict === 'clean') return 'clean';
    if (row.verdict === 'suspicious') return 'suspicious';
    return 'other';
  }

  function renderChart() {
    if (!chart) return;
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    const points = Array.from({ length: chartDays }, (_, index) => {
      const date = new Date(today);
      date.setDate(today.getDate() - (chartDays - index - 1));
      return { date, counts: { clean: 0, suspicious: 0, detected: 0, other: 0 } };
    });
    const byDate = new Map(points.map((point, index) => {
      const key = new Date(point.date).setHours(0, 0, 0, 0);
      return [key, index];
    }));
    rows.forEach(row => {
      if (!completed(row)) return;
      const timestamp = new Date(row.created_at).getTime();
      if (!Number.isFinite(timestamp)) return;
      const date = new Date(timestamp);
      const index = byDate.get(new Date(date).setHours(0, 0, 0, 0));
      if (index === undefined) return;
      points[index].counts[outcome(row)]++;
    });

    const total = points.reduce((sum, point) => sum + Object.values(point.counts).reduce((a, b) => a + b, 0), 0);
    const max = Math.max(1, ...points.map(point => Object.values(point.counts).reduce((a, b) => a + b, 0)));
    const width = Math.max(320, Math.round(chart.clientWidth || 900));
    const compact = width < 520;
    const height = Math.max(180, Math.round(chart.clientHeight || (compact ? 220 : width * 284 / 900)));
    const left = compact ? 31 : 48, right = compact ? 5 : 12, top = compact ? 10 : 15, bottom = compact ? 27 : 34;
    const plotWidth = width - left - right, plotHeight = height - top - bottom;
    const slot = plotWidth / points.length, barWidth = Math.min(chartDays === 7 ? (compact ? 28 : 42) : (compact ? 8 : 17), slot * .62);
    const tickValues = max <= 6
      ? Array.from({ length: max + 1 }, (_, index) => max - index)
      : [max, Math.round(max * .75), Math.round(max * .5), Math.round(max * .25), 0].filter((value, index, values) => values.indexOf(value) === index);
    const ticks = tickValues.map(value => {
      const y = top + plotHeight * (1 - value / max);
      return `<g class="chart-tick"><line x1="${left}" y1="${y}" x2="${width - right}" y2="${y}"/><text x="${left - 11}" y="${y + 4}" text-anchor="end">${value}</text></g>`;
    }).join('');
    const dateLabel = chartDays === 7
      ? new Intl.DateTimeFormat('tr-TR', { weekday: 'short' })
      : new Intl.DateTimeFormat('tr-TR', { day: '2-digit', month: 'short' });
    const fullDateLabel = new Intl.DateTimeFormat('tr-TR', { day: 'numeric', month: 'long', year: 'numeric' });
    const bars = points.map((point, index) => {
      const values = ['clean', 'suspicious', 'detected', 'other'];
      const pointTotal = values.reduce((sum, key) => sum + point.counts[key], 0);
      const x = left + index * slot + (slot - barWidth) / 2;
      let base = top + plotHeight;
      const rects = values.map(key => {
        const value = point.counts[key];
        if (!value) return '';
        const barHeight = value / max * plotHeight;
        base -= barHeight;
        return `<rect class="chart-bar chart-${key}" x="${x.toFixed(2)}" y="${base.toFixed(2)}" width="${barWidth.toFixed(2)}" height="${Math.max(1, barHeight).toFixed(2)}" rx="${Math.min(4, barWidth / 3).toFixed(1)}"/>`;
      }).join('');
      const labelVisible = chartDays === 7 || index % 5 === 0 || index === points.length - 1;
      const label = labelVisible ? dateLabel.format(point.date).replace(/\.$/, '') : '';
      const detail = `${fullDateLabel.format(point.date)} · ${pointTotal} rapor · Temiz ${point.counts.clean} · Şüpheli ${point.counts.suspicious} · Eşleşme ${point.counts.detected} · Diğer ${point.counts.other}`;
      return `<g class="chart-day"><title>${detail}</title>${rects}<text class="chart-x-label" x="${(left + index * slot + slot / 2).toFixed(2)}" y="${height - 9}" text-anchor="middle">${label}</text></g>`;
    }).join('');
    chart.innerHTML = `<svg class="overview-svg" viewBox="0 0 ${width} ${height}" role="img" aria-label="Son ${chartDays} gündeki tamamlanmış tarama raporları">${ticks}${bars}</svg>`;
    if (chartEmpty) chartEmpty.hidden = total > 0;
    if (chartRangeLabel) chartRangeLabel.textContent = `Son ${chartDays} gün · günlük rapor sayısı`;
    const activityTotal = document.getElementById('activityTotal');
    if (activityTotal) activityTotal.textContent = total;
  }

  chartRanges?.addEventListener('click', event => {
    const button = event.target.closest('button[data-days]');
    if (!button) return;
    chartDays = Number(button.dataset.days) === 7 ? 7 : 30;
    chartRanges.querySelectorAll('button[data-days]').forEach(item => {
      const active = Number(item.dataset.days) === chartDays;
      item.classList.toggle('active', active);
      item.setAttribute('aria-pressed', String(active));
    });
    renderChart();
  });
  let chartResizeTimer;
  window.addEventListener('resize', () => {
    clearTimeout(chartResizeTimer);
    chartResizeTimer = setTimeout(renderChart, 120);
  }, { passive: true });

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
    const detected = done.filter(isDetected).length;
    const clean = done.filter(x => outcome(x) === 'clean').length;
    const suspicious = done.filter(x => outcome(x) === 'suspicious').length;
    const active = rows.filter(row => !completed(row) && isActive(row)).length;
    const other = Math.max(0, rows.length - clean - suspicious - detected - active);
    const now = Date.now();
    const week = done.filter(row => {
      const age = now - new Date(row.created_at).getTime();
      return Number.isFinite(age) && age >= 0 && age < 7 * 864e5;
    }).length;
    const set = (id, v) => { const el = document.getElementById(id); if (el) el.textContent = v; };
    set('total', rows.length);
    set('completed', done.length);
    set('detected', detected);
    set('rate', done.length ? Math.round(detected / done.length * 100) + '%' : '0%');
    set('week', week);
    set('donutTotal', rows.length);
    set('lClean', clean);
    set('lDetected', detected);
    set('lSuspicious', suspicious);
    set('lActive', active);
    set('lOther', other);

    const donut = document.getElementById('donut');
    if (donut) {
      const parts = [
        { count: clean, color: '#45e0a1' }, { count: suspicious, color: '#ffb547' },
        { count: detected, color: '#ff5d5d' }, { count: active, color: '#8faeff' },
        { count: other, color: '#55555d' }
      ];
      let angle = 0;
      const stops = parts.filter(part => part.count > 0).map(part => {
        const start = angle;
        angle += part.count / Math.max(1, rows.length) * 360;
        return `${part.color} ${start.toFixed(2)}deg ${angle.toFixed(2)}deg`;
      });
      donut.style.background = stops.length ? `conic-gradient(from -90deg, ${stops.join(', ')})` : '#303034';
      donut.setAttribute('aria-label', `Tarama dağılımı: ${clean} temiz, ${suspicious} şüpheli, ${detected} eşleşme, ${active} devam ediyor, ${other} diğer veya sonuçsuz`);
    }
    renderChart();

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
