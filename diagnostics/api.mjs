const CODES = new Set([
  'panic', 'bsod_recovery', 'startup', 'admin', 'awe_error', 'cache_bypass_error',
  'alloc_error', 'engine_error', 'ram_fault', 'whea_fault',
  'smbios_error', 'update_check', 'update_download', 'update_apply', 'test'
]);
const STATES = new Set(['open', 'working', 'fixed']);

const HEADERS = {
  'Cache-Control': 'no-store',
  'X-Content-Type-Options': 'nosniff',
  'Referrer-Policy': 'no-referrer',
  'Content-Security-Policy':
    "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
};

function reply(status, data = null) {
  return new Response(data, { status, headers: HEADERS });
}

function esc(s) {
  return String(s ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

const textOk = (v, max = 64) =>
  typeof v === 'string' && v.length <= max && !/[\x00-\x08\x0b\x0c\x0e-\x1f]/.test(v);
const intOk = (v, min, max) => Number.isInteger(v) && v >= min && v <= max;

export function validEvent(e, now) {
  if (!e || typeof e !== 'object') return false;
  if (!CODES.has(e.code)) return false;
  if (typeof e.id !== 'string' || !/^[a-f0-9]{32}$/.test(e.id)) return false;
  if (typeof e.version !== 'string' || !/^\d{1,4}\.\d{1,4}\.\d{1,4}$/.test(e.version)) return false;
  if (!intOk(e.build, 0, 999999)) return false;
  if (!intOk(e.line, 0, 10000000)) return false;
  if (!intOk(e.at, now - 2592000, now + 300)) return false;
  if (!textOk(e.model, 64) || !e.model.length) return false;
  if (!textOk(e.cpu || '', 80) || !textOk(e.ram || '', 48) || !textOk(e.board || '', 64)) return false;
  if (!textOk(e.chip_lanes || '', 32) || !textOk(e.detail || '', 400)) return false;
  if (!intOk(e.ram_errors ?? 0, 0, 100000000)) return false;
  if (!intOk(e.whea_errors ?? 0, 0, 1000000)) return false;
  if (!intOk(e.health_score ?? 100, 0, 100)) return false;
  return true;
}

async function readJson(req, maxBytes = 4096) {
  if (!req.headers.get('content-type')?.startsWith('application/json') || !req.body) return null;
  const reader = req.body.getReader();
  const dec = new TextDecoder();
  let total = 0;
  let str = '';
  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    if ((total += value.length) > maxBytes) {
      await reader.cancel();
      return null;
    }
    str += dec.decode(value, { stream: true });
  }
  try {
    return JSON.parse(str + dec.decode());
  } catch {
    return null;
  }
}

async function authorized(req, key) {
  if (!key || key.length < 16) return false;
  const hash = async (s) => new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(s)));
  const a = await hash(req.headers.get('Authorization') || '');
  const b = await hash('Bearer ' + key);
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
  return diff === 0;
}

function genShareCode() {
  const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  const buf = new Uint8Array(6);
  crypto.getRandomValues(buf);
  let out = 'TP-';
  for (let i = 0; i < 6; i++) out += chars[buf[i] % chars.length];
  return out;
}

function renderPublicReportPage(row) {
  let p = {};
  try { p = JSON.parse(row.payload_json || '{}'); } catch {}
  const lanes = Array.isArray(p.lane_errors) && p.lane_errors.length === 8 ? p.lane_errors : [0,0,0,0,0,0,0,0];
  const sticks = Array.isArray(p.sticks) ? p.sticks : [];
  const patterns = Array.isArray(p.patterns) ? p.patterns : [];
  const bench = p.bench || {};
  const lat = Array.isArray(p.latency) ? p.latency : [];
  const scoreColor = row.health_score >= 90 ? '#34d399' : (row.health_score >= 60 ? '#fbbf24' : '#f87171');

  let svgChips = '';
  for (let side = 0; side < 2; side++) {
    const yOff = side * 105;
    svgChips += `<text x="14" y="${yOff + 14}" fill="#94a3b8" font-size="11" font-weight="bold">${side === 0 ? 'Mặt trước (Rank 0)' : 'Mặt sau (Rank 1 — Cặp DQ)'}</text>`;
    svgChips += `<rect x="10" y="${yOff + 20}" width="820" height="78" rx="8" fill="#0e3026" stroke="#227858" stroke-width="2"/>`;
    for (let i = 0; i < 8; i++) {
      const cnt = lanes[i] || 0;
      const fill = cnt > 0 ? (side === 1 ? '#78350f' : '#7f1d1d') : '#161c26';
      const stroke = cnt > 0 ? (side === 1 ? '#fbbf24' : '#f87171') : '#34d399';
      const x = 30 + i * 98;
      svgChips += `<rect x="${x}" y="${yOff + 29}" width="86" height="54" rx="5" fill="${fill}" stroke="${stroke}" stroke-width="2"/>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 48}" fill="#fff" font-size="13" font-weight="bold" text-anchor="middle">${side === 0 ? 'C' + (i + 1) : 'C' + (i + 1) + 'B'}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 63}" fill="#cbd5e1" font-size="9.5" text-anchor="middle">bit ${i * 8}-${i * 8 + 7}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 77}" fill="${cnt > 0 ? '#fca5a5' : '#6ee7b7'}" font-size="9.5" text-anchor="middle">${cnt > 0 ? cnt + ' lỗi' : 'OK'}</text>`;
    }
  }

  const sticksHtml = sticks.length
    ? `<table><tr><th>Khe</th><th>Dung lượng</th><th>Loại</th><th>Tốc độ</th><th>Hãng</th><th>Mã linh kiện</th></tr>${sticks
        .map(s => `<tr><td>${esc(s.slot)}</td><td>${esc(s.mb)} MB</td><td>${esc(s.type)}</td><td>${esc(s.speed)} MT/s</td><td>${esc(s.mfg)}</td><td>${esc(s.part)}</td></tr>`)
        .join('')}</table>`
    : '<p class="muted">Không có dữ liệu SMBIOS.</p>';

  const patternsHtml = patterns.length
    ? `<table><tr><th>Vòng</th><th>Bài test</th><th>Thời gian</th><th>Lỗi</th><th>KQ</th></tr>${patterns
        .map(x => `<tr><td>#${esc(x.pass)}</td><td>${esc(x.name)}</td><td>${Number(x.sec || 0).toFixed(2)}s</td><td>${esc(x.err)}</td><td class="${x.err > 0 ? 'err' : 'ok'}">${x.err > 0 ? 'FAIL' : 'PASS'}</td></tr>`)
        .join('')}</table>`
    : '';

  const latHtml = lat.length
    ? `<table><tr>${lat.map(x => `<th>${esc(x.label)}</th>`).join('')}</tr><tr>${lat.map(x => `<td><b>${Number(x.ns || 0).toFixed(1)} ns</b><br><small>${esc(x.tier)}</small></td>`).join('')}</tr></table>`
    : '';

  const dt = new Date((row.created_at || 0) * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' });

  return `<!doctype html><html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
  <title>Báo cáo RAM ${esc(row.share_code)} · RamTest Pro</title>
  <style>
  *{box-sizing:border-box}body{margin:0;background:#0b1120;color:#e2e8f0;font:14px/1.55 "Segoe UI",system-ui,sans-serif;padding:18px}
  .wrap{max-width:980px;margin:auto}.card{background:#172136;border:1px solid #2a3958;border-radius:12px;padding:16px;margin-bottom:14px}
  .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:10px;margin-bottom:14px}
  .kpi{background:#0f172a;border:1px solid #2a3958;border-radius:10px;padding:12px}.kpi small{color:#94a3b8;display:block;font-size:11px;text-transform:uppercase}.kpi b{font-size:20px;color:#38bdf8}
  h1,h2{color:#38bdf8;margin:0 0 10px}h1{font-size:22px}h2{font-size:16px}
  table{width:100%;border-collapse:collapse;margin-top:6px;overflow-x:auto;display:block}th,td{border:1px solid #2a3958;padding:7px 9px;text-align:left;font-size:12.5px}th{background:#0f172a;color:#94a3b8}
  .ok{color:#34d399;font-weight:bold}.err{color:#f87171;font-weight:bold}.muted{color:#94a3b8}
  .btn{background:#38bdf8;color:#0b1120;border:none;padding:8px 14px;border-radius:8px;font-weight:700;cursor:pointer;float:right}
  @media print{.btn{display:none}body{background:#fff;color:#000}.card,.kpi{background:#fff;border-color:#ccc}}
  </style></head><body><div class="wrap">
  <button class="btn" onclick="window.print()">In / Lưu PDF</button>
  <h1>Báo cáo chẩn đoán RAM · Mã <code>${esc(row.share_code)}</code></h1>
  <p class="muted">${row.case_id ? 'Ca sửa: <b>' + esc(row.case_id) + '</b> · ' : ''}Máy: <b>${esc(row.model)}</b> · CPU: <b>${esc(row.cpu)}</b> · ${esc(row.os)} · ${dt} · v${esc(row.version)}</p>
  <div class="grid">
    <div class="kpi"><small>Điểm sức khỏe</small><b style="color:${scoreColor}">${row.health_score} / 100</b></div>
    <div class="kpi"><small>Độ phủ RAM test</small><b>${row.tested_mb} MB</b><small>${Number(row.coverage_pct || 0).toFixed(1)}% của ${Number(row.total_gb || 0).toFixed(1)} GB</small></div>
    <div class="kpi"><small>Lỗi phần mềm / WHEA</small><b style="color:${row.total_errors + row.whea_errors === 0 ? '#34d399' : '#f87171'}">${row.total_errors} / ${row.whea_errors}</b></div>
    <div class="kpi"><small>Băng thông (W / R / C)</small><b>${Number(bench.write || 0).toFixed(1)} / ${Number(bench.read || 0).toFixed(1)} GB/s</b><small>Copy: ${Number(bench.copy || 0).toFixed(1)} GB/s</small></div>
  </div>
  <div class="card"><h2>1. Kết luận &amp; Phân loại</h2><p class="${row.total_errors === 0 ? 'ok' : 'err'}">${esc(row.verdict)}</p><p>Phân loại: <b>${esc(row.classification)}</b></p></div>
  <div class="card"><h2>2. Sơ đồ chip RAM 2 mặt (C1 → C8)</h2><svg width="100%" viewBox="0 0 840 212" xmlns="http://www.w3.org/2000/svg">${svgChips}</svg></div>
  <div class="card"><h2>3. Thanh RAM (SMBIOS Type 17)</h2>${sticksHtml}</div>
  ${latHtml ? '<div class="card"><h2>4. Độ trễ Pointer-Chasing (L1 → DRAM)</h2>' + latHtml + '</div>' : ''}
  ${patternsHtml ? '<div class="card"><h2>5. Chi tiết các bài test (' + patterns.length + ')</h2>' + patternsHtml + '</div>' : ''}
  <p class="muted" style="text-align:center">RamTest Pro · TRUONGPHAT · <a href="/" style="color:#38bdf8">Mở Sổ lỗi hệ thống</a></p>
  </div></body></html>`;
}

export async function handle(req, env, page) {
  const url = new URL(req.url);
  const path = url.pathname;

  if (req.method === 'GET' && path === '/') {
    return new Response(page, { headers: { ...HEADERS, 'Content-Type': 'text/html; charset=utf-8' } });
  }

  if (req.method === 'GET' && path === '/v1/config') {
    return Response.json(
      { latest_version: '1.1.0', notice: '', telemetry_enabled: true },
      { headers: HEADERS }
    );
  }

  if (req.method === 'GET' && path.startsWith('/r/')) {
    const code = path.slice(3).trim().toUpperCase();
    if (!/^TP-[A-Z0-9]{6}$/.test(code)) return reply(404, 'Mã báo cáo không hợp lệ.');
    const row = await env.DB.prepare('SELECT * FROM reports WHERE share_code = ?').bind(code).first();
    if (!row) return reply(404, 'Không tìm thấy báo cáo hoặc báo cáo đã hết hạn (90 ngày).');
    return new Response(renderPublicReportPage(row), {
      headers: { ...HEADERS, 'Content-Type': 'text/html; charset=utf-8' },
    });
  }

  const isIngest = path === '/v1/events' && req.method === 'POST';
  const isReportCreate = path === '/v1/reports' && req.method === 'POST';
  const isOverview = path === '/api/overview' && req.method === 'GET';
  const isHardware = path === '/api/hardware' && req.method === 'GET';
  const isReportsList = path === '/api/reports' && req.method === 'GET';
  const isSummary = path === '/api/summary' && req.method === 'GET';
  const isState = path === '/api/state' && req.method === 'POST';

  if (!isIngest && !isReportCreate && !isOverview && !isHardware && !isReportsList && !isSummary && !isState) {
    return reply(404);
  }

  if (env.LIMIT) {
    const ip = req.headers.get('CF-Connecting-IP') || 'local';
    const rl = await env.LIMIT.limit({ key: (isIngest || isReportCreate ? 'write:' : 'read:') + ip });
    if (!rl.success) return reply(429);
  }

  if ((isSummary || isState) && !(await authorized(req, env.ADMIN_KEY))) {
    return reply(401);
  }

  const db = env.DB;

  if (isReportCreate) {
    const body = await readJson(req, 32768);
    if (!body || !textOk(body.model || '', 64) || !textOk(body.version || '', 24)) return reply(400);
    const shareCode = genShareCode();
    await db
      .prepare(
        `INSERT INTO reports
         (share_code, case_id, version, model, cpu, os, total_gb, tested_mb, coverage_pct, health_score, total_errors, whea_errors, classification, verdict, payload_json)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`
      )
      .bind(
        shareCode,
        String(body.case_id || '').slice(0, 64),
        String(body.version || '1.1.0').slice(0, 24),
        String(body.model || 'Windows PC').slice(0, 64),
        String(body.cpu || '').slice(0, 80),
        String(body.os || '').slice(0, 64),
        Number(body.total_gb || 0),
        Math.max(0, Math.floor(Number(body.tested_mb || 0))),
        Number(body.coverage_pct || 0),
        Math.max(0, Math.min(100, Math.floor(Number(body.health_score ?? 100)))),
        Math.max(0, Math.floor(Number(body.total_errors || 0))),
        Math.max(0, Math.floor(Number(body.whea_errors || 0))),
        String(body.classification || '').slice(0, 80),
        String(body.verdict || '').slice(0, 240),
        JSON.stringify(body).slice(0, 28000)
      )
      .run();
    return Response.json(
      { code: shareCode, url: `${url.origin}/r/${shareCode}` },
      { status: 201, headers: HEADERS }
    );
  }

  if (isIngest) {
    const e = await readJson(req, 4096);
    if (!validEvent(e, Math.floor(Date.now() / 1000))) return reply(400);
    await db
      .prepare(
        `INSERT OR IGNORE INTO events
        (id, code, version, build, model, cpu, ram, board, chip_lanes, ram_errors, whea_errors, health_score, awe_active, cache_bypass, detail, at, line)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`
      )
      .bind(
        e.id, e.code, e.version, e.build, e.model,
        e.cpu || '', e.ram || '', e.board || '', e.chip_lanes || '',
        e.ram_errors ?? 0, e.whea_errors ?? 0, e.health_score ?? 100,
        e.awe_active ? 1 : 0, e.cache_bypass ? 1 : 0,
        e.detail || '', e.at, e.line
      )
      .run();
    return reply(204);
  }

  if (isState) {
    const body = await readJson(req, 2048);
    if (!body || !CODES.has(body.code) || !STATES.has(body.state) || !intOk(body.line ?? 0, 0, 10000000) || typeof body.version !== 'string') {
      return reply(400);
    }
    await db
      .prepare('INSERT OR REPLACE INTO issues(code, line, version, state, changed) VALUES (?, ?, ?, ?, unixepoch())')
      .bind(body.code, body.line ?? 0, body.version, body.state)
      .run();
    return reply(204);
  }

  const days = Number(url.searchParams.get('days') || 7);
  if (![1, 7, 30].includes(days)) return reply(400);

  if (isHardware) {
    const { results } = await db
      .prepare(
        `SELECT model, cpu, ram, board, count(*) n,
                sum(CASE WHEN code IN ('ram_fault','whea_fault') THEN 1 ELSE 0 END) fault_count,
                min(health_score) min_score, max(at) last
         FROM events WHERE at >= unixepoch() - ?
         GROUP BY model, cpu, ram, board
         ORDER BY fault_count DESC, n DESC LIMIT 300`
      )
      .bind(days * 86400)
      .all();
    return Response.json({ rows: results || [] }, { headers: HEADERS });
  }

  if (isReportsList) {
    const { results } = await db
      .prepare(
        `SELECT share_code, case_id, version, model, cpu, total_gb, tested_mb, coverage_pct, health_score, total_errors, whea_errors, classification, created_at
         FROM reports ORDER BY created_at DESC LIMIT 100`
      )
      .all();
    return Response.json({ rows: results || [] }, { headers: HEADERS });
  }

  const { results } = await db
    .prepare(
      `SELECT e.code, e.line, e.version, e.build, e.model, e.cpu, e.ram, e.board,
              e.chip_lanes, max(e.ram_errors) ram_errors, max(e.whea_errors) whea_errors,
              min(e.health_score) health_score, e.awe_active, e.cache_bypass, e.detail,
              date(e.at, 'unixepoch', '+7 hours') day, count(*) n, min(e.at) first, max(e.at) last,
              CASE WHEN i.state = 'fixed' AND max(e.received) > i.changed THEN 'again' ELSE coalesce(i.state, 'open') END state
       FROM events e
       LEFT JOIN issues i USING(code, line, version)
       WHERE e.at >= unixepoch() - ?
       GROUP BY e.code, e.line, e.version, e.build, e.model, e.cpu, e.ram, e.board, e.chip_lanes, e.detail, day
       ORDER BY last DESC LIMIT 2000`
    )
    .bind(days * 86400)
    .all();

  return Response.json({ rows: results || [] }, { headers: HEADERS });
}
