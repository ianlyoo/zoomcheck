(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const dialog = $('share-dialog');
  const open = $('btn-share');
  const start = $('share-start');
  const stop = $('share-stop');
  const copy = $('share-copy');
  const link = $('share-link');
  const info = $('share-info');
  const t = key => (window.ZOOMCHECK_LOCALES[document.documentElement.lang] || window.ZOOMCHECK_LOCALES.ko)[key];
  let current = null, busy = false;
  function render() {
    open.textContent = t(current ? 'share_on' : 'share_button');
    open.classList.toggle('share-on', Boolean(current));
    if (!dialog.open) return;
    start.hidden = !!current;
    copy.hidden = stop.hidden = link.hidden = !current;
    const group = current ? current.group : $('group-filter').value;
    const meeting = current ? current.meetingId : $('meeting-id').value.trim();
    $('share-scope').textContent = [meeting, group || t('share_all')].filter(Boolean).join(' · ');
    link.value = current?.link || '';
    copy.disabled = stop.disabled = start.disabled = busy;
  }
  async function update(method = 'GET') {
    if (busy) return;
    busy = true;
    const changed = method !== 'GET';
    if (changed) info.textContent = t('share_busy');
    render();
    try {
      const options = {method, cache:'no-store'};
      if (method === 'POST') {
        options.headers = { 'Content-Type': 'application/json' };
        options.body = JSON.stringify({ meetingId:$('meeting-id').value.trim(), group:$('group-filter').value });
      }
      const response = await fetch('/api/sharing', options);
      if (!response.ok) {
        info.textContent = t(response.status === 501 ? 'share_upgrade' : response.status === 409 || response.status === 400 ? 'share_not_ready' : 'share_error');
        return;
      }
      const data = await response.json();
      const previous = current;
      current = data.share || null;
      if (method === 'DELETE') info.textContent = t(data.confirmed ? 'share_stopped' : 'share_expiring');
      else if (previous && !current) info.textContent = t('share_stopped');
      else if (method === 'POST') await copyUrl();
    } catch { info.textContent = t('share_error'); }
    finally { busy = false; render(); }
  }
  async function copyUrl() {
    if (!current) return;
    link.hidden = false;
    link.value = current.link;
    const value = current.link;
    try {
      await navigator.clipboard.writeText(value);
      if (current?.link === value) info.textContent = t('share_copied');
    } catch {
      link.focus(); link.select();
      info.textContent = t('share_manual');
    }
  }
  open.onclick = () => {
    info.textContent = '';
    dialog.showModal();
    render();
    update();
  };
  dialog.addEventListener('close', () => { link.value = ''; });
  start.onclick = () => update('POST');
  stop.onclick = () => update('DELETE');
  copy.onclick = copyUrl;
  link.onclick = () => link.select();
  $('share-close').onclick = () => dialog.close();
  window.setInterval(() => { if (!document.hidden && (current || dialog.open)) update(); }, 4000);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) update(); });
  new MutationObserver(render).observe(document.documentElement, { attributes:true, attributeFilter:['lang'] });
  update();
})();
