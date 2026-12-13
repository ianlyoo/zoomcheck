const {test} = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const {webcrypto} = require('node:crypto');
const source = fs.readFileSync(path.join(__dirname, '../src/ZoomCheck.Relay/wwwroot/zoom-app/app.js'), 'utf8');
const flush = () => new Promise(resolve => setImmediate(resolve));

// Drive the shipped companion through its own connect and sync controls. The
// crypto double records what would be encrypted and never contacts a server.
async function companion() {
  const events = {}, timers = new Map(), nodes = {}, sent = [];
  function element(id) {
    return nodes[id] ??= {addEventListener(name, fn) { this[name] = fn; }};
  }
  const sdk = {
    config: async () => ({}),
    getMeetingContext: async () => ({meetingID:'test-meeting'}),
    getUserContext: async () => ({role:'host'}),
    getMeetingUUID: async () => ({meetingUUID:'occurrence-A'}),
    getSupportedJsApis: async () => ({supportedApis:Object.keys(sdk)}),
    getMeetingParticipants: async () => ({participants:[{participantUUID:'one',screenName:'Sample'}]}),
    onMeeting(handler) { events.meeting = handler; }
  };
  const crypto = {
    getRandomValues: view => webcrypto.getRandomValues(view),
    subtle: new Proxy({}, {get: (_,op) => async (...args) => {
      if (op === 'encrypt') sent.push(JSON.parse(new TextDecoder().decode(args[2])));
      return new Uint8Array(32);
    }})
  };
  const serverTime = new Date(Date.now()-21000).toISOString();
  const fetch = async url => ({ok:true,status:200,json:async () => url.endsWith('/redeem')
    ? {sessionId:'sample',companionToken:'sample',desktopPublicKey:'AA==',salt:'AA==',serverTime}
    : {messages:[],serverTime}});
  const listen = (event,fn) => { events[event] = fn; };
  vm.runInNewContext(source, {
    window:{zoomSdk:sdk,crypto,atob,btoa,location:{origin:'https://relay.invalid'},addEventListener:listen},
    document:{getElementById:element,addEventListener:listen}, fetch, TextEncoder, TextDecoder, AbortController,
    setTimeout(fn,ms) { timers.set(fn,ms); return fn; }, clearTimeout(fn) { timers.delete(fn); },
    setInterval(fn) { if (fn.name === "heartbeat") events.heartbeat = fn; }, clearInterval() {}
  });
  await flush();
  element('pairing-code').value='123456';
  element('btn-connect').click();
  await flush();
  const frames = () => sent.filter(x=>x.participants);
  assert.equal(frames().length,1);
  return {sdk,frames,events,timers,serverTime,sent,sync:async()=>{element('btn-sync').click();await flush();}};
}

test('a missed occurrence or empty context cannot sign a frame or tear down the same meeting',async()=>{
  const {sdk,frames,sync,events,serverTime,sent}=await companion();
  assert.ok(Math.abs(Date.parse(frames()[0].capturedAt)-Date.parse(serverTime))<2000);
  const uuid=sdk.getMeetingUUID, context=sdk.getMeetingContext;
  sdk.getMeetingUUID=async()=>{throw Error('transient')};
  await sync();
  events.heartbeat();await flush();
  assert.equal(sent.at(-1).waitingForOccurrence,true);
  sdk.getMeetingUUID=uuid;
  sdk.getMeetingContext=async()=>({});
  await sync();
  assert.equal(frames().length,1);
  sdk.getMeetingContext=context;
  events.visibilitychange();await flush();
  assert.equal(frames().length,2);
  sdk.getMeetingUUID=async()=>({meetingUUID:'occurrence-B'});
  await sync();
  sdk.getMeetingUUID=uuid;
  await sync();
  assert.equal(frames().length,2);
});

test('an unresolved read releases the next sync and its late result cannot publish',async()=>{
  const {sdk,frames,timers,sync,events}=await companion();
  const read=sdk.getMeetingParticipants;
  let resolve;
  sdk.getMeetingParticipants=()=>new Promise(r=>{resolve=r});
  await sync();
  for(const fn of timers.keys()) fn();
  await flush();
  sdk.getMeetingParticipants=read;
  await sync();
  assert.equal(frames().length,2);
  resolve({participants:[]});await flush();
  events.meeting({action:'ended'});await sync();
  assert.equal(frames().length,2);
});
