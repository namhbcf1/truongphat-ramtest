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

async function readJson(req, maxBytes = 65536) {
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

function fmtDur(sec) {
  const s = Math.max(0, Math.floor(Number(sec || 0)));
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
  return [h, m, r].map(x => String(x).padStart(2, '0')).join(':');
}

function renderPublicReportPage(row, relatedRuns = []) {
  let p = {};
  try { p = JSON.parse(row.payload_json || '{}'); } catch {}
  const lanes = Array.isArray(p.lane_errors) && p.lane_errors.length === 8 ? p.lane_errors : [0,0,0,0,0,0,0,0];
  const badBits = new Set(Array.isArray(p.bad_bits) ? p.bad_bits : []);
  const sticks = Array.isArray(p.sticks) ? p.sticks : [];
  const patterns = Array.isArray(p.patterns) ? p.patterns : [];
  const errors = Array.isArray(p.errors) ? p.errors : [];
  const recs = Array.isArray(p.recommendations) ? p.recommendations : [];
  const details = Array.isArray(p.details) ? p.details : [];
  const spdWarns = Array.isArray(p.spd_warnings) ? p.spd_warnings : [];
  const wheaMsgs = Array.isArray(p.whea_messages) ? p.whea_messages : [];
  const bench = p.bench || {};
  const lat = Array.isArray(p.latency) ? p.latency : [];
  const statusTag = p.run_status || (row.total_errors > 0 ? 'FAIL' : (row.whea_errors > 0 ? 'WHEA' : 'PASS'));
  const scoreColor = row.health_score >= 90 ? '#34d399' : (row.health_score >= 60 ? '#fbbf24' : '#f87171');
  const badChipNames = lanes.map((v, i) => v > 0 ? `C${i + 1} (bit ${i * 8}-${i * 8 + 7}: ${v} lỗi)` : '').filter(Boolean);
  const isLpddr = sticks.some(s => String(s.type || '').toUpperCase().includes('LPDDR'));
  let targetRamNote = '';
  if (row.total_errors > 0 || row.whea_errors > 0) {
    if (isLpddr) {
      const s0 = sticks[0] || {};
      targetRamNote = `🎯 RAM HÀN ONBOARD (${esc(s0.type || 'LPDDR')} ${esc(s0.speed || '')} MT/s · ${esc(s0.mfg || '')} <code>${esc(s0.part || '')}</code>): Lỗi trên byte lane <b>${esc(badChipNames.join(', ') || 'chưa rõ')}</b>.<br>🔧 <b>Hướng xử lý:</b> Nếu lỗi ít địa chỉ, dùng script <code>bcdedit {badmemory}</code> bên dưới để khóa trang vật lý hỏng; nếu lỗi nặng cả lane, cần khò nhấc/đóng lại chip nhớ tương ứng trên mainboard.`;
    } else if (sticks.length === 1) {
      const s = sticks[0];
      targetRamNote = `🎯 CHỐT THANH LỖI DUY NHẤT: <b>${esc(s.slot)} — ${esc(s.mb)} MB ${esc(s.type)} ${esc(s.speed)} MT/s · ${esc(s.mfg)} (<code>${esc(s.part)}</code>)</b>` +
        (badChipNames.length ? `<br>🔎 Vị trí chip lỗi: <b>${esc(badChipNames.join(' · '))}</b> (lưu ý nếu RAM 2 mặt Rank 0/1 cần khò nhiệt ~60°C hoặc test đối xứng để phân biệt mặt trước C vs mặt sau CB).` : '');
    } else if (sticks.length > 1) {
      const stickList = sticks.map(s => `${esc(s.slot)}: ${esc(s.mb)}MB ${esc(s.mfg)} ${esc(s.part)}`).join(' · ');
      targetRamNote = `⚠ ĐANG CẮM ${sticks.length} THANH XEN KẼ KÊNH (${stickList}): Windows không phân biệt được thanh nào đang lỗi ở lane <b>${esc(badChipNames.join(', '))}</b>.<br>🔧 <b>Bắt buộc:</b> Tháo ra test <b>TỪNG THANH MỘT</b> để chốt chính xác thanh hỏng trước khi nhấc chip hoặc đổi bảo hành!`;
    } else {
      targetRamNote = `🔎 Phát hiện lỗi ở lane <b>${esc(badChipNames.join(', ') || 'chưa rõ')}</b> (SMBIOS không trả danh sách khe RAM — hãy kiểm tra trực tiếp thanh RAM đang gắn trên máy).`;
    }
  }

  // Dual-Rank PCB SVG
  let svgChips = '';
  for (let side = 0; side < 2; side++) {
    const yOff = side * 105;
    svgChips += `<text x="14" y="${yOff + 14}" fill="#94a3b8" font-size="11" font-weight="bold">${side === 0 ? 'Mặt trước (Rank 0 — C1 → C8)' : 'Mặt sau (Rank 1 — Cặp DQ đối diện C1B → C8B)'}</text>`;
    svgChips += `<rect x="10" y="${yOff + 20}" width="820" height="78" rx="8" fill="#0e3026" stroke="#227858" stroke-width="2"/>`;
    for (let i = 0; i < 8; i++) {
      const cnt = lanes[i] || 0;
      const suspect = cnt > 0 && (side === 1 || sticks.length > 1);
      const fill = cnt > 0 ? (suspect ? '#78350f' : '#7f1d1d') : '#161c26';
      const stroke = cnt > 0 ? (suspect ? '#fbbf24' : '#f87171') : '#34d399';
      const x = 30 + i * 98;
      svgChips += `<rect x="${x}" y="${yOff + 29}" width="86" height="54" rx="5" fill="${fill}" stroke="${stroke}" stroke-width="2"/>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 48}" fill="#fff" font-size="13" font-weight="bold" text-anchor="middle">${side === 0 ? 'C' + (i + 1) : 'C' + (i + 1) + 'B'}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 63}" fill="#cbd5e1" font-size="9.5" text-anchor="middle">bit ${i * 8}-${i * 8 + 7}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 77}" fill="${cnt > 0 ? (suspect ? '#fde047' : '#fca5a5') : '#6ee7b7'}" font-size="9.5" text-anchor="middle">${cnt > 0 ? cnt + ' lỗi' : 'OK'}</text>`;
    }
  }

  // 64-bit LED Matrix SVG
  let svgBits = '';
  for (let bit = 0; bit < 64; bit++) {
    const r = Math.floor(bit / 16), c = bit % 16;
    const bx = 12 + c * 51, by = 6 + r * 28;
    const bad = badBits.has(bit);
    svgBits += `<rect x="${bx}" y="${by}" width="46" height="22" rx="4" fill="${bad ? '#b91c1c' : '#14532d'}" stroke="${bad ? '#f87171' : '#22c55e'}"/>`;
    svgBits += `<text x="${bx + 23}" y="${by + 15}" fill="#fff" font-size="10" font-family="Consolas,monospace" font-weight="bold" text-anchor="middle">${String(bit).padStart(2, '0')}</text>`;
  }

  // Latency Ladder Bar SVG
  let svgLat = '';
  if (lat.length) {
    const maxNs = Math.max(10, ...lat.map(x => Number(x.ns || 0)));
    const bw = 82, gap = 18;
    lat.forEach((pt, i) => {
      const ns = Number(pt.ns || 0);
      const h = Math.max(8, Math.round((ns / maxNs) * 105));
      const x = 24 + i * (bw + gap), y = 128 - h;
      const col = pt.tier === 'L1 Cache' ? '#38bdf8' : (pt.tier === 'L2 Cache' ? '#3b82f6' : (pt.tier === 'L3 Cache' ? '#fbbf24' : '#34d399'));
      svgLat += `<rect x="${x}" y="${y}" width="${bw}" height="${h}" rx="4" fill="${col}"/>`;
      svgLat += `<text x="${x + bw / 2}" y="${y - 5}" fill="#f1f5f9" font-size="11" font-weight="bold" text-anchor="middle">${ns.toFixed(2)}ns</text>`;
      svgLat += `<text x="${x + bw / 2}" y="144" fill="#94a3b8" font-size="10.5" text-anchor="middle">${esc(pt.label)}</text>`;
      svgLat += `<text x="${x + bw / 2}" y="158" fill="${col}" font-size="9.5" font-weight="bold" text-anchor="middle">${esc(pt.tier)}</text>`;
    });
  }

  const sticksHtml = sticks.length
    ? `<table><tr><th>Khe</th><th>Bank</th><th>Dung lượng</th><th>Loại</th><th>Tốc độ</th><th>Hãng</th><th>Mã linh kiện (Part)</th><th>Width</th><th>ECC</th></tr>${sticks
        .map(s => `<tr><td>${esc(s.slot)}</td><td>${esc(s.bank || '')}</td><td>${esc(s.mb)} MB</td><td>${esc(s.type)}</td><td>${esc(s.speed)} MT/s</td><td>${esc(s.mfg)}</td><td><code>${esc(s.part)}</code></td><td>${s.dw ? s.dw + '/' + s.tw + 'b' : '--'}</td><td>${s.ecc ? 'Có' : 'Không'}</td></tr>`)
        .join('')}</table>`
    : '<p class="muted">Không đọc được bảng SMBIOS Type 17.</p>';

  const spdHtml = `<div class="card"><h2>Kiểm tra SPD / Firmware RAM (SMBIOS Integrity)</h2>${
    spdWarns.length
      ? spdWarns.map(w => `<p class="warn">⚠ ${esc(w)}</p>`).join('') +
        `<p class="muted">💡 <b>Hướng dẫn nạp lại SPD/FW khi lỗi:</b> Dùng mạch nạp SPD ngoài (đế nạp DDR4/DDR5, RT809H hoặc CH341A + đế chuyển), đọc file <code>.bin</code> từ thanh RAM <b>cùng mã Part Number</b> còn sống rồi nạp sang thanh lỗi (hoặc thay chip EEPROM mới nếu bị khóa ghi PSWP).</p>`
      : `<p class="ok">✓ SPD / SMBIOS bình thường — Đọc đủ thông số thanh RAM, không phát hiện lệch dung lượng hay tốc độ 0 MT/s.</p>`
  }</div>`;

  const wheaHtml = `<div class="card"><h2>Nhật ký phần cứng Windows (WHEA-Logger / ECC)</h2>${
    row.whea_errors > 0
      ? `<p class="err">Phát hiện ${row.whea_errors} sự kiện WHEA/ECC trong lúc kiểm tra:</p><pre>${esc(wheaMsgs.join('\n') || 'Có sự kiện WHEA trong Event Viewer (System).')}</pre>`
      : `<p class="ok">✓ 0 sự kiện lỗi phần cứng WHEA/ECC được ghi nhận.</p>`
  }</div>`;

  const patternsHtml = patterns.length
    ? `<table><tr><th>Vòng</th><th>Thuật toán</th><th>Thời gian</th><th>Số lỗi</th><th>Trạng thái</th></tr>${patterns
        .map(x => `<tr><td>#${esc(x.pass)}</td><td>${esc(x.name)}</td><td>${Number(x.sec || 0).toFixed(2)} s</td><td>${esc(x.err)}</td><td class="${x.err > 0 ? 'err' : 'ok'}">${x.err > 0 ? 'FAIL' : 'PASS'}</td></tr>`)
        .join('')}</table>`
    : '<p class="muted">Không có bảng lượt test chi tiết.</p>';

  const errorsHtml = errors.length
    ? `<div class="card"><h2>6. Danh sách địa chỉ lỗi chi tiết (${errors.length} mẫu)</h2><div class="tbl-wrap"><table><tr><th>Giờ</th><th>Bài test</th><th>Địa chỉ ảo</th><th>Vật lý (AWE)</th><th>Kỳ vọng</th><th>Thực tế</th><th>XOR</th><th>Hướng lật</th><th>Bit</th><th>Chip</th></tr>${errors
        .map(e => `<tr><td>${esc(e.t)}</td><td>${esc(e.pat)}</td><td><code>${esc(e.va)}</code></td><td><code>${esc(e.pa)}</code></td><td><code>${esc(e.exp)}</code></td><td><code>${esc(e.act)}</code></td><td><code>${esc(e.xor || '')}</code></td><td>${esc(e.flip)}</td><td>${esc(e.bits)}</td><td><b>${esc(e.lane)}</b></td></tr>`)
        .join('')}</table></div></div>`
    : '';

  const badMemHtml = p.badmemory_script
    ? `<div class="card"><h2>Cứu RAM Onboard — Script Windows BadMemoryList</h2><pre id="bmScript">${esc(p.badmemory_script)}</pre></div>`
    : '';

  const relatedHtml = relatedRuns.length > 1
    ? `<div class="card"><h2>Lịch sử đối chiếu (Trước / Sau — cùng Mã ca hoặc Máy)</h2><table><tr><th>Mã báo cáo</th><th>Thời gian</th><th>Độ phủ</th><th>Lỗi / WHEA</th><th>Điểm</th><th>Phân loại</th></tr>${relatedRuns
        .map(r => `<tr${r.share_code === row.share_code ? ' style="background:#1e3a5f"' : ''}><td><a href="/r/${esc(r.share_code)}">${esc(r.share_code)}</a>${r.share_code === row.share_code ? ' (Đang xem)' : ''}</td><td>${new Date(r.created_at * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })}</td><td>${r.tested_mb} MB (${Number(r.coverage_pct || 0).toFixed(0)}%)</td><td class="${r.total_errors > 0 ? 'err' : 'ok'}">${r.total_errors} / ${r.whea_errors}</td><td><b>${r.health_score}/100</b></td><td>${esc(r.classification)}</td></tr>`)
        .join('')}</table></div>`
    : '';

  const dt = new Date((row.created_at || 0) * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' });

  return `<!doctype html><html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
  <title>Báo cáo RAM ${esc(row.share_code)} · RamTest Pro</title>
  <style>
  *{box-sizing:border-box}body{margin:0;background:#0b1120;color:#e2e8f0;font:14px/1.55 "Segoe UI",system-ui,sans-serif;padding:18px}
  .wrap{max-width:1040px;margin:auto}.card{background:#172136;border:1px solid #2a3958;border-radius:12px;padding:18px;margin-bottom:14px}
  .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:10px;margin-bottom:14px}
  .kpi{background:#0f172a;border:1px solid #2a3958;border-radius:10px;padding:12px}.kpi small{color:#94a3b8;display:block;font-size:11px;text-transform:uppercase}.kpi b{font-size:20px;color:#38bdf8}
  h1,h2{color:#38bdf8;margin:0 0 10px}h1{font-size:22px}h2{font-size:16px}
  table{width:100%;border-collapse:collapse;margin-top:6px}th,td{border:1px solid #2a3958;padding:7px 9px;text-align:left;font-size:12.5px}th{background:#0f172a;color:#94a3b8}
  .tbl-wrap{overflow-x:auto}.ok{color:#34d399;font-weight:bold}.err{color:#f87171;font-weight:bold}.warn{color:#fbbf24;font-weight:bold}.muted{color:#94a3b8}
  pre{background:#0f172a;border:1px solid #2a3958;padding:12px;border-radius:8px;overflow:auto;color:#34d399;font-size:12px}
  a{color:#38bdf8;text-decoration:none;font-weight:600}code{color:#7dd3fc}
  .actions{float:right;display:flex;gap:8px}.btn{background:#38bdf8;color:#0b1120;border:none;padding:8px 14px;border-radius:8px;font-weight:700;cursor:pointer;font-size:13px}.btn.sec{background:#334155;color:#fff}
  @media print{.actions{display:none}body{background:#fff;color:#000}.card,.kpi,pre{background:#fff;border-color:#ccc;color:#000}th{background:#f1f5f9;color:#000}}
  </style></head><body><div class="wrap">
  <div class="actions">
    <button class="btn sec" onclick="const b=new Blob([document.documentElement.outerHTML],{type:'text/html'});const a=document.createElement('a');a.href=URL.createObjectURL(b);a.download='BaoCao_RAM_${esc(row.share_code)}.html';a.click()">⬇ Tải HTML</button>
    <button class="btn sec" onclick="navigator.clipboard&&navigator.clipboard.writeText(location.href);this.textContent='Đã copy!'">Copy Link</button>
    <button class="btn" onclick="window.print()">In / Lưu PDF</button>
  </div>
  <h1>Báo cáo chẩn đoán RAM · <code>${esc(row.share_code)}</code> <span class="${row.total_errors === 0 ? 'ok' : 'err'}" style="font-size:15px">[${esc(statusTag)}]</span></h1>
  <p class="muted">${row.case_id ? 'Mã ca: <b>' + esc(row.case_id) + '</b> · ' : ''}Máy: <b>${esc(row.model)}</b> · CPU: <b>${esc(row.cpu)}</b> · ${esc(row.os)} · ${dt} · v${esc(row.version)}</p>
  <div class="grid">
    <div class="kpi"><small>Điểm sức khỏe RAM</small><b style="color:${scoreColor}">${row.health_score} / 100</b><small>${esc(p.mode || 'MAX 100%')}</small></div>
    <div class="kpi"><small>Độ phủ RAM vật lý</small><b>${row.tested_mb} MB (${Number(row.coverage_pct || 0).toFixed(0)}%)</b><small>Tổng ${Number(row.total_gb || 0).toFixed(1)} GB${p.reclaimed_mb > 0 ? ' · Dọn +' + p.reclaimed_mb + ' MB' : ''}</small></div>
    <div class="kpi"><small>Tốc độ TB / Thời lượng</small><b>${Number(p.avg_speed || 0).toFixed(0)} MB/s</b><small>Thời gian: ${fmtDur(p.duration_sec)}</small></div>
    <div class="kpi"><small>Tổng lỗi / WHEA-ECC</small><b style="color:${row.total_errors + row.whea_errors === 0 ? '#34d399' : '#f87171'}">${row.total_errors} / ${row.whea_errors}</b><small>${p.cache_bypass ? 'AVX2/MOVNTI+CLFLUSH' : 'Managed'} · ${p.awe_active ? 'AWE Physical' : 'VirtualAlloc'}</small></div>
  </div>
  <div class="card">
    <h2>1. Kết luận, Định vị thanh/chip lỗi &amp; Khuyến nghị</h2>
    <p class="${row.total_errors === 0 ? 'ok' : 'err'}">${esc(row.verdict)}</p>
    ${targetRamNote ? `<div style="background:#0f172a;border-left:4px solid #f87171;padding:10px 12px;border-radius:6px;margin:10px 0">${targetRamNote}</div>` : ''}
    <p>Phân loại: <b>${esc(row.classification)}</b>${p.on_battery ? ' · <span class="warn">⚠ Cảnh báo: Máy test khi đang dùng Pin</span>' : ''}</p>
    ${details.map(d => `<p>${esc(d)}</p>`).join('')}
    ${recs.map(r => `<p class="warn">${esc(r)}</p>`).join('')}
  </div>
  ${spdHtml}
  ${relatedHtml}
  <div class="card">
    <h2>2. Sơ đồ thanh RAM 2 mặt (Rank 0 / Rank 1) &amp; Ma trận 64-bit</h2>
    <svg width="100%" viewBox="0 0 840 212" xmlns="http://www.w3.org/2000/svg">${svgChips}</svg>
    <svg width="100%" viewBox="0 0 840 120" xmlns="http://www.w3.org/2000/svg" style="margin-top:8px">${svgBits}</svg>
  </div>
  <div class="card">
    <h2>3. Hiệu năng: Băng thông (GB/s) &amp; Độ trễ Pointer-Chasing (L1 → DRAM)</h2>
    <div class="tbl-wrap"><table><tr><th>Write (AVX2/MOVNTI)</th><th>Read (64-bit)</th><th>Copy</th><th>Lý thuyết SMBIOS</th></tr>
    <tr><td><b>${Number(bench.write || 0).toFixed(2)} GB/s</b></td><td><b>${Number(bench.read || 0).toFixed(2)} GB/s</b></td><td><b>${Number(bench.copy || 0).toFixed(2)} GB/s</b></td><td>~${Number(bench.theory || 0).toFixed(1)} GB/s</td></tr></table></div>
    ${svgLat ? `<svg width="100%" viewBox="0 0 840 165" xmlns="http://www.w3.org/2000/svg" style="margin-top:12px">${svgLat}</svg>` : ''}
  </div>
  <div class="card"><h2>4. Thông số thanh RAM (SMBIOS Type 17)</h2><div class="tbl-wrap">${sticksHtml}</div></div>
  <div class="card"><h2>5. Chi tiết các bài test (${patterns.length} lượt)</h2><div class="tbl-wrap">${patternsHtml}</div></div>
  ${wheaHtml}
  ${errorsHtml}
  ${badMemHtml}
  <p class="muted" style="text-align:center">RamTest Pro · TRUONGPHAT · <a href="/">← Quay lại Trung tâm Sổ lỗi &amp; Mọi lần test</a></p>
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
      { latest_version: '2.0.1', notice: '', telemetry_enabled: true },
      { headers: HEADERS }
    );
  }

  if (req.method === 'GET' && path.startsWith('/r/')) {
    const code = path.slice(3).trim().toUpperCase();
    if (!/^TP-[A-Z0-9]{6}$/.test(code)) return reply(404, 'Mã báo cáo không hợp lệ.');
    const row = await env.DB.prepare('SELECT * FROM reports WHERE share_code = ?').bind(code).first();
    if (!row) return reply(404, 'Không tìm thấy báo cáo hoặc báo cáo đã hết hạn (90 ngày).');

    let related = [];
    if (row.case_id) {
      const r = await env.DB.prepare(
        'SELECT share_code, tested_mb, coverage_pct, total_errors, whea_errors, health_score, classification, created_at FROM reports WHERE case_id = ? ORDER BY created_at DESC LIMIT 10'
      ).bind(row.case_id).all();
      related = r.results || [];
    } else if (row.model) {
      const r = await env.DB.prepare(
        'SELECT share_code, tested_mb, coverage_pct, total_errors, whea_errors, health_score, classification, created_at FROM reports WHERE model = ? ORDER BY created_at DESC LIMIT 6'
      ).bind(row.model).all();
      related = r.results || [];
    }

    return new Response(renderPublicReportPage(row, related), {
      headers: { ...HEADERS, 'Content-Type': 'text/html; charset=utf-8' },
    });
  }

  const isIngest = path === '/v1/events' && req.method === 'POST';
  const isReportCreate = path === '/v1/reports' && req.method === 'POST';
  const isOverview = path === '/api/overview' && req.method === 'GET';
  const isHardware = path === '/api/hardware' && req.method === 'GET';
  const isReportsList = path === '/api/reports' && req.method === 'GET';
  const isStats = path === '/api/stats' && req.method === 'GET';
  const isSummary = path === '/api/summary' && req.method === 'GET';
  const isState = path === '/api/state' && req.method === 'POST';

  if (!isIngest && !isReportCreate && !isOverview && !isHardware && !isReportsList && !isStats && !isSummary && !isState) {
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
    const body = await readJson(req, 131072);
    if (!body || !textOk(body.model || '', 64) || !textOk(body.version || '', 24)) return reply(400);
    const shareCode = genShareCode();
    let payloadStr = JSON.stringify(body);
    if (payloadStr.length > 110000 && Array.isArray(body.errors)) {
      body.errors = body.errors.slice(0, 40);
      payloadStr = JSON.stringify(body);
    }
    await db
      .prepare(
        `INSERT INTO reports
         (share_code, case_id, version, model, cpu, os, total_gb, tested_mb, coverage_pct, health_score, total_errors, whea_errors, classification, verdict, payload_json)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`
      )
      .bind(
        shareCode,
        String(body.case_id || '').slice(0, 64),
        String(body.version || '2.0.1').slice(0, 24),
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
        payloadStr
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

  const days = Number(url.searchParams.get('days') || 30);
  const safeDays = [1, 7, 30, 90].includes(days) ? days : 30;

  if (isReportsList) {
    const { results } = await db
      .prepare(
        `SELECT share_code, case_id, version, model, cpu, os, total_gb, tested_mb, coverage_pct,
                health_score, total_errors, whea_errors, classification, verdict, payload_json, created_at,
                date(created_at, 'unixepoch', '+7 hours') day
         FROM reports
         WHERE created_at >= unixepoch() - ?
         ORDER BY created_at DESC LIMIT 500`
      )
      .bind(safeDays * 86400)
      .all();

    const rows = (results || []).map(r => {
      let p = {};
      try { p = JSON.parse(r.payload_json || '{}'); } catch {}
      const lanes = Array.isArray(p.lane_errors) ? p.lane_errors : [0,0,0,0,0,0,0,0];
      const badChips = lanes.map((v, i) => v > 0 ? 'C' + (i + 1) : '').filter(Boolean).join(',');
      let ramSummary = '';
      if (Array.isArray(p.sticks) && p.sticks.length) {
        const s0 = p.sticks[0];
        const allSame = p.sticks.every(s => s.mb === s0.mb && s.mfg === s0.mfg && s.part === s0.part);
        const fmtCap = mb => mb >= 1024 ? `${Math.round(mb / 1024)}G` : `${mb}M`;
        if (allSame) {
          ramSummary = `${p.sticks.length}×${fmtCap(s0.mb || 0)} ${s0.type || ''} ${s0.speed || ''} ${s0.mfg || ''} ${s0.part ? '(' + s0.part + ')' : ''}`.trim();
        } else {
          ramSummary = p.sticks.map(s => `${fmtCap(s.mb || 0)} ${s.type || ''} ${s.mfg || ''} ${s.part || ''}`.trim()).join(' + ');
        }
      }
      const patList = Array.isArray(p.patterns) ? p.patterns : [];
      const patPass = patList.filter(x => !x.err).length;
      const spdWarnCount = Array.isArray(p.spd_warnings) ? p.spd_warnings.length : 0;
      return {
        share_code: r.share_code,
        case_id: r.case_id,
        version: r.version,
        model: r.model,
        cpu: r.cpu,
        ram: ramSummary,
        stick_count: Array.isArray(p.sticks) ? p.sticks.length : 0,
        pat_summary: patList.length ? `${patPass}/${patList.length}` : '--',
        spd_warn: spdWarnCount,
        total_gb: r.total_gb,
        tested_mb: r.tested_mb,
        coverage_pct: r.coverage_pct,
        health_score: r.health_score,
        total_errors: r.total_errors,
        whea_errors: r.whea_errors,
        bad_chips: badChips,
        run_status: p.run_status || (r.total_errors > 0 ? 'FAIL' : (r.whea_errors > 0 ? 'WHEA' : 'PASS')),
        duration_sec: p.duration_sec || 0,
        avg_speed: p.avg_speed || 0,
        classification: r.classification,
        day: r.day,
        created_at: r.created_at,
      };
    });
    return Response.json({ rows }, { headers: HEADERS });
  }

  if (isStats) {
    const { results } = await db
      .prepare('SELECT model, total_errors, whea_errors, health_score, payload_json FROM reports WHERE created_at >= unixepoch() - ? LIMIT 1000')
      .bind(safeDays * 86400)
      .all();
    const chipTotals = [0, 0, 0, 0, 0, 0, 0, 0];
    const mfgMap = new Map();
    for (const r of results || []) {
      let p = {};
      try { p = JSON.parse(r.payload_json || '{}'); } catch {}
      if (Array.isArray(p.lane_errors)) {
        for (let i = 0; i < 8; i++) chipTotals[i] += Number(p.lane_errors[i] || 0);
      }
      const mfg = (Array.isArray(p.sticks) && p.sticks.length && p.sticks[0].mfg) ? p.sticks[0].mfg : 'Unknown';
      const cur = mfgMap.get(mfg) || { mfg, total: 0, failed: 0 };
      cur.total++;
      if (r.total_errors > 0 || r.whea_errors > 0) cur.failed++;
      mfgMap.set(mfg, cur);
    }
    return Response.json(
      { chip_totals: chipTotals, manufacturers: [...mfgMap.values()].sort((a, b) => b.failed - a.failed || b.total - a.total) },
      { headers: HEADERS }
    );
  }

  if (isHardware) {
    const { results } = await db
      .prepare(
        `SELECT model, cpu, count(*) total_runs,
                sum(CASE WHEN total_errors > 0 OR whea_errors > 0 THEN 1 ELSE 0 END) fault_runs,
                min(health_score) min_score, round(avg(coverage_pct), 1) avg_cov, max(created_at) last
         FROM reports WHERE created_at >= unixepoch() - ?
         GROUP BY model, cpu
         ORDER BY fault_runs DESC, total_runs DESC LIMIT 300`
      )
      .bind(safeDays * 86400)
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
    .bind(safeDays * 86400)
    .all();

  return Response.json({ rows: results || [] }, { headers: HEADERS });
}
