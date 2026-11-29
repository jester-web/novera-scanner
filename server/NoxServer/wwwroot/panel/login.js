(() => {
  const forms = { login: document.getElementById('login'), register: document.getElementById('register') };
  document.querySelectorAll('[data-to]').forEach(b => b.addEventListener('click', () => {
    Object.entries(forms).forEach(([k, f]) => { f.hidden = k !== b.dataset.to; });
    forms[b.dataset.to].querySelector('input').focus();
  }));
  if (location.hash === '#register') { forms.login.hidden = true; forms.register.hidden = false; }

  Nox.api('/api/auth/me', { noRedirect: true }).then(() => { location.href = '/panel/'; }).catch(() => { });

  function bind(form, url, msgId) {
    const msg = document.getElementById(msgId);
    form.addEventListener('submit', async e => {
      e.preventDefault();
      const btn = form.querySelector('button[type=submit]');
      btn.disabled = true;
      Nox.say(msg, '');
      try {
        await Nox.api(url, { body: Object.fromEntries(new FormData(form)), noRedirect: true });
        location.href = '/panel/';
      } catch (err) { Nox.say(msg, err.message, 'err'); }
      finally { btn.disabled = false; }
    });
  }
  bind(forms.login, '/api/auth/login', 'loginMsg');
  bind(forms.register, '/api/auth/register', 'regMsg');
})();
