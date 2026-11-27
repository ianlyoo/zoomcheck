/* ZoomCheck AI 카메라 확인 패널 — 선택 기능, 회의마다 운영자가 켠다. 백엔드 계약: /api/vision/* (v1).
   app.js와 상태를 공유하지 않는다: 언어는 <html lang>, 회의 ID는 #meeting-id 입력에서 읽는다. */
(function () {
  'use strict';

  var API = '/api/vision';
  var POLL_MS = 3000;
  var AUDIT_LIMIT = 100;
  var STORE = { setup: 'zoomcheck.vision.setup.v1', open: 'zoomcheck.vision.open' };
  var LANGS = ['ko', 'en', 'es'];
  var MODES = ['dryRun', 'queue', 'live'];
  var LOOPBACK = ['127.0.0.1', 'localhost', '::1'];
  var INTERVAL = { min: 5, max: 600, initial: 20 };
  var ERROR_CODES = ['notice_required', 'remote_ack_required', 'live_confirm_required', 'invalid_source', 'invalid_endpoint',
    'screen_unsupported', 'roster_required', 'already_running', 'not_running', 'paused', 'not_found', 'invalid_settings'];
  /* 서버 상태가 화면과 달라서 난 오류: 최신 상태를 다시 읽으면 해소된다. */
  var RELOAD_STATUS_ON = ['already_running', 'not_running', 'paused'];
  var SAVED_FIELDS = ['sourceKind', 'folderPath', 'x', 'y', 'width', 'height', 'preset', 'readerBaseUrl', 'readerModel',
    'classifier', 'classifierBaseUrl', 'classifierModel', 'mode', 'interval'];

  var state = {
    lang: 'ko',
    status: null,
    unavailable: false,
    open: false,
    view: 'status',
    setup: false,
    queue: [],
    audit: [],
    auditLoaded: false,
    message: null,
    busy: false,
    preview: null,
    previewBusy: false,
    liveSwitch: false,
    copiedId: null,
    pollId: null,
    polling: false,
    signatures: {}
  };
  var el = {};

  /* ---- 문구 ---------------------------------------------------------------------------- */
  function locales() {
    return (typeof ZOOMCHECK_LOCALES !== 'undefined' && ZOOMCHECK_LOCALES) || (typeof window !== 'undefined' && window.ZOOMCHECK_LOCALES) || {};
  }
  function t(key, params) {
    var all = locales();
    var text = all[state.lang] && all[state.lang][key];
    if (text === undefined) { text = all.ko && all.ko[key]; }
    if (text === undefined) { text = key; }
    return params ? text.replace(/\{(\w+)\}/g, function (placeholder, name) {
      return Object.prototype.hasOwnProperty.call(params, name) ? String(params[name]) : placeholder;
    }) : text;
  }
  /* 서버가 새 라벨·이벤트·규칙 id를 보내면 번역 없이 그대로 보여 준다. */
  function term(prefix, id) {
    if (id === null || id === undefined || id === '') { return '–'; }
    return known(prefix + id) ? t(prefix + id) : String(id);
  }
  function known(key) { return Object.prototype.hasOwnProperty.call(locales().ko || {}, key); }
  function currentLang() {
    var lang = document.documentElement && document.documentElement.lang;
    return LANGS.indexOf(lang) >= 0 ? lang : 'ko';
  }
  function errorText(error) {
    var code = error && error.code;
    if (ERROR_CODES.indexOf(code) >= 0) { return t('vision_error_' + code); }
    if (error && error.status === 0) { return t('vision_error_network'); }
    return t('vision_error_unknown', { code: code || (error && error.status) || '?' });
  }

  /* 백엔드의 영어 오류 문장 중 아는 것은 번역하고, 모르는 것은 그대로 보여 준다. */
  function modelError(text) {
    var value = String(text || '');
    var match = /^(reader|classifier) returned HTTP (\d+)$/.exec(value);
    if (match) { return t('vision_err_http', { who: t('vision_err_who_' + match[1]), code: match[2] }); }
    match = /^(reader|classifier) (timed out|unreachable)$/.exec(value);
    if (match) { return t(match[2] === 'timed out' ? 'vision_err_timeout' : 'vision_err_unreachable', { who: t('vision_err_who_' + match[1]) }); }
    if (/^(malformed (reader|classifier) response|malformed model reply|empty model reply)$/.test(value)) { return t('vision_err_malformed'); }
    return value;
  }
  function sourceText(kind, label) {
    if (!label) { return '–'; }
    return kind === 'screen' ? t('vision_source_screen') + ' ' + label : label;
  }
  /* 기록의 detail은 "key=value" 토큰이다(데이터베이스용). 화면에는 언어별 문장으로 바꿔 보여 준다. */
  function pairs(text) {
    var out = {};
    String(text).split(/;\s*|\s+(?=[a-z_]+=)/).forEach(function (part) {
      var at = part.indexOf('=');
      if (at > 0) { out[part.slice(0, at).trim()] = part.slice(at + 1).trim(); }
    });
    return out;
  }
  function detailText(row) {
    var detail = String(row.detail || '');
    if (!detail || row.event === 'operator_action') { return ''; }
    if (row.event === 'sample' && detail.indexOf('error: ') === 0) { return t('vision_detail_error', { error: modelError(detail.slice(7)) }); }
    if (detail.indexOf('broadcast_failed: ') === 0) { return t('vision_detail_broadcast_failed', { error: detail.slice(18) }); }
    if (known('vision_detail_' + detail)) { return t('vision_detail_' + detail); }
    var kv = pairs(detail);
    if (row.event === 'sample' && kv.tiles !== undefined) {
      return t('vision_detail_sample', { tiles: kv.tiles, matched: kv.matched, unmatched: kv.unmatched, unreadable: kv.unreadable,
        seconds: (Number(kv.latency_ms) / 1000).toFixed(1) });
    }
    if (row.event === 'session_started' && kv.notice) {
      return [
        t('vision_detail_notice'),
        t(kv.remote_ack === 'yes' ? 'vision_detail_remote_yes' : 'vision_detail_remote_none'),
        sourceText(kv.source_kind, kv.source),
        t('vision_detail_reader', { value: kv.reader || '–' }),
        kv.classifier === 'reader' ? t('vision_classifier_reader') : t('vision_detail_classifier', { value: kv.classifier || '–' }),
        t('vision_detail_interval', { n: kv.interval_s || '–' })
      ].join(' · ');
    }
    if (kv.from) { return t('vision_detail_mode_from', { mode: term('vision_mode_', kv.from) }); }
    if (kv.streak) { return t('vision_detail_streak', { n: kv.streak }); }
    return row.event === 'error' || row.event === 'sample' ? modelError(detail) : detail;
  }

  /* ---- 형식 ---------------------------------------------------------------------------- */
  function pad(value) { return value < 10 ? '0' + value : String(value); }
  function formatTime(value) {
    var date = value ? new Date(value) : null;
    return date && !isNaN(date.getTime()) ? pad(date.getHours()) + ':' + pad(date.getMinutes()) + ':' + pad(date.getSeconds()) : '–';
  }
  function percent(value) { return typeof value === 'number' ? Math.round(value * 100) + '%' : '–'; }
  function count(value) { return typeof value === 'number' ? String(value) : '–'; }
  function hostOf(url) {
    var match = /^\s*https?:\/\/(?:[^@\/?#]*@)?(\[[^\]]*\]|[^:\/?#]*)/i.exec(url || '');
    return match ? match[1].replace(/^\[|\]$/g, '').toLowerCase() : '';
  }
  function intOf(value) {
    var text = String(value === undefined || value === null ? '' : value).trim();
    var number = Number(text);
    return text !== '' && Math.floor(number) === number ? number : NaN;
  }
  function meetingId() {
    var input = document.getElementById('meeting-id');
    return input ? String(input.value || '').replace(/\D/g, '') : '';
  }

  /* ---- 저장소 --------------------------------------------------------------------------- */
  function readStore(key) { try { return localStorage.getItem(key); } catch (_) { return null; } }
  function writeStore(key, value) { try { localStorage.setItem(key, value); } catch (_) { /* 저장소가 막혀도 패널은 동작한다. */ } }

  /* ---- 서버 ----------------------------------------------------------------------------- */
  function request(method, path, body) {
    return fetch(API + path, {
      method: method,
      headers: body === undefined ? { Accept: 'application/json' } : { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
      credentials: 'same-origin'
    }).then(function (response) {
      if (response.ok) { return response.json(); }
      return response.json().then(function (problem) {
        throw { status: response.status, code: problem && problem.code };
      }, function () { throw { status: response.status, code: null }; });
    }, function () { throw { status: 0, code: null }; });
  }

  function applyStatus(payload) {
    var wasRunning = running();
    var queuedBefore = queuedCount();
    state.status = payload || null;
    state.unavailable = false;
    if (running()) { state.setup = false; }
    if (wasRunning && !running()) { state.liveSwitch = false; }
    if (!state.preset && state.status) { fillPresetDefaults(); }
    syncPolling();
    render();
    if (queuedCount() !== queuedBefore && !(state.open && state.view === 'queue')) { loadQueue(); }
  }
  /* 대기열 탭의 숫자는 status의 counts.queued가 바뀔 때만 다시 읽는다. */
  function queuedCount() {
    var current = session();
    return current && current.counts ? current.counts.queued || 0 : 0;
  }
  function loadStatus() {
    return request('GET', '/status').then(applyStatus, function (error) {
      if (!state.status) { state.unavailable = true; }
      state.message = { kind: 'bad', text: errorText(error) };
      syncPolling();
      render();
    });
  }
  function loadQueue() {
    return request('GET', '/queue').then(function (payload) {
      state.queue = (payload && payload.items) || [];
      render();
    }, showError);
  }
  function loadAudit() {
    return request('GET', '/audit?limit=' + AUDIT_LIMIT).then(function (payload) {
      state.audit = (payload && payload.items) || [];
      state.auditLoaded = true;
      render();
    }, showError);
  }
  function showError(error) {
    state.message = { kind: 'bad', text: errorText(error) };
    render();
    if (error && RELOAD_STATUS_ON.indexOf(error.code) >= 0) { return loadStatus(); }
    if (error && error.code === 'not_found') { return loadQueue(); }
    return null;
  }
  /* 버튼 하나가 서버 상태를 바꾸는 동안 다른 동작을 막는다. */
  function act(method, path, body) {
    if (state.busy) { return Promise.resolve(null); }
    state.busy = true;
    state.message = null;
    render();
    return request(method, path, body).then(function (payload) {
      state.busy = false;
      return payload;
    }, function (error) {
      state.busy = false;
      showError(error);
      return null;
    });
  }

  function running() { return !!(state.status && state.status.running && state.status.session); }
  function session() { return running() ? state.status.session : null; }

  function syncPolling() {
    var wanted = running() && !document.hidden;
    if (wanted && !state.pollId) { state.pollId = window.setInterval(poll, POLL_MS); }
    if (!wanted && state.pollId) { window.clearInterval(state.pollId); state.pollId = null; }
  }
  function poll() {
    if (state.polling || document.hidden) { return; }
    state.polling = true;
    var jobs = [loadStatus()];
    if (state.open && state.view === 'queue') { jobs.push(loadQueue()); }
    if (state.open && state.view === 'audit') { jobs.push(loadAudit()); }
    Promise.all(jobs).then(function () { state.polling = false; });
  }

  /* ---- 설정 양식 ------------------------------------------------------------------------ */
  function presets() { return (state.status && state.status.presets) || []; }
  function presetById(id) { return presets().filter(function (item) { return item.id === id; })[0] || null; }
  function applyPreset(preset) {
    if (!preset) { return; }
    el.readerUrl.value = preset.readerBaseUrl || '';
    el.readerModel.value = preset.readerModel || '';
    el.classifier.value = preset.classifier === 'jev' ? 'jev' : 'reader';
    el.classifierUrl.value = preset.classifierBaseUrl || '';
    el.classifierModel.value = preset.classifierModel || '';
  }
  /* 저장된 설정이 없을 때만 첫 프리셋 값으로 채운다. */
  function fillPresetDefaults() {
    renderPresetOptions();
    if (readStore(STORE.setup)) { state.preset = el.preset.value || 'saved'; return; }
    var first = presets()[0];
    if (!first) { return; }
    el.preset.value = first.id;
    applyPreset(first);
    state.preset = first.id;
  }

  function readForm() {
    var mode = el.modeRadios.filter(function (radio) { return radio.checked; })[0];
    return {
      sourceKind: el.sourceScreen.checked && screenSupported() ? 'screen' : 'folder',
      folderPath: String(el.folderPath.value || '').trim(),
      x: intOf(el.regionX.value), y: intOf(el.regionY.value), width: intOf(el.regionW.value), height: intOf(el.regionH.value),
      preset: el.preset.value || '',
      readerBaseUrl: String(el.readerUrl.value || '').trim(),
      readerModel: String(el.readerModel.value || '').trim(),
      classifier: el.classifier.value === 'jev' ? 'jev' : 'reader',
      classifierBaseUrl: String(el.classifierUrl.value || '').trim(),
      classifierModel: String(el.classifierModel.value || '').trim(),
      mode: mode ? mode.value : 'dryRun',
      interval: intOf(el.interval.value),
      notified: !!el.notice.checked,
      remoteAck: !!el.remoteAck.checked,
      liveConfirmed: !!el.liveConfirm.checked
    };
  }
  function screenSupported() { return !!(state.status && state.status.screenCaptureSupported); }
  /* 영역 칸을 모두 비우면 주 화면 전체(백엔드가 실제 픽셀로 잰다). */
  function regionBlank(form) { return [form.x, form.y, form.width, form.height].every(function (n) { return isNaN(n); }); }
  function sourceOf(form) {
    if (form.sourceKind !== 'screen') { return { kind: 'folder', folderPath: form.folderPath }; }
    return regionBlank(form) ? { kind: 'screen' } : { kind: 'screen', x: form.x, y: form.y, width: form.width, height: form.height };
  }
  function sourceReady(form) {
    return form.sourceKind === 'screen'
      ? regionBlank(form) || (!isNaN(form.x) && !isNaN(form.y) && form.width > 0 && form.height > 0)
      : form.folderPath.length > 0;
  }
  function destinationHosts(form) {
    var hosts = [hostOf(form.readerBaseUrl)];
    if (form.classifier === 'jev') { hosts.push(hostOf(form.classifierBaseUrl)); }
    return hosts.filter(function (host, index) { return host && hosts.indexOf(host) === index; });
  }
  function isRemote(hosts) { return hosts.some(function (host) { return LOOPBACK.indexOf(host) < 0; }); }
  function setupProblems(form) {
    var problems = [];
    if (!meetingId()) { problems.push('vision_need_meeting'); }
    if (!sourceReady(form)) { problems.push(form.sourceKind === 'screen' ? 'vision_need_region' : 'vision_need_folder'); }
    if (!hostOf(form.readerBaseUrl) || !form.readerModel) { problems.push('vision_need_reader'); }
    if (form.classifier === 'jev' && (!hostOf(form.classifierBaseUrl) || !form.classifierModel)) { problems.push('vision_need_classifier'); }
    if (!(form.interval >= INTERVAL.min && form.interval <= INTERVAL.max)) { problems.push('vision_need_interval'); }
    if (!form.notified) { problems.push('vision_need_notice'); }
    if (isRemote(destinationHosts(form)) && !form.remoteAck) { problems.push('vision_need_remote_ack'); }
    if (form.mode === 'live' && !form.liveConfirmed) { problems.push('vision_need_live_confirm'); }
    return problems;
  }
  function sessionBody(form) {
    var jev = form.classifier === 'jev';
    return {
      meetingId: meetingId(),
      participantsNotified: form.notified,
      source: sourceOf(form),
      endpoint: {
        preset: form.preset, readerBaseUrl: form.readerBaseUrl, readerModel: form.readerModel, classifier: form.classifier,
        classifierBaseUrl: jev ? form.classifierBaseUrl : '', classifierModel: jev ? form.classifierModel : ''
      },
      remoteEndpointAcknowledged: isRemote(destinationHosts(form)) && form.remoteAck,
      mode: form.mode,
      liveBroadcastConfirmed: form.mode === 'live' && form.liveConfirmed,
      sampleIntervalSeconds: form.interval
    };
  }
  /* 비밀이 아닌 설정만 저장한다. 안내·외부 전송·실시간 확인은 회의마다 새로 받는다. */
  function saveForm() {
    var form = readForm();
    var saved = {};
    SAVED_FIELDS.forEach(function (key) { saved[key] = form[key]; });
    saved.x = el.regionX.value; saved.y = el.regionY.value; saved.width = el.regionW.value; saved.height = el.regionH.value;
    saved.interval = el.interval.value;
    writeStore(STORE.setup, JSON.stringify(saved));
  }
  function restoreForm() {
    var saved = null;
    try { saved = JSON.parse(readStore(STORE.setup) || 'null'); } catch (_) { saved = null; }
    el.interval.value = String(INTERVAL.initial);
    if (!saved) { return; }
    el.sourceScreen.checked = saved.sourceKind === 'screen';
    el.sourceFolder.checked = !el.sourceScreen.checked;
    el.folderPath.value = saved.folderPath || '';
    el.regionX.value = saved.x === undefined ? '' : String(saved.x);
    el.regionY.value = saved.y === undefined ? '' : String(saved.y);
    el.regionW.value = saved.width === undefined ? '' : String(saved.width);
    el.regionH.value = saved.height === undefined ? '' : String(saved.height);
    el.readerUrl.value = saved.readerBaseUrl || '';
    el.readerModel.value = saved.readerModel || '';
    el.classifier.value = saved.classifier === 'jev' ? 'jev' : 'reader';
    el.classifierUrl.value = saved.classifierBaseUrl || '';
    el.classifierModel.value = saved.classifierModel || '';
    el.interval.value = saved.interval === undefined || saved.interval === '' ? String(INTERVAL.initial) : String(saved.interval);
    el.savedPreset = saved.preset || '';
    var mode = MODES.indexOf(saved.mode) >= 0 ? saved.mode : 'dryRun';
    el.modeRadios.forEach(function (radio) { radio.checked = radio.value === mode; });
  }

  /* ---- 동작 ----------------------------------------------------------------------------- */
  function setOpen(open, options) {
    state.open = !!open;
    writeStore(STORE.open, state.open ? '1' : '0');
    render();
    if (state.open && options && options.focus) {
      el.title.focus();
      if (el.root.scrollIntoView) { el.root.scrollIntoView({ block: 'start', behavior: 'smooth' }); }
    }
    if (!state.open && options && options.focus) { el.strip.focus(); }
    if (state.open && state.view === 'queue') { loadQueue(); }
    if (state.open && state.view === 'audit') { loadAudit(); }
  }
  function showView(view) {
    state.view = view;
    state.message = null;
    render();
    if (view === 'queue') { loadQueue(); }
    if (view === 'audit') { loadAudit(); }
  }
  function beginSetup() {
    state.setup = true;
    state.message = null;
    render();
    el.sourceFolder.focus();
  }
  function cancelSetup() {
    state.setup = false;
    state.preview = null;
    render();
    el.btnSetup.focus();
  }
  function start() {
    var form = readForm();
    if (setupProblems(form).length) { render(); return Promise.resolve(null); }
    return act('POST', '/session', sessionBody(form)).then(function (payload) {
      if (!payload) { return; }
      el.notice.checked = false;
      el.remoteAck.checked = false;
      el.liveConfirm.checked = false;
      state.preview = null;
      applyStatus(payload);
      el.title.focus();
    });
  }
  function stop() {
    return act('DELETE', '/session').then(function (payload) {
      if (!payload) { return; }
      applyStatus(payload);
      el.btnSetup.focus();
    });
  }
  function patch(body) {
    return act('PATCH', '/session', body).then(function (payload) {
      if (!payload) { return; }
      state.liveSwitch = false;
      el.liveSwitchConfirm.checked = false;
      applyStatus(payload);
    });
  }
  function chooseMode(mode) {
    var current = session();
    if (!current || mode === current.mode) { state.liveSwitch = false; render(); return Promise.resolve(null); }
    if (mode === 'live') {
      state.liveSwitch = true;
      el.liveSwitchConfirm.checked = false;
      render();
      el.liveSwitchConfirm.focus();
      return Promise.resolve(null);
    }
    state.liveSwitch = false;
    return patch({ mode: mode });
  }
  function confirmLiveSwitch() {
    if (!el.liveSwitchConfirm.checked) { return Promise.resolve(null); }
    return patch({ mode: 'live', liveBroadcastConfirmed: true }).then(focusCurrentMode);
  }
  function focusCurrentMode() {
    var current = session();
    var button = current && el.modeButtons.filter(function (item) { return item.getAttribute('data-mode') === current.mode; })[0];
    if (button) { button.focus(); }
  }
  function togglePause() {
    var current = session();
    return current ? patch({ paused: !current.paused }) : Promise.resolve(null);
  }
  function sampleNow() {
    return act('POST', '/session/sample').then(function (payload) { if (payload) { applyStatus(payload); } });
  }
  function preview() {
    var form = readForm();
    if (!sourceReady(form) || state.previewBusy) { return Promise.resolve(null); }
    state.previewBusy = true;
    state.preview = null;
    state.message = null;
    render();
    return request('POST', '/preview', sourceOf(form)).then(function (result) {
      state.previewBusy = false;
      state.preview = result && Object.assign({ kind: form.sourceKind }, result);
      render();
    }, function (error) {
      state.previewBusy = false;
      showError(error);
    });
  }
  function markQueue(item, action) {
    return act('POST', '/queue/' + encodeURIComponent(item.id) + '/' + action).then(function (updated) {
      if (!updated) { return; }
      state.queue = state.queue.map(function (entry) { return entry.id === updated.id ? updated : entry; });
      render();
      var next = el.queueList.querySelector('[data-copy]');
      (next || el.btnQueueRefresh).focus();
    });
  }
  function copyDraft(item) {
    var clipboard = typeof navigator !== 'undefined' && navigator.clipboard;
    var failed = function () { state.message = { kind: 'bad', text: t('vision_copy_failed') }; render(); };
    if (!clipboard || !clipboard.writeText) { failed(); return Promise.resolve(false); }
    return clipboard.writeText(item.message || '').then(function () {
      state.copiedId = item.id;
      state.message = null;
      render();
      window.setTimeout(function () { if (state.copiedId === item.id) { state.copiedId = null; render(); } }, 2500);
      return true;
    }, function () { failed(); return false; });
  }

  /* ---- DOM ------------------------------------------------------------------------------ */
  function h(tag, props, children) {
    var node = document.createElement(tag);
    Object.keys(props || {}).forEach(function (key) {
      var value = props[key];
      if (value === undefined || value === null || value === false) { return; }
      if (key === 'className') { node.className = value; }
      else if (key === 'text') { node.textContent = value; }
      else if (key === 'hidden' || key === 'value' || key === 'checked') { node[key] = value; }
      else { node.setAttribute(key, value === true ? '' : String(value)); }
    });
    (children || []).forEach(function (child) { if (child) { node.appendChild(child); } });
    return node;
  }
  function field(labelNode, input, extra) {
    return h('label', { className: 'vision-field' + (extra ? ' ' + extra : '') }, [labelNode, input]);
  }
  function choice(input, textNode, descNode) {
    return h('label', { className: 'mode-option vision-choice' }, [input, h('span', null, [textNode, descNode])]);
  }

  function build(root) {
    el.root = root;
    el.title = h('h2', { id: 'vision-title', tabindex: '-1' });
    el.pill = h('span', { className: 'vision-pill' });
    el.btnClose = h('button', { type: 'button', className: 'btn compact ghost' });
    var header = h('div', { className: 'vision-header' }, [h('div', null, [el.title, el.pill]), el.btnClose]);

    el.tabLabels = {};
    el.tabs = ['status', 'queue', 'audit'].map(function (view) {
      el.tabLabels[view] = h('span');
      return h('button', { type: 'button', role: 'tab', 'data-view': view, id: 'vision-tab-' + view, 'aria-controls': 'vision-view-' + view }, [el.tabLabels[view]]);
    });
    el.queueCount = h('span', { className: 'vision-tab-count' });
    el.tabs[1].appendChild(el.queueCount);
    var tabs = h('div', { className: 'vision-tabs', role: 'tablist' }, el.tabs);

    el.message = h('p', { className: 'vision-message', role: 'alert', hidden: true });

    /* 상태 보기: 꺼짐 · 확인 불가 · 설정 · 실행 중 */
    el.offText = h('p');
    el.settingsText = h('p', { className: 'vision-warning', hidden: true });
    el.btnSetup = h('button', { type: 'button', className: 'btn primary compact' });
    el.offBlock = h('div', { className: 'vision-off' }, [el.offText, el.settingsText, el.btnSetup]);

    el.unavailableText = h('p');
    el.btnRetry = h('button', { type: 'button', className: 'btn secondary compact' });
    el.unavailableBlock = h('div', { className: 'vision-off' }, [el.unavailableText, el.btnRetry]);

    buildSetup();
    buildRunning();

    el.viewStatus = h('div', { className: 'vision-view', role: 'tabpanel', id: 'vision-view-status', 'aria-labelledby': 'vision-tab-status' },
      [el.offBlock, el.unavailableBlock, el.setupBlock, el.runBlock]);

    el.queueIntro = h('p', { className: 'vision-muted' });
    el.btnQueueRefresh = h('button', { type: 'button', className: 'btn secondary compact' });
    el.queueList = h('ol', { className: 'vision-drafts' });
    el.queueEmpty = h('p', { className: 'vision-empty' });
    el.viewQueue = h('div', { className: 'vision-view', role: 'tabpanel', id: 'vision-view-queue', 'aria-labelledby': 'vision-tab-queue' }, [
      h('div', { className: 'vision-toolbar' }, [el.queueIntro, el.btnQueueRefresh]), el.queueList, el.queueEmpty
    ]);

    el.auditIntro = h('p', { className: 'vision-muted' });
    el.btnAuditRefresh = h('button', { type: 'button', className: 'btn secondary compact' });
    el.auditList = h('ol', { className: 'vision-audit' });
    el.auditEmpty = h('p', { className: 'vision-empty' });
    el.viewAudit = h('div', { className: 'vision-view', role: 'tabpanel', id: 'vision-view-audit', 'aria-labelledby': 'vision-tab-audit' }, [
      h('div', { className: 'vision-toolbar' }, [el.auditIntro, el.btnAuditRefresh]), el.auditList, el.auditEmpty
    ]);

    el.body = h('div', { className: 'vision-body' }, [el.message, el.viewStatus, el.viewQueue, el.viewAudit]);
    root.replaceChildren(header, tabs, el.body);
    root.setAttribute('aria-labelledby', 'vision-title');

    el.stripDot = h('span', { className: 'status-dot', 'aria-hidden': 'true' });
    el.stripLabel = h('span');
    el.stripState = h('strong');
    el.strip = h('button', { type: 'button', className: 'connection-item vision-strip', id: 'btn-vision-detail', 'aria-controls': root.id },
      [el.stripDot, el.stripLabel, el.stripState]);
    var strip = document.querySelector('.connection-strip');
    if (strip) {
      // First in the strip: on a narrow or long-language header the strip scrolls, and the entry must not be the item cut off.
      strip.insertBefore(el.strip, strip.firstChild);
      watchStripOverflow(strip);
    }
  }

  /* 상단 연결 줄이 넘치면 오른쪽 끝을 흐리게 해서 가로로 더 있다는 것을 보여 준다. */
  function watchStripOverflow(strip) {
    function update() {
      var hidden = strip.scrollWidth - strip.clientWidth - strip.scrollLeft > 1;
      var name = String(strip.className || '').replace(/\s*\bis-overflowing\b/g, '');
      strip.className = hidden ? name + ' is-overflowing' : name;
    }
    strip.addEventListener('scroll', update);
    if (typeof ResizeObserver === 'function') { new ResizeObserver(update).observe(strip); }
    update();
  }

  function buildSetup() {
    el.legendSource = h('legend');
    el.sourceFolder = h('input', { type: 'radio', name: 'vision-source', value: 'folder', checked: true });
    el.sourceScreen = h('input', { type: 'radio', name: 'vision-source', value: 'screen' });
    el.sourceFolderText = h('strong'); el.sourceScreenText = h('strong');
    el.sourceFolderDesc = h('small'); el.sourceScreenDesc = h('small');
    el.folderLabel = h('span');
    el.folderPath = h('input', { type: 'text', autocomplete: 'off', spellcheck: 'false', placeholder: 'C:\\ZoomCheck\\frames' });
    el.folderField = field(el.folderLabel, el.folderPath);
    el.regionLabels = [h('span', { text: 'X' }), h('span', { text: 'Y' }), h('span'), h('span')];
    el.regionX = h('input', { type: 'number', step: '1', inputmode: 'numeric' });
    el.regionY = h('input', { type: 'number', step: '1', inputmode: 'numeric' });
    el.regionW = h('input', { type: 'number', min: '1', step: '1', inputmode: 'numeric' });
    el.regionH = h('input', { type: 'number', min: '1', step: '1', inputmode: 'numeric' });
    el.regionField = h('div', { className: 'vision-region' }, [
      field(el.regionLabels[0], el.regionX), field(el.regionLabels[1], el.regionY),
      field(el.regionLabels[2], el.regionW), field(el.regionLabels[3], el.regionH)
    ]);
    el.btnPreview = h('button', { type: 'button', className: 'btn secondary compact' });
    el.previewImage = h('img', { className: 'vision-preview-image', alt: '' });
    el.previewCaption = h('figcaption');
    el.previewFigure = h('figure', { className: 'vision-preview', hidden: true }, [el.previewImage, el.previewCaption]);
    var sourceSet = h('fieldset', { className: 'vision-fieldset' }, [
      el.legendSource,
      h('div', { className: 'vision-choices two' }, [
        choice(el.sourceFolder, el.sourceFolderText, el.sourceFolderDesc),
        choice(el.sourceScreen, el.sourceScreenText, el.sourceScreenDesc)
      ]),
      el.folderField, el.regionField,
      h('div', { className: 'button-row' }, [el.btnPreview]), el.previewFigure
    ]);

    el.legendEndpoint = h('legend');
    el.presetLabel = h('span');
    el.preset = h('select');
    el.readerUrlLabel = h('span'); el.readerModelLabel = h('span');
    el.readerUrl = h('input', { type: 'url', autocomplete: 'off', spellcheck: 'false', inputmode: 'url', placeholder: 'https://…/v1' });
    el.readerModel = h('input', { type: 'text', autocomplete: 'off', spellcheck: 'false' });
    el.classifierLabel = h('span');
    el.classifier = h('select');
    el.classifierOptions = ['reader', 'jev'].map(function (value) { return h('option', { value: value }); });
    el.classifierOptions.forEach(function (option) { el.classifier.appendChild(option); });
    el.classifier.value = 'reader';
    el.classifierUrlLabel = h('span'); el.classifierModelLabel = h('span');
    el.classifierUrl = h('input', { type: 'url', autocomplete: 'off', spellcheck: 'false', inputmode: 'url', placeholder: 'https://…/v1' });
    el.classifierModel = h('input', { type: 'text', autocomplete: 'off', spellcheck: 'false' });
    el.classifierFields = h('div', { className: 'vision-pair' }, [field(el.classifierUrlLabel, el.classifierUrl), field(el.classifierModelLabel, el.classifierModel)]);
    el.destination = h('p', { className: 'vision-destination' });
    el.keyStatus = h('strong');
    el.keyNoteBefore = h('span');
    el.keyEnv = h('code', { text: 'ZOOMCHECK_Vision__ApiKey' });
    el.keyNoteAfter = h('span');
    el.keyLine = h('p', { className: 'vision-muted vision-key' }, [el.keyStatus, el.keyNoteBefore, el.keyEnv, el.keyNoteAfter]);
    var endpointSet = h('fieldset', { className: 'vision-fieldset' }, [
      el.legendEndpoint,
      field(el.presetLabel, el.preset),
      h('div', { className: 'vision-pair' }, [field(el.readerUrlLabel, el.readerUrl), field(el.readerModelLabel, el.readerModel)]),
      field(el.classifierLabel, el.classifier),
      el.classifierFields, el.destination, el.keyLine
    ]);

    el.legendConsent = h('legend');
    el.notice = h('input', { type: 'checkbox' });
    el.noticeText = h('span');
    el.remoteAck = h('input', { type: 'checkbox' });
    el.remoteAckText = h('span');
    el.remoteAckField = h('label', { className: 'vision-check is-remote' }, [el.remoteAck, el.remoteAckText]);
    var consentSet = h('fieldset', { className: 'vision-fieldset' }, [
      el.legendConsent, h('label', { className: 'vision-check' }, [el.notice, el.noticeText]), el.remoteAckField
    ]);

    el.legendMode = h('legend');
    el.modeRadios = MODES.map(function (mode) { return h('input', { type: 'radio', name: 'vision-mode', value: mode, checked: mode === 'dryRun' }); });
    el.modeTexts = MODES.map(function () { return h('strong'); });
    el.modeDescs = MODES.map(function () { return h('small'); });
    el.liveConfirm = h('input', { type: 'checkbox' });
    el.liveConfirmText = h('span');
    el.liveConfirmField = h('label', { className: 'vision-check is-live' }, [el.liveConfirm, el.liveConfirmText]);
    el.intervalLabel = h('span');
    el.interval = h('input', { type: 'number', min: String(INTERVAL.min), max: String(INTERVAL.max), step: '1', inputmode: 'numeric' });
    el.intervalUnit = h('span', { className: 'vision-muted' });
    var modeSet = h('fieldset', { className: 'vision-fieldset' }, [
      el.legendMode,
      h('div', { className: 'vision-choices' }, MODES.map(function (mode, index) { return choice(el.modeRadios[index], el.modeTexts[index], el.modeDescs[index]); })),
      el.liveConfirmField,
      h('label', { className: 'vision-interval' }, [el.intervalLabel, el.interval, el.intervalUnit])
    ]);

    el.problemsTitle = h('strong');
    el.problems = h('ul');
    el.problemsBlock = h('div', { className: 'vision-problems', 'aria-live': 'polite' }, [el.problemsTitle, el.problems]);
    el.btnStart = h('button', { type: 'button', className: 'btn primary' });
    el.btnCancel = h('button', { type: 'button', className: 'btn secondary' });
    el.setupBlock = h('div', { className: 'vision-setup' }, [
      sourceSet, endpointSet, consentSet, modeSet, el.problemsBlock,
      h('div', { className: 'button-row vision-actions' }, [el.btnStart, el.btnCancel])
    ]);
  }

  function buildRunning() {
    el.estimateNote = h('p', { className: 'vision-note' });
    el.modeButtons = MODES.map(function (mode) { return h('button', { type: 'button', 'data-mode': mode, 'aria-pressed': 'false' }); });
    el.modeGroup = h('div', { className: 'vision-segmented', role: 'group' }, el.modeButtons);
    el.modeDesc = h('p', { className: 'vision-muted' });
    el.liveSwitchText = h('p');
    el.liveSwitchConfirm = h('input', { type: 'checkbox' });
    el.liveSwitchConfirmText = h('span');
    el.btnLiveSwitch = h('button', { type: 'button', className: 'btn primary compact' });
    el.btnLiveCancel = h('button', { type: 'button', className: 'btn secondary compact' });
    el.liveSwitchBlock = h('div', { className: 'vision-live-switch', hidden: true }, [
      el.liveSwitchText, h('label', { className: 'vision-check' }, [el.liveSwitchConfirm, el.liveSwitchConfirmText]),
      h('div', { className: 'button-row' }, [el.btnLiveSwitch, el.btnLiveCancel])
    ]);
    el.btnPause = h('button', { type: 'button', className: 'btn secondary compact' });
    el.btnSample = h('button', { type: 'button', className: 'btn secondary compact' });
    el.btnStop = h('button', { type: 'button', className: 'btn secondary compact vision-stop' });
    el.sessionLine = h('p', { className: 'vision-muted vision-session' });
    el.warning = h('p', { className: 'vision-warning', hidden: true });
    el.sampleLine = h('p', { className: 'vision-sample' });
    el.sampleError = h('p', { className: 'vision-error', hidden: true });
    el.facts = h('dl', { className: 'vision-facts' });
    el.counts = h('dl', { className: 'vision-facts is-counts' });
    el.peopleTitle = h('h3');
    el.peopleTable = h('table', { className: 'vision-people' });
    el.peopleEmpty = h('p', { className: 'vision-empty', hidden: true });
    el.peopleLegend = h('p', { className: 'vision-muted', hidden: true });
    el.runBlock = h('div', { className: 'vision-run' }, [
      el.estimateNote,
      h('div', { className: 'vision-controls' }, [el.modeGroup, h('div', { className: 'button-row' }, [el.btnPause, el.btnSample, el.btnStop])]),
      el.modeDesc, el.liveSwitchBlock, el.warning, el.sessionLine,
      h('div', { className: 'vision-sample-block' }, [el.sampleLine, el.facts, el.sampleError]),
      el.counts,
      h('div', { className: 'vision-people-block' }, [el.peopleTitle, el.peopleTable, el.peopleEmpty, el.peopleLegend])
    ]);
  }

  function bind() {
    el.strip.addEventListener('click', function () { setOpen(!state.open, { focus: true }); });
    el.btnClose.addEventListener('click', function () { setOpen(false, { focus: true }); });
    el.tabs.forEach(function (tab, index) {
      tab.addEventListener('click', function () { showView(tab.getAttribute('data-view')); });
      tab.addEventListener('keydown', function (event) {
        var step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
        if (!step) { return; }
        event.preventDefault();
        var next = el.tabs[(index + step + el.tabs.length) % el.tabs.length];
        showView(next.getAttribute('data-view'));
        next.focus();
      });
    });
    el.btnSetup.addEventListener('click', beginSetup);
    el.btnRetry.addEventListener('click', function () { state.message = null; loadStatus(); });
    el.btnCancel.addEventListener('click', cancelSetup);
    el.btnStart.addEventListener('click', start);
    el.btnPreview.addEventListener('click', preview);
    el.preset.addEventListener('change', function () { applyPreset(presetById(el.preset.value)); onFormChange(); });
    [el.sourceFolder, el.sourceScreen, el.folderPath, el.regionX, el.regionY, el.regionW, el.regionH].forEach(function (input) {
      input.addEventListener('input', function () { state.preview = null; onFormChange(); });
      input.addEventListener('change', function () { state.preview = null; onFormChange(); });
    });
    [el.readerUrl, el.readerModel, el.classifier, el.classifierUrl, el.classifierModel, el.interval, el.notice, el.remoteAck, el.liveConfirm]
      .concat(el.modeRadios).forEach(function (input) {
        input.addEventListener('input', onFormChange);
        input.addEventListener('change', onFormChange);
      });
    el.modeButtons.forEach(function (button) { button.addEventListener('click', function () { chooseMode(button.getAttribute('data-mode')); }); });
    el.liveSwitchConfirm.addEventListener('change', render);
    el.btnLiveSwitch.addEventListener('click', confirmLiveSwitch);
    el.btnLiveCancel.addEventListener('click', function () { state.liveSwitch = false; render(); focusCurrentMode(); });
    el.btnPause.addEventListener('click', togglePause);
    el.btnSample.addEventListener('click', sampleNow);
    el.btnStop.addEventListener('click', stop);
    el.btnQueueRefresh.addEventListener('click', loadQueue);
    el.btnAuditRefresh.addEventListener('click', loadAudit);
    var meeting = document.getElementById('meeting-id');
    if (meeting) { meeting.addEventListener('input', render); }
    document.addEventListener('visibilitychange', function () {
      syncPolling();
      if (!document.hidden && state.status && state.status.running) { poll(); }
    });
    if (typeof MutationObserver !== 'undefined') {
      new MutationObserver(function () {
        if (currentLang() === state.lang) { return; }
        state.lang = currentLang();
        render();
      }).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
    }
  }
  function onFormChange() {
    saveForm();
    render();
  }

  /* ---- 그리기 --------------------------------------------------------------------------- */
  function setText(node, text) { if (node.textContent !== text) { node.textContent = text; } }
  function stateKey() {
    if (state.unavailable) { return 'unavailable'; }
    var current = session();
    if (!current) { return 'off'; }
    return current.paused ? 'paused' : current.mode;
  }
  function stateTone() {
    var current = session();
    if (!current) { return state.unavailable ? 'bad' : ''; }
    if (current.lastSample && current.lastSample.error) { return 'bad'; }
    if (current.paused || (current.mode === 'live' && !current.liveAvailable)) { return 'warn'; }
    return 'ok';
  }
  function stateText() {
    var key = stateKey();
    return key === 'unavailable' || key === 'off' || key === 'paused' ? t('vision_state_' + key) : term('vision_mode_', key);
  }
  function pendingDrafts() { return state.queue.filter(function (item) { return item.status === 'pending'; }).length; }

  function render() {
    if (!el.root) { return; }
    var tone = stateTone();
    el.root.hidden = !state.open;
    /* 요청 중에는 버튼을 끄지 않고(초점 유지) 패널 전체에 진행 중 표시만 한다. */
    el.root.setAttribute('aria-busy', state.busy || state.previewBusy ? 'true' : 'false');
    setText(el.title, t('vision_title'));
    setText(el.pill, stateText());
    el.pill.className = 'vision-pill' + (tone ? ' is-' + tone : '');
    setText(el.btnClose, t('vision_close'));

    setText(el.stripLabel, t('vision_strip'));
    setText(el.stripState, stateText());
    el.stripDot.className = 'status-dot' + (tone ? ' ' + tone : '');
    el.strip.setAttribute('aria-expanded', state.open ? 'true' : 'false');
    el.strip.setAttribute('aria-label', t('vision_strip_aria', { state: stateText() }));

    var labels = { status: t('vision_tab_status'), queue: t('vision_tab_queue'), audit: t('vision_tab_audit') };
    el.tabs.forEach(function (tab) {
      var view = tab.getAttribute('data-view');
      setText(el.tabLabels[view], labels[view]);
      tab.setAttribute('aria-selected', state.view === view ? 'true' : 'false');
      tab.setAttribute('tabindex', state.view === view ? '0' : '-1');
    });
    var pending = pendingDrafts();
    setText(el.queueCount, pending ? String(pending) : '');
    el.queueCount.hidden = !pending;

    el.message.hidden = !state.message;
    setText(el.message, state.message ? state.message.text : '');
    el.message.className = 'vision-message' + (state.message ? ' is-' + state.message.kind : '');

    el.viewStatus.hidden = state.view !== 'status';
    el.viewQueue.hidden = state.view !== 'queue';
    el.viewAudit.hidden = state.view !== 'audit';

    renderStatusView();
    renderQueue();
    renderAudit();
  }

  function renderStatusView() {
    var isRunning = running();
    /* 꺼짐·설정·실행 화면이 바뀌면 새 화면의 맨 위부터 보여 준다. */
    var phase = state.view + '|' + (state.unavailable ? 'unavailable' : isRunning ? 'running' : state.setup ? 'setup' : 'off');
    if (state.phase !== phase) { state.phase = phase; el.body.scrollTop = 0; }
    el.unavailableBlock.hidden = !state.unavailable || isRunning;
    el.offBlock.hidden = state.unavailable || isRunning || state.setup;
    el.setupBlock.hidden = state.unavailable || isRunning || !state.setup;
    el.runBlock.hidden = !isRunning;
    setText(el.unavailableText, t('vision_unavailable'));
    setText(el.btnRetry, t('vision_retry'));
    setText(el.offText, t('vision_off_line'));
    var settingsError = state.status && state.status.settingsError;
    el.settingsText.hidden = !settingsError;
    setText(el.settingsText, settingsError ? t('vision_settings_problem', { detail: settingsError }) : '');
    setText(el.btnSetup, t('vision_setup_action'));
    if (!el.setupBlock.hidden) { renderSetup(); }
    if (isRunning) { renderRunning(); }
  }

  function renderPresetOptions() {
    var list = presets();
    var signature = state.lang + '|' + list.map(function (item) { return item.id; }).join(',');
    if (state.signatures.presets === signature) { return; }
    state.signatures.presets = signature;
    var selected = el.preset.value || el.savedPreset || '';
    el.preset.replaceChildren.apply(el.preset, list.map(function (item) {
      var key = 'vision_preset_' + String(item.id).replace(/-/g, '_');
      return h('option', { value: item.id, text: known(key) ? t(key) : String(item.id) });
    }));
    if (selected && presetById(selected)) { el.preset.value = selected; }
  }

  function renderSetup() {
    var form = readForm();
    var supported = screenSupported();
    renderPresetOptions();
    setText(el.legendSource, t('vision_source_legend'));
    setText(el.sourceFolderText, t('vision_source_folder'));
    setText(el.sourceFolderDesc, t('vision_source_folder_desc'));
    setText(el.sourceScreenText, t('vision_source_screen'));
    setText(el.sourceScreenDesc, t(supported ? 'vision_source_screen_desc' : 'vision_source_screen_unsupported'));
    el.sourceScreen.disabled = !supported;
    if (!supported && el.sourceScreen.checked) { el.sourceScreen.checked = false; el.sourceFolder.checked = true; }
    el.folderField.hidden = form.sourceKind !== 'folder';
    el.regionField.hidden = form.sourceKind !== 'screen';
    setText(el.folderLabel, t('vision_folder_path'));
    setText(el.regionLabels[2], t('vision_region_width'));
    setText(el.regionLabels[3], t('vision_region_height'));
    setText(el.btnPreview, t(state.previewBusy ? 'vision_preview_busy' : 'vision_preview'));
    el.btnPreview.disabled = !sourceReady(form);
    el.previewFigure.hidden = !state.preview;
    if (state.preview) {
      if (el.previewImage.getAttribute('src') !== state.preview.imageDataUrl) { el.previewImage.setAttribute('src', state.preview.imageDataUrl); }
      el.previewImage.setAttribute('width', String(state.preview.width || 960));
      el.previewImage.setAttribute('height', String(state.preview.height || 540));
      el.previewImage.setAttribute('alt', t('vision_preview_alt'));
      setText(el.previewCaption, t('vision_preview_caption', { label: sourceText(state.preview.kind, state.preview.label) }));
    } else if (el.previewImage.getAttribute('src')) {
      el.previewImage.removeAttribute('src');
    }

    setText(el.legendEndpoint, t('vision_endpoint_legend'));
    setText(el.presetLabel, t('vision_preset'));
    setText(el.readerUrlLabel, t('vision_reader_url'));
    setText(el.readerModelLabel, t('vision_reader_model'));
    setText(el.classifierLabel, t('vision_classifier'));
    setText(el.classifierOptions[0], t('vision_classifier_reader'));
    setText(el.classifierOptions[1], t('vision_classifier_jev'));
    setText(el.classifierUrlLabel, t('vision_classifier_url'));
    setText(el.classifierModelLabel, t('vision_classifier_model'));
    el.classifierFields.hidden = form.classifier !== 'jev';
    var hosts = destinationHosts(form);
    var remote = isRemote(hosts);
    setText(el.destination, !hosts.length ? t('vision_destination_none')
      : t(remote ? 'vision_destination_remote' : 'vision_destination_local', { hosts: hosts.join(', ') }));
    el.destination.className = 'vision-destination' + (remote ? ' is-remote' : '');
    var keySet = !!(state.status && state.status.apiKeyConfigured);
    setText(el.keyStatus, t(keySet ? 'vision_key_set' : 'vision_key_missing'));
    el.keyStatus.className = keySet ? 'is-ok' : '';
    setText(el.keyNoteBefore, t('vision_key_note_before'));
    setText(el.keyNoteAfter, t('vision_key_note_after'));

    setText(el.legendConsent, t('vision_consent_legend'));
    setText(el.noticeText, t('vision_notice'));
    el.remoteAckField.hidden = !remote;
    setText(el.remoteAckText, t('vision_remote_ack', { hosts: hosts.join(', ') }));

    setText(el.legendMode, t('vision_mode_legend'));
    MODES.forEach(function (mode, index) {
      setText(el.modeTexts[index], t('vision_mode_' + mode));
      setText(el.modeDescs[index], t('vision_mode_' + mode + '_desc'));
    });
    el.liveConfirmField.hidden = form.mode !== 'live';
    setText(el.liveConfirmText, t('vision_live_confirm'));
    setText(el.intervalLabel, t('vision_interval'));
    setText(el.intervalUnit, t('vision_interval_unit', { min: INTERVAL.min, max: INTERVAL.max }));

    var problems = setupProblems(form);
    el.problemsBlock.hidden = !problems.length;
    setText(el.problemsTitle, t('vision_problems_title'));
    var signature = state.lang + '|' + problems.join(',');
    if (state.signatures.problems !== signature) {
      state.signatures.problems = signature;
      el.problems.replaceChildren.apply(el.problems, problems.map(function (key) { return h('li', { text: t(key) }); }));
    }
    setText(el.btnStart, t(state.busy ? 'vision_start_busy' : 'vision_start'));
    el.btnStart.disabled = problems.length > 0;
    setText(el.btnCancel, t('vision_cancel'));
  }

  function renderRunning() {
    var current = session();
    var sample = current.lastSample;
    var endpoint = current.endpoint || {};
    setText(el.estimateNote, t('vision_estimate_note'));
    el.modeGroup.setAttribute('aria-label', t('vision_mode_legend'));
    el.modeButtons.forEach(function (button) {
      var mode = button.getAttribute('data-mode');
      setText(button, t('vision_mode_' + mode));
      button.setAttribute('aria-pressed', (state.liveSwitch ? mode === 'live' : mode === current.mode) ? 'true' : 'false');
    });
    setText(el.modeDesc, known('vision_mode_' + current.mode + '_desc') ? t('vision_mode_' + current.mode + '_desc') : '');
    el.liveSwitchBlock.hidden = !state.liveSwitch;
    setText(el.liveSwitchText, t('vision_live_switch_text'));
    setText(el.liveSwitchConfirmText, t('vision_live_confirm'));
    setText(el.btnLiveSwitch, t('vision_live_switch_apply'));
    el.btnLiveSwitch.disabled = !el.liveSwitchConfirm.checked;
    setText(el.btnLiveCancel, t('vision_cancel'));

    setText(el.btnPause, t(current.paused ? 'vision_resume' : 'vision_pause'));
    setText(el.btnSample, t('vision_sample_now'));
    setText(el.btnStop, t('vision_stop'));
    el.btnSample.disabled = !!current.paused;

    var warning = current.paused ? t('vision_paused_note')
      : current.mode === 'live' && !current.liveAvailable ? t('vision_live_unavailable') : '';
    el.warning.hidden = !warning;
    setText(el.warning, warning);

    var hosts = [endpoint.readerHost, endpoint.classifier === 'jev' ? endpoint.classifierHost : null]
      .filter(function (host, index, all) { return host && all.indexOf(host) === index; });
    setText(el.sessionLine, t('vision_session_line', {
      meeting: current.meetingId || '–',
      source: current.source ? sourceText(current.source.kind, current.source.label) : '–',
      hosts: hosts.join(', ') || '–',
      where: t(endpoint.remote ? 'vision_where_remote' : 'vision_where_local'),
      seconds: current.sampleIntervalSeconds || '–'
    }));

    setText(el.sampleLine, sample
      ? t(current.paused ? 'vision_sample_line_paused' : 'vision_sample_line', { time: formatTime(sample.at), next: formatTime(current.nextSampleAt) })
      : t('vision_sample_none'));
    renderFacts(el.facts, 'facts', sample ? [
      ['vision_fact_tiles', count(sample.tiles)], ['vision_fact_matched', count(sample.matched)],
      ['vision_fact_unmatched', count(sample.unmatched)], ['vision_fact_unreadable', count(sample.unreadable)],
      ['vision_fact_latency', typeof sample.latencyMs === 'number' ? t('vision_seconds_value', { value: (sample.latencyMs / 1000).toFixed(1) }) : '–']
    ] : []);
    el.facts.hidden = !sample;
    el.sampleError.hidden = !(sample && sample.error);
    setText(el.sampleError, sample && sample.error ? t('vision_sample_error', { error: modelError(sample.error) }) : '');
    var counts = current.counts || {};
    renderFacts(el.counts, 'counts', [
      ['vision_count_wouldSend', count(counts.wouldSend)], ['vision_count_queued', count(counts.queued)],
      ['vision_count_sent', count(counts.sent)], ['vision_count_suppressed', count(counts.suppressed)]
    ]);
    renderPeople(current.participants || []);
  }

  function renderFacts(list, name, facts) {
    var signature = state.lang + '|' + JSON.stringify(facts);
    if (state.signatures[name] === signature) { return; }
    state.signatures[name] = signature;
    list.replaceChildren.apply(list, facts.map(function (fact) {
      return h('div', null, [h('dt', { text: t(fact[0]) }), h('dd', { text: fact[1] })]);
    }));
  }

  function labelPill(id) {
    var advisory = ((state.status && state.status.labels) || []).some(function (label) { return label.id === id && label.advisory; });
    return h('span', { className: 'vision-label is-' + String(id).replace(/[^a-z_]/gi, '') + (advisory ? ' is-advisory' : ''), text: term('vision_label_', id) });
  }

  function renderPeople(people) {
    setText(el.peopleTitle, t('vision_people_title', { count: people.length }));
    el.peopleEmpty.hidden = people.length > 0;
    el.peopleTable.hidden = people.length === 0;
    setText(el.peopleEmpty, t('vision_people_empty'));
    var needsHuman = people.some(function (person) { return person.needsHuman; });
    el.peopleLegend.hidden = !needsHuman;
    setText(el.peopleLegend, t('vision_needs_human_note'));
    var signature = state.lang + '|' + JSON.stringify(people) + '|' + JSON.stringify((state.status && state.status.labels) || []);
    if (state.signatures.people === signature) { return; }
    state.signatures.people = signature;
    var head = h('thead', null, [h('tr', null, ['vision_col_name', 'vision_col_label', 'vision_col_confidence', 'vision_col_advisories']
      .map(function (key, index) { return h('th', { scope: 'col', className: index > 1 ? 'num' : null, text: t(key) }); }))]);
    var body = h('tbody', null, people.map(function (person) {
      return h('tr', { className: person.needsHuman ? 'needs-human' : null }, [
        h('th', { scope: 'row' }, [
          h('span', { text: person.name || person.personId || '–' }),
          person.needsHuman ? h('span', { className: 'vision-flag', text: t('vision_needs_human') }) : null
        ]),
        h('td', null, [labelPill(person.label)]),
        h('td', { className: 'num', text: percent(person.confidence) }),
        h('td', { className: 'num', text: count(person.advisories) })
      ]);
    }));
    el.peopleTable.replaceChildren(h('caption', { className: 'vh', text: t('vision_people_caption') }), head, body);
  }

  function renderQueue() {
    setText(el.queueIntro, t('vision_queue_intro'));
    setText(el.btnQueueRefresh, t('vision_refresh'));
    el.queueEmpty.hidden = state.queue.length > 0;
    setText(el.queueEmpty, t(running() && session().mode !== 'queue' ? 'vision_queue_empty_other_mode' : 'vision_queue_empty'));
    var signature = state.lang + '|' + state.copiedId + '|' + JSON.stringify(state.queue);
    if (state.signatures.queue === signature) { return; }
    state.signatures.queue = signature;
    el.queueList.replaceChildren.apply(el.queueList, state.queue.map(function (item) {
      var pending = item.status === 'pending';
      var actions = pending ? h('div', { className: 'button-row' }, [
        h('button', { type: 'button', className: 'btn primary compact', 'data-copy': item.id, text: t(state.copiedId === item.id ? 'vision_copied' : 'vision_copy') }),
        h('button', { type: 'button', className: 'btn secondary compact', 'data-sent': item.id, text: t('vision_mark_sent') }),
        h('button', { type: 'button', className: 'btn ghost compact', 'data-dismiss': item.id, text: t('vision_dismiss') })
      ]) : h('p', { className: 'vision-muted', text: term('vision_draft_', item.status) });
      var node = h('li', { className: 'vision-draft' + (pending ? '' : ' is-done') }, [
        h('div', { className: 'vision-draft-head' }, [h('strong', { text: item.name || '–' }), labelPill(item.label), h('time', { text: formatTime(item.createdAt) })]),
        h('p', { className: 'vision-draft-message', text: item.message || '' }),
        actions
      ]);
      if (pending) {
        actions.children[0].addEventListener('click', function () { copyDraft(item); });
        actions.children[1].addEventListener('click', function () { markQueue(item, 'sent'); });
        actions.children[2].addEventListener('click', function () { markQueue(item, 'dismiss'); });
      }
      return node;
    }));
  }

  function renderAudit() {
    setText(el.auditIntro, t('vision_audit_intro', { count: state.audit.length }));
    setText(el.btnAuditRefresh, t('vision_refresh'));
    el.auditEmpty.hidden = !state.auditLoaded || state.audit.length > 0;
    setText(el.auditEmpty, t('vision_audit_empty'));
    var signature = state.lang + '|' + JSON.stringify(state.audit);
    if (state.signatures.audit === signature) { return; }
    state.signatures.audit = signature;
    el.auditList.replaceChildren.apply(el.auditList, state.audit.map(function (row) {
      var meta = [row.rule ? term('vision_rule_', row.rule) : '', row.mode ? term('vision_mode_', row.mode) : '']
        .filter(Boolean).join(' · ');
      return h('li', { className: 'vision-audit-row is-' + String(row.event || '').replace(/[^a-z_]/gi, '') }, [
        h('time', { text: formatTime(row.at) }),
        h('div', { className: 'vision-audit-main' }, [
          h('p', null, [
            h('strong', { text: term('vision_event_', row.event) }),
            row.name ? h('span', { className: 'vision-audit-name', text: row.name }) : null,
            row.label ? labelPill(row.label) : null
          ]),
          row.message ? h('p', { className: 'vision-audit-message', text: row.message }) : null,
          detailText(row) || row.operatorAction ? h('p', { className: 'vision-muted', text: [row.operatorAction ? term('vision_draft_', row.operatorAction) : '', detailText(row)].filter(Boolean).join(' · ') }) : null
        ]),
        h('span', { className: 'vision-audit-meta', text: meta })
      ]);
    }));
  }

  function init() {
    var root = document.getElementById('vision-panel');
    if (!root) { return; }
    state.lang = currentLang();
    build(root);
    restoreForm();
    bind();
    state.open = readStore(STORE.open) === '1';
    render();
    loadStatus();
  }

  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', init); }
  else { init(); }
})();
