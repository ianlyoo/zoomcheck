(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const filters = [...document.querySelectorAll('[data-key]')];
  const label = { Present: '참석', Left: '퇴장', NotJoined: '미입장' };
  const accepts = {
    absent: p => p.state !== 'Present', present: p => p.state === 'Present',
    left: p => p.state === 'Left', all: () => true, duplicate: p => p.connections > 1
  };
  const clock = new Intl.DateTimeFormat('ko-KR', {
    timeZone: 'Asia/Seoul', hourCycle: 'h23', hour: '2-digit', minute: '2-digit', second: '2-digit'
  });
  const time = value => value ? clock.format(new Date(value)) : '–';
  const digits = value => String(value || '').replace(/\D/g, '');
  const formatPhone = value => String(value || '')
    .replace(/^82(1[016789]\d{7,8})$/, '+82-$1')
    .replace(/^(0(?:1[016789]|2|[3-6]\d)|070|\+82-1[016789])(\d{3,4})(\d{4})$/, '$1-$2-$3');
  const searchKey = value => String(value || '').toLowerCase().replace(/\s/g, '');
  const collator = new Intl.Collator('ko', { numeric: true });
  let people = [], filter = 'absent', lastNonce, lastRows, deadline, timer, feedback, version = 0;
  let running = false;
  const bytes = encoded => Uint8Array.from(atob(encoded.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));

  function render(reset) {
    const term = searchKey($('query').value);
    const tel = digits(term);
    const key = term ? 'all' : filter;
    for (const button of filters) {
      button.setAttribute('aria-pressed', String(button.dataset.key === key));
      button.querySelector('span').textContent = people.filter(accepts[button.dataset.key]).length;
    }
    const result = people.filter(p => accepts[key](p) && (!term ||
      [p.number, p.name, p.group].some(v => searchKey(v).includes(term)) ||
      (tel && /^[+()\d.-]+$/.test(term) && digits(p.phone).includes(tel))));
    if (key === 'absent') result.sort((a,b) => Number(accepts.left(a)) - Number(accepts.left(b)));
    const rows = JSON.stringify(result);
    if (lastRows !== rows) {
      lastRows = rows;
      const focus = document.activeElement;
      const keep = focus?.closest('#rows') ? focus.dataset.row : null;
      const body = document.createDocumentFragment();
      let restore;
      for (const person of result) {
        const row = document.createElement('tr');
        const cell = value => {
          const td = document.createElement('td');
          td.textContent = value || '–';
          row.append(td);
          return td;
        };
        cell(person.number);
        cell(person.name);
        cell(person.group);
        const status = cell(label[person.state]);
        status.className = person.state;
        if (person.connections > 1) {
          const duplicate = document.createElement('span');
          duplicate.className = 'duplicate';
          duplicate.textContent = '중복 ' + person.connections;
          status.append(duplicate);
        }
        const phone = cell(person.phone);
        if (person.phone) {
          const button = document.createElement('button');
          button.className = 'phone';
          button.dataset.row = JSON.stringify([person.number, person.name]);
          button.setAttribute('aria-label', person.name + ' 전화번호 복사 ' + person.phone);
          button.textContent = formatPhone(person.phone);
          button.append($('copy-icon').content.cloneNode(true));
          phone.replaceChildren(button);
          if (button.dataset.row === keep) restore = button;
        }
        cell(time(person.joined)).dataset.label = '입장';
        cell(time(person.state === 'Left' ? person.left : null)).dataset.label = '퇴장';
        body.append(row);
      }
      $('rows').replaceChildren(body);
      if (restore) restore.focus({ preventScroll: true });
    }
    if (reset) $('sheet').scrollTop = 0;
    $('empty').hidden = result.length > 0;
    $('empty').textContent = term ? '검색 결과가 없어요. 다른 이름이나 번호로 찾아보세요.' :
      !people.length ? '표시할 명단이 없어요.' : key === 'absent' ? '모두 참석했어요.' :
      key === 'left' ? '퇴장한 분이 없어요.' : key === 'duplicate' ? '중복 접속이 없어요.' : '현재 참석한 분이 없어요.';
    $('count').textContent = term ? '전체에서 ' + result.length + '명 검색' :
      result.length + '명 표시' + (key === 'absent' ? ' · 미입장과 퇴장 포함' : '');
  }

  $('query').addEventListener('input', () => render(true));
  for (const button of filters) button.addEventListener('click', () => {
    $('query').value = '';
    filter = button.dataset.key;
    render(true);
  });
  $('rows').addEventListener('click', async event => {
    const button = event.target.closest('button');
    if (!button) return;
    const current = version;
    let message = '전화번호를 복사했어요';
    try { await navigator.clipboard.writeText(button.textContent); }
    catch { message = '복사가 차단됐어요. 번호를 선택해서 복사해 주세요.'; }
    if (current !== version) return;
    $('feedback').textContent = message;
    $('feedback').hidden = false;
    clearTimeout(feedback);
    feedback = setTimeout(() => $('feedback').hidden = true, 2300);
  });

  function hide(message, advice, state) {
    $('board').hidden = true;
    $('rows').replaceChildren();
    $('query').value = '';
    for (const id of ['scope', 'total', 'updated', 'excluded', 'count']) $(id).textContent = '';
    filters.forEach(b => b.querySelector('span').textContent = '');
    people = [];
    lastNonce = lastRows = undefined;
    $('feedback').hidden = true;
    $('notice').hidden = false;
    $('message').textContent = message;
    $('advice').textContent = advice;
    $('live').textContent = state;
    $('live').dataset.state = '';
  }

  // Expiry of a local frame is not proof that the server link ended. Clear
  // immediately and revalidate the same reader until the relay answers.
  function revalidate() {
    hide('연결을 다시 확인하고 있어요', '연결이 복구되면 최신 명단이 자동으로 표시돼요.', '재연결 중');
  }

  function stop() {
    ++version;
    clearTimeout(timer);
    clearTimeout(deadline);
    running = false;
    hide('공유가 종료됐어요', '회의 종료, 공유 중지 또는 참가자 정보 수신 중단으로 링크가 만료됐어요. 새 링크는 운영자에게 요청해 주세요.', '만료됨');
  }

  function show(frame, nonce) {
    people = frame.people.sort((a,b) => collator.compare(a.number,b.number) || collator.compare(a.name,b.name));
    $('scope').textContent = frame.group || '전체 그룹';
    $('total').textContent = people.length + '명 중 ' + people.filter(accepts.present).length + '명 참석';
    $('excluded').textContent = frame.excluded ? frame.excluded + '명 제외' : '';
    $('updated').textContent = '최근 갱신 ' + time(frame.at) + ' · 한국 시간';
    $('live').textContent = '실시간';
    $('live').dataset.state = 'ok';
    $('notice').hidden = true;
    $('board').hidden = false;
    render(false);
    lastNonce = nonce;
  }

  async function start() {
    if (running || document.hidden) return;
    running = true;
    const current = ++version;
    const parts = /^#([A-Za-z0-9_-]{43})\.([A-Za-z0-9_-]{43})$/.exec(location.hash);
    if (!parts || !window.crypto.subtle) {
      hide('링크를 열 수 없어요', '브라우저에서 전체 HTTPS 링크를 열어 주세요.', '연결 안 됨');
      return;
    }
    const key = await crypto.subtle.importKey('raw', bytes(parts[2]), 'AES-GCM', false, ['decrypt']);
    async function poll() {
      if (current !== version) return;
      const started = Date.now();
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 6000);
      try {
        const res = await fetch('/api/v1/view', { signal: controller.signal, cache: 'no-store',
          credentials: 'omit', redirect: 'error', headers: { Authorization: 'Bearer ' + parts[1] } });
        if (current !== version) return;
        if ([401,403,404,410].includes(res.status)) return stop();
        if (!res.ok) throw new Error();
        const frame = await res.json();
        if (current !== version) return;
        let value;
        if (frame.nonce !== lastNonce) {
          try {
            const data = await crypto.subtle.decrypt({name:'AES-GCM', iv:bytes(frame.nonce)}, key, bytes(frame.ciphertext));
            value = JSON.parse(new TextDecoder().decode(data));
          } catch {
            if (current === version) { stop(); hide('올바른 링크인지 확인해 주세요', '운영자에게서 받은 원본 링크를 다시 열어 주세요.', '확인 실패'); }
            return;
          }
          if (current !== version) return;
        }
        const remaining = Math.min(frame.remainingMs, 30000) - Math.max(0, Date.now() - started);
        if (!(remaining > 0)) throw new Error();
        if (value) show(value, frame.nonce);
        clearTimeout(deadline);
        deadline = setTimeout(revalidate, remaining);
      } catch {
        if (current !== version) return;
        revalidate();
      } finally { clearTimeout(timeout); }
      if (current === version) timer = setTimeout(poll, 2500);
    }
    await poll();
  }

  function suspend() {
    stop();
    hide('공유 링크를 확인하고 있어요', '', '연결 중');
  }
  document.addEventListener('visibilitychange', () => document.hidden ? suspend() : start());
  window.addEventListener('offline', suspend);
  window.addEventListener('online', start);
  window.addEventListener('pagehide', suspend);
  window.addEventListener('pageshow', start);
  window.addEventListener('hashchange', () => { suspend(); start(); });
  start();
})();
