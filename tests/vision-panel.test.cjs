'use strict';
/* AI 카메라 확인 패널(vision-panel.js) 회귀 테스트. 의존성 없음: vm + 가짜 DOM + 가짜 fetch.
   기대값은 백엔드 계약(/api/vision/*)과 화면 문구를 그대로 적은 리터럴이다. */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const WWWROOT = path.join(__dirname, '../src/ZoomCheck.Backend/wwwroot');
const LOCALES = require(path.join(WWWROOT, 'locales.js'));
const SOURCE = fs.readFileSync(path.join(WWWROOT, 'vision-panel.js'), 'utf8');
const INSTRUMENTED = SOURCE.replace(/\n\}\)\(\);\s*$/, '\n  globalThis.__vision = el;\n})();\n');
const SETUP_KEY = 'zoomcheck.vision.setup.v1';

const PRESETS = [
  { id: 'opencode-zen-jev', readerBaseUrl: 'https://opencode.ai/inference/openai/v1', readerModel: 'mimo-v2.6-flash-free', classifier: 'jev', classifierBaseUrl: 'https://opencode.ai/inference/systemone/v1', classifierModel: 'jev-1.13-free' },
  { id: 'openai-compatible', readerBaseUrl: '', readerModel: '', classifier: 'reader', classifierBaseUrl: '', classifierModel: '' },
  { id: 'ollama-local', readerBaseUrl: 'http://127.0.0.1:11434/v1', readerModel: '', classifier: 'reader', classifierBaseUrl: '', classifierModel: '' }
];
const LABELS = [
  { id: 'present', advisory: false }, { id: 'away', advisory: true }, { id: 'camera_off', advisory: true }, { id: 'unreadable', advisory: false }
];

function statusOff(overrides) {
  return Object.assign({
    running: false, session: null, labels: LABELS, presets: PRESETS, apiKeyConfigured: true, screenCaptureSupported: true,
    policy: { debounceSamples: 2, cooldownMinutes: 10, maxPerParticipant: 3, globalPerMinute: 6, joinGraceSeconds: 120, minConfidence: 0.7 }
  }, overrides || {});
}
function statusRunning(session) {
  return statusOff({
    running: true,
    session: Object.assign({
      id: '9f2c41d7', meetingId: '12345678901', startedAt: '2026-11-27T04:00:00Z', mode: 'dryRun', paused: false,
      source: { kind: 'folder', label: 'C:\\ZoomCheck\\frames' },
      endpoint: { preset: 'opencode-zen-jev', readerHost: 'opencode.ai', readerModel: 'mimo-v2.6-flash-free', classifier: 'jev', classifierHost: 'opencode.ai', classifierModel: 'jev-1.13-free', remote: true },
      sampleIntervalSeconds: 20, nextSampleAt: '2026-11-27T04:01:20Z',
      lastSample: { at: '2026-11-27T04:01:00Z', tiles: 12, matched: 11, unmatched: 1, unreadable: 0, latencyMs: 2140, error: null },
      counts: { wouldSend: 1, queued: 0, sent: 0, suppressed: 2 }, liveAvailable: false,
      participants: [
        { personId: 'p-8', name: '윤태오', label: 'camera_off', confidence: 0.93, streak: 2, advisories: 3, lastAdvisoryAt: null, needsHuman: true },
        { personId: 'p-9', name: '장보미', label: 'away', confidence: 0.88, streak: 1, advisories: 0, lastAdvisoryAt: null, needsHuman: false }
      ]
    }, session || {})
  });
}

/* ---- 가짜 DOM ------------------------------------------------------------------------------ */
class Element {
  constructor(tag, doc) {
    this.tagName = tag.toUpperCase();
    this.ownerDocument = doc;
    this.children = [];
    this.parentNode = null;
    this.attributes = {};
    this.listeners = {};
    this.className = '';
    this.hidden = false;
    this.disabled = false;
    this.checked = false;
    this.scrollTop = 0;
    this._text = '';
    this._value = '';
  }
  get value() {
    if (this.tagName !== 'SELECT') { return this._value; }
    const options = this.children.filter(child => child.tagName === 'OPTION');
    return options.some(option => option.value === this._value) ? this._value : (options[0] ? options[0].value : '');
  }
  set value(next) { this._value = String(next); }
  get id() { return this.attributes.id || ''; }
  get textContent() { return this._text + this.children.map(child => child.textContent).join(''); }
  set textContent(next) { this.children.forEach(child => { child.parentNode = null; }); this.children = []; this._text = String(next); }
  appendChild(child) {
    if (child.parentNode) { child.parentNode.children = child.parentNode.children.filter(node => node !== child); }
    child.parentNode = this;
    this.children.push(child);
    return child;
  }
  get firstChild() { return this.children[0] || null; }
  insertBefore(child, ref) {
    this.appendChild(child);
    if (ref) { this.children.splice(this.children.indexOf(child), 1); this.children.splice(this.children.indexOf(ref), 0, child); }
    return child;
  }
  replaceChildren(...nodes) {
    this.children.forEach(child => { child.parentNode = null; });
    this.children = [];
    this._text = '';
    nodes.forEach(node => this.appendChild(node));
  }
  setAttribute(name, next) {
    this.attributes[name] = String(next);
    if (name === 'disabled') { this.disabled = true; }
  }
  getAttribute(name) { return Object.prototype.hasOwnProperty.call(this.attributes, name) ? this.attributes[name] : null; }
  removeAttribute(name) { delete this.attributes[name]; if (name === 'disabled') { this.disabled = false; } }
  addEventListener(type, listener) { (this.listeners[type] = this.listeners[type] || []).push(listener); }
  dispatch(type, extra) {
    const event = Object.assign({ type, target: this, preventDefault() { event.defaultPrevented = true; } }, extra || {});
    (this.listeners[type] || []).slice().forEach(listener => listener.call(this, event));
    return event;
  }
  click() { if (!this.disabled) { this.dispatch('click'); } }
  focus() { this.ownerDocument.activeElement = this; }
  matches(selector) {
    let match = /^\.([\w-]+)$/.exec(selector);
    if (match) { return this.className.split(/\s+/).includes(match[1]); }
    match = /^\[([\w-]+)(?:="([^"]*)")?\]$/.exec(selector);
    if (match) { return match[2] === undefined ? this.getAttribute(match[1]) !== null : this.getAttribute(match[1]) === match[2]; }
    return this.tagName === selector.toUpperCase();
  }
  descendants() { return this.children.flatMap(child => [child, ...child.descendants()]); }
  querySelectorAll(selector) { return this.descendants().filter(node => node.matches(selector)); }
  querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
}

function shown(node) {
  for (let current = node; current; current = current.parentNode) { if (current.hidden) { return false; } }
  return true;
}
function visibleText(node) {
  if (node.hidden) { return ''; }
  return node._text + node.children.map(visibleText).join('');
}

function harness(options) {
  const opts = Object.assign({ lang: 'ko', meeting: '12345678901', storage: new Map(), clipboardFails: false }, options || {});
  const listeners = {};
  const document = {
    readyState: 'complete', hidden: false, activeElement: null,
    createElement: tag => new Element(tag, document),
    getElementById: id => [body, ...body.descendants()].find(node => node.id === id) || null,
    querySelector: selector => body.querySelector(selector),
    addEventListener: (type, listener) => { (listeners[type] = listeners[type] || []).push(listener); },
    dispatch: type => (listeners[type] || []).forEach(listener => listener({ type }))
  };
  const documentElement = new Element('html', document);
  documentElement.lang = opts.lang;
  document.documentElement = documentElement;
  const body = new Element('body', document);
  const strip = body.appendChild(new Element('div', document));
  strip.className = 'connection-strip';
  const meeting = body.appendChild(new Element('input', document));
  meeting.setAttribute('id', 'meeting-id');
  meeting.value = opts.meeting;
  const root = body.appendChild(new Element('section', document));
  root.setAttribute('id', 'vision-panel');
  root.hidden = true;

  const observers = [];
  class MutationObserver {
    constructor(callback) { this.callback = callback; }
    observe(target, init) { observers.push({ target, init, callback: this.callback }); }
  }

  const requests = [];
  const intervals = new Map();
  const timeouts = new Map();
  let timerId = 0;
  const clipboardWrites = [];
  const context = {
    document, MutationObserver, console,
    localStorage: {
      getItem: key => (opts.storage.has(key) ? opts.storage.get(key) : null),
      setItem: (key, next) => { opts.storage.set(key, String(next)); }
    },
    navigator: {
      clipboard: {
        writeText: text => {
          clipboardWrites.push(text);
          return opts.clipboardFails ? Promise.reject(new Error('denied')) : Promise.resolve();
        }
      }
    },
    fetch: (url, init) => new Promise((resolve, reject) => {
      requests.push({ url, method: init.method, body: init.body === undefined ? undefined : JSON.parse(init.body), resolve, reject });
    }),
    setInterval: (callback, ms) => { intervals.set(++timerId, { callback, ms }); return timerId; },
    clearInterval: id => { intervals.delete(id); },
    setTimeout: (callback, ms) => { timeouts.set(++timerId, { callback, ms }); return timerId; },
    clearTimeout: id => { timeouts.delete(id); },
    ZOOMCHECK_LOCALES: LOCALES
  };
  context.window = context;
  vm.createContext(context);
  vm.runInContext(INSTRUMENTED, context, { filename: 'vision-panel.js' });

  const h = {
    v: context.__vision, document, root, strip, meeting, requests, intervals, timeouts, clipboardWrites, storage: opts.storage,
    take(method, url) {
      const index = requests.findIndex(request => request.method === method && request.url === url);
      assert.ok(index >= 0, `expected ${method} ${url}; pending: ${requests.map(r => `${r.method} ${r.url}`).join(', ') || 'none'}`);
      return requests.splice(index, 1)[0];
    },
    async respond(request, payload, status) {
      const code = status || 200;
      request.resolve({ ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(payload) });
      await drain();
    },
    async problem(request, status, code) {
      await h.respond(request, { type: 'about:blank', title: code, status, code }, status);
    },
    async networkFailure(request) { request.reject(new TypeError('Failed to fetch')); await drain(); },
    tick() { [...intervals.values()].forEach(timer => timer.callback()); },
    setLang(lang) {
      documentElement.lang = lang;
      observers.forEach(observer => observer.callback([{ type: 'attributes', attributeName: 'lang' }]));
    },
    setHidden(hidden) { document.hidden = hidden; document.dispatch('visibilitychange'); }
  };
  return h;
}

async function drain() { for (let i = 0; i < 8; i += 1) { await new Promise(resolve => setImmediate(resolve)); } }
async function booted(status, options) {
  const h = harness(options);
  await h.respond(h.take('GET', '/api/vision/status'), status || statusOff());
  return h;
}
function type(input, text) { input.value = text; input.dispatch('input'); }
function tick(box, on) { box.checked = on !== false; box.dispatch('change'); }
function choose(radio, group) { group.forEach(item => { item.checked = item === radio; }); radio.dispatch('change'); }
function select(input, next) { input.value = next; input.dispatch('change'); }
function problems(h) { return shown(h.v.problemsBlock) ? h.v.problems.children.map(item => item.textContent) : []; }
function modeRadio(h, mode) { return h.v.modeRadios.find(radio => radio.value === mode); }
function modeButton(h, mode) { return h.v.modeButtons.find(button => button.getAttribute('data-mode') === mode); }
function openSetup(h) { h.v.strip.click(); h.v.btnSetup.click(); }

/* ---- 설정 검증 ------------------------------------------------------------------------------ */
test('off state offers one line and a set-up action; the strip button opens and closes the panel', async () => {
  const h = await booted();
  assert.equal(h.root.hidden, true);
  assert.equal(h.v.strip.parentNode, h.strip);
  assert.equal(h.v.stripState.textContent, '꺼짐');
  h.v.strip.click();
  assert.equal(h.root.hidden, false);
  assert.equal(h.v.strip.getAttribute('aria-expanded'), 'true');
  assert.equal(visibleText(h.v.viewStatus), 'AI 카메라 확인이 꺼져 있어요. 필요한 회의에서만 켜는 선택 기능이에요.설정하기');
  h.v.btnClose.click();
  assert.equal(h.root.hidden, true);
  assert.equal(h.document.activeElement, h.v.strip);
});

test('start stays disabled until participants were told, and asks for the outside-server acknowledgment only for non-loopback hosts', async () => {
  const h = await booted();
  openSetup(h);
  type(h.v.folderPath, 'C:\\ZoomCheck\\frames');
  assert.equal(h.v.preset.value, 'opencode-zen-jev');
  assert.equal(h.v.btnStart.disabled, true);
  assert.deepEqual(problems(h), ['참가자 안내 여부에 체크해 주세요', '외부 서버 전송에 체크해 주세요']);
  assert.equal(shown(h.v.remoteAckField), true);
  assert.equal(h.v.destination.textContent, '화면 이미지를 이 PC 밖의 서버로 보내요: opencode.ai');

  tick(h.v.notice);
  assert.equal(h.v.btnStart.disabled, true);
  tick(h.v.remoteAck);
  assert.equal(h.v.btnStart.disabled, false);
  assert.deepEqual(problems(h), []);

  select(h.v.preset, 'ollama-local');
  type(h.v.readerModel, 'qwen2.5vl:7b');
  tick(h.v.remoteAck, false);
  assert.equal(shown(h.v.remoteAckField), false);
  assert.equal(h.v.btnStart.disabled, false);
  assert.equal(h.v.destination.textContent, '화면 이미지는 이 PC 안(127.0.0.1)에서만 처리돼요.');

  const cases = [
    ['http://localhost:11434/v1', false], ['http://[::1]:11434/v1', false], ['HTTP://LOCALHOST/v1', false],
    ['http://127.0.0.2:11434/v1', true], ['http://localhost.example.com/v1', true], ['https://10.0.0.5/v1', true]
  ];
  for (const [url, remote] of cases) {
    type(h.v.readerUrl, url);
    assert.equal(shown(h.v.remoteAckField), remote, url);
    assert.equal(h.v.btnStart.disabled, remote, url);
  }

  type(h.v.readerUrl, 'http://127.0.0.1:11434/v1');
  type(h.v.classifierUrl, 'https://classifier.example.org/v1');
  assert.equal(shown(h.v.remoteAckField), false, 'classifier URL is ignored while the reader model decides');
  select(h.v.classifier, 'jev');
  type(h.v.classifierModel, 'jev-1.13-free');
  assert.equal(shown(h.v.remoteAckField), true, 'a remote Jev host needs the acknowledgment');
  assert.deepEqual(problems(h), ['외부 서버 전송에 체크해 주세요']);
});

test('live mode needs its own confirmation, and meeting ID, source, model and interval are required', async () => {
  const h = await booted();
  openSetup(h);
  select(h.v.preset, 'ollama-local');
  type(h.v.readerModel, 'qwen2.5vl:7b');
  tick(h.v.notice);
  assert.equal(shown(h.v.liveConfirmField), false);
  assert.deepEqual(problems(h), ['폴더 경로를 입력해 주세요']);
  type(h.v.folderPath, 'D:\\frames');
  assert.equal(h.v.btnStart.disabled, false);

  choose(modeRadio(h, 'live'), h.v.modeRadios);
  assert.equal(shown(h.v.liveConfirmField), true);
  assert.equal(h.v.btnStart.disabled, true);
  assert.deepEqual(problems(h), ['실시간 전송 확인에 체크해 주세요']);
  tick(h.v.liveConfirm);
  assert.equal(h.v.btnStart.disabled, false);

  for (const [text, ok] of [['4', false], ['5', true], ['600', true], ['601', false], ['20.5', false], ['', false]]) {
    type(h.v.interval, text);
    assert.equal(h.v.btnStart.disabled, !ok, `interval ${JSON.stringify(text)}`);
  }
  type(h.v.interval, '20');

  h.meeting.value = '';
  h.meeting.dispatch('input');
  assert.deepEqual(problems(h), ['상단에 회의 ID를 입력해 주세요']);
  h.meeting.value = '123 4567 8901';
  h.meeting.dispatch('input');

  type(h.v.readerModel, '');
  assert.deepEqual(problems(h), ['판독 모델 주소와 이름을 입력해 주세요']);
});

test('screen region is offered only when the backend supports it', async () => {
  const unsupported = await booted(statusOff({ screenCaptureSupported: false }));
  openSetup(unsupported);
  assert.equal(unsupported.v.sourceScreen.disabled, true);
  assert.equal(unsupported.v.sourceScreenDesc.textContent, '이 PC에서는 쓸 수 없어요');

  const supported = await booted();
  openSetup(supported);
  assert.equal(supported.v.sourceScreen.disabled, false);
  choose(supported.v.sourceScreen, [supported.v.sourceFolder, supported.v.sourceScreen]);
  assert.equal(shown(supported.v.regionField), true);
  assert.equal(shown(supported.v.folderField), false);
  assert.ok(!problems(supported).includes('화면 영역의 X, Y, 너비, 높이를 모두 입력하거나 모두 비워 주세요'), 'empty region = whole main screen');
  type(supported.v.regionX, '0');
  assert.ok(problems(supported).includes('화면 영역의 X, Y, 너비, 높이를 모두 입력하거나 모두 비워 주세요'));
});

test('an empty screen region posts the whole main screen', async () => {
  const h = await booted(statusOff(), { meeting: '123 4567 8901' });
  openSetup(h);
  choose(h.v.sourceScreen, [h.v.sourceFolder, h.v.sourceScreen]);
  select(h.v.preset, 'ollama-local');
  type(h.v.readerModel, 'qwen2.5vl:7b');
  tick(h.v.notice);
  h.v.btnPreview.click();
  assert.deepEqual(h.take('POST', '/api/vision/preview').body, { kind: 'screen' });
  h.v.btnStart.click();
  assert.deepEqual(h.take('POST', '/api/vision/session').body.source, { kind: 'screen' });
});

/* ---- 요청 본문 ------------------------------------------------------------------------------ */
test('start posts the contract body for a remote Jev setup and switches to the running view', async () => {
  const h = await booted();
  openSetup(h);
  type(h.v.folderPath, 'C:\\ZoomCheck\\frames');
  tick(h.v.notice);
  tick(h.v.remoteAck);
  h.v.btnStart.focus();
  h.v.btnStart.click();
  assert.equal(h.v.btnStart.textContent, '시작하는 중…');
  assert.equal(h.root.getAttribute('aria-busy'), 'true');
  assert.equal(h.document.activeElement, h.v.btnStart, 'the busy button keeps keyboard focus');
  h.v.btnStart.click();
  assert.equal(h.requests.filter(r => r.method === 'POST').length, 1, 'a second click while busy sends nothing');
  const request = h.take('POST', '/api/vision/session');
  assert.deepEqual(request.body, {
    meetingId: '12345678901',
    participantsNotified: true,
    source: { kind: 'folder', folderPath: 'C:\\ZoomCheck\\frames' },
    endpoint: {
      preset: 'opencode-zen-jev', readerBaseUrl: 'https://opencode.ai/inference/openai/v1', readerModel: 'mimo-v2.6-flash-free',
      classifier: 'jev', classifierBaseUrl: 'https://opencode.ai/inference/systemone/v1', classifierModel: 'jev-1.13-free'
    },
    remoteEndpointAcknowledged: true,
    mode: 'dryRun',
    liveBroadcastConfirmed: false,
    sampleIntervalSeconds: 20
  });
  await h.respond(request, statusRunning());
  assert.equal(shown(h.v.runBlock), true);
  assert.equal(shown(h.v.setupBlock), false);
  assert.equal(h.document.activeElement, h.v.title, 'focus moves to the panel heading once running');
  assert.equal(h.v.estimateNote.textContent, 'AI가 추정한 결과예요. 출석 기록은 바뀌지 않아요.');
  assert.equal(h.v.stripState.textContent, '시험 운영');
  assert.equal(h.v.notice.checked, false, 'the notice box is asked again for the next session');
  assert.equal(h.v.remoteAck.checked, false);
});

test('start posts a screen region with a local reader in live mode', async () => {
  const h = await booted(statusOff(), { meeting: '123 4567 8901' });
  openSetup(h);
  choose(h.v.sourceScreen, [h.v.sourceFolder, h.v.sourceScreen]);
  type(h.v.regionX, '0');
  type(h.v.regionY, '40');
  type(h.v.regionW, '1280');
  type(h.v.regionH, '720');
  select(h.v.preset, 'ollama-local');
  type(h.v.readerModel, 'qwen2.5vl:7b');
  type(h.v.classifierUrl, 'https://ignored.example/v1');
  choose(modeRadio(h, 'live'), h.v.modeRadios);
  tick(h.v.liveConfirm);
  tick(h.v.notice);
  type(h.v.interval, '45');
  h.v.btnStart.click();
  assert.deepEqual(h.take('POST', '/api/vision/session').body, {
    meetingId: '12345678901',
    participantsNotified: true,
    source: { kind: 'screen', x: 0, y: 40, width: 1280, height: 720 },
    endpoint: { preset: 'ollama-local', readerBaseUrl: 'http://127.0.0.1:11434/v1', readerModel: 'qwen2.5vl:7b', classifier: 'reader', classifierBaseUrl: '', classifierModel: '' },
    remoteEndpointAcknowledged: false,
    mode: 'live',
    liveBroadcastConfirmed: true,
    sampleIntervalSeconds: 45
  });
});

test('preview posts the source, shows the image in place and never stores it', async () => {
  const h = await booted();
  openSetup(h);
  assert.equal(h.v.btnPreview.disabled, true);
  type(h.v.folderPath, 'C:\\ZoomCheck\\frames');
  h.v.btnPreview.click();
  assert.equal(h.v.btnPreview.textContent, '불러오는 중…');
  const request = h.take('POST', '/api/vision/preview');
  assert.deepEqual(request.body, { kind: 'folder', folderPath: 'C:\\ZoomCheck\\frames' });
  await h.respond(request, { imageDataUrl: 'data:image/png;base64,iVBORw0KGgo=', width: 960, height: 540, label: 'frame-02.png' });
  assert.equal(shown(h.v.previewFigure), true);
  assert.equal(h.v.previewImage.getAttribute('src'), 'data:image/png;base64,iVBORw0KGgo=');
  assert.equal(h.v.previewCaption.textContent, 'frame-02.png · 미리보기는 저장하지 않아요');
  for (const value of h.storage.values()) { assert.ok(!value.includes('base64'), 'preview image must not be stored'); }
  type(h.v.folderPath, 'C:\\other');
  assert.equal(shown(h.v.previewFigure), false, 'a changed source drops the old preview');
});

test('non-secret setup fields are remembered; consent, live confirmation and keys are not', async () => {
  const storage = new Map();
  const first = await booted(statusOff({ apiKeyConfigured: false }), { storage });
  openSetup(first);
  type(first.v.folderPath, 'C:\\ZoomCheck\\frames');
  choose(modeRadio(first, 'queue'), first.v.modeRadios);
  tick(first.v.notice);
  tick(first.v.remoteAck);
  type(first.v.interval, '30');
  assert.equal(first.v.keyStatus.textContent, 'API 키 없음. 무료 모델이나 이 PC의 모델은 키 없이 쓸 수 있어요.');
  assert.ok(visibleText(first.v.keyLine).includes('ZOOMCHECK_Vision__ApiKey'));
  assert.equal(first.root.querySelectorAll('input').filter(input => input.getAttribute('type') === 'password').length, 0);

  const saved = JSON.parse(storage.get(SETUP_KEY));
  assert.equal(saved.folderPath, 'C:\\ZoomCheck\\frames');
  assert.equal(saved.mode, 'queue');
  assert.equal(saved.interval, '30');
  for (const key of Object.keys(saved)) { assert.ok(!/notif|ack|confirm|key|secret|token/i.test(key), `stored field ${key}`); }

  const second = await booted(statusOff(), { storage });
  openSetup(second);
  assert.equal(second.v.folderPath.value, 'C:\\ZoomCheck\\frames');
  assert.equal(modeRadio(second, 'queue').checked, true);
  assert.equal(second.v.interval.value, '30');
  assert.equal(second.v.preset.value, 'opencode-zen-jev');
  assert.equal(second.v.notice.checked, false);
  assert.equal(second.v.remoteAck.checked, false);
  assert.equal(second.v.keyStatus.textContent, 'API 키 설정됨.');
});

test('running controls send PATCH, sample and DELETE bodies from the contract; live needs an inline confirmation', async () => {
  const h = await booted(statusRunning());
  h.v.strip.click();
  assert.equal(visibleText(h.v.sampleLine), `마지막 확인 ${clock('2026-11-27T04:01:00Z')} · 다음 확인 ${clock('2026-11-27T04:01:20Z')}`);
  assert.deepEqual(h.v.facts.children.map(fact => fact.textContent), ['타일12', '명단 일치11', '명단에 없음1', '판독 불가0', '처리 시간2.1초']);
  assert.deepEqual(h.v.counts.children.map(fact => fact.textContent), ['보냈을 안내1', '대기열에 넣음0', '보낸 안내0', '보류한 안내2']);
  const rows = h.v.peopleTable.querySelectorAll('tr').slice(1).map(row => row.children.map(cell => cell.textContent));
  assert.deepEqual(rows, [['윤태오직접 확인', '카메라 꺼짐', '93%', '3'], ['장보미', '화면에 없음', '88%', '0']]);

  modeButton(h, 'queue').click();
  const toQueue = h.take('PATCH', '/api/vision/session');
  assert.deepEqual(toQueue.body, { mode: 'queue' });
  await h.respond(toQueue, statusRunning({ mode: 'queue' }));
  assert.equal(modeButton(h, 'queue').getAttribute('aria-pressed'), 'true');

  modeButton(h, 'live').click();
  assert.equal(h.requests.filter(r => r.method === 'PATCH').length, 0, 'live is not sent before the confirmation');
  assert.equal(shown(h.v.liveSwitchBlock), true);
  assert.equal(h.v.btnLiveSwitch.disabled, true);
  tick(h.v.liveSwitchConfirm);
  assert.equal(h.v.btnLiveSwitch.disabled, false);
  h.v.btnLiveSwitch.click();
  const toLive = h.take('PATCH', '/api/vision/session');
  assert.deepEqual(toLive.body, { mode: 'live', liveBroadcastConfirmed: true });
  await h.respond(toLive, statusRunning({ mode: 'live', liveAvailable: false }));
  assert.equal(shown(h.v.liveSwitchBlock), false);
  assert.equal(h.document.activeElement, modeButton(h, 'live'));
  assert.equal(visibleText(h.v.warning), 'Zoom 앱(Companion)이 연결되지 않아 실시간 메시지를 보낼 수 없어요. 보내지 못한 메시지는 기록에 남아요.');

  h.v.btnPause.click();
  const pause = h.take('PATCH', '/api/vision/session');
  assert.deepEqual(pause.body, { paused: true });
  await h.respond(pause, statusRunning({ mode: 'live', paused: true }));
  assert.equal(h.v.btnPause.textContent, '다시 시작');
  assert.equal(h.v.btnSample.disabled, true);
  assert.equal(h.v.stripState.textContent, '일시정지');
  h.v.btnPause.click();
  const resume = h.take('PATCH', '/api/vision/session');
  assert.deepEqual(resume.body, { paused: false });
  await h.respond(resume, statusRunning({ mode: 'live' }));

  h.v.btnSample.click();
  const sample = h.take('POST', '/api/vision/session/sample');
  assert.equal(sample.body, undefined);
  await h.respond(sample, statusRunning({ mode: 'live' }));

  h.v.btnStop.click();
  const stop = h.take('DELETE', '/api/vision/session');
  assert.equal(stop.body, undefined);
  await h.respond(stop, statusOff());
  assert.equal(shown(h.v.offBlock), true);
  assert.equal(h.document.activeElement, h.v.btnSetup);
  assert.equal(h.v.stripState.textContent, '꺼짐');
});

/* ---- 폴링 ---------------------------------------------------------------------------------- */
test('status is polled every 3 s while running, queue and audit only while their view is open, and polling stops on stop or hidden page', async () => {
  const off = await booted();
  assert.equal(off.intervals.size, 0, 'no polling while off');

  const h = await booted(statusRunning());
  assert.deepEqual([...h.intervals.values()].map(timer => timer.ms), [3000]);
  h.tick();
  await h.respond(h.take('GET', '/api/vision/status'), statusRunning());
  assert.equal(h.requests.length, 0);

  h.v.strip.click();
  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'queue').click();
  await h.respond(h.take('GET', '/api/vision/queue'), { items: [] });
  h.tick();
  assert.deepEqual(h.requests.map(r => `${r.method} ${r.url}`).sort(), ['GET /api/vision/queue', 'GET /api/vision/status']);
  await h.respond(h.take('GET', '/api/vision/status'), statusRunning());
  await h.respond(h.take('GET', '/api/vision/queue'), { items: [] });

  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'audit').click();
  await h.respond(h.take('GET', '/api/vision/audit?limit=100'), { items: [] });
  h.tick();
  assert.deepEqual(h.requests.map(r => `${r.method} ${r.url}`).sort(), ['GET /api/vision/audit?limit=100', 'GET /api/vision/status']);
  await h.respond(h.take('GET', '/api/vision/status'), statusRunning());
  await h.respond(h.take('GET', '/api/vision/audit?limit=100'), { items: [] });

  h.setHidden(true);
  assert.equal(h.intervals.size, 0, 'hidden page stops polling');
  h.setHidden(false);
  assert.equal(h.intervals.size, 1);
  assert.deepEqual(h.requests.map(r => `${r.method} ${r.url}`).sort(), ['GET /api/vision/audit?limit=100', 'GET /api/vision/status'], 'visible again polls at once');
  await h.respond(h.take('GET', '/api/vision/status'), statusRunning());
  await h.respond(h.take('GET', '/api/vision/audit?limit=100'), { items: [] });

  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'status').click();
  h.v.btnStop.click();
  await h.respond(h.take('DELETE', '/api/vision/session'), statusOff());
  assert.equal(h.intervals.size, 0, 'stop ends polling');
  h.tick();
  assert.equal(h.requests.length, 0);
});

test('polling stops when the backend reports the session ended elsewhere', async () => {
  const h = await booted(statusRunning());
  h.tick();
  await h.respond(h.take('GET', '/api/vision/status'), statusOff());
  assert.equal(h.intervals.size, 0);
});

/* ---- 대기열 -------------------------------------------------------------------------------- */
const DRAFTS = [
  { id: 'q-2', createdAt: '2026-11-27T04:02:00Z', personId: 'p-9', name: '장보미', label: 'away', message: '장보미님, 화면에 보이지 않아요. 자리에 돌아오시면 카메라 앞에 앉아 주세요.', status: 'pending' },
  { id: 'q-1', createdAt: '2026-11-27T04:01:00Z', personId: 'p-8', name: '윤태오', label: 'camera_off', message: '윤태오님, 카메라가 꺼져 있어요. 출석 확인을 위해 카메라를 켜 주세요.', status: 'pending' },
  { id: 'q-0', createdAt: '2026-11-27T04:00:00Z', personId: 'p-8', name: '윤태오', label: 'camera_off', message: '이전 문구', status: 'sent' }
];

test('queue drafts can be copied, marked sent and dismissed through the contract endpoints', async () => {
  const h = await booted(statusRunning({ mode: 'queue', counts: { wouldSend: 0, queued: 3, sent: 1, suppressed: 0 } }));
  await h.respond(h.take('GET', '/api/vision/queue'), { items: DRAFTS });
  assert.equal(h.v.queueCount.textContent, '2', 'tab shows the pending count');

  h.v.strip.click();
  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'queue').click();
  await h.respond(h.take('GET', '/api/vision/queue'), { items: DRAFTS });
  const items = () => h.v.queueList.children;
  assert.equal(items().length, 3);
  assert.equal(items()[2].querySelector('[data-copy]'), null, 'handled drafts have no actions');
  assert.equal(visibleText(items()[2]).endsWith('보냄'), true);

  items()[1].querySelector('[data-copy]').click();
  await drain();
  assert.deepEqual(h.clipboardWrites, ['윤태오님, 카메라가 꺼져 있어요. 출석 확인을 위해 카메라를 켜 주세요.']);
  assert.equal(items()[1].querySelector('[data-copy]').textContent, '복사됨');

  items()[0].querySelector('[data-sent]').click();
  const sent = h.take('POST', '/api/vision/queue/q-2/sent');
  assert.equal(sent.body, undefined);
  await h.respond(sent, Object.assign({}, DRAFTS[0], { status: 'sent' }));
  assert.equal(items()[0].querySelector('[data-copy]'), null);
  assert.equal(h.v.queueCount.textContent, '1');

  items()[1].querySelector('[data-dismiss]').click();
  const dismiss = h.take('POST', '/api/vision/queue/q-1/dismiss');
  await h.problem(dismiss, 404, 'not_found');
  assert.equal(visibleText(h.v.message), '이 문구를 찾지 못했어요. 목록을 다시 불러왔어요.');
  h.take('GET', '/api/vision/queue');
});

test('a failed clipboard write explains how to copy by hand', async () => {
  const h = await booted(statusRunning({ mode: 'queue', counts: { wouldSend: 0, queued: 1, sent: 0, suppressed: 0 } }), { clipboardFails: true });
  await h.respond(h.take('GET', '/api/vision/queue'), { items: DRAFTS.slice(1, 2) });
  h.v.strip.click();
  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'queue').click();
  await h.respond(h.take('GET', '/api/vision/queue'), { items: DRAFTS.slice(1, 2) });
  h.v.queueList.children[0].querySelector('[data-copy]').click();
  await drain();
  assert.equal(visibleText(h.v.message), '복사하지 못했어요. 문구를 직접 선택해서 복사해 주세요.');
});

/* ---- 기록 ---------------------------------------------------------------------------------- */
test('audit rows show time, event, name, label, rule, mode and message; unknown ids are shown verbatim', async () => {
  const h = await booted(statusRunning());
  h.v.strip.click();
  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'audit').click();
  await h.respond(h.take('GET', '/api/vision/audit?limit=100'), {
    items: [
      { id: 3, at: '2026-11-27T04:03:00Z', event: 'calibrated', name: null, label: null, rule: null, mode: null, message: null, operatorAction: null, detail: null },
      { id: 2, at: '2026-11-27T04:02:00Z', event: 'decision', name: '윤태오', label: 'camera_off', rule: 'cooldown', mode: 'queue', message: null, operatorAction: null, detail: null },
      { id: 1, at: '2026-11-27T04:01:00Z', event: 'error', name: '장보미', label: 'away', rule: 'advisory', mode: 'live', message: '자리를 비우신 분은 돌아오시면 카메라 앞에 앉아 주세요.', operatorAction: null, detail: 'send_failed' }
    ]
  });
  const rows = h.v.auditList.children.map(row => visibleText(row));
  assert.deepEqual(rows, [
    `${clock('2026-11-27T04:03:00Z')}calibrated`,
    `${clock('2026-11-27T04:02:00Z')}판정윤태오카메라 꺼짐재안내 대기 · 문구 대기열`,
    `${clock('2026-11-27T04:01:00Z')}오류장보미화면에 없음자리를 비우신 분은 돌아오시면 카메라 앞에 앉아 주세요.send_failed안내 대상 · 실시간 전송`
  ]);
  assert.equal(h.v.auditIntro.textContent, '최근 기록 3건');
  h.v.btnAuditRefresh.click();
  h.take('GET', '/api/vision/audit?limit=100');
});

test('audit details from the backend are shown as sentences in the dashboard language', async () => {
  const h = await booted(statusRunning());
  h.v.strip.click();
  h.v.tabs.find(tab => tab.getAttribute('data-view') === 'audit').click();
  const row = (id, event, detail, extra) => Object.assign({ id, at: '2026-11-27T04:00:00Z', event, name: null, label: null, rule: null, mode: null, message: null, operatorAction: null, detail }, extra || {});
  await h.respond(h.take('GET', '/api/vision/audit?limit=100'), {
    items: [
      row(7, 'operator_action', 'q-2', { operatorAction: 'sent' }),
      row(6, 'decision', 'broadcast_failed: Zoom App is not connected'),
      row(5, 'decision', 'queued'),
      row(4, 'decision', 'streak=1'),
      row(3, 'sample', 'error: reader returned HTTP 429'),
      row(2, 'sample', 'tiles=12 matched=11 unmatched=1 unreadable=0 latency_ms=5773'),
      row(1, 'session_started', 'notice=confirmed; remote_ack=yes; source_kind=screen; source=0,0 · 1920×1080; reader=opencode.ai mimo-v2.6-flash-free; classifier=opencode.ai jev-1.13-free; interval_s=20')
    ]
  });
  const details = () => h.v.auditList.children.map(item => visibleText(item.querySelector('.vision-muted') || { textContent: '' }));
  assert.deepEqual(details(), [
    '보냄',
    '보내기 실패: Zoom App is not connected',
    '대기열에 넣음',
    '연속 1번째',
    '실패: 판독 모델 서버가 HTTP 429 오류를 돌려줬어요',
    '타일 12 · 명단 일치 11 · 명단에 없음 1 · 판독 불가 0 · 5.8초',
    '참가자 안내 확인함 · 외부 서버 전송 동의함 · 화면 영역 0,0 · 1920×1080 · 판독 opencode.ai mimo-v2.6-flash-free · 판정 opencode.ai jev-1.13-free · 20초마다'
  ]);
  h.setLang('en');
  assert.equal(details()[5], 'Tiles 12 · matched 11 · not on roster 1 · unreadable 0 · 5.8 s');
  assert.equal(details()[4], 'Failed: The reader model returned HTTP 429');
});

test('a settings problem is shown while off and start errors map to it', async () => {
  const h = await booted(statusOff({ settingsError: 'C:\\Users\\me\\vision.json: unexpected end' }));
  h.v.strip.click();
  assert.equal(visibleText(h.v.settingsText), '설정 문제: C:\\Users\\me\\vision.json: unexpected end');
  const fine = await booted(statusOff());
  fine.v.strip.click();
  assert.equal(fine.v.settingsText.hidden, true);
});

test('an unknown label id from the backend is rendered verbatim', async () => {
  const h = await booted(statusRunning({ participants: [{ personId: 'p-1', name: '김예린', label: 'blurred', confidence: 0.8, streak: 1, advisories: 0, lastAdvisoryAt: null, needsHuman: false }] }));
  const cells = h.v.peopleTable.querySelectorAll('td');
  assert.equal(cells[0].textContent, 'blurred');
});

/* ---- 오류 문구 ------------------------------------------------------------------------------ */
const ERROR_TEXT = {
  ko: {
    notice_required: '참가자에게 AI 카메라 확인을 알렸는지 체크해 주세요.',
    remote_ack_required: '화면 이미지를 외부 서버로 보내는 것에 체크해 주세요.',
    live_confirm_required: '실시간 전송은 따로 확인해야 켤 수 있어요.',
    invalid_source: '화면을 가져올 곳을 찾지 못했어요. 폴더 경로나 영역을 확인해 주세요.',
    invalid_endpoint: '모델 주소나 이름이 올바르지 않아요.',
    screen_unsupported: '이 PC에서는 화면 영역을 쓸 수 없어요. 폴더를 선택해 주세요.',
    roster_required: '먼저 참가자 명단을 올려 주세요.',
    already_running: '이미 실행 중이에요. 최신 상태를 불러왔어요.',
    not_running: 'AI 카메라 확인이 꺼져 있어요. 최신 상태를 불러왔어요.',
    paused: '일시정지 중에는 지금 확인을 쓸 수 없어요.',
    not_found: '이 문구를 찾지 못했어요. 목록을 다시 불러왔어요.'
  },
  en: {
    notice_required: 'Confirm that participants were told about AI camera checks.',
    remote_ack_required: 'Confirm that images may be sent to an outside server.',
    live_confirm_required: 'Live broadcast needs its own confirmation.',
    invalid_source: 'Couldn\'t use that image source. Check the folder path or region.',
    invalid_endpoint: 'A model base URL or name is not valid.',
    screen_unsupported: 'Screen regions are not available on this PC. Choose a folder.',
    roster_required: 'Upload a participant roster first.',
    already_running: 'Already running. Loaded the latest status.',
    not_running: 'Vision assist is off. Loaded the latest status.',
    paused: 'Check now is not available while paused.',
    not_found: 'Couldn\'t find that draft. The list was reloaded.'
  },
  es: {
    notice_required: 'Confirma que avisaste a los participantes de la revisión de cámaras con IA.',
    remote_ack_required: 'Confirma que las imágenes pueden enviarse a un servidor externo.',
    live_confirm_required: 'El envío en vivo necesita su propia confirmación.',
    invalid_source: 'No se pudo usar ese origen de imagen. Revisa la ruta o la región.',
    invalid_endpoint: 'Una URL base o un nombre de modelo no es válido.',
    screen_unsupported: 'Las regiones de pantalla no están disponibles en este PC. Elige una carpeta.',
    roster_required: 'Sube primero la lista de participantes.',
    already_running: 'Ya está en marcha. Se cargó el estado actual.',
    not_running: 'El asistente visual está apagado. Se cargó el estado actual.',
    paused: 'Revisar ahora no está disponible en pausa.',
    not_found: 'No se encontró ese borrador. Se recargó la lista.'
  }
};
const FALLBACK_TEXT = {
  ko: ['백엔드에 연결하지 못했어요. ZoomCheck가 실행 중인지 확인해 주세요.', '요청을 처리하지 못했어요 (teapot).'],
  en: ['Couldn\'t reach the backend. Check that ZoomCheck is running.', 'Couldn\'t complete the request (teapot).'],
  es: ['No se pudo conectar con el backend. Comprueba que ZoomCheck esté en marcha.', 'No se pudo completar la solicitud (teapot).']
};

for (const lang of ['ko', 'en', 'es']) {
  test(`every contract error code maps to a ${lang} message`, async () => {
    const h = await booted(statusOff(), { lang });
    openSetup(h);
    select(h.v.preset, 'ollama-local');
    type(h.v.readerModel, 'qwen2.5vl:7b');
    type(h.v.folderPath, 'C:\\frames');
    tick(h.v.notice);
    for (const [code, text] of Object.entries(ERROR_TEXT[lang])) {
      h.v.btnStart.click();
      const status = ['already_running', 'not_running', 'paused'].includes(code) ? 409 : code === 'not_found' ? 404 : 400;
      await h.problem(h.take('POST', '/api/vision/session'), status, code);
      assert.equal(visibleText(h.v.message), text, code);
      /* 409·404 뒤에 패널이 다시 읽는 status/queue 요청은 꺼진 상태로 답한다. */
      for (const reload of h.requests.splice(0)) { await h.respond(reload, reload.url.endsWith('/queue') ? { items: [] } : statusOff()); }
    }
    h.v.btnStart.click();
    await h.networkFailure(h.take('POST', '/api/vision/session'));
    assert.equal(visibleText(h.v.message), FALLBACK_TEXT[lang][0]);
    h.v.btnStart.click();
    await h.problem(h.take('POST', '/api/vision/session'), 418, 'teapot');
    assert.equal(visibleText(h.v.message), FALLBACK_TEXT[lang][1]);
  });
}

test('a status load failure shows a retry instead of the setup action', async () => {
  const h = harness();
  await h.networkFailure(h.take('GET', '/api/vision/status'));
  h.v.strip.click();
  assert.equal(shown(h.v.unavailableBlock), true);
  assert.equal(shown(h.v.offBlock), false);
  assert.equal(h.v.stripState.textContent, '확인 불가');
  h.v.btnRetry.click();
  await h.respond(h.take('GET', '/api/vision/status'), statusOff());
  assert.equal(shown(h.v.offBlock), true);
});

test('switching the dashboard language re-renders the panel', async () => {
  const h = await booted(statusRunning());
  h.v.strip.click();
  h.setLang('en');
  assert.equal(h.v.title.textContent, 'Vision assist');
  assert.equal(h.v.estimateNote.textContent, 'These are AI estimates. Attendance records never change.');
  assert.equal(h.v.peopleTable.querySelectorAll('td')[0].textContent, 'Camera off');
  h.setLang('es');
  assert.equal(h.v.title.textContent, 'Asistente visual');
  assert.equal(h.v.stripState.textContent, 'Prueba');
  assert.equal(h.v.peopleTable.querySelectorAll('td')[0].textContent, 'Cámara apagada');
});

/* ---- 문구 키 ------------------------------------------------------------------------------- */
test('vision_* locale keys match across ko, en and es and cover every id in the contract', () => {
  const keys = lang => Object.keys(LOCALES[lang]).filter(key => key.startsWith('vision_')).sort();
  const ko = keys('ko');
  assert.ok(ko.length > 100);
  assert.deepEqual(keys('en'), ko);
  assert.deepEqual(keys('es'), ko);
  const placeholders = text => [...String(text).matchAll(/\{(\w+)\}/g)].map(match => match[1]).sort();
  for (const key of ko) {
    for (const lang of ['en', 'es']) {
      assert.deepEqual(placeholders(LOCALES[lang][key]), placeholders(LOCALES.ko[key]), `${lang}.${key} placeholders`);
    }
  }

  const literalKeys = [...new Set([...SOURCE.matchAll(/'(vision_[A-Za-z_]+)'/g)].map(match => match[1]))].filter(key => !key.endsWith('_'));
  for (const key of literalKeys) { assert.ok(ko.includes(key), `vision-panel.js uses ${key}`); }
  const contractIds = {
    vision_label_: ['present', 'away', 'camera_off', 'unreadable'],
    vision_mode_: ['dryRun', 'queue', 'live', 'dryRun_desc', 'queue_desc', 'live_desc'],
    vision_event_: ['session_started', 'session_stopped', 'mode_changed', 'paused', 'resumed', 'sample', 'decision', 'operator_action', 'error'],
    vision_rule_: ['advisory', 'debounce', 'cooldown', 'participant_cap', 'needs_human', 'global_cap', 'join_grace', 'low_confidence', 'unmatched'],
    vision_error_: ['notice_required', 'remote_ack_required', 'live_confirm_required', 'invalid_source', 'invalid_endpoint', 'screen_unsupported',
      'roster_required', 'already_running', 'not_running', 'paused', 'not_found', 'network', 'unknown'],
    vision_draft_: ['pending', 'sent', 'dismissed'],
    vision_preset_: ['opencode_zen_jev', 'openai_compatible', 'ollama_local'],
    vision_state_: ['off', 'paused', 'unavailable']
  };
  for (const [prefix, ids] of Object.entries(contractIds)) {
    for (const id of ids) { assert.ok(ko.includes(prefix + id), `${prefix}${id}`); }
  }
});

test('panel copy avoids monitoring, emotion, attention and drowsiness wording and has no key input', () => {
  const banned = /감시|감정|집중|졸음|졸린|surveil|monitor|emotion|attention|attentive|drows|sleep|vigila|emoci|atenci|somnol|sueño/i;
  for (const lang of ['ko', 'en', 'es']) {
    for (const [key, text] of Object.entries(LOCALES[lang]).filter(([key]) => key.startsWith('vision_'))) {
      assert.ok(!banned.test(text), `${lang}.${key}: ${text}`);
    }
  }
  assert.ok(!banned.test(SOURCE.replace(/\/\*[\s\S]*?\*\//g, '')));
  assert.ok(!/type: 'password'|apiKey'?\s*:/.test(SOURCE), 'no API key field or request property');
});

function clock(iso) {
  const date = new Date(iso);
  const pad = value => String(value).padStart(2, '0');
  return `${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}
