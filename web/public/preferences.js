// Applies the saved language and theme before the first paint (FR-10-050); App.tsx keeps them up to date. A file of its own,
// because the content security policy allows no script inside the page.
(function () {
  var saved = {};
  try {
    saved = (JSON.parse(localStorage.getItem('pms-preferences')) || {}).state || {};
  } catch {
    // Unreadable: the defaults apply.
  }
  var root = document.documentElement;
  root.lang = saved.language === 'en' ? 'en' : 'ar';
  root.dir = root.lang === 'ar' ? 'rtl' : 'ltr';
  var dark = saved.theme === 'dark' || (saved.theme !== 'light' && matchMedia('(prefers-color-scheme: dark)').matches);
  root.classList.toggle('dark', dark);
})();
