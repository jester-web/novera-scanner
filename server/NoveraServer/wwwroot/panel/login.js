(() => {
  const status = document.getElementById('loginStatus');
  const params = new URLSearchParams(location.search);
  const messages = {
    unconfigured: 'Discord ile giriş henüz sunucu tarafında yapılandırılmadı.',
    cancelled: 'Discord girişi tamamlanmadı. Yeniden deneyebilirsin.',
    failed: 'Discord doğrulaması başarısız oldu. Biraz sonra tekrar dene.',
    unauthorized: 'Bu Discord hesabına henüz panel erişimi verilmemiş. Hesap sahibinden veya yöneticiden erişim iste.',
    disabled: 'Bu hesap veya bağlı olduğu ekip devre dışı bırakılmış.',
    error: 'Giriş tamamlanamadı. Lütfen yeniden dene.'
  };
  const issue = params.get('discord');
  if (issue && messages[issue]) {
    status.textContent = messages[issue];
    status.classList.add('error');
  }

  Novera.api('/api/auth/me', { noRedirect: true })
    .then(() => { location.replace('/panel/'); })
    .catch(() => {});
})();
