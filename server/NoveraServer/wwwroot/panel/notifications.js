(async () => {
  const { esc, api, subscribe, toast, say } = Novera;
  await Novera.shell('notifications', { title: '' });

  const listEl = document.getElementById('notifList');
  const composeEl = document.getElementById('notifCompose');
  const form = document.getElementById('notifForm');
  const msg = document.getElementById('notifMsg');

  function fmtNotifDate(iso) {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return String(iso);
    return d.toLocaleString('tr-TR', {
      day: '2-digit',
      month: 'short',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit'
    });
  }

  async function load() {
    const d = await api('/api/notifications');
    composeEl.hidden = !d.can_post;
    const items = d.items || [];
    if (!items.length) {
      listEl.innerHTML = '<div class="empty">Henüz güncelleme veya duyuru paylaşılmadı.</div>';
      return;
    }
    listEl.innerHTML = items.map(n => `
      <article class="notif-item">
        <div class="notif-top">
          <div class="notif-title-wrap">
            <span class="notif-tag">${esc(n.tag || 'Sürüm')}</span>
            <strong>${esc(n.title)}</strong>
          </div>
          <div class="notif-meta">
            <span>${esc(fmtNotifDate(n.created_at))}</span>
            ${d.can_post ? `<button type="button" class="btn sm ghost" data-del="${esc(n.id)}">Sil</button>` : ''}
          </div>
        </div>
        ${n.body ? `<p>${esc(n.body)}</p>` : ''}
      </article>`).join('');
  }

  form.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await api('/api/super/notifications', { body: Object.fromEntries(new FormData(form)) });
      form.reset();
      say(msg, '');
      toast('Güncelleme paylaşıldı.');
      load();
    } catch (err) { say(msg, err.message, 'err'); }
  });

  listEl.addEventListener('click', async e => {
    const btn = e.target.closest('[data-del]');
    if (!btn) return;
    if (!confirm('Bu bildirim silinsin mi?')) return;
    try {
      await api(`/api/super/notifications/${btn.dataset.del}`, { method: 'DELETE' });
      toast('Bildirim silindi.');
      load();
    } catch (err) { toast(err.message, true); }
  });

  subscribe(load);
  load();
})();
