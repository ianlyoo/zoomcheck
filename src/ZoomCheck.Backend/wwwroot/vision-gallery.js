/* 합성 Zoom 갤러리 — AI 카메라 확인 데모와 테스트 고정 이미지(tests/fixtures/vision-gallery)용.
   실제 사람 사진은 쓰지 않는다: 이름은 가짜, 사람은 평면 만화 도형이다. */
(function () {
  'use strict';

  var WIDTH = 1280;
  var HEIGHT = 720;
  var COLUMNS = 4;
  var ROWS = 3;
  var GAP = 8;
  var TILE_W = 300;
  var TILE_H = Math.round(TILE_W * 9 / 16);
  var STEP_MS = 4000;
  var CAPTION = 'Synthetic demo — fake names';

  var PEOPLE = ['김예린', '이도윤', '박수안', '최하람', '정민결', '강이든', '조서하', '윤태오', '장보미', '임재원', 'Alex Kim', 'iPad (2)'];
  /* 장면마다 'present'가 아닌 타일만 적는다. */
  var FRAMES = [
    { '윤태오': 'camera_off' },
    { '윤태오': 'camera_off', '장보미': 'away' },
    { '윤태오': 'camera_off', '장보미': 'away' },
    { '윤태오': 'camera_off' },
    { 'iPad (2)': 'camera_off' },
    { '윤태오': 'camera_off' }
  ];
  var WALLS = ['#c9d6df', '#e3d5c1', '#cfd8c4', '#d9cbd8', '#c4d3d6', '#ded6c8', '#c8cfe0', '#d6dccb', '#e0cdc4', '#cdd5cf', '#d3cbbf', '#c6cfd8'];
  var SHIRTS = ['#3d5a80', '#9a4f3d', '#4f6d4a', '#6a4c7d', '#2f6f73', '#7a5c3a', '#41506b', '#5e7244', '#8a4a5c', '#3f6157', '#6b5540', '#4b5d7a'];
  var SKIN = ['#f1c9a5', '#e0ac82', '#c68b63', '#f3d2b3', '#d49a6a', '#eabf98'];
  var HAIR = ['#2b2420', '#4a3426', '#1f1b1a', '#6b4a32', '#3a2c25', '#151313'];

  var canvas = document.getElementById('gallery');
  var ctx = canvas.getContext('2d');
  var font = 'system-ui, -apple-system, "Segoe UI", "Apple SD Gothic Neo", "Malgun Gothic", sans-serif';

  function roundRect(x, y, w, h, r) {
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
  }

  function room(index, w, h) {
    ctx.fillStyle = WALLS[index % WALLS.length];
    ctx.fillRect(0, 0, w, h);
    /* 벽에 걸린 액자나 창문으로 방마다 조금씩 다르게 보이게 한다. */
    ctx.fillStyle = 'rgba(255, 255, 255, 0.35)';
    if (index % 3 === 0) { ctx.fillRect(w * 0.08, h * 0.12, w * 0.2, h * 0.3); }
    else if (index % 3 === 1) { ctx.fillRect(w * 0.7, h * 0.1, w * 0.22, h * 0.36); }
    else { ctx.fillRect(w * 0.06, h * 0.52, w * 0.16, h * 0.08); ctx.fillRect(w * 0.06, h * 0.64, w * 0.16, h * 0.08); }
    ctx.fillStyle = 'rgba(0, 0, 0, 0.12)';
    ctx.fillRect(0, h * 0.86, w, h * 0.14);
  }

  function chair(w, h) {
    var cx = w / 2;
    ctx.fillStyle = '#3b3f46';
    roundRect(cx - w * 0.15, h * 0.4, w * 0.3, h * 0.42, 14);
    ctx.fill();
    ctx.fillStyle = '#2c2f35';
    roundRect(cx - w * 0.19, h * 0.78, w * 0.38, h * 0.12, 8);
    ctx.fill();
  }

  function person(index, w, h) {
    var cx = w / 2 + ((index % 3) - 1) * w * 0.04;
    var headR = h * 0.16;
    var headY = h * 0.46;
    chair(w, h);
    ctx.fillStyle = SHIRTS[index % SHIRTS.length];
    ctx.beginPath();
    ctx.moveTo(cx - w * 0.22, h);
    ctx.quadraticCurveTo(cx - w * 0.22, h * 0.7, cx - w * 0.08, h * 0.68);
    ctx.lineTo(cx + w * 0.08, h * 0.68);
    ctx.quadraticCurveTo(cx + w * 0.22, h * 0.7, cx + w * 0.22, h);
    ctx.closePath();
    ctx.fill();
    ctx.fillStyle = SKIN[index % SKIN.length];
    ctx.fillRect(cx - headR * 0.35, headY + headR * 0.6, headR * 0.7, h * 0.68 - headY - headR * 0.6 + 2);
    ctx.beginPath();
    ctx.arc(cx, headY, headR, 0, Math.PI * 2);
    ctx.fill();
    ctx.fillStyle = HAIR[index % HAIR.length];
    ctx.beginPath();
    ctx.arc(cx, headY - headR * 0.12, headR * 1.04, Math.PI * 1.02, Math.PI * 1.98);
    ctx.closePath();
    ctx.fill();
    ctx.fillStyle = 'rgba(30, 30, 30, 0.75)';
    ctx.beginPath();
    ctx.arc(cx - headR * 0.36, headY + headR * 0.12, 2.2, 0, Math.PI * 2);
    ctx.arc(cx + headR * 0.36, headY + headR * 0.12, 2.2, 0, Math.PI * 2);
    ctx.fill();
  }

  function cameraOff(name, w, h) {
    ctx.fillStyle = '#232427';
    ctx.fillRect(0, 0, w, h);
    ctx.fillStyle = '#f2f2f2';
    ctx.font = '600 24px ' + font;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillText(name, w / 2, h / 2 - 6);
    ctx.textAlign = 'left';
    ctx.textBaseline = 'alphabetic';
  }

  function nameLabel(name, h, muted) {
    ctx.font = '500 13px ' + font;
    var textW = ctx.measureText(name).width;
    var micW = muted ? 16 : 0;
    ctx.fillStyle = 'rgba(0, 0, 0, 0.62)';
    roundRect(6, h - 28, textW + micW + 14, 22, 4);
    ctx.fill();
    if (muted) {
      /* 음소거 마이크: 빨간 사선이 그어진 작은 마이크 모양 */
      ctx.strokeStyle = '#f2f2f2';
      ctx.lineWidth = 1.5;
      roundRect(15, h - 23, 5, 8, 2.5);
      ctx.stroke();
      ctx.strokeStyle = '#e5484d';
      ctx.beginPath();
      ctx.moveTo(12, h - 24);
      ctx.lineTo(23, h - 11);
      ctx.stroke();
    }
    ctx.fillStyle = '#ffffff';
    ctx.fillText(name, 13 + micW, h - 12);
  }

  function tile(name, index, label) {
    var column = index % COLUMNS;
    var row = Math.floor(index / COLUMNS);
    var gridW = COLUMNS * TILE_W + (COLUMNS - 1) * GAP;
    var gridH = ROWS * TILE_H + (ROWS - 1) * GAP;
    var x = (WIDTH - gridW) / 2 + column * (TILE_W + GAP);
    var y = (HEIGHT - gridH) / 2 + row * (TILE_H + GAP);
    ctx.save();
    ctx.translate(x, y);
    roundRect(0, 0, TILE_W, TILE_H, 6);
    ctx.clip();
    if (label === 'camera_off') {
      cameraOff(name, TILE_W, TILE_H);
    } else {
      room(index, TILE_W, TILE_H);
      if (label === 'away') { chair(TILE_W, TILE_H); } else { person(index, TILE_W, TILE_H); }
    }
    nameLabel(name, TILE_H, index % 4 !== 1);
    ctx.restore();
  }

  function draw(frameNumber) {
    var frame = FRAMES[frameNumber - 1];
    ctx.fillStyle = '#1a1a1a';
    ctx.fillRect(0, 0, WIDTH, HEIGHT);
    PEOPLE.forEach(function (name, index) { tile(name, index, frame[name] || 'present'); });
    ctx.font = '500 13px ' + font;
    ctx.fillStyle = '#b8b8b8';
    ctx.textAlign = 'right';
    ctx.fillText(CAPTION + ' · frame ' + frameNumber + '/' + FRAMES.length, WIDTH - 24, HEIGHT - 22);
    ctx.textAlign = 'left';
    canvas.setAttribute('data-frame', String(frameNumber));
  }

  var requested = Number(new URLSearchParams(window.location.search).get('frame'));
  if (requested >= 1 && requested <= FRAMES.length && Math.floor(requested) === requested) {
    draw(requested);
    return;
  }
  var current = 1;
  draw(current);
  window.setInterval(function () {
    if (document.hidden) { return; }
    current = current % FRAMES.length + 1;
    draw(current);
  }, STEP_MS);
})();
