(async () => {
  const { esc, api, fmt, ago, L, badge, toast } = Novera;
  await Novera.shell('scans', { title: 'Rapor', actions: '<a class="btn" href="/">← Taramalar</a>' });
  const page = document.getElementById('page');
  const id = new URLSearchParams(location.search).get('id');

  const sysLabels = {
    machineName: 'Bilgisayar adı', userName: 'Windows kullanıcısı', os: 'İşletim sistemi', build: 'Build', elevated: 'Yönetici izniyle çalıştı',
    bootTime: 'Son açılış', installDate: 'Format Tarihi', uptimeMinutes: 'Açık kalma (dk)', hwid: 'HWID özeti', secureBoot: 'Secure Boot', testSigning: 'Test-signing',
    integrityChecks: 'Sürücü imza denetimi', manufacturer: 'Üretici', model: 'Model', biosVersion: 'BIOS', prefetch: 'Prefetch', usbStorageDevices: 'USB depolama aygıtları', pciDevices: 'PCI aygıtları', hvciEnabled: 'HVCI',
    hypervisor: 'Sanal makine', fivemRunning: 'FiveM açıktı', fivemPath: 'FiveM klasörü', steamIds: 'Steam hesapları', timeZone: 'Saat dilimi', scannerVersion: 'Tarayıcı sürümü'
  };
  const artLabels = {
    processes: 'İşlemler', drivers: 'Sürücüler', fivemModules: 'FiveM modülleri', hooks: 'Hook kontrolü', memoryRegions: 'Bellek bölgeleri',
    prefetch: 'Prefetch', bam: 'BAM', userAssist: 'UserAssist', muiCache: 'MUICache', compatStore: 'Compat. Store', shimcache: 'Shimcache',
    amcache: 'Amcache', suspiciousFiles: 'İncelenen dosyalar', recent: 'Son açılanlar', fivemFolders: 'FiveM klasörleri', fivemRpf: 'RPF dosyaları', eventLog: 'Olay günlüğü',
    apiAnalysis: 'API analizi', recycleBin: 'Çöp kutusu', defenderEvents: 'Defender olayları', hardware: 'Donanım', accountTraces: 'Hesap izleri'
  };
  const sevOrder = { high: 0, medium: 1, low: 2, info: 3 };
  const val = v => v === true ? 'Evet' : v === false ? 'Hayır' : (v === null || v === undefined || v === '') ? '—'
    : (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(v)) ? fmt(v) : Array.isArray(v) ? v.map(x => /^\d{4}-/.test(x) ? fmt(x) : x).join(', ')
    : typeof v === 'object' ? JSON.stringify(v) : String(v);

  let timer;
  async function load() {
    clearTimeout(timer);
    let d;
    try { d = await api(`/api/scans/${encodeURIComponent(id)}`); }
    catch (err) { page.innerHTML = `<div class="card empty">${esc(err.message)}</div>`; return; }
    if (!d.report) { renderWaiting(d.pin); timer = setTimeout(load, d.pin.status === 'aborted' ? 4000 : 2000); return; }
    render(d);
  }

  function renderWaiting(p) {
    const p100 = p.progress || 0;
    page.innerHTML = `
      <div class="card card-pad" style="display:grid;gap:14px;max-width:640px">
        <div style="display:flex;align-items:center;gap:12px"><span class="pin-cell" style="font-size:18px">${esc(p.pin)}</span>${badge(p.status, L.status[p.status] || p.status, true)}</div>
        ${p.status === 'scanning' ? `
          <div style="display:flex;align-items:baseline;gap:10px"><strong style="font-size:40px;letter-spacing:-.03em;font-variant-numeric:tabular-nums">%${esc(p100)}</strong><span class="muted">${esc(p.stage || 'Başlıyor…')}</span></div>
          <div class="progress" style="width:100%;height:6px"><i style="width:${Math.max(3, p100)}%"></i></div>
          <p class="dim" style="margin:0">Oyuncu taramayı başlattı. Sayfa kendini yeniliyor; rapor gelince burada açılacak.</p>`
        : p.status === 'aborted' ? `
          <div style="display:flex;align-items:baseline;gap:10px"><strong style="font-size:40px;letter-spacing:-.03em;font-variant-numeric:tabular-nums;color:var(--high)">%${esc(p100)}</strong><span class="muted">${esc(p.stage || 'Aşama bilinmiyor')}</span></div>
          <div class="progress aborted" style="width:100%;height:6px"><i style="width:${Math.max(3, p100)}%"></i></div>
          <p style="margin:0;color:var(--high)">Tarama tamamlanmadan durdu. Oyuncu Görev Yöneticisi üzerinden veya bağlantıyı keserek süreci sonlandırmış olabilir.${p.last_heartbeat ? ` Son sinyal: ${esc(fmt(p.last_heartbeat))}` : ''}</p>`
        : `<p class="muted" style="margin:0">Rapor henüz yok. ${p.status === 'downloaded' ? 'Oyuncu dosyayı indirdi, henüz çalıştırmadı.' : p.status === 'waiting' ? 'Oyuncu PIN\'i henüz girmedi.' : ''}</p>`}
      </div>`;
  }

  function render({ pin, scan, history, report, can_decide }) {
    document.title = `Rapor ${pin.pin} · Novera Panel`;
    const sys = report.system || {};
    const findings = (report.findings || []).slice().sort((a, b) => (sevOrder[a.severity] ?? 9) - (sevOrder[b.severity] ?? 9));
    const verdictText = {
      detected: 'Bilinen bir imzayla eşleşme ya da yüksek önemli bulgu var.',
      suspicious: 'Kesin eşleşme yok, ama incelenmesi gereken bulgular var.',
      clean: 'Bilinen imzalarla eşleşme bulunmadı.'
    };
    const count = s => findings.filter(f => f.severity === s).length;
    const calcRisk = (high, medium, low) => {
      const h = Number(high) || 0, m = Number(medium) || 0, l = Number(low) || 0;
      const highScore = h <= 0 ? 0 : h === 1 ? 45 : h === 2 ? 70 : h === 3 ? 85 : 85 + (h - 3) * 7;
      const medScore = m <= 0 ? 0 : m === 1 ? 14 : m === 2 ? 24 : Math.min(45, 24 + (m - 2) * 5);
      const lowScore = Math.min(12, Math.max(0, l) * 2);
      let total = highScore + medScore + lowScore;
      if (h === 0) total = Math.min(55, total);
      return Math.min(100, total);
    };
    const risk = calcRisk(scan.high, scan.medium, scan.low);
    const automatic = report.automaticDecision || scan.verdict;
    const arts = report.artifacts || {};
    const artifactRows = keys => keys.reduce((total, key) => total + (Array.isArray(arts[key]) ? arts[key].length : 0), 0);
    const menu = [
      ['findings', '◉', 'Bulgular', findings.length],
      ['operations', '⌁', 'İşlemler', artifactRows(['processes', 'drivers', 'fivemModules', 'hooks', 'memoryRegions'])],
      ['events', '≡', 'Olay günlüğü', artifactRows(['eventLog', 'defenderEvents'])],
      ['recent', '▤', 'Son dosyalar', artifactRows(['recent', 'prefetch', 'bam', 'userAssist', 'muiCache', 'compatStore', 'shimcache', 'amcache'])],
      ['powershell', '›_', 'PowerShell', artifactRows(['powershell', 'powershellHistory'])],
      ['windows', '▣', 'Pencereler & ekran', artifactRows(['windows', 'windowHistory', 'screenshots'])],
      ['accounts', '♧', 'Hesaplar', artifactRows(['accountTraces', 'steamIds'])],
      ['rpf', '▱', 'RPF', artifactRows(['fivemRpf'])],
      ['feloxac', '◎', 'FeloxAC', artifactRows(['feloxAC', 'feloxac'])],
      ['system', '⚙', 'Sistem & oturum', Object.keys(sys).length]
    ];
    const categoryMap = {
      operations: ['processes', 'drivers', 'fivemModules', 'hooks', 'memoryRegions'],
      events: ['eventLog', 'defenderEvents'],
      recent: ['recent', 'prefetch', 'bam', 'userAssist', 'muiCache', 'compatStore', 'shimcache', 'amcache'],
      powershell: ['powershell', 'powershellHistory'], windows: ['windows', 'windowHistory', 'screenshots'],
      accounts: ['accountTraces', 'steamIds'], rpf: ['fivemRpf'], feloxac: ['feloxAC', 'feloxac']
    };

    page.innerHTML = `
      <section class="card verdict ${esc(scan.verdict)}">
        <span class="orb"></span>
        <div><h2>${esc(L.verdict[scan.verdict])}</h2><p>${esc(verdictText[scan.verdict] || '')}</p><p class="dim">Otomatik karar: <b>${esc(L.verdict[automatic] || automatic || '—')}</b> · Risk: <b>%${Math.round(risk)}</b></p></div>
        <div class="spacer"></div>
        <div class="counts">${badge('high', `${scan.high} yüksek`)}${badge('medium', `${scan.medium} orta`)}${badge('low', `${scan.low} düşük`)}${badge('info', `${scan.info} bilgi`)}</div>
      </section>
      <section class="card report-summary"><div><small>KRİTİK</small><b>${scan.high}</b><span>bulgu</span></div><div><small>RİSKLİ</small><b>${scan.medium}</b><span>bulgu</span></div><div><small>TEMİZ</small><b>${scan.low + scan.info}</b><span>kontrol</span></div><div class="summary-system"><small>BİLGİSAYAR</small><b>${esc(sys.machineName || '—')}</b><span>${esc(sys.userName || '—')}</span></div><div class="summary-risk"><small>RİSK SKORU</small><b>%${Math.round(risk)}</b><i><em style="width:${Math.min(100, Math.max(0, risk))}%"></em></i></div></section>

      <div class="report-grid">
        <aside class="report-sidebar" aria-label="Rapor bölümleri">
          <div class="report-sidebar-title">İnceleme alanları <span>${menu.length}</span></div>
          <nav class="report-menu" id="reportMenu">
            ${menu.map(([key, icon, label, total], index) => `<button class="${index === 0 ? 'active' : ''}" data-menu-category="${key}"><small>${String(index + 1).padStart(2, '0')}</small><i>${icon}</i><span>${label}</span><b>${total}</b></button>`).join('')}
          </nav>
        </aside>
        <div>
          <div class="report-category-tabs" id="reportCategoryTabs" role="tablist" aria-label="Rapor kategorileri">
            <button class="active" data-category="findings" role="tab" aria-selected="true">Bulgular<span>${findings.length}</span></button>
            <button data-category="records" role="tab" aria-selected="false">Kayıtlar<span>${Object.values(report.artifacts || {}).filter(Array.isArray).reduce((n, rows) => n + rows.length, 0)}</span></button>
          </div>

          <section class="card report-category-panel" data-report-category="findings">
            <div class="card-head">
              <h2>Bulgular</h2>
              <div class="spacer"></div>
              <div class="tabs" id="sevTabs">
                <button data-s="" class="active">Tümü<span class="n">${findings.length}</span></button>
                ${['high', 'medium', 'low', 'info'].map(s => `<button data-s="${s}">${L.sev[s]}<span class="n">${count(s)}</span></button>`).join('')}
              </div>
            </div>
            <div id="findings"></div>
          </section>

          <section class="card report-category-panel" data-report-category="records" hidden>
            <div class="card-head">
              <h2>Kayıtlar</h2>
              <div class="spacer"></div>
              <input class="input" id="artSearch" placeholder="Bu tabloda ara" style="max-width:240px;height:34px">
            </div>
            <div style="padding:12px 16px 0"><div class="tabs" id="artTabs"></div></div>
            <div class="table-wrap scroll" id="artTable" style="margin-top:10px;border-top:1px solid var(--line)"></div>
          </section>
        </div>

        <div>
          <section class="card automatic-decision">
            <div class="card-head"><div><h2>Otomatik karar</h2><p style="margin:4px 0 0">Sistem bulgulara göre değerlendirdi.</p></div></div>
            <div class="risk-gauge-wrap">
              <div class="risk-gauge risk-${esc(automatic)}" style="--risk:${Math.min(100, Math.max(0, risk))}%">
                <div><strong>%${Math.round(risk)}</strong><span>hile riski</span></div>
              </div>
              <div class="risk-result"><b>${esc(L.verdict[automatic] || automatic || 'Belirsiz')}</b><span>${esc(verdictText[automatic] || 'Rapor bulguları incelendi.')}</span></div>
            </div>
          </section>

          <section class="card">
            <div class="card-head"><h2>HWID geçmişi</h2><p>${history.length ? `${history.length} önceki tarama` : 'İlk kez taranıyor'}</p></div>
            ${history.length ? `<div class="hist">${history.map(h => `
              <a href="/panel/scan.html?id=${encodeURIComponent(h.id)}">
                <span><span class="pin-cell">${esc(h.pin)}</span> ${esc(h.player_name || h.label || '')}${h.player_discord_id ? ` <small class="dim mono">(${esc(h.player_discord_id)})</small>` : ''}</span>
                <span>${h.decision ? badge(h.decision, L.decision[h.decision]) : badge(h.verdict, L.verdict[h.verdict])}</span>
                <small>${esc(fmt(h.received_at))}${h.team ? ' · ' + esc(h.team) : ''}</small>
              </a>`).join('')}</div>` : '<div class="empty" style="padding:22px">Bu bilgisayar daha önce taranmamış.</div>'}
          </section>

          <section class="card">
            <div class="card-head"><h2>Tarama</h2></div>
            <div class="kv" style="grid-template-columns:1fr 1fr">
              <div><span>PIN</span><b class="mono">${esc(pin.pin)}</b></div>
              <div><span>Oyuncu</span><b>${pin.player_avatar_url ? `<span class="user-mini"><span class="mini-avatar sm"><img src="${esc(pin.player_avatar_url)}" alt=""></span><span>${esc(pin.player_name || pin.label || '—')}</span></span>` : esc(pin.player_name || pin.label || '—')}</b></div>
              <div><span>Oyuncu Discord ID</span><b class="mono">${esc(pin.player_discord_id || '—')}</b></div>
              <div><span>Oluşturan</span><b>${esc(pin.created_by_name || '—')}</b></div>
              <div><span>Süre</span><b>${report.durationMs ? esc((report.durationMs / 1000).toFixed(1)) + ' sn' : '—'}</b></div>
              <div><span>Başladı</span><b>${esc(fmt(report.startedAt))}</b></div>
              <div><span>Bitti</span><b>${esc(fmt(report.finishedAt))}</b></div>
              <div><span>İndirme IP</span><b class="mono">${esc(pin.download_ip || '—')}</b></div>
              <div><span>Tarama IP</span><b class="mono">${esc(pin.client_ip || '—')}</b></div>
            </div>
          </section>

          <section class="card" id="systemCard">
            <div class="card-head"><h2>Sistem</h2></div>
            <div class="kv" style="grid-template-columns:1fr 1fr">${Object.keys(sys).map(k => `<div><span>${esc(sysLabels[k] || k)}</span><b>${esc(val(sys[k]))}</b></div>`).join('')}</div>
          </section>

          <section class="card">
            <div class="card-head"><h2>FiveM özeti</h2><p>Yerel dosya analizi</p></div>
            <div class="kv" style="grid-template-columns:1fr 1fr">
              <div><span>Mods içindeki RPF</span><b>${esc(sys.fivemModsRpfCount ?? 0)}</b></div>
              <div><span>FiveM yolu</span><b class="mono">${esc(sys.fivemPath || 'Bulunamadı')}</b></div>
              <div><span>Discord süreci</span><b>${(report.system && report.system.discordRunning) ? 'Açık' : 'Bulunamadı'}</b></div>
            </div>
          </section>
        </div>
      </div>
      <p class="dim" style="margin:0;font-size:12.5px">Bir programın geçmişte çalışmış olması ya da bilgisayarda bulunması tek başına hile kanıtı değildir. Kararı bulguların tamamına bakarak ver.</p>`;

    // findings
    const categoryTabs = document.getElementById('reportCategoryTabs');
    const categoryPanels = document.querySelectorAll('[data-report-category]');
    const reportMenu = document.getElementById('reportMenu');
    const selectCategory = category => {
      const isFindings = category === 'findings';
      const recordsButton = categoryTabs.querySelector('[data-category="records"]');
      categoryTabs.querySelectorAll('button').forEach(x => {
        const active = x.dataset.category === (isFindings ? 'findings' : 'records');
        x.classList.toggle('active', active);
        x.setAttribute('aria-selected', String(active));
      });
      categoryPanels.forEach(panel => { panel.hidden = panel.dataset.reportCategory !== (isFindings ? 'findings' : 'records'); });
      if (category === 'system') {
        document.getElementById('systemCard')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
        return;
      }
      if (!isFindings) {
        cur = categoryMap[category]?.find(key => Array.isArray(arts[key]) && arts[key].length) || keys[0];
        draw();
      }
      if (recordsButton) recordsButton.scrollIntoView({ block: 'nearest' });
    };
    reportMenu.addEventListener('click', e => {
      const button = e.target.closest('[data-menu-category]'); if (!button) return;
      reportMenu.querySelectorAll('button').forEach(x => x.classList.toggle('active', x === button));
      selectCategory(button.dataset.menuCategory);
    });
    categoryTabs.addEventListener('click', e => {
      const button = e.target.closest('button'); if (!button) return;
      const category = button.dataset.category;
      categoryTabs.querySelectorAll('button').forEach(x => {
        const active = x === button;
        x.classList.toggle('active', active);
        x.setAttribute('aria-selected', String(active));
      });
      categoryPanels.forEach(panel => { panel.hidden = panel.dataset.reportCategory !== category; });
    });

    const fEl = document.getElementById('findings');
    const showFindings = s => {
      const list = s ? findings.filter(f => f.severity === s) : findings;
      fEl.innerHTML = list.length ? list.map(f => `
        <div class="finding">
          <div>${badge(f.severity, L.sev[f.severity] || f.severity)}</div>
          <div>
            <div class="t">${esc(f.title)}</div>
            ${f.detail ? `<div class="d">${esc(f.detail)}</div>` : ''}
            ${f.path ? `<div class="p">${esc(f.path)}</div>` : ''}
            <div class="tags"><span>${esc(f.module)}</span>${f.time ? `<span>${esc(fmt(f.time))}</span>` : ''}${f.signature ? `<span class="mono">${esc(f.signature)}</span>` : ''}</div>
          </div>
        </div>`).join('') : '<div class="empty">Bu seviyede bulgu yok.</div>';
    };
    showFindings('');
    document.getElementById('sevTabs').addEventListener('click', e => {
      const b = e.target.closest('button'); if (!b) return;
      document.querySelectorAll('#sevTabs button').forEach(x => x.classList.toggle('active', x === b));
      showFindings(b.dataset.s);
    });

    // artifacts
    const keys = Object.keys(arts).filter(k => Array.isArray(arts[k]) && arts[k].length);
    const tabs = document.getElementById('artTabs');
    const table = document.getElementById('artTable');
    const search = document.getElementById('artSearch');
    let cur = keys[0];
    tabs.innerHTML = keys.map(k => `<button data-k="${esc(k)}">${esc(artLabels[k] || k)}<span class="n">${arts[k].length}</span></button>`).join('');
    const draw = () => {
      tabs.querySelectorAll('button').forEach(b => b.classList.toggle('active', b.dataset.k === cur));
      const rows = arts[cur] || [];
      const q = search.value.trim().toLowerCase();
      const list = q ? rows.filter(r => JSON.stringify(r).toLowerCase().includes(q)) : rows;
      const cols = [...new Set(rows.slice(0, 50).flatMap(r => Object.keys(r)))];
      table.innerHTML = list.length
        ? `<table><thead><tr>${cols.map(c => `<th>${esc(c)}</th>`).join('')}</tr></thead><tbody>${list.slice(0, 2000).map(r => `<tr>${cols.map(c => `<td class="mono" style="overflow-wrap:anywhere">${esc(val(r[c]))}</td>`).join('')}</tr>`).join('')}</tbody></table>`
        : '<div class="empty">Kayıt yok.</div>';
    };
    tabs.addEventListener('click', e => { const b = e.target.closest('button'); if (b) { cur = b.dataset.k; draw(); } });
    search.addEventListener('input', draw);
    if (cur) draw(); else table.innerHTML = '<div class="empty">Kayıt yok.</div>';
  }

  load();
})();
