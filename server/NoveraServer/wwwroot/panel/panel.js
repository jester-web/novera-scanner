// Shared helpers for the panel. Anything that comes from the server or a player's report goes through esc().
// Basic browser shortcut deterrent. This is not a security boundary.
document.addEventListener('contextmenu', e => e.preventDefault());
document.addEventListener('keydown', e => {
  const key = String(e.key || '').toLowerCase();
  if (e.key === 'F12' || (e.ctrlKey && e.shiftKey && ['i', 'j', 'c'].includes(key)) || (e.ctrlKey && key === 'u')) {
    e.preventDefault(); e.stopPropagation();
  }
}, true);
const Novera = (() => {
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

  async function api(path, { method, body, noRedirect } = {}) {
    const res = await fetch(path, {
      method: method || (body !== undefined ? 'POST' : 'GET'),
      headers: body !== undefined ? { 'Content-Type': 'application/json' } : {},
      body: body !== undefined ? JSON.stringify(body) : undefined,
      credentials: 'same-origin',
      cache: 'no-store'
    });
    if (res.status === 401 && !noRedirect) { location.href = '/panel/login.html'; throw new Error('Oturum kapalı.'); }
    const text = await res.text();
    let data = null;
    if (text) { try { data = JSON.parse(text); } catch { data = null; } }
    if (!res.ok) {
      if (res.status === 429) throw new Error('Çok fazla istek. Biraz bekleyip tekrar dene.');
      throw new Error((data && data.error) || `İstek başarısız (${res.status}).`);
    }
    return data;
  }

  const fmt = iso => {
    if (!iso) return '—';
    const d = new Date(iso);
    return isNaN(d) ? String(iso) : d.toLocaleString('tr-TR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
  };
  const ago = iso => {
    if (!iso) return '—';
    const s = Math.round((Date.now() - new Date(iso)) / 1000);
    if (s < 45) return 'az önce';
    if (s < 3600) return `${Math.max(1, Math.round(s / 60))} dk önce`;
    if (s < 86400) return `${Math.round(s / 3600)} sa önce`;
    if (s < 86400 * 30) return `${Math.round(s / 86400)} gün önce`;
    return fmt(iso);
  };

  const L = {
    status: { waiting: 'İndirilmedi', downloaded: 'İndirildi', scanning: 'Taranıyor', aborted: 'Yarıda kesildi', completed: 'Tamamlandı', expired: 'Süresi doldu' },
    verdict: { detected: 'Eşleşme var', suspicious: 'Şüpheli', clean: 'Temiz' },
    decision: { clean: 'Temiz', suspicious: 'Şüpheli', cheat: 'Hileli' },
    sev: { high: 'Yüksek', medium: 'Orta', low: 'Düşük', info: 'Bilgi' },
    role: { owner: 'Sahip', staff: 'Yetkili', viewer: 'İzleyici', super: 'Süper admin' },
  };
  const badge = (cls, text, dotted = false) => `<span class="badge ${dotted ? 'dotted ' : ''}b-${esc(cls)}">${esc(text)}</span>`;

  const icons = {
    scans: 'M4 6h16M4 12h16M4 18h10',
    leaderboard: 'M8 21h8M12 17v4M7 4h10v4a5 5 0 0 1-10 0V4ZM4 5h3v3a3 3 0 0 1-3-3ZM20 5h-3v3a3 3 0 0 0 3-3Z',
    lookup: 'M11 19a8 8 0 1 1 0-16 8 8 0 0 1 0 16ZM21 21l-4.35-4.35',
    notifications: 'M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9M13.73 21a2 2 0 0 1-3.46 0',
    overview: 'M4 19V5M4 19h16M8 15v-3M12 15V8M16 15v-6',
    custom: 'M12 3a9 9 0 1 0 0 18c1.1 0 1.6-.8 1.6-1.6 0-.9-.7-1.4-.7-2.2 0-.9.7-1.5 1.6-1.5H17a4 4 0 0 0 4-4c0-4.7-4-8.7-9-8.7ZM7.5 11.5h.01M10.5 7.5h.01M15 8.5h.01',
    strings: 'M4 5h16M4 12h16M4 19h16',
    team: 'M16 19v-1a4 4 0 0 0-4-4H7a4 4 0 0 0-4 4v1M9.5 10a3 3 0 1 0 0-6 3 3 0 0 0 0 6ZM21 19v-1a4 4 0 0 0-3-3.9M15 4.1a3 3 0 0 1 0 5.8',
    sessions: 'M4 7a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v2a2 2 0 0 0 0 6v2a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-2a2 2 0 0 0 0-6ZM14 5v14',
    tutorial: 'M4 19.5v-15A2.5 2.5 0 0 1 6.5 2H20v20H6.5a2.5 2.5 0 0 1 0-5H20',
    account: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM4 20a8 8 0 0 1 16 0',
    super: 'M12 3l7 3v6c0 4.5-3 7.5-7 9-4-1.5-7-4.5-7-9V6Z',
    out: 'M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3M10 16l-4-4 4-4M6 12h10',
  };
  const icon = name => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${icons[name]}"/></svg>`;

  let me = null;
  async function shell(active, { title, subtitle, actions } = {}) {
    me = await api('/api/auth/me');
    const manage = me.role === 'super' || me.team_role === 'owner';
    const customize = manage;
    const link = (href, key, label, show = true) => show
      ? `<a href="${href}" class="${active === key ? 'active' : ''}">${icon(key)}${label}</a>` : '';
    const credits = me.unlimited ? 'Sınırsız' : me.credits;
    const body = document.body;
    const main = document.querySelector('main');
    const shellEl = document.createElement('div');
    shellEl.className = 'shell';
    shellEl.innerHTML = `
      <aside>
        <a class="brand" href="/panel/"><img src="/shared/logo.png" alt=""><span class="brand-wordmark">NoveraScanner</span></a>
        <div class="side-scroll">
          <nav class="side-nav">
            <span class="side-label">Ana</span>
            ${link('/panel/', 'overview', 'Overview')}
            ${link('/panel/scans.html', 'scans', 'Taramalar')}
            ${link('/panel/leaderboard.html', 'leaderboard', 'Sıralama')}
            ${link('/panel/lookup.html', 'lookup', 'Lookup')}
            ${(customize || manage) ? `<span class="side-label">Araçlar</span>
            ${link('/panel/customize.html', 'custom', 'Özelleştirme', customize)}
            ${link('/panel/custom-strings.html', 'strings', 'Custom Strings', customize)}
            ${link('/panel/team.html', 'team', 'Ekip', manage)}
            ${link('/panel/sessions.html', 'sessions', 'Oturumlar', manage)}` : ''}
            <span class="side-label">Diğer</span>
            ${link('/panel/tutorial.html', 'tutorial', 'Tutorial')}
            ${link('/panel/account.html', 'account', 'Hesap')}
            ${me.role === 'super' ? `<span class="side-label">Yönetim</span>${link('/panel/super.html', 'super', 'Yönetim')}` : ''}
          </nav>
        </div>
        <nav class="side-nav side-bottom">
          ${link('/panel/notifications.html', 'notifications', 'Bildirimler')}
        </nav>
        <div class="side-foot">
          <div class="profile-avatar">${me.avatar_url ? `<img src="${esc(me.avatar_url)}" alt="">` : ''}</div><div><b></b><span>${esc(L.role[me.role === 'super' ? 'super' : me.team_role])}</span></div>
          <button class="btn ghost sm" id="logout" title="Çıkış">${icon('out').replace('<svg', '<svg width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"')}</button>
        </div>
      </aside>`;
    shellEl.querySelector('.side-foot b').textContent = me.display_name || me.username;
    if (!me.avatar_url) shellEl.querySelector('.profile-avatar').textContent = (me.display_name || me.username || '?').slice(0, 2).toUpperCase();
    body.insertBefore(shellEl, main);
    shellEl.appendChild(main);
    if (title) {
      const head = document.createElement('div');
      head.className = 'page-head';
      head.innerHTML = `<div><h1></h1>${subtitle ? '<p></p>' : ''}</div><div class="spacer"></div>${actions || ''}`;
      head.querySelector('h1').textContent = title;
      if (subtitle) head.querySelector('p').textContent = subtitle;
      main.prepend(head);
    }
    shellEl.querySelector('#logout').addEventListener('click', async () => {
      await api('/api/auth/logout', { body: {} });
      location.href = '/panel/login.html';
    });
    return me;
  }

  async function refreshCredits() {
    try {
      const m = await api('/api/auth/me');
      const box = document.querySelector('.teambox .credits');
      if (!box) return;
      box.querySelector('strong').textContent = m.unlimited ? 'Sınırsız' : m.credits;
      box.classList.toggle('zero', !m.unlimited && m.credits <= 0);
    } catch { }
  }

  let toastTimer;
  function toast(text, err = false) {
    let el = document.querySelector('.toast');
    if (!el) { el = document.createElement('div'); el.className = 'toast'; el.setAttribute('role', 'status'); document.body.appendChild(el); }
    el.textContent = text;
    el.classList.toggle('err', err);
    requestAnimationFrame(() => el.classList.add('on'));
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('on'), 2600);
  }

  function say(el, text, kind = '') { el.textContent = text; el.className = 'msg ' + kind; }

  // Scanner window replica used on the customize page.
  function contrastOn(hex) {
    const n = parseInt((hex || '#f4f4f5').slice(1), 16), r = n >> 16, g = (n >> 8) & 255, b = n & 255;
    return (0.299 * r + 0.587 * g + 0.114 * b) > 150 ? '#18181a' : '#ffffff';
  }

  function isUnlimitedSub(expiresAt) {
    return typeof expiresAt === 'string' && expiresAt.startsWith('9999-');
  }

  function subscribe(onEvent) {
    if (typeof EventSource === 'undefined') return () => {};
    let es = null;
    let closed = false;
    const connect = () => {
      if (closed) return;
      es = new EventSource('/api/events', { withCredentials: true });
      es.onmessage = () => { try { onEvent(); } catch { } };
      es.onerror = () => {
        if (es) { es.close(); es = null; }
        if (!closed) setTimeout(connect, 3000);
      };
    };
    connect();
    return () => { closed = true; if (es) es.close(); };
  }

  return { esc, api, fmt, ago, L, badge, shell, toast, say, refreshCredits, contrastOn, isUnlimitedSub, subscribe, get me() { return me; } };
})();
