(() => {
  'use strict';
  const header = value => value.toLowerCase().replace(/[\s._*()（）-]/g, '');
  const fields = {
    full: ['성함', '이름', '성명', 'fullname', 'name'],
    given: ['이름', 'firstname', 'givenname'],
    family: ['성', 'lastname', 'familyname', 'surname'],
    email: ['email', 'emailaddress', 'useremail', '이메일', '이메일주소', '전자메일'],
    uuid: ['participantuuid', 'zoomparticipantuuid', '참가자uuid']
  };
  const licenceHeader = /^(?:의사(?:면허)?번호(?:의사면허번호)?(?:를?입력해(?:주세요|주십시오|주시기바랍니다))?(?:숫자만)?[.!?。]?|medicallicen[cs]enumber|physicianlicen[cs]enumber)$/;
  function column(headers, field) {
    const matches = value => field === 'licence' ? licenceHeader.test(value) : fields[field].includes(value);
    const indices = headers.map((name, i) => matches(header(name)) ? i : -1).filter(i => i >= 0);
    return indices.length === 1 ? indices[0] : -1;
  }
  function licence(headers, row) {
    return row[column(headers, 'licence')] || '';
  }
  function lookup({headers, rows}, connections, query) {
    const term = query.trim();
    if (term) {
      // A search narrows the list of candidates only. It never establishes a link.
      const fold = value => value.toLowerCase().replace(/\s/g, '');
      const needle = fold(term);
      const digits = /^[+()\d.\s-]+$/.test(term) && term.replace(/\D/g, '');
      const full = column(headers, 'full'), given = column(headers, 'given'), family = column(headers, 'family');
      const hits = rows.filter(row => {
        if (row.some(value => fold(value).includes(needle) ||
          (digits && value.replace(/\D/g, '').includes(digits)))) return true;
        const names = row[given] && row[family]
          ? [row[family] + row[given], row[given] + row[family]] : [row[full] || ''];
        return names.some(name => fold(name).includes(needle) || (fold(name).length >= 2 && needle.includes(fold(name))));
      });
      return { status: hits.length > 1 ? 'candidates' : hits.length ? 'candidate' : 'unknown', hits };
    }
    if (connections.length > 1) return { status: 'multiple', hits: [] };
    const connection = connections[0] || {};
    const uuid = /^zoom-app:(.+)$/.exec(connection.presenceKey || '')?.[1];
    const id = column(headers, 'uuid'), email = column(headers, 'email');
    const byId = uuid && id >= 0;
    const byEmail = connection.email && email >= 0;
    if (!byId && !byEmail) return { status: 'missing', hits: [] };
    const hits = rows.filter(row => (!byId || row[id] === uuid) &&
      (!byEmail || row[email]?.toLowerCase() === connection.email.trim().toLowerCase()));
    if (hits.length !== 1) return { status: hits.length ? 'ambiguous' : 'unknown', hits: [] };
    return { status: byId ? 'uuid' : 'email', hits };
  }
  if (typeof module !== 'undefined') {
    module.exports = {lookup, licence};
    return;
  }

  function add(parent, tag, text, className) {
    const node = document.createElement(tag);
    node.textContent = text || '';
    if (className) node.className = className;
    parent.append(node);
    return node;
  }
  function action(parent, text, key, fn) {
    const button = add(parent, 'button', text, 'btn secondary compact');
    button.type = 'button';
    button.dataset.focusKey = 'registration-' + key;
    button.onclick = fn;
    return button;
  }
  function answer(parent, rest, headers, row, t, index) {
    const dl = add(parent, 'dl', '', 'detail-list');
    const value = licence(headers, row);
    add(dl, 'dt', t('reg_licence'));
    const dd = add(dl, 'dd', '', 'reg-number');
    if (value) {
      const number = add(dd, 'strong', value);
      action(dd, t('reg_copy'), 'copy-' + index, async event => {
        const button = event.currentTarget;
        try {
          await navigator.clipboard.writeText(value);
          button.textContent = t('reg_copied');
        } catch {
          window.getSelection().selectAllChildren(number);
          button.textContent = t('reg_manual');
        }
      });
    } else {
      dd.textContent = t(column(headers, 'licence') < 0 ? 'reg_no_column' : 'reg_blank');
    }
    const answers = rest === parent ? dl : add(rest, 'dl', '', 'detail-list');
    const skip = column(headers, 'licence');
    headers.forEach((question, i) => {
      if (!question || !row[i] || i === skip) return;
      add(answers, 'dt', question);
      add(answers, 'dd', row[i]);
    });
  }

  // Answers live only in this tab and meeting. An in-flight import belongs to that same scope.
  let scope, report, loading, failed, selected, query;
  function reset(next) {
    scope = next;
    report = loading = selected = null;
    failed = false;
    query = '';
  }
  function render(parent, row, next, t, refresh) {
    if (scope !== next) reset(next);
    const identity = JSON.stringify([row.key, row.connections.map(c => c.key)]);
    if (identity !== selected) { selected = identity; query = ''; }
    const block = add(parent, 'section', '', 'registration');
    const bar = add(block, 'div', '', 'reg-bar');
    add(bar, 'h3', t('reg_title'));
    const file = add(bar, 'input');
    file.type = 'file';
    file.accept = '.xlsx,.xls,.csv';
    file.hidden = true;
    file.onchange = async () => {
      const source = file.files[0];
      if (!source || scope !== next) return;
      const body = new FormData();
      body.append('file', source);
      loading = source;
      failed = false;
      report = null;
      query = '';
      refresh();
      try {
        const response = await fetch('/api/registration', { method:'POST', body, cache:'no-store' });
        if (!response.ok) throw new Error();
        const data = await response.json();
        if (loading !== source) return;
        // Zoom reports can have meeting metadata before the participant table.
        const start = data.findIndex(r => r.some(h => licenceHeader.test(header(h))) ||
          (r.filter(Boolean).length >= 2 && (column(r, 'uuid') >= 0 || column(r, 'email') >= 0)));
        const i = Math.max(0, start);
        if (i === data.length - 1) throw new Error();
        report = { headers: data[i], rows: data.slice(i + 1), name: source.name };
      } catch {
        if (loading === source) failed = true;
      } finally {
        if (loading === source) { loading = null; refresh(); }
      }
    };
    action(bar, t(loading ? 'reg_loading' : report ? 'reg_replace' : 'reg_open'), 'import', () => file.click()).disabled = !!loading;
    if (!report) {
      add(block, 'p', t(failed ? 'reg_failed' : 'reg_help'));
      return;
    }
    action(bar, t('reg_clear'), 'clear', () => { reset(next); refresh(); });
    const summary = add(block, 'div');
    add(block, 'p', report.name + ' · ' + t('reg_private'));
    const input = add(block, 'input');
    input.type = 'search';
    input.autocomplete = 'off';
    input.spellcheck = false;
    input.placeholder = t('reg_search');
    input.setAttribute('aria-label', input.placeholder);
    input.dataset.focusKey = 'registration-query';
    input.value = query;
    const results = add(block, 'div');
    function search() {
      query = input.value;
      const {status, hits} = lookup(report, row.connections, query);
      summary.replaceChildren();
      results.replaceChildren();
      const exact = status === 'uuid' || status === 'email';
      const list = exact ? summary : results;
      add(list, 'p', t('reg_' + status, {count:hits.length}), exact ? 'reg-exact' : 'reg-status').role = 'status';
      let shown = 0;
      function more() {
        const end = Math.min(hits.length, shown + 10);
        for (; shown < end; shown++) answer(list, results, report.headers, hits[shown], t, shown);
        if (shown < hits.length) {
          const button = action(list, t('reg_more'), 'more', () => { button.remove(); more(); });
        }
      }
      more();
    }
    input.oninput = search;
    search();
  }
  window.ZoomRegistration = { render, reset };
})();
