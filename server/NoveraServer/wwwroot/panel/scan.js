(async () => {
  const { esc, api, fmt, L, badge } = Novera;
  await Novera.shell('scans', { title: 'Rapor', actions: '<a class="btn" href="/">← Geri dön</a>' });

  const page = document.getElementById('page');
  const id = new URLSearchParams(location.search).get('id');
  const severityOrder = { high: 0, medium: 1, low: 2, info: 3 };
  const systemLabels = {
    machineName: 'Bilgisayar adı', userName: 'Windows kullanıcısı', os: 'İşletim sistemi', build: 'Windows build',
    elevated: 'Yönetici izni', bootTime: 'Son açılış', installDate: 'Windows kurulum tarihi',
    uptimeMinutes: 'Açık kalma (dk)', hwid: 'HWID özeti', secureBoot: 'Secure Boot',
    testSigning: 'Test-signing', integrityChecks: 'Sürücü imza denetimi', manufacturer: 'Üretici',
    model: 'Model', biosVersion: 'BIOS sürümü', prefetch: 'Prefetch durumu',
    usbStorageDevices: 'USB depolama aygıtı sayısı', pciDevices: 'PCI aygıtı sayısı',
    hvciEnabled: 'HVCI', hypervisor: 'Sanal makine', fivemRunning: 'Tarama sırasında FiveM açıktı',
    fivemPath: 'FiveM klasörü', fivemModsRpfCount: 'FiveM mods içindeki RPF sayısı',
    discordRunning: 'Tarama sırasında Discord açıktı', steamIds: 'Bulunan SteamID64 değerleri',
    timeZone: 'Saat dilimi', scannerVersion: 'Tarayıcı sürümü'
  };
  const artifactLabels = {
    processes: 'Çalışan işlemler', drivers: 'Yüklü sürücüler', fivemModules: 'FiveM modülleri',
    hooks: 'Hook kayıtları', memoryRegions: 'Bellek bölgeleri', prefetch: 'Prefetch kayıtları',
    bam: 'BAM kayıtları', userAssist: 'UserAssist kayıtları', muiCache: 'MUICache kayıtları',
    compatStore: 'Compat. Store kayıtları', shimcache: 'Shimcache kayıtları',
    amcache: 'Amcache kayıtları', suspiciousFiles: 'İncelenen dosyalar', recent: 'Son açılan dosyalar',
    fivemFolders: 'FiveM klasörleri', fivemRpf: 'RPF dosyaları', fivemMods: 'FiveM mods klasörleri',
    eventLog: 'Windows olay günlüğü', apiAnalysis: 'API analiz kayıtları', recycleBin: 'Geri dönüşüm kutusu',
    defenderEvents: 'Defender olayları', hardware: 'Donanım kayıtları', accountTraces: 'Hesap izleri'
  };
  const fieldLabels = {
    name: 'Ad', path: 'Yol', pid: 'PID', started: 'Başlangıç zamanı', window: 'Pencere başlığı',
    onDisk: 'Dosya diskte mevcut', exists: 'Dosya mevcut', present: 'İz bulundu',
    service: 'Hizmet', type: 'Tür', count: 'Sayı', event: 'Olay', time: 'Zaman',
    detail: 'Ayrıntı', message: 'Mesaj', opened: 'Son açılma', lastRun: 'Son çalıştırılma',
    runCount: 'Çalıştırılma sayısı', modified: 'Değiştirilme', deleted: 'Silinme zamanı',
    size: 'Boyut', sid: 'Windows SID', hash: 'Hash', sha256: 'SHA-256',
    module: 'Modül', address: 'Adres', location: 'Konum', files: 'Dosya sayısı',
    rpf: 'RPF sayısı', source: 'Kaynak', status: 'Durum', durationMs: 'Süre (ms)',
    order: 'Sıra', user: 'Kullanıcı'
  };
  const categories = [
    { key: 'findings', icon: '◉', label: 'Bulgular', title: 'Bulgu günlüğü', description: 'Önem derecesine göre sıralanmış tarama bulguları.' },
    { key: 'scaninfo', icon: '◷', label: 'Tarama bilgisi', title: 'Tarama bilgisi', description: 'PIN, tarama zamanı, süre, sürüm ve modül durumları.' },
    { key: 'history', icon: '⟲', label: 'HWID geçmişi', title: 'HWID geçmişi', description: 'Bu ekibin aynı HWID ile daha önce aldığı raporlar.' },
    { key: 'operations', icon: '⌁', label: 'İşlemler', title: 'İşlemler ve bellek', description: 'İşlem, sürücü, FiveM modülü ve bellek inceleme kayıtları.', sources: ['processes', 'drivers', 'fivemModules', 'hooks', 'memoryRegions', 'apiAnalysis'] },
    { key: 'events', icon: '≡', label: 'Olay günlüğü', title: 'Windows olayları', description: 'Tarama raporundaki Windows ve Defender olay kayıtları.', sources: ['eventLog', 'defenderEvents'] },
    { key: 'recent', icon: '▤', label: 'Son dosyalar', title: 'Dosya ve kullanım izleri', description: 'Son açılan dosyalar ve Windows adli iz kayıtları.', sources: ['suspiciousFiles', 'recent', 'prefetch', 'bam', 'userAssist', 'muiCache', 'compatStore', 'shimcache', 'amcache', 'recycleBin'] },
    { key: 'powershell', icon: '›_', label: 'PowerShell', title: 'Açık PowerShell süreçleri', description: 'Yalnızca tarama anında açık olan PowerShell süreçleri.' },
    { key: 'windows', icon: '▣', label: 'Pencereler & ekran', title: 'Pencereler ve ekran', description: 'Onay sonrası tarama sırasında alınan tek ekran görüntüsü ve pencere başlıkları.' },
    { key: 'accounts', icon: '♧', label: 'Hesaplar', title: 'Discord ve Steam profilleri', description: 'PIN ile eşleşen Discord profili, bulunan SteamID64 değerleri ve herkese açık profil bilgileri.' },
    { key: 'hardware', icon: '▱', label: 'Donanım', title: 'Donanım kayıtları', description: 'Tarama raporunda bulunan USB depolama ve PCI aygıt sayımları.', sources: ['hardware'] },
    { key: 'rpf', icon: '▧', label: 'RPF', title: 'RPF dosyaları', description: 'FiveM klasörlerinde raporlanan RPF dosyaları.', sources: ['fivemRpf'] },
    { key: 'system', icon: '⚙', label: 'Sistem & oturum', title: 'Sistem ve oturum özeti', description: 'İstemcinin tarama raporunda gönderdiği sistem alanları.' },
    { key: 'fivem', icon: '▣', label: 'FiveM özeti', title: 'FiveM özeti', description: 'FiveM durumu, klasörleri, modülleri ve RPF kayıtları.', sources: ['fivemFolders', 'fivemRpf', 'fivemMods', 'fivemModules'] }
  ];

  const valueText = value => {
    if (value === true) return 'Evet';
    if (value === false) return 'Hayır';
    if (value === null || value === undefined || value === '') return '—';
    if (Array.isArray(value)) return value.length ? value.map(valueText).join(', ') : '—';
    if (typeof value === 'object') return JSON.stringify(value);
    if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(value)) return fmt(value);
    return String(value);
  };
  const prettyField = key => fieldLabels[key] || key;
  const nonEmptyRows = (artifacts, sources) => sources.flatMap(source =>
    (Array.isArray(artifacts[source]) ? artifacts[source] : []).map(row => ({ source, row }))
  );
  const allArtifactCount = artifacts => Object.values(artifacts).reduce((total, rows) =>
    total + (Array.isArray(rows) ? rows.length : 0), 0);
  let timer;

  async function load() {
    clearTimeout(timer);
    try {
      const data = await api('/api/scans/' + encodeURIComponent(id));
      if (!data.report) {
        renderWaiting(data.pin);
        timer = setTimeout(load, data.pin.status === 'aborted' ? 4000 : 2000);
        return;
      }
      render(data);
    } catch (error) {
      page.innerHTML = '<div class="card empty">' + esc(error.message) + '</div>';
    }
  }

  function renderWaiting(pin) {
    const progress = Number(pin.progress) || 0;
    const message = pin.status === 'scanning'
      ? 'Tarama başladı. Rapor hazırlandığında bu sayfa otomatik yenilenecek.'
      : pin.status === 'aborted' ? 'Tarama tamamlanmadan durdu.' : 'Rapor henüz hazır değil.';
    page.innerHTML = '<section class="card report-waiting"><div class="report-waiting-pin"><span class="pin-cell">' +
      esc(pin.pin) + '</span>' + badge(pin.status, L.status[pin.status] || pin.status, true) +
      '</div><strong>%' + esc(progress) + '</strong><div class="progress"><i style="width:' +
      Math.max(3, Math.min(100, progress)) + '%"></i></div><p>' + esc(message) + '</p></section>';
  }

  function render(data) {
    const { pin, scan, history = [], report } = data;
    const system = report.system || {};
    const artifacts = report.artifacts || {};
    const findings = (report.findings || []).slice().sort((a, b) =>
      (severityOrder[a.severity] ?? 9) - (severityOrder[b.severity] ?? 9)
    );
    const automatic = report.automaticDecision || scan.verdict || 'suspicious';
    const risk = Number.isFinite(Number(report.riskScore)) ? Math.max(0, Math.min(100, Number(report.riskScore))) : 0;
    const counts = {
      high: findings.filter(item => item.severity === 'high').length,
      medium: findings.filter(item => item.severity === 'medium').length,
      low: findings.filter(item => item.severity === 'low').length
    };
    const verdictLabels = { detected: 'Eşleşme var', suspicious: 'Şüpheli', clean: 'Temiz' };
    const verdictDescriptions = {
      detected: 'Tarama raporunda yüksek önem dereceli bulgu veya eşleşme bulunuyor.',
      suspicious: 'Kesin eşleşme yok; incelenmesi gereken uyarılar bulunuyor.',
      clean: 'Tarama raporunda bilinen imzalarla eşleşme bulunmadı.'
    };
    const playerName = pin.player_name || pin.label || 'Bilinmeyen kullanıcı';
    const completedAt = report.finishedAt || scan.received_at;
    const windowRows = (Array.isArray(artifacts.processes) ? artifacts.processes : [])
      .filter(row => typeof row.window === 'string' && row.window.trim());
    const powershellRows = (Array.isArray(artifacts.processes) ? artifacts.processes : [])
      .filter(row => /^(powershell|powershell_ise|pwsh)(\.exe)?$/i.test(String(row.name || '').trim()));
    const screenCaptures = Array.isArray(report.screenCaptures) ? report.screenCaptures : [];

    function categoryRows(category) {
      if (category.key === 'windows') return windowRows.map(row => ({ source: 'processes', row }));
      if (category.key === 'powershell') return powershellRows.map(row => ({ source: 'processes', row }));
      return nonEmptyRows(artifacts, category.sources || []);
    }

    function categoryCount(category) {
      if (category.key === 'findings') return findings.length;
      if (category.key === 'scaninfo') return (Array.isArray(report.modules) ? report.modules.length : 0) + 8;
      if (category.key === 'history') return history.length;
      if (category.key === 'system') return Object.keys(system).length;
      if (category.key === 'accounts') {
        const traces = Array.isArray(artifacts.accountTraces) ? artifacts.accountTraces : [];
        const steamIds = new Set([
          ...(Array.isArray(system.steamIds) ? system.steamIds : []),
          ...traces.filter(row => row.service === 'SteamID64').map(row => row.path)
        ].map(String).filter(value => /^\d{17}$/.test(value)));
        const otherTraces = traces.filter(row => !(row.service === 'SteamID64' && /^\d{17}$/.test(String(row.path || '')))).length;
        return steamIds.size + otherTraces + (pin.player_discord_id ? 1 : 0);
      }
      if (category.key === 'windows') return windowRows.length + screenCaptures.length;
      if (category.key === 'powershell') return powershellRows.length;
      return categoryRows(category).length;
    }

    page.innerHTML =
      '<div class="report-topline"><div class="report-heading"><span class="kicker">TARAMA RAPORU</span>' +
      '<h1>' + esc(playerName) + '</h1><span class="report-heading-meta">PIN ' + esc(pin.pin) +
      ' <i>·</i> ' + esc(fmt(completedAt)) + '</span></div><div class="report-top-actions">' +
      '<span class="report-pin">PIN: ' + esc(pin.pin) + '</span><a class="btn" href="/">← Geri dön</a></div></div>' +
      '<section class="report-hero card verdict-' + esc(automatic) + '">' +
      '<div class="report-score"><div class="score-ring risk-' + esc(automatic) +
      '" style="--risk:' + risk + '%"><strong>' + Math.round(risk) + '</strong><small>/ 100</small>' +
      '<span>RİSK<br>SKORU</span></div></div>' +
      '<div class="report-verdict"><div class="report-verdict-kicker">OTOMATİK DEĞERLENDİRME</div>' +
      '<div class="decision-state"><span>' + (automatic === 'clean' ? '✓' : automatic === 'detected' ? '!' : '△') +
      '</span><h2>' + esc(L.verdict[scan.verdict] || verdictLabels[automatic] || automatic) + '</h2></div>' +
      '<p>' + esc(verdictDescriptions[automatic] || 'Tarama sonucu ve kayıtlar aşağıda listelenmiştir.') +
      '</p>' + (scan.decision ? '<div class="report-manual-decision"><small>Yetkili kararı</small><b>' +
      esc(L.verdict[scan.decision] || verdictLabels[scan.decision] || scan.decision) + '</b>' +
      (scan.decision_note ? '<span>' + esc(scan.decision_note) + '</span>' : '') + '</div>' : '') +
      '<small class="report-score-note">Skor, rapordaki bulguların önem derecelerinden oluşturulmuştur.</small></div>' +
      '<div class="report-person"><div class="report-person-head">İNCELENEN KULLANICI</div>' +
      '<div class="report-person-name">' + (pin.player_avatar_url
        ? '<img src="' + esc(pin.player_avatar_url) + '" alt="">'
        : '<span class="avatar-fallback">?</span>') + '<b>' + esc(playerName) + '</b></div>' +
      '<div class="report-person-line"><span>İşletim sistemi</span><b>' + esc(system.os || '—') + '</b></div>' +
      '<div class="report-person-line"><span>Tamamlandı</span><b>' + esc(fmt(completedAt)) + '</b></div></div>' +
      '<div class="report-stats"><div><small>Bulgu kaydı</small><b>' + findings.length +
      '</b></div><div><small>Yüksek</small><b class="stat-high">' + (scan.high ?? counts.high) +
      '</b></div><div><small>Orta</small><b class="stat-medium">' + (scan.medium ?? counts.medium) +
      '</b></div><div><small>Toplanan kayıt</small><b>' + allArtifactCount(artifacts) + '</b></div></div></section>' +
      '<div class="report-layout"><aside class="report-sidebar"><div class="report-sidebar-title">İNCELEME ALANLARI' +
      '<span>' + categories.length + ' bölüm</span></div><nav id="reportMenu" class="report-menu" aria-label="Rapor kategorileri">' +
      categories.map((category, index) => '<button type="button" class="' + (index === 0 ? 'active' : '') +
        '" data-category="' + esc(category.key) + '" aria-pressed="' + (index === 0 ? 'true' : 'false') +
        '"><small>' + String(index + 1).padStart(2, '0') + '</small><i aria-hidden="true">' + category.icon +
        '</i><span>' + esc(category.label) + '</span><b>' +
        (categoryCount(category) === null ? '—' : categoryCount(category)) + '</b></button>').join('') +
      '</nav><p class="report-sidebar-note">Bölüm sayıları raporda bulunan kayıtları gösterir.</p></aside>' +
      '<main class="report-content card"><div class="report-content-head"><div><span class="kicker" id="categoryKicker">BULGULAR</span>' +
      '<h2 id="categoryTitle">Bulgu günlüğü</h2><p id="categoryDescription">' + esc(categories[0].description) +
      '</p></div><label class="report-search"><span class="sr-only">Bu kategoride ara</span>' +
      '<input id="reportSearch" type="search" placeholder="Dosya adı, yol veya kayıt ara..." autocomplete="off">' +
      '<i aria-hidden="true">⌕</i></label></div><div id="categoryContent"></div></main>' +
      '<aside class="report-right"><section class="card side-card"><div class="side-card-head"><h3>Tarama bilgisi</h3>' +
      '</div><div class="side-kv"><span>PIN</span><b class="mono">' + esc(pin.pin) +
      '</b><span>Durum</span><b>' + esc(L.status[pin.status] || pin.status || 'Tamamlandı') +
      '</b><span>Süre</span><b>' + (report.durationMs ? esc((report.durationMs / 1000).toFixed(1)) + ' sn' : '—') +
      '</b><span>Tamamlandı</span><b>' + esc(fmt(completedAt)) + '</b></div></section>' +
      '<section class="card side-card"><div class="side-card-head"><h3>HWID geçmişi</h3><span>' +
      history.length + '</span></div>' + (history.length
        ? '<div class="side-history">' + history.slice(0, 8).map(item =>
          '<a href="/panel/scan.html?id=' + encodeURIComponent(item.id) + '"><b>' +
          esc(item.player_name || item.label || item.pin || 'Tarama') + '</b><small>' +
          esc(fmt(item.received_at)) + '</small></a>').join('') + '</div>'
        : '<div class="empty side-empty">Önceki HWID eşleşmesi bulunamadı.</div>') +
      (history.length > 8 ? '<small class="side-history-more">Son 8 kayıt gösteriliyor · toplam ' + history.length + '</small>' : '') +
      '</section></aside></div><p class="report-footnote">Bir programın bilgisayarda bulunması veya geçmişte çalışmış olması tek başına hile kanıtı değildir. Nihai değerlendirme bulgular birlikte incelenerek yapılmalıdır.</p>';

    const menu = document.getElementById('reportMenu');
    const content = document.getElementById('categoryContent');
    const search = document.getElementById('reportSearch');
    let selected = 'findings';
    let findingFilter = 'all';

    function filteredText(value, query) {
      return !query || String(value).toLocaleLowerCase('tr-TR').includes(query);
    }

    function renderFindings(query) {
      const list = findings.filter(item => {
        const matchesFilter = findingFilter === 'all' || item.severity === findingFilter;
        return matchesFilter && filteredText([
          item.title, item.detail, item.path, item.module, item.signature, item.severity
        ].join(' '), query);
      });
      content.innerHTML = '<div class="report-filterbar" role="group" aria-label="Bulgu önem filtresi">' +
        [['all', 'Tümü', findings.length], ['high', 'Yüksek', counts.high], ['medium', 'Uyarılar', counts.medium]]
          .map(([key, label, count]) => '<button type="button" class="' +
            (findingFilter === key ? 'active' : '') + '" data-finding-filter="' + key +
            '" aria-pressed="' + (findingFilter === key ? 'true' : 'false') + '">' + label +
            ' <b>' + count + '</b></button>').join('') + '</div>' +
        (list.length ? '<div class="report-finding-list">' + list.map(item =>
          '<article class="report-finding severity-' + esc(item.severity) + '"><div class="report-finding-mark">' +
          (item.severity === 'high' ? '!' : item.severity === 'medium' ? '△' : '·') +
          '</div><div class="report-finding-body"><div class="report-finding-tags">' +
          badge(item.severity, L.sev[item.severity] || item.severity) +
          (item.module ? '<span>' + esc(item.module) + '</span>' : '') + '</div><strong>' +
          esc(item.title || 'Bulgu') + '</strong>' + (item.detail ? '<p>' + esc(item.detail) + '</p>' : '') +
          (item.path ? '<code>' + esc(item.path) + '</code>' : '') +
          (item.time ? '<small>' + esc(fmt(item.time)) + '</small>' : '') +
          '</div><span class="report-finding-state" aria-hidden="true">⌄</span></article>').join('') +
          '</div>' : '<div class="empty report-empty">Bu filtrede eşleşen bulgu yok.</div>');
    }

    function recordCard(item, query) {
      const row = item.row || {};
      const searchable = JSON.stringify(row) + ' ' + (artifactLabels[item.source] || item.source);
      if (!filteredText(searchable, query)) return '';
      const entries = Object.entries(row);
      const mainEntry = entries.find(([key, value]) =>
        ['name', 'path', 'event', 'service', 'type', 'title', 'process'].includes(key) && value !== null && value !== ''
      );
      const title = mainEntry ? valueText(mainEntry[1]) : entries.slice(0, 2).map(([, value]) => valueText(value)).join(' · ');
      const visibleEntries = entries.filter(([, value]) => value !== null && value !== undefined && value !== '');
      return '<details class="report-record"><summary><span class="record-severity-mark" aria-hidden="true">△</span>' +
        '<span class="record-summary-main"><span class="report-finding-tags"><span class="record-source">' +
        esc(artifactLabels[item.source] || item.source) + '</span></span><strong>' + esc(title || 'Kayıt') +
        '</strong></span><span class="record-chevron" aria-hidden="true">⌄</span></summary>' +
        (visibleEntries.length ? '<div class="record-values">' + visibleEntries.map(([key, value]) =>
          '<div><small>' + esc(prettyField(key)) + '</small><span>' + esc(valueText(value)) + '</span></div>'
        ).join('') + '</div>' : '') + '</details>';
    }

    function renderRecords(category, query) {
      const rows = categoryRows(category).filter(item =>
        filteredText(JSON.stringify(item.row) + ' ' + (artifactLabels[item.source] || item.source), query)
      );
      const list = rows.slice(0, 500).map(item => recordCard(item, '')).filter(Boolean);
      content.innerHTML = '<div class="report-filterbar"><span>' + esc(category.label) +
        ' <b>' + rows.length + '</b></span><span>Tarama raporundaki kayıtlar</span></div>' +
        (list.length ? '<div class="report-record-list">' + list.join('') + '</div>'
          : '<div class="empty report-empty">Bu kategoride eşleşen kayıt bulunamadı.</div>') +
        (rows.length > list.length ? '<p class="report-list-limit-note">İlk 500 kayıt gösteriliyor. Diğer kayıtları bulmak için aramayı daralt.</p>' : '');
    }

    function renderAccounts(query) {
      const rows = (Array.isArray(artifacts.accountTraces) ? artifacts.accountTraces : [])
        .filter(row => filteredText(JSON.stringify(row), query));
      const steamIds = Array.from(new Set([
        ...(Array.isArray(system.steamIds) ? system.steamIds : []),
        ...(Array.isArray(artifacts.accountTraces) ? artifacts.accountTraces
          .filter(row => row.service === 'SteamID64').map(row => row.path) : [])
      ].map(String).filter(value => /^\d{17}$/.test(value))));
      const steamProfiles = Array.isArray(report.steamProfiles) ? report.steamProfiles : [];
      const steamProfileCards = steamIds.filter(id => {
        const profile = steamProfiles.find(item => String(item.steamId) === id) || {};
        return filteredText([id, profile.personaName, profile.profileUrl].join(' '), query);
      }).map(id => {
        const profile = steamProfiles.find(item => String(item.steamId) === id) || {};
        const profileUrl = /^https:\/\/steamcommunity\.com\//i.test(String(profile.profileUrl || ''))
          ? profile.profileUrl : 'https://steamcommunity.com/profiles/' + encodeURIComponent(id);
        const avatarUrl = /^https:\/\/[^/]*(steamcdn-a\.akamaihd\.net|steamstatic\.com)\//i.test(String(profile.avatarUrl || ''))
          ? '<img src="' + esc(profile.avatarUrl) + '" alt="" loading="lazy">'
          : '<span class="account-record-icon" aria-hidden="true">S</span>';
        return '<article class="report-record account-profile"><div class="account-record-head">' + avatarUrl +
          '<span class="record-summary-main"><span class="record-source">Steam profili</span><strong>' +
          esc(profile.personaName || 'SteamID64 ' + id) + '</strong><small class="dim mono">' + esc(id) +
          '</small></span><a class="account-profile-link" href="' + esc(profileUrl) +
          '" target="_blank" rel="noopener noreferrer">Profili aç ↗</a></div></article>';
      });
      const discordSearchText = [pin.player_name, pin.label, pin.player_discord_id].join(' ');
      const discordProfile = pin.player_discord_id && filteredText(discordSearchText, query)
        ? '<article class="report-record account-profile"><div class="account-record-head">' +
          (pin.player_avatar_url ? '<img src="' + esc(pin.player_avatar_url) + '" alt="" loading="lazy">' :
            '<span class="account-record-icon" aria-hidden="true">D</span>') +
          '<span class="record-summary-main"><span class="record-source">PIN ile eşleşen Discord profili</span><strong>' +
          esc(pin.player_name || pin.label || 'Discord kullanıcısı') + '</strong><small class="dim mono">' +
          esc(pin.player_discord_id) + '</small></span><a class="account-profile-link" href="https://discord.com/users/' +
          encodeURIComponent(pin.player_discord_id) + '" target="_blank" rel="noopener noreferrer">Profili aç ↗</a></div></article>'
        : '';
      const traceCards = rows.map(row => {
        const isSteam = row.service === 'SteamID64' && /^\d{17}$/.test(String(row.path || ''));
        if (isSteam) return '';
        return '<article class="report-record account-record"><div class="account-record-head"><span class="account-record-icon" aria-hidden="true">♧</span>' +
          '<span class="record-summary-main"><span class="record-source">' + esc(row.service || 'Hesap izi') +
          '</span><strong>' + esc(row.present ? 'Hizmet klasörü bulundu' : 'Hizmet klasörü bulunamadı') +
          '</strong></span><span class="account-present ' + (row.present ? 'yes' : 'no') + '">' +
          (row.present ? 'İz bulundu' : 'İz yok') + '</span></div>' +
          (row.path ? '<div class="record-path">' + esc(row.path) + '</div>' : '') + '</article>';
      }).filter(Boolean);
      const profileCards = (discordProfile ? [discordProfile] : []).concat(steamProfileCards);
      const allCards = profileCards.concat(traceCards);
      content.innerHTML = '<div class="report-filterbar"><span>Toplanan hesap izleri <b>' +
        allCards.length + '</b></span><span>Discord / Steam profilleri ve yerel hizmet izleri</span></div>' +
        (allCards.length ? '<div class="report-record-list">' + allCards.join('') + '</div>'
          : '<div class="empty report-empty">Bu raporda hesap izi bulunamadı.</div>') +
        '<p class="report-category-note">Discord profili PIN oluşturulurken seçilen kullanıcıdır. Steam adı ve avatarı, yalnızca bulunan SteamID64 için herkese açık profil bilgisi mevcutsa gösterilir; aksi durumda SteamID64 ve profil bağlantısı listelenir. Parola, oturum tokenı veya özel profil verisi okunmaz.</p>';
    }

    function renderSystem(query) {
      const entries = Object.entries(system).filter(([key, value]) =>
        filteredText(systemLabels[key] + ' ' + key + ' ' + valueText(value), query)
      );
      content.innerHTML = '<div class="report-filterbar"><span>Sistem alanı <b>' +
        entries.length + '</b></span><span>İstemci raporundan</span></div>' +
        (entries.length ? '<div class="report-system-grid">' + entries.map(([key, value]) =>
          '<div><small>' + esc(systemLabels[key] || key) + '</small><b>' + esc(valueText(value)) + '</b></div>'
        ).join('') + '</div>' : '<div class="empty report-empty">Bu raporda sistem alanı bulunamadı.</div>');
    }

    function renderPowerShell(query) {
      const rows = powershellRows.filter(row => filteredText(JSON.stringify(row), query));
      const list = rows.slice(0, 100).map(row => recordCard({ source: 'processes', row }, '')).filter(Boolean);
      content.innerHTML = '<div class="report-filterbar"><span>Açık PowerShell süreci <b>' +
        rows.length + '</b></span><span>Tarama anındaki süreç listesi</span></div>' +
        (list.length ? '<div class="report-record-list">' + list.join('') + '</div>' :
          '<div class="report-collection-notice"><span aria-hidden="true">i</span>' +
          '<div><strong>Tarama sırasında açık PowerShell süreci bulunmadı</strong><p>PowerShell geçmişi veya daha önce çalıştırılmış komutlar bu tarayıcı tarafından toplanmaz.</p></div></div>');
    }

    function renderScanInfo(query) {
      const startedAt = report.startedAt || pin.started_at;
      const finishedAt = report.finishedAt || scan.received_at;
      const info = [
        ['PIN', pin.pin], ['Durum', L.status[pin.status] || pin.status || 'Tamamlandı'],
        ['Koşullar', pin.consent_accepted_at ? 'Kabul edildi' : 'Onay bilgisi yok'],
        ['Onay zamanı', pin.consent_accepted_at || '—'], ['Başlangıç', startedAt || '—'],
        ['Tamamlanma', finishedAt || '—'], ['Süre', report.durationMs ? (report.durationMs / 1000).toFixed(1) + ' sn' : '—'],
        ['Tarayıcı sürümü', report.version || '—']
      ].filter(([label, value]) => filteredText(label + ' ' + value, query));
      const modules = Array.isArray(report.modules) ? report.modules : [];
      const moduleRows = modules.filter(item => filteredText([item.name, item.id, item.status, item.note].join(' '), query));
      content.innerHTML = '<div class="report-filterbar"><span>Tarama özeti <b>' + info.length +
        '</b></span><span>Sunucu ve istemci kayıtları</span></div>' +
        '<div class="report-system-grid">' + info.map(([label, value]) =>
          '<div><small>' + esc(label) + '</small><b>' + esc(valueText(value)) + '</b></div>'
        ).join('') + '</div><div class="report-filterbar report-subsection-bar"><span>Tarama modülleri <b>' +
        moduleRows.length + '</b></span></div>' +
        (moduleRows.length ? '<div class="report-record-list">' + moduleRows.map(item =>
          '<article class="report-record module-record"><div class="module-record-head"><span class="record-source">' +
          esc(item.id || 'Modül') + '</span><strong>' + esc(item.name || item.id || 'Tarama modülü') +
          '</strong><span class="module-status ' + (item.status === 'ok' ? 'yes' : 'no') + '">' +
          esc(item.status || '—') + '</span></div><div class="record-values">' +
          '<div><small>Öğe sayısı</small><span>' + esc(valueText(item.items)) + '</span></div>' +
          '<div><small>Süre</small><span>' + esc(valueText(item.durationMs)) + '</span></div>' +
          (item.note ? '<div><small>Not</small><span>' + esc(item.note) + '</span></div>' : '') +
          '</div></article>').join('') + '</div>' :
          '<div class="empty report-empty">Bu raporda modül ayrıntısı bulunmuyor.</div>');
    }

    function renderHistory(query) {
      const rows = history.filter(item => filteredText([
        item.player_name, item.label, item.pin, item.verdict, item.decision, item.team, item.received_at
      ].join(' '), query));
      content.innerHTML = '<div class="report-filterbar"><span>Önceki HWID eşleşmeleri <b>' +
        rows.length + '</b></span><span>Bu sunucunun erişebildiği kayıtlar</span></div>' +
        (rows.length ? '<div class="report-record-list">' + rows.map(item =>
          '<a class="report-record history-record" href="/panel/scan.html?id=' + encodeURIComponent(item.id) +
          '"><span class="history-record-main"><span class="record-source">PIN ' + esc(item.pin || '—') +
          ' · ' + esc(fmt(item.received_at)) + '</span><strong>' +
          esc(item.player_name || item.label || 'Tarama') + '</strong><small>' +
          esc(item.team || 'Bu sunucu') + '</small></span><span class="badge">' +
          esc(L.verdict[item.decision || item.verdict] || item.decision || item.verdict || 'Rapor') +
          '</span></a>').join('') + '</div>' :
          '<div class="empty report-empty">Bu bilgisayar için önceki HWID eşleşmesi bulunamadı.</div>');
    }

    function renderWindows(query) {
      const rows = windowRows.filter(row => filteredText(JSON.stringify(row), query));
      const list = rows.slice(0, 200).map(row => recordCard({ source: 'processes', row }, '')).filter(Boolean);
      const captures = screenCaptures.map((capture, index) => {
        const mime = capture.mimeType === 'image/jpeg' ? capture.mimeType : '';
        const data = typeof capture.data === 'string' && /^[A-Za-z0-9+/]+={0,2}$/.test(capture.data) ? capture.data : '';
        if (!mime || !data || !filteredText(capture.capturedAt, query)) return '';
        return '<figure class="screen-capture"><img src="data:' + mime + ';base64,' + data +
          '" alt="Tarama sırasında alınan ekran görüntüsü ' + (index + 1) +
          '" loading="lazy"><figcaption><span>Tarama sırasında alınan görüntü</span><small>' +
          esc(fmt(capture.capturedAt)) + ' · ' + esc(capture.width || '—') + ' × ' +
          esc(capture.height || '—') + '</small></figcaption></figure>';
      }).filter(Boolean);
      const captureStatus = report.screenCaptureStatus === 'unavailable'
        ? '<div class="report-collection-notice"><span aria-hidden="true">!</span><div><strong>Ekran görüntüsü alınamadı</strong><p>Bu taramada yakalama başarısız oldu. Pencere başlıkları aşağıda listelenir.</p></div></div>'
        : !captures.length ? '<div class="report-collection-notice"><span aria-hidden="true">i</span><div><strong>Bu raporda ekran görüntüsü yok</strong><p>Eski tarayıcı sürümleri ekran görüntüsü eklemiyordu.</p></div></div>' : '';
      content.innerHTML = (captures.length ? '<div class="screen-capture-grid">' + captures.join('') + '</div>' : captureStatus) +
        '<div class="report-filterbar report-subsection-bar"><span>Pencere başlıkları <b>' +
        rows.length + '</b></span><span>Tarama anında açık penceresi görünen süreçler</span></div>' +
        (list.length ? '<div class="report-record-list">' + list.join('') + '</div>' :
          '<div class="empty report-empty">Tarama sırasında görünür pencere başlığı bulunmadı.</div>');
    }

    function renderFiveM(query) {
      const summaryFields = ['fivemRunning', 'fivemPath', 'fivemModsRpfCount', 'discordRunning'];
      const summary = summaryFields.filter(key => Object.prototype.hasOwnProperty.call(system, key))
        .filter(key => filteredText(systemLabels[key] + ' ' + valueText(system[key]), query));
      const rows = categoryRows(categories.find(category => category.key === 'fivem')).filter(item =>
        filteredText(JSON.stringify(item.row) + ' ' + (artifactLabels[item.source] || item.source), query)
      );
      const list = rows.slice(0, 500).map(item => recordCard(item, '')).filter(Boolean);
      content.innerHTML = '<div class="report-filterbar"><span>FiveM sistem özeti <b>' +
        summary.length + '</b></span><span>Raporlanan durum ve dosya kayıtları</span></div>' +
        (summary.length ? '<div class="report-system-grid">' + summary.map(key =>
          '<div><small>' + esc(systemLabels[key]) + '</small><b>' + esc(valueText(system[key])) + '</b></div>'
        ).join('') + '</div>' : '<div class="report-empty-inline">Bu raporda FiveM sistem özeti alanı bulunmuyor.</div>') +
        '<div class="report-filterbar report-subsection-bar"><span>FiveM kayıtları <b>' + rows.length +
        '</b></span></div>' + (list.length ? '<div class="report-record-list">' + list.join('') + '</div>'
          : '<div class="empty report-empty">FiveM dosya veya modül kaydı bulunamadı.</div>') +
        (rows.length > list.length ? '<p class="report-list-limit-note">İlk 500 kayıt gösteriliyor. Diğer kayıtları bulmak için aramayı daralt.</p>' : '');
    }

    function selectCategory(key) {
      const category = categories.find(item => item.key === key);
      if (!category) return;
      menu.querySelectorAll('button[data-category]').forEach(button => {
        const active = button.dataset.category === key;
        button.classList.toggle('active', active);
        button.setAttribute('aria-pressed', String(active));
      });
      if (selected !== key) findingFilter = 'all';
      selected = key;
      document.getElementById('categoryKicker').textContent = category.label.toLocaleUpperCase('tr-TR');
      document.getElementById('categoryTitle').textContent = category.title;
      document.getElementById('categoryDescription').textContent = category.description;
      const query = search.value.trim().toLocaleLowerCase('tr-TR');
      if (key === 'findings') renderFindings(query);
      else if (key === 'scaninfo') renderScanInfo(query);
      else if (key === 'history') renderHistory(query);
      else if (key === 'accounts') renderAccounts(query);
      else if (key === 'powershell') renderPowerShell(query);
      else if (key === 'windows') renderWindows(query);
      else if (key === 'system') renderSystem(query);
      else if (key === 'fivem') renderFiveM(query);
      else renderRecords(category, query);
    }

    menu.addEventListener('click', event => {
      const button = event.target.closest('button[data-category]');
      if (button) selectCategory(button.dataset.category);
    });
    content.addEventListener('click', event => {
      const button = event.target.closest('button[data-finding-filter]');
      if (button && selected === 'findings') {
        findingFilter = button.dataset.findingFilter;
        renderFindings(search.value.trim().toLocaleLowerCase('tr-TR'));
      }
    });
    search.addEventListener('input', () => selectCategory(selected));
    selectCategory('findings');
  }

  load();
})();
