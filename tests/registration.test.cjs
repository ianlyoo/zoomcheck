const test = require('node:test');
const assert = require('node:assert/strict');
const { lookup, licence } = require('../src/ZoomCheck.Backend/wwwroot/registration.js');
const headers = ['번호', '성명', '이메일 주소', '참가자 UUID', '의사 면허 번호', '병원'];
const first = ['97', '시험', 'qa@example.invalid', 'P-1', '000042', '가상'];
const second = ['98', '시험', 'qa@example.invalid', 'P-2', '', '가상'];
const table = { headers, rows: [first, second] };
const guest = { presenceKey: 'zoom-app:P-1', rawName: 'Guest', email: null };

test('the form answer keeps its zeros independently of the sequence and Zoom identifier', () => {
  assert.deepEqual(lookup(table, [guest], ''), { status: 'uuid', hits: [first] });
  assert.equal(licence(headers, first), '000042');
  assert.equal(licence(headers, second), '');
  assert.equal(licence(['번호', '면허', '전화번호', 'User ID'], first), '');
  assert.equal(licence(['의사번호', '의사면허번호'], first), '');
});
test('shared email, evidence conflicts, name collisions and missing data never assign an identity', () => {
  assert.equal(lookup(table, [{ email: first[2] }], '').status, 'ambiguous');
  assert.equal(lookup(table, [guest, guest], '').status, 'multiple');
  assert.equal(lookup(table, [{ rawName: '시험' }], '').status, 'missing');
  assert.equal(lookup(table, [{ email: 'other@example.invalid' }], '').status, 'unknown');
  assert.equal(lookup(table, [{ ...guest, email: 'other@example.invalid' }], '').status, 'unknown');
  assert.deepEqual(lookup(table, [], '시험'), {status:'candidates', hits:[first,second]});
  assert.deepEqual(lookup(table, [], '42').hits, []);
  assert.deepEqual(lookup(table, [], '000042'), {status:'candidate', hits:[first]});
  assert.equal(lookup({...table, rows:[first]}, [{email:'QA@example.invalid'}], '').status, 'email');
});
