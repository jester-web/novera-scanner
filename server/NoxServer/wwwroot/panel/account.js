(async () => {
  const me = await Nox.shell('account', { title: 'Hesap' });
  const head = document.querySelector('.page-head p') || document.createElement('p');
  head.textContent = `${me.username} · ${Nox.L.role[me.role === 'super' ? 'super' : me.team_role]}`;
  if (!head.parentNode) document.querySelector('.page-head h1').after(head);

  const form = document.getElementById('pw');
  form.addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await Nox.api('/api/auth/password', { body: { current: form.current.value, new: form.new.value } });
      form.reset();
      Nox.say(document.getElementById('pwMsg'), '');
      Nox.toast('Şifre güncellendi.');
    } catch (err) { Nox.say(document.getElementById('pwMsg'), err.message, 'err'); }
  });
})();
