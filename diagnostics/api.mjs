const CODES = new Set([
  'panic', 'bsod_recovery', 'startup', 'admin', 'awe_error', 'cache_bypass_error',
  'alloc_error', 'engine_error', 'ram_fault', 'whea_fault',
  'smbios_error', 'update_check', 'update_download', 'update_apply', 'test'
]);
const STATES = new Set(['open', 'working', 'fixed']);
const REPAIR_STATES = {
  open: 'Chờ kiểm tra / Mới',
  chip_replaced: 'Đã thay chip nhớ',
  pfn_locked: 'Đã khóa PFN Onboard',
  spd_flashed: 'Đã nạp lại SPD',
  cleaned_xmp: 'Đã vệ sinh / Hạ XMP',
  warranty_done: 'Hoàn tất · Bảo hành OK'
};

async function sha256Hex(str) {
  const bytes = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(str));
  return [...new Uint8Array(bytes)].map(b => b.toString(16).padStart(2, '0')).join('');
}

function genEditToken() {
  const b = new Uint8Array(12);
  crypto.getRandomValues(b);
  return [...b].map(x => x.toString(16).padStart(2, '0')).join('');
}

let _extraTablesOk = false;
async function ensureExtraTables(db) {
  if (_extraTablesOk) return;
  try {
    await db.prepare('CREATE TABLE IF NOT EXISTS report_meta (share_code TEXT PRIMARY KEY, token_hash TEXT NOT NULL, repair_state TEXT NOT NULL DEFAULT \'open\', tech_note TEXT NOT NULL DEFAULT \'\', updated_at INTEGER DEFAULT (unixepoch()))').run();
    await db.prepare('CREATE TABLE IF NOT EXISTS stick_history (sn TEXT NOT NULL, share_code TEXT NOT NULL, part TEXT NOT NULL DEFAULT \'\', mfg TEXT NOT NULL DEFAULT \'\', model TEXT NOT NULL DEFAULT \'\', total_errors INTEGER NOT NULL DEFAULT 0, bad_chips TEXT NOT NULL DEFAULT \'\', created_at INTEGER DEFAULT (unixepoch()), PRIMARY KEY(sn, share_code))').run();
    await db.prepare('CREATE INDEX IF NOT EXISTS idx_stick_sn ON stick_history(sn)').run();
    _extraTablesOk = true;
  } catch {}
}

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

function makeQrSvg(text, pixelSize = 104) {
  const bytes = new TextEncoder().encode(String(text || ''));
  const dataCwsT = [0, 19, 34, 55, 80, 108];
  const ecCwsT = [0, 7, 10, 15, 20, 26];
  let ver = 0;
  for (let v = 1; v <= 5; v++) {
    if (bytes.length <= ((dataCwsT[v] * 8 - 12) >> 3)) { ver = v; break; }
  }
  if (!ver) return '';

  const gfExp = new Uint8Array(512), gfLog = new Uint8Array(256);
  let x = 1;
  for (let i = 0; i < 255; i++) { gfExp[i] = x; gfLog[x] = i; x <<= 1; if (x & 0x100) x ^= 0x11d; }
  for (let i = 255; i < 512; i++) gfExp[i] = gfExp[i - 255];
  const gfMul = (a, b) => (a && b) ? gfExp[gfLog[a] + gfLog[b]] : 0;

  const dataCws = dataCwsT[ver], ecCws = ecCwsT[ver], size = 17 + 4 * ver;
  const gen = new Uint8Array(ecCws + 1); gen[0] = 1;
  for (let i = 0; i < ecCws; i++) {
    for (let j = i + 1; j >= 1; j--) gen[j] ^= gfMul(gen[j - 1], gfExp[i]);
  }

  const bits = [];
  const pushB = (val, n) => { for (let i = n - 1; i >= 0; i--) bits.push((val >> i) & 1); };
  pushB(4, 4); pushB(bytes.length, 8);
  for (const b of bytes) pushB(b, 8);
  pushB(0, Math.min(4, dataCws * 8 - bits.length));
  while (bits.length & 7) bits.push(0);
  const dataBytes = new Uint8Array(dataCws);
  let cwIdx = 0;
  for (let i = 0; i < bits.length; i += 8) {
    let v = 0; for (let k = 0; k < 8; k++) v = (v << 1) | bits[i + k]; dataBytes[cwIdx++] = v;
  }
  let tog = false;
  while (cwIdx < dataCws) { dataBytes[cwIdx++] = tog ? 0x11 : 0xec; tog = !tog; }

  const rem = new Uint8Array(ecCws);
  for (let i = 0; i < dataBytes.length; i++) {
    const lead = dataBytes[i] ^ rem[0];
    rem.copyWithin(0, 1); rem[ecCws - 1] = 0;
    if (lead) for (let j = 0; j < ecCws; j++) rem[j] ^= gfMul(gen[j + 1], lead);
  }
  const stream = new Uint8Array(dataCws + ecCws);
  stream.set(dataBytes, 0); stream.set(rem, dataCws);

  const mod = Array.from({ length: size }, () => new Uint8Array(size));
  const func = Array.from({ length: size }, () => new Uint8Array(size));
  const placeFinder = (r0, c0) => {
    for (let dr = -1; dr <= 7; dr++) for (let dc = -1; dc <= 7; dc++) {
      const r = r0 + dr, c = c0 + dc;
      if (r < 0 || c < 0 || r >= size || c >= size) continue;
      func[r][c] = 1;
      mod[r][c] = (dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6 && (dr === 0 || dr === 6 || dc === 0 || dc === 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4))) ? 1 : 0;
    }
  };
  placeFinder(0, 0); placeFinder(0, size - 7); placeFinder(size - 7, 0);
  if (ver >= 2) {
    const cr = size - 7, cc = size - 7;
    for (let dr = -2; dr <= 2; dr++) for (let dc = -2; dc <= 2; dc++) {
      func[cr + dr][cc + dc] = 1;
      mod[cr + dr][cc + dc] = (Math.abs(dr) === 2 || Math.abs(dc) === 2 || (dr === 0 && dc === 0)) ? 1 : 0;
    }
  }
  for (let i = 8; i < size - 8; i++) {
    func[6][i] = 1; mod[6][i] = (i & 1) === 0 ? 1 : 0;
    func[i][6] = 1; mod[i][6] = (i & 1) === 0 ? 1 : 0;
  }
  func[size - 8][8] = 1; mod[size - 8][8] = 1;
  const drawFmt = (m, f, maskId) => {
    const d = (1 << 3) | (maskId & 7);
    let r = d << 10;
    for (let i = 14; i >= 10; i--) if ((r >> i) & 1) r ^= (0x537 << (i - 10));
    const fmt = ((d << 10) | r) ^ 0x5412;
    for (let i = 0; i <= 5; i++) {
      const bit = (fmt >> (14 - i)) & 1;
      m[8][i] = bit; m[size - 1 - i][8] = bit; if (f) { f[8][i] = 1; f[size - 1 - i][8] = 1; }
    }
    const b8 = (fmt >> 8) & 1, b7 = (fmt >> 7) & 1, b6 = (fmt >> 6) & 1;
    m[8][7] = b8; m[size - 7][8] = b8; m[8][8] = b7; m[8][size - 8] = b7; m[7][8] = b6; m[8][size - 7] = b6;
    if (f) { f[8][7] = f[size - 7][8] = f[8][8] = f[8][size - 8] = f[7][8] = f[8][size - 7] = 1; }
    for (let i = 0; i <= 5; i++) {
      const bit = (fmt >> (5 - i)) & 1;
      m[5 - i][8] = bit; m[8][size - 6 + i] = bit; if (f) { f[5 - i][8] = 1; f[8][size - 6 + i] = 1; }
    }
  };
  drawFmt(mod, func, 0);

  let bp = 0, up = true; const totB = stream.length * 8;
  for (let cr = size - 1; cr >= 1; cr -= 2) {
    if (cr === 6) cr = 5;
    for (let s = 0; s < size; s++) {
      const r = up ? (size - 1 - s) : s;
      for (let dc = 0; dc < 2; dc++) {
        const c = cr - dc;
        if (!func[r][c]) {
          mod[r][c] = bp < totB ? ((stream[bp >> 3] >> (7 - (bp & 7))) & 1) : 0;
          bp++;
        }
      }
    }
    up = !up;
  }

  const maskFn = [
    (r, c) => ((r + c) & 1) === 0, (r) => (r & 1) === 0, (_, c) => (c % 3) === 0, (r, c) => ((r + c) % 3) === 0,
    (r, c) => (((r >> 1) + Math.floor(c / 3)) & 1) === 0, (r, c) => ((r * c) & 1) + ((r * c) % 3) === 0,
    (r, c) => (((r * c) & 1) + ((r * c) % 3)) % 2 === 0, (r, c) => (((r + c) & 1) + ((r * c) % 3)) % 2 === 0
  ];
  let best = mod, bestPen = 1e9;
  for (let mId = 0; mId < 8; mId++) {
    const cand = mod.map((row, r) => row.map((v, c) => func[r][c] ? v : (v ^ (maskFn[mId](r, c) ? 1 : 0))));
    drawFmt(cand, null, mId);
    let pen = 0;
    for (let r = 0; r < size; r++) {
      let rc = 1, rr = 1;
      for (let c = 1; c < size; c++) {
        rc = cand[r][c] === cand[r][c - 1] ? rc + 1 : (pen += rc >= 5 ? 3 + rc - 5 : 0, 1);
        rr = cand[c][r] === cand[c - 1][r] ? rr + 1 : (pen += rr >= 5 ? 3 + rr - 5 : 0, 1);
      }
      if (rc >= 5) pen += 3 + rc - 5; if (rr >= 5) pen += 3 + rr - 5;
    }
    if (pen < bestPen) { bestPen = pen; best = cand; }
  }

  const q = 3, full = size + q * 2;
  let path = '';
  for (let r = 0; r < size; r++) for (let c = 0; c < size; c++) if (best[r][c]) path += `M${c + q},${r + q}h1v1h-1z`;
  return `<svg width="${pixelSize}" height="${pixelSize}" viewBox="0 0 ${full} ${full}" shape-rendering="crispEdges" xmlns="http://www.w3.org/2000/svg"><rect width="${full}" height="${full}" rx="1" fill="#fff"/><path fill="#0F1114" d="${path}"/></svg>`;
}

function renderPublicReportPage(row, relatedRuns = [], baseOrigin = 'https://ramtestpro-reports.bangachieu2.workers.dev', meta = null, serialHist = []) {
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
  const spdDump = p.spd_dump && typeof p.spd_dump === 'object' ? p.spd_dump : null;
  const dimmLoc = p.dimm_locate && typeof p.dimm_locate === 'object' ? p.dimm_locate : null;
  const therm = p.thermal && typeof p.thermal === 'object' ? p.thermal : null;
  const treeSteps = Array.isArray(p.decision_tree) ? p.decision_tree : [];
  const addrFault = p.addr_fault && typeof p.addr_fault === 'object' ? p.addr_fault : null;
  const xmpCheck = p.xmp_check && typeof p.xmp_check === 'object' ? p.xmp_check : null;
  const bsodInfo = p.bsod && typeof p.bsod === 'object' ? p.bsod : null;
  const qrSvg = makeQrSvg(`${baseOrigin}/r/${row.share_code}`, 102);
  const wheaMsgs = Array.isArray(p.whea_messages) ? p.whea_messages : [];
  const bench = p.bench || {};
  const lat = Array.isArray(p.latency) ? p.latency : [];
  const statusTag = p.run_status || (row.total_errors > 0 ? 'FAIL' : (row.whea_errors > 0 ? 'WHEA' : 'PASS'));
  const scoreColor = row.health_score >= 90 ? '#4AC26B' : (row.health_score >= 60 ? '#E3B341' : '#E84D4A');
  const badChipNames = lanes.map((v, i) => v > 0 ? `C${i + 1} (bit ${i * 8}-${i * 8 + 7}: ${v} lỗi)` : '').filter(Boolean);
  const isLpddr = sticks.some(s => String(s.type || '').toUpperCase().includes('LPDDR'));
  let targetRamNote = '';
  if (row.total_errors > 0 || row.whea_errors > 0) {
    if (isLpddr) {
      const s0 = sticks[0] || {};
      targetRamNote = `<b>[ONBOARD]</b> RAM HÀN ONBOARD (${esc(s0.type || 'LPDDR')} ${esc(s0.speed || '')} MT/s | ${esc(s0.mfg || '')} <code>${esc(s0.part || '')}</code>): Lỗi trên byte lane <b>${esc(badChipNames.join(', ') || 'chưa rõ')}</b>.<br><b>[Hướng xử lý]</b> Nếu lỗi ít địa chỉ, dùng script <code>bcdedit {badmemory}</code> bên dưới để khóa trang vật lý hỏng; nếu lỗi nặng cả lane, cần đóng/thay chip nhớ tương ứng trên mainboard.`;
    } else if (sticks.length === 1) {
      const s = sticks[0];
      targetRamNote = `<b>[CHỐT THANH LỖI]</b> <b>${esc(s.slot)} — ${esc(s.mb)} MB ${esc(s.type)} ${esc(s.speed)} MT/s | ${esc(s.mfg)} (<code>${esc(s.part)}</code>)</b>` +
        (badChipNames.length ? `<br><b>[Vị trí chip lỗi]</b> <b>${esc(badChipNames.join(' | '))}</b> (nếu RAM 2 mặt Rank 0/1 cần test nhiệt ~60°C hoặc test đối xứng để phân biệt mặt trước C vs mặt sau CB).` : '');
    } else if (sticks.length > 1) {
      const stickList = sticks.map(s => `${esc(s.slot)}: ${esc(s.mb)}MB ${esc(s.mfg)} ${esc(s.part)}`).join(' | ');
      targetRamNote = `<b>[CẢNH BÁO]</b> ĐANG CẮM ${sticks.length} THANH XEN KẼ KÊNH (${stickList}): Windows không phân biệt được thanh nào đang lỗi ở lane <b>${esc(badChipNames.join(', '))}</b>.<br><b>[Bắt buộc]</b> Tháo ra test <b>TỪNG THANH MỘT</b> để chốt chính xác thanh hỏng trước khi nhấc chip hoặc đổi bảo hành.`;
    } else {
      targetRamNote = `<b>[Chip lỗi]</b> Phát hiện lỗi ở lane <b>${esc(badChipNames.join(', ') || 'chưa rõ')}</b> (SMBIOS không trả danh sách khe RAM — kiểm tra trực tiếp thanh RAM đang gắn trên máy).`;
    }
  }

  // Dual-Rank PCB SVG
  let svgChips = '';
  for (let side = 0; side < 2; side++) {
    const yOff = side * 105;
    svgChips += `<text x="14" y="${yOff + 14}" fill="#8E97A4" font-size="11" font-weight="600" font-family="Segoe UI">${side === 0 ? 'Mặt trước (Rank 0 — C1..C8)' : 'Mặt sau (Rank 1 — Đối diện C1B..C8B)'}</text>`;
    svgChips += `<rect x="10" y="${yOff + 20}" width="820" height="78" rx="2" fill="#16261E" stroke="#2E523F" stroke-width="1.5"/>`;
    for (let i = 0; i < 8; i++) {
      const cnt = lanes[i] || 0;
      const suspect = cnt > 0 && (side === 1 || sticks.length > 1);
      const fill = cnt > 0 ? (suspect ? '#2E2412' : '#2D1416') : '#1B1E24';
      const stroke = cnt > 0 ? (suspect ? '#E3B341' : '#E84D4A') : '#304A3D';
      const x = 30 + i * 98;
      svgChips += `<rect x="${x}" y="${yOff + 29}" width="86" height="54" rx="1" fill="${fill}" stroke="${stroke}" stroke-width="1.5"/>`;
      svgChips += `<circle cx="${x + 6}" cy="${yOff + 77}" r="2" fill="#8E97A4"/>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 48}" fill="#E8ECF2" font-size="13" font-weight="bold" font-family="Consolas" text-anchor="middle">${side === 0 ? 'C' + (i + 1) : 'C' + (i + 1) + 'B'}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 63}" fill="#8E97A4" font-size="9.5" font-family="Consolas" text-anchor="middle">bit ${i * 8}-${i * 8 + 7}</text>`;
      svgChips += `<text x="${x + 43}" y="${yOff + 77}" fill="${cnt > 0 ? (suspect ? '#E3B341' : '#E84D4A') : '#4AC26B'}" font-size="9.5" font-family="Consolas" text-anchor="middle">${cnt > 0 ? cnt + ' lỗi' : 'OK'}</text>`;
    }
  }

  // 64-bit LED Matrix SVG
  let svgBits = '';
  for (let bit = 0; bit < 64; bit++) {
    const r = Math.floor(bit / 16), c = bit % 16;
    const bx = 12 + c * 51, by = 6 + r * 28;
    const bad = badBits.has(bit);
    svgBits += `<rect x="${bx}" y="${by}" width="46" height="22" rx="1" fill="${bad ? '#2D1416' : '#122018'}" stroke="${bad ? '#E84D4A' : '#304A3D'}"/>`;
    svgBits += `<text x="${bx + 23}" y="${by + 15}" fill="${bad ? '#E8ECF2' : '#4AC26B'}" font-size="10" font-family="Consolas,monospace" font-weight="bold" text-anchor="middle">${String(bit).padStart(2, '0')}</text>`;
  }

  // Latency Ladder Bar SVG
  let svgLat = '';
  if (lat.length) {
    const maxNs = Math.max(10, ...lat.map(x => Number(x.ns || 0)));
    const bw = 82, gap = 18;
    svgLat += `<rect x="0" y="0" width="840" height="165" fill="#0F1114" stroke="#303540" rx="2"/>`;
    lat.forEach((pt, i) => {
      const ns = Number(pt.ns || 0);
      const h = Math.max(8, Math.round((ns / maxNs) * 98));
      const x = 24 + i * (bw + gap), y = 124 - h;
      const col = pt.tier === 'L1 Cache' ? '#7DAEF8' : (pt.tier === 'L2 Cache' ? '#4A80C4' : (pt.tier === 'L3 Cache' ? '#E3B341' : '#4AC26B'));
      svgLat += `<rect x="${x}" y="${y}" width="${bw}" height="${h}" rx="0" fill="${col}"/>`;
      svgLat += `<text x="${x + bw / 2}" y="${y - 5}" fill="#E8ECF2" font-size="11" font-family="Consolas" font-weight="bold" text-anchor="middle">${ns.toFixed(2)}ns</text>`;
      svgLat += `<text x="${x + bw / 2}" y="140" fill="#8E97A4" font-size="10.5" font-family="Consolas" text-anchor="middle">${esc(pt.label)}</text>`;
      svgLat += `<text x="${x + bw / 2}" y="155" fill="${col}" font-size="9.5" font-family="Segoe UI" font-weight="600" text-anchor="middle">${esc(pt.tier)}</text>`;
    });
  }

  const sticksHtml = sticks.length
    ? `<table><tr><th>Khe</th><th>Bank</th><th>Dung lượng</th><th>Loại</th><th>Tốc độ</th><th>Hãng</th><th>Mã linh kiện (Part)</th><th>Serial</th><th>Width / Áp</th><th>ECC</th></tr>${sticks
        .map(s => `<tr><td>${esc(s.slot)}</td><td>${esc(s.bank || '')}</td><td class="num">${esc(s.mb)} MB</td><td>${esc(s.type)}${s.onboard ? ' (Onboard)' : ''}</td><td class="num">${esc(s.speed)} MT/s</td><td>${esc(s.mfg)}</td><td><code>${esc(s.part)}</code></td><td><code>${esc(s.sn || '--')}</code></td><td class="num">${s.dw ? s.dw + '/' + s.tw + 'b' : '--'}${s.volt_mv ? ' | ' + (s.volt_mv / 1000).toFixed(2) + 'V' : ''}</td><td>${s.ecc ? 'Có' : 'Không'}</td></tr>`)
        .join('')}</table>`
    : '<p class="muted">Không đọc được bảng SMBIOS Type 17.</p>';

  const rStateKey = (meta && meta.repair_state) ? meta.repair_state : (p.repair_state || 'open');
  const rStateLabel = REPAIR_STATES[rStateKey] || REPAIR_STATES.open;
  const rNoteTxt = (meta && meta.tech_note) ? meta.tech_note : (p.tech_note || '');
  const repairMetaHtml = `<div style="margin-top:8px;padding:8px 12px;border-radius:2px;background:#0F1114;border:1px solid #303540;display:flex;align-items:center;gap:10px;flex-wrap:wrap">
    <span class="pill ${rStateKey === 'warranty_done' || rStateKey === 'chip_replaced' || rStateKey === 'pfn_locked' ? 'ok' : 'warn'}" id="repBadge">${esc(rStateLabel)}</span>
    <span id="repNote" class="muted">${rNoteTxt ? esc(rNoteTxt) : 'Chưa có ghi chú kỹ thuật viên.'}</span>
    <span id="repEditBox" style="margin-left:auto;display:none;gap:6px;align-items:center;flex-wrap:wrap" class="actions">
      <select id="selRepState" style="background:#14161A;color:#E8ECF2;border:1px solid #303540;padding:4px 8px;border-radius:2px;font-size:12px">
        ${Object.entries(REPAIR_STATES).map(([k, v]) => `<option value="${k}"${k === rStateKey ? ' selected' : ''}>${esc(v)}</option>`).join('')}
      </select>
      <input id="inpRepNote" value="${esc(rNoteTxt)}" placeholder="Ghi chú sửa chữa / tem BH..." style="background:#14161A;color:#E8ECF2;border:1px solid #303540;padding:4px 8px;border-radius:2px;font-size:12px;width:190px">
      <button class="btn sec" style="padding:4px 10px;font-size:12px" onclick="saveRepairMeta()">Lưu</button>
    </span>
  </div>`;

  const serialHistHtml = Array.isArray(serialHist) && serialHist.length > 0
    ? `<div class="card"><h2>Lịch sử thanh RAM theo Serial Number (Phát hiện tái bảo hành / Đổi máy)</h2>
      <div class="tbl-wrap"><table><tr><th>Serial Number</th><th>Mã phiếu</th><th>Thời gian</th><th>Máy</th><th>Chip lỗi</th><th>Tổng lỗi</th></tr>${serialHist
        .map(h => `<tr><td><code>${esc(h.sn)}</code></td><td><a href="/r/${esc(h.share_code)}">${esc(h.share_code)}</a></td><td class="num">${new Date(h.created_at * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })}</td><td>${esc(h.model)}</td><td><b>${esc(h.bad_chips || 'OK')}</b></td><td class="num ${h.total_errors > 0 ? 'err' : 'ok'}">${h.total_errors}</td></tr>`)
        .join('')}</table></div></div>`
    : '';

  const spdDumpHtml = spdDump
    ? `<h3 style="color:#7DAEF8;margin:14px 0 6px;font-size:13.5px">Phân tích chuyên sâu file Dump SPD (<code>${esc(spdDump.file || 'dump.bin')}</code>)</h3>
      <div class="tbl-wrap"><table><tr><th>Chuẩn / Dạng</th><th>Hãng Module</th><th>Hãng Die Chip</th><th>Part Number</th><th>Cấu trúc (Geometry)</th><th>Timing JEDEC</th><th>Profile</th><th>CRC-16</th></tr>
      <tr><td><b>${esc(spdDump.gen)} ${esc(spdDump.mod_type)}</b> (${esc(spdDump.volt)})</td><td>${esc(spdDump.mod_mfg)}</td><td><b>${esc(spdDump.die_mfg)}</b></td><td><code>${esc(spdDump.part)}</code></td><td>${esc(spdDump.geom)}</td><td>${esc(spdDump.timing)}</td><td>${esc(spdDump.profile)}</td><td class="${spdDump.crc_ok ? 'ok' : 'err'}">${esc(spdDump.crc_text)}</td></tr></table></div>` +
      (Array.isArray(spdDump.linter) && spdDump.linter.length ? spdDump.linter.map(w => `<p class="warn">[Linter] ${esc(w)}</p>`).join('') : '')
    : '';

  const spdHtml = `<div class="card"><h2>Kiểm tra SPD / Firmware RAM (SMBIOS Integrity &amp; JEDEC Dump)</h2>${
    spdWarns.length
      ? spdWarns.map(w => `<p class="warn">[Cảnh báo] ${esc(w)}</p>`).join('')
      : `<p class="ok">[OK] SPD / SMBIOS bình thường — Đọc đủ thông số thanh RAM, không phát hiện lệch dung lượng hay tốc độ 0 MT/s.</p>`
  }${spdDumpHtml}${
    (spdWarns.length || (spdDump && !spdDump.crc_ok))
      ? `<p class="muted" style="margin-top:10px"><b>[Khuyến nghị nạp SPD/FW]</b> Dùng mạch nạp SPD ngoài (Arduino <a href="https://github.com/1a2m3/SPD-Reader-Writer" target="_blank">SPD-Reader-Writer</a>, RT809H hoặc CH341A + đế chuyển), sửa CRC-16 trực tiếp trong <a href="/">SPD/FW Lab</a> hoặc đọc file <code>.bin</code> từ thanh RAM <b>cùng mã Part Number</b> còn sống rồi nạp sang (thay chip EEPROM mới nếu bị khóa ghi PSWP).</p>`
      : ''
  }</div>`;

  const dimmLocHtml = dimmLoc && (dimmLoc.ch_a + dimmLoc.ch_b > 0 || dimmLoc.verdict)
    ? `<div class="card"><h2>Định vị Kênh / Rank / Bank / Row (Giải mã địa chỉ vật lý - DIMM)</h2>
      <p><b>Hồ sơ IMC:</b> ${esc(dimmLoc.profile || '--')} | <b>Độ tin cậy:</b> <span class="${dimmLoc.conf_col === 'ok' ? 'ok' : (dimmLoc.conf_col === 'err' ? 'err' : 'warn')}">${esc(dimmLoc.conf || '--')}</span> | <b>Kênh A / B:</b> <span class="num">${esc(dimmLoc.ch_a || 0)} / ${esc(dimmLoc.ch_b || 0)}</span> | <b>Rank 0 / 1:</b> <span class="num">${esc(dimmLoc.r0 || 0)} / ${esc(dimmLoc.r1 || 0)}</span></p>
      <p class="${dimmLoc.conf_col === 'err' ? 'err' : 'warn'}">${esc(dimmLoc.verdict || '')}</p></div>`
    : '';

  let thermHtml = '';
  if (therm) {
    const pts = Array.isArray(therm.pts) ? therm.pts : [];
    let svgTherm = '';
    if (pts.length >= 2) {
      let maxT = 70, minT = 25, maxE = 1, maxS = Math.max(1, Number(pts[pts.length - 1].s || 1));
      pts.forEach(pt => {
        if (pt.c != null && pt.c > maxT) maxT = pt.c;
        if (pt.r != null && pt.r > maxT) maxT = pt.r;
        if (pt.e > maxE) maxE = pt.e;
      });
      const cPts = [], rPts = [], ePts = [];
      pts.forEach(pt => {
        const x = (40 + (Number(pt.s || 0) / maxS) * 760).toFixed(1);
        ePts.push(`${x},${(140 - (Number(pt.e || 0) / maxE) * 115).toFixed(1)}`);
        if (pt.c != null) cPts.push(`${x},${(140 - ((pt.c - minT) / Math.max(1, maxT - minT)) * 115).toFixed(1)}`);
        if (pt.r != null) rPts.push(`${x},${(140 - ((pt.r - minT) / Math.max(1, maxT - minT)) * 115).toFixed(1)}`);
      });
      svgTherm = `<svg width="100%" viewBox="0 0 840 165" xmlns="http://www.w3.org/2000/svg" style="margin-top:8px">
        <rect x="40" y="20" width="760" height="120" fill="#0F1114" stroke="#303540"/>
        <line x1="40" y1="50" x2="800" y2="50" stroke="#242933" stroke-dasharray="2,4"/><line x1="40" y1="80" x2="800" y2="80" stroke="#242933" stroke-dasharray="2,4"/><line x1="40" y1="110" x2="800" y2="110" stroke="#242933" stroke-dasharray="2,4"/>
        ${pts[pts.length - 1].e > 0 ? `<polyline fill="none" stroke="#E84D4A" stroke-width="2.0" points="${ePts.join(' ')}"/>` : ''}
        ${cPts.length >= 2 ? `<polyline fill="none" stroke="#E3B341" stroke-width="1.8" points="${cPts.join(' ')}"/>` : ''}
        ${rPts.length >= 2 ? `<polyline fill="none" stroke="#7DAEF8" stroke-width="2.0" points="${rPts.join(' ')}"/>` : ''}
        <rect x="42" y="6" width="8" height="8" fill="#E3B341"/><text x="54" y="14" fill="#E3B341" font-size="11" font-family="Segoe UI">CPU °C</text>
        <rect x="110" y="6" width="8" height="8" fill="#7DAEF8"/><text x="122" y="14" fill="#7DAEF8" font-size="11" font-family="Segoe UI">RAM °C</text>
        <rect x="180" y="6" width="8" height="8" fill="#E84D4A"/><text x="192" y="14" fill="#E84D4A" font-size="11" font-family="Segoe UI">Lỗi tích lũy (max ${maxE})</text>
        <text x="40" y="156" fill="#8E97A4" font-size="10" font-family="Consolas">0s</text>
        <text x="772" y="156" fill="#8E97A4" font-size="10" font-family="Consolas">${Math.round(maxS)}s</text>
      </svg>`;
    }
    const cRange = therm.cpu_max != null ? `${Math.round(therm.cpu_min)}–${Math.round(therm.cpu_max)}°C` : '--';
    const rRange = therm.ram_max != null ? `${Math.round(therm.ram_min)}–${Math.round(therm.ram_max)}°C` : '--';
    const vTxt = `${therm.vcore_max != null ? Number(therm.vcore_max).toFixed(2) + 'V' : '--'} / ${therm.vdimm_max != null ? Number(therm.vdimm_max).toFixed(2) + 'V' : '--'}`;
    thermHtml = `<div class="card"><h2>Nhiệt độ &amp; Điện áp trong lúc test (Phân biệt Lỗi Nóng vs Lỗi Cứng)</h2>
      <p><b>Nguồn:</b> ${esc(therm.source || '--')} | <b>Phân loại:</b> <span class="${therm.col === 'ok' ? 'ok' : (therm.col === 'err' ? 'err' : 'warn')}">${esc(therm.cls || '--')}</span> | <b>CPU:</b> <span class="num">${cRange}</span> | <b>RAM:</b> <span class="num">${rRange}</span> | <b>Vcore/VDIMM:</b> <span class="num">${vTxt}</span></p>
      <p>${esc(therm.verdict || '')}</p>${svgTherm}</div>`;
  }

  const wheaHtml = `<div class="card"><h2>Nhật ký phần cứng Windows (WHEA-Logger / ECC)</h2>${
    row.whea_errors > 0
      ? `<p class="err">Phát hiện ${row.whea_errors} sự kiện WHEA/ECC trong lúc kiểm tra:</p><pre>${esc(wheaMsgs.join('\n') || 'Có sự kiện WHEA trong Event Viewer (System).')}</pre>`
      : `<p class="ok">[OK] 0 sự kiện lỗi phần cứng WHEA/ECC được ghi nhận.</p>`
  }</div>`;

  const bsodHtml = bsodInfo
    ? `<div class="card"><h2>Lịch sử BSOD Minidump &amp; BugCheck (${bsodInfo.total || 0} sự cố / 30 ngày)</h2>
      <p class="${bsodInfo.ram_likely > 0 ? 'err' : 'ok'}">${esc(bsodInfo.summary || '')}</p>
      ${Array.isArray(bsodInfo.items) && bsodInfo.items.length
        ? `<div class="tbl-wrap"><table><tr><th>Thời gian</th><th>Mã BugCheck</th><th>Tên lỗi</th><th>Nghi RAM</th><th>Nguồn</th><th>Nhận định</th></tr>${bsodInfo.items
            .map(b => `<tr><td>${esc(b.time)}</td><td><code>${esc(b.code)}</code></td><td><b>${esc(b.name)}</b></td><td class="${b.ram ? 'err' : 'warn'}">${b.ram ? 'Rất cao' : 'Khác'}</td><td>${esc(b.src)}</td><td>${esc(b.hint)}</td></tr>`)
            .join('')}</table></div>`
        : ''}</div>`
    : '';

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
        .map(r => `<tr${r.share_code === row.share_code ? ' style="background:#1F2B3E"' : ''}><td><a href="/r/${esc(r.share_code)}">${esc(r.share_code)}</a>${r.share_code === row.share_code ? ' (Đang xem)' : ''}</td><td class="num">${new Date(r.created_at * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })}</td><td class="num">${r.tested_mb} MB (${Number(r.coverage_pct || 0).toFixed(0)}%)</td><td class="num ${r.total_errors > 0 ? 'err' : 'ok'}">${r.total_errors} / ${r.whea_errors}</td><td class="num"><b>${r.health_score}/100</b></td><td>${esc(r.classification)}</td></tr>`)
        .join('')}</table></div>`
    : '';

  const dt = new Date((row.created_at || 0) * 1000).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' });

  return `<!doctype html><html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
  <title>Báo cáo RAM ${esc(row.share_code)} | RamTest Pro</title>
  <style>
  *{box-sizing:border-box}
  body{margin:0;background:#14161A;color:#E8ECF2;font:13.5px/1.5 "Segoe UI",system-ui,sans-serif;padding:18px}
  .wrap{max-width:1100px;margin:auto}
  .hero{background:#0F1114;border:1px solid #303540;border-radius:3px;padding:16px 18px;margin-bottom:14px;display:flex;align-items:flex-start;justify-content:space-between;gap:14px;flex-wrap:wrap}
  .card{background:#1B1E24;border:1px solid #303540;border-radius:3px;padding:16px 18px;margin-bottom:14px}
  .grid{display:grid;grid-template-columns:repeat(4,1fr);gap:1px;background:#303540;border:1px solid #303540;border-radius:3px;overflow:hidden;margin-bottom:14px}
  .kpi{background:#0F1114;padding:12px 14px;border-left:2px solid var(--accent,#7DAEF8)}
  .kpi small{color:#8E97A4;display:block;font-size:11.5px;font-weight:600}
  .kpi b{display:block;font:700 20px/1.2 Consolas,"Cascadia Mono",monospace;font-variant-numeric:tabular-nums;color:#E8ECF2;margin:3px 0}
  h1{color:#E8ECF2;font-size:19px;margin:0 0 8px;display:flex;align-items:center;gap:8px;flex-wrap:wrap}
  h2{color:#7DAEF8;font-size:15px;margin:0 0 10px;padding-bottom:6px;border-bottom:1px solid #303540}
  table{width:100%;border-collapse:collapse;margin-top:6px}th,td{border:1px solid #303540;padding:7px 9px;text-align:left;font-size:12.5px}th{background:#0F1114;color:#8E97A4;font-size:11.5px;font-weight:600}
  .tbl-wrap{overflow-x:auto}.ok{color:#4AC26B;font-weight:bold}.err{color:#E84D4A;font-weight:bold}.warn{color:#E3B341;font-weight:bold}.muted{color:#8E97A4}
  .num,code,pre{font-family:Consolas,"Cascadia Mono",monospace;font-variant-numeric:tabular-nums}
  .pill{padding:2px 8px;border-radius:2px;font:700 11.5px/1.3 Consolas,monospace;border:1px solid #303540}.pill.ok{background:#122018;color:#4AC26B;border-color:#2D593D}.pill.err{background:#2D1416;color:#E84D4A;border-color:#692B2B}.pill.warn{background:#2B2212;color:#E3B341;border-color:#61491C}
  pre{background:#0F1114;border:1px solid #303540;padding:11px;border-radius:2px;overflow:auto;color:#4AC26B;font-size:12px}
  a{color:#7DAEF8;text-decoration:none;font-weight:600}code{color:#7DAEF8;background:#0F1114;border:1px solid #303540;padding:1px 5px;border-radius:2px}
  .actions{display:flex;gap:8px;flex-wrap:wrap}.btn{background:#1F57B8;color:#fff;border:1px solid #3B76D9;padding:7px 13px;border-radius:2px;font-weight:600;cursor:pointer;font-size:12.5px}.btn.sec{background:#1B1E24;border:1px solid #303540;color:#E8ECF2}
  .note-box{background:#0F1114;border:1px solid #303540;border-left:2px solid #E84D4A;padding:10px 12px;border-radius:2px;margin:10px 0}
  @media(max-width:860px){.grid{grid-template-columns:1fr 1fr}}
  @media print{.actions{display:none}body{background:#fff;color:#000}.hero,.card,.kpi,.note-box,pre{background:#fff;border-color:#cbd5e1;color:#000}.grid{background:#cbd5e1;border-color:#cbd5e1}th{background:#f1f5f9;color:#000}h1,h2,.kpi b{color:#000}body.compact-slip .hide-slip{display:none!important}}
  </style></head><body><div class="wrap">
  <div class="hero">
    <div style="flex:1;min-width:260px">
      <h1>Báo cáo chẩn đoán RAM | <code>${esc(row.share_code)}</code> <span class="pill ${row.total_errors === 0 ? 'ok' : 'err'}">${esc(statusTag)}</span></h1>
      <div class="muted">${row.case_id ? 'Mã ca: <b>' + esc(row.case_id) + '</b> | ' : ''}Máy: <b>${esc(row.model)}</b> | CPU: <b>${esc(row.cpu)}</b> | ${esc(row.os)} | <span class="num">${dt}</span> | <span class="num">v${esc(row.version)}</span></div>
      <div class="actions" style="margin-top:10px">
        <button class="btn sec" onclick="const b=new Blob([document.documentElement.outerHTML],{type:'text/html'});const a=document.createElement('a');a.href=URL.createObjectURL(b);a.download='BaoCao_RAM_${esc(row.share_code)}.html';a.click()">Tải HTML</button>
        <button class="btn sec" onclick="navigator.clipboard&&navigator.clipboard.writeText(location.href);this.textContent='Đã copy!'">Copy Link</button>
        <button class="btn sec" onclick="document.body.classList.add('compact-slip');window.print();setTimeout(()=>document.body.classList.remove('compact-slip'),500)">In Phiếu QR (1 trang)</button>
        <button class="btn" onclick="document.body.classList.remove('compact-slip');window.print()">In / Lưu PDF</button>
      </div>
    </div>
    ${qrSvg ? `<div style="text-align:center;flex:0 0 auto">${qrSvg}<div style="font-size:11px;color:#7DAEF8;font-weight:700;font-family:Consolas,monospace;margin-top:3px">${esc(row.share_code)}</div></div>` : ''}
    <div style="flex-basis:100%">${repairMetaHtml}</div>
  </div>
  <div class="grid">
    <div class="kpi" style="--accent:${scoreColor}"><small>Điểm sức khỏe RAM</small><b style="color:${scoreColor}">${row.health_score} / 100</b><small>${esc(p.mode || 'MAX 100%')}</small></div>
    <div class="kpi" style="--accent:#7DAEF8"><small>Độ phủ RAM vật lý</small><b>${row.tested_mb} MB (${Number(row.coverage_pct || 0).toFixed(0)}%)</b><small>Tổng ${Number(row.total_gb || 0).toFixed(1)} GB${p.reclaimed_mb > 0 ? ' | Dọn +' + p.reclaimed_mb + ' MB' : ''}</small></div>
    <div class="kpi" style="--accent:#7DAEF8"><small>Tốc độ TB / Thời lượng</small><b>${Number(p.avg_speed || 0).toFixed(0)} MB/s</b><small>Thời gian: ${fmtDur(p.duration_sec)}</small></div>
    <div class="kpi" style="--accent:${row.total_errors + row.whea_errors === 0 ? '#4AC26B' : '#E84D4A'}"><small>Tổng lỗi / WHEA-ECC</small><b style="color:${row.total_errors + row.whea_errors === 0 ? '#4AC26B' : '#E84D4A'}">${row.total_errors} / ${row.whea_errors}</b><small>${p.cache_bypass ? 'AVX2/MOVNTI+CLFLUSH' : 'Managed'} | ${p.awe_active ? 'AWE Physical' : 'VirtualAlloc'}</small></div>
  </div>
  <div class="card">
    <h2>1. Kết luận, Định vị thanh/chip lỗi &amp; Khuyến nghị</h2>
    <p class="${row.total_errors === 0 ? 'ok' : 'err'}">${esc(row.verdict)}</p>
    ${targetRamNote ? `<div class="note-box">${targetRamNote}</div>` : ''}
    <p>Phân loại: <b>${esc(row.classification)}</b>${p.on_battery ? ' | <span class="warn">[Cảnh báo] Máy test khi đang dùng Pin</span>' : ''}</p>
    ${addrFault && addrFault.suspect ? `<div class="note-box" style="background:#1F1315"><b>${esc(addrFault.summary)}</b></div>` : ''}
    ${xmpCheck && xmpCheck.oc ? `<div class="note-box" style="background:#1A1710;border-left-color:#E3B341">${esc(xmpCheck.summary)}</div>` : ''}
    ${treeSteps.length ? `<div class="note-box" style="border-left-color:#7DAEF8"><b style="color:#7DAEF8">[Quyết định xử lý]</b>${treeSteps.map(st => `<div style="margin-top:4px">${esc(st)}</div>`).join('')}</div>` : ''}
    ${details.map(d => `<p>${esc(d)}</p>`).join('')}
    ${recs.map(r => `<p class="warn">${esc(r)}</p>`).join('')}
  </div>
  ${dimmLocHtml}
  ${thermHtml}
  ${bsodHtml}
  ${spdHtml}
  ${serialHistHtml}
  ${relatedHtml}
  <div class="card">
    <h2>2. Sơ đồ thanh RAM 2 mặt (Rank 0 / Rank 1) &amp; Ma trận 64-bit</h2>
    <svg width="100%" viewBox="0 0 840 212" xmlns="http://www.w3.org/2000/svg">${svgChips}</svg>
    <svg width="100%" viewBox="0 0 840 120" xmlns="http://www.w3.org/2000/svg" style="margin-top:8px">${svgBits}</svg>
  </div>
  <div class="card hide-slip">
    <h2>3. Hiệu năng: Băng thông (GB/s) &amp; Độ trễ Pointer-Chasing (L1 - L3 - DRAM)</h2>
    <div class="tbl-wrap"><table><tr><th>Write (AVX2/MOVNTI)</th><th>Read (64-bit)</th><th>Copy</th><th>Lý thuyết SMBIOS</th></tr>
    <tr><td class="num"><b>${Number(bench.write || 0).toFixed(2)} GB/s</b></td><td class="num"><b>${Number(bench.read || 0).toFixed(2)} GB/s</b></td><td class="num"><b>${Number(bench.copy || 0).toFixed(2)} GB/s</b></td><td class="num">~${Number(bench.theory || 0).toFixed(1)} GB/s</td></tr></table></div>
    ${svgLat ? `<svg width="100%" viewBox="0 0 840 165" xmlns="http://www.w3.org/2000/svg" style="margin-top:12px">${svgLat}</svg>` : ''}
  </div>
  <div class="card"><h2>4. Thông số thanh RAM (SMBIOS Type 17)</h2><div class="tbl-wrap">${sticksHtml}</div></div>
  <div class="card hide-slip"><h2>5. Chi tiết các bài test (${patterns.length} lượt)</h2><div class="tbl-wrap">${patternsHtml}</div></div>
  <div class="hide-slip">${wheaHtml}${errorsHtml}${badMemHtml}</div>
  <p class="muted" style="text-align:center">RamTest Pro | TRUONGPHAT | <a href="/">Quay lại Trung tâm Sổ lỗi &amp; Mọi lần test</a></p>
  <script>
  const _tok = (location.hash.match(/k=([a-f0-9]{16,64})/i) || [])[1] || '';
  if (_tok) { const b = document.getElementById('repEditBox'); if (b) b.style.display = 'flex'; }
  async function saveRepairMeta() {
    if (!_tok) return;
    const st = document.getElementById('selRepState').value;
    const note = document.getElementById('inpRepNote').value;
    const res = await fetch('/api/report-meta', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ share_code: '${esc(row.share_code)}', edit_token: _tok, repair_state: st, tech_note: note })
    });
    if (res.ok) {
      document.getElementById('repBadge').textContent = document.getElementById('selRepState').selectedOptions[0].textContent;
      document.getElementById('repNote').textContent = note || 'Chưa có ghi chú kỹ thuật viên.';
    } else {
      alert('Không lưu được (token không khớp).');
    }
  }
  </script>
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
      { latest_version: '2.9.0', notice: '', telemetry_enabled: true },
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

    let meta = null;
    let serialHist = [];
    try {
      meta = await env.DB.prepare('SELECT repair_state, tech_note FROM report_meta WHERE share_code = ?').bind(code).first();
      const parsed = JSON.parse(row.payload_json || '{}');
      const sns = (Array.isArray(parsed.sticks) ? parsed.sticks : []).map(s => String(s.sn || '').trim()).filter(s => s.length >= 4);
      if (sns.length) {
        const placeholders = sns.slice(0, 6).map(() => '?').join(',');
        const sh = await env.DB.prepare(
          `SELECT sn, share_code, part, mfg, model, total_errors, bad_chips, created_at FROM stick_history WHERE sn IN (${placeholders}) AND share_code != ? ORDER BY created_at DESC LIMIT 15`
        ).bind(...sns.slice(0, 6), code).all();
        serialHist = sh.results || [];
      }
    } catch {}

    return new Response(renderPublicReportPage(row, related, url.origin, meta, serialHist), {
      headers: { ...HEADERS, 'Content-Type': 'text/html; charset=utf-8' },
    });
  }

  const isIngest = path === '/v1/events' && req.method === 'POST';
  const isReportCreate = path === '/v1/reports' && req.method === 'POST';
  const isReportMeta = path === '/api/report-meta' && req.method === 'POST';
  const isSerialQuery = path === '/api/serial' && req.method === 'GET';
  const isOverview = path === '/api/overview' && req.method === 'GET';
  const isHardware = path === '/api/hardware' && req.method === 'GET';
  const isReportsList = path === '/api/reports' && req.method === 'GET';
  const isStats = path === '/api/stats' && req.method === 'GET';
  const isSummary = path === '/api/summary' && req.method === 'GET';
  const isState = path === '/api/state' && req.method === 'POST';

  if (!isIngest && !isReportCreate && !isReportMeta && !isSerialQuery && !isOverview && !isHardware && !isReportsList && !isStats && !isSummary && !isState) {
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
    await ensureExtraTables(db);
    const shareCode = genShareCode();
    const editToken = genEditToken();
    const tokHash = await sha256Hex(editToken);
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
        String(body.version || '2.6.0').slice(0, 24),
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

    try {
      const repState = REPAIR_STATES[body.repair_state] ? body.repair_state : 'open';
      await db.prepare('INSERT OR REPLACE INTO report_meta(share_code, token_hash, repair_state, tech_note, updated_at) VALUES (?, ?, ?, ?, unixepoch())')
        .bind(shareCode, tokHash, repState, String(body.tech_note || '').slice(0, 240)).run();
      const lanes = Array.isArray(body.lane_errors) ? body.lane_errors : [];
      const badChips = lanes.map((v, i) => v > 0 ? 'C' + (i + 1) : '').filter(Boolean).join(',');
      if (Array.isArray(body.sticks)) {
        for (const s of body.sticks) {
          const sn = String(s.sn || '').trim();
          if (sn.length >= 4) {
            await db.prepare('INSERT OR REPLACE INTO stick_history(sn, share_code, part, mfg, model, total_errors, bad_chips, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, unixepoch())')
              .bind(sn.slice(0, 48), shareCode, String(s.part || '').slice(0, 48), String(s.mfg || '').slice(0, 32), String(body.model || '').slice(0, 64), Math.max(0, Math.floor(Number(body.total_errors || 0))), badChips).run();
          }
        }
      }
    } catch {}

    return Response.json(
      { code: shareCode, url: `${url.origin}/r/${shareCode}`, edit_token: editToken },
      { status: 201, headers: HEADERS }
    );
  }

  if (isReportMeta) {
    await ensureExtraTables(db);
    const body = await readJson(req, 4096);
    if (!body || !/^TP-[A-Z0-9]{6}$/.test(String(body.share_code || '')) || !REPAIR_STATES[body.repair_state])
      return reply(400);
    const row = await db.prepare('SELECT token_hash FROM report_meta WHERE share_code = ?').bind(body.share_code).first();
    const okAdmin = await authorized(req, env.ADMIN_KEY);
    const okTok = row && typeof body.edit_token === 'string' && (await sha256Hex(body.edit_token)) === row.token_hash;
    if (!okAdmin && !okTok) return reply(401);
    await db.prepare('UPDATE report_meta SET repair_state = ?, tech_note = ?, updated_at = unixepoch() WHERE share_code = ?')
      .bind(body.repair_state, String(body.tech_note || '').slice(0, 240), body.share_code).run();
    return Response.json({ ok: true }, { headers: HEADERS });
  }

  if (isSerialQuery) {
    await ensureExtraTables(db);
    const raw = String(url.searchParams.get('sn') || '').trim();
    const sns = raw.split(',').map(x => x.trim()).filter(x => x.length >= 4).slice(0, 8);
    if (!sns.length) return Response.json({ rows: [] }, { headers: HEADERS });
    const placeholders = sns.map(() => '?').join(',');
    const { results } = await db.prepare(
      `SELECT sn, share_code, part, mfg, model, total_errors, bad_chips, created_at FROM stick_history WHERE sn IN (${placeholders}) ORDER BY created_at DESC LIMIT 25`
    ).bind(...sns).all();
    return Response.json({ rows: results || [] }, { headers: HEADERS });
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
    await ensureExtraTables(db);
    const { results } = await db
      .prepare(
        `SELECT r.share_code, r.case_id, r.version, r.model, r.cpu, r.os, r.total_gb, r.tested_mb, r.coverage_pct,
                r.health_score, r.total_errors, r.whea_errors, r.classification, r.verdict, r.payload_json, r.created_at,
                date(r.created_at, 'unixepoch', '+7 hours') day,
                coalesce(m.repair_state, 'open') repair_state, coalesce(m.tech_note, '') tech_note
         FROM reports r
         LEFT JOIN report_meta m USING(share_code)
         WHERE r.created_at >= unixepoch() - ?
         ORDER BY r.created_at DESC LIMIT 500`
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
      const spdWarnCount = (Array.isArray(p.spd_warnings) ? p.spd_warnings.length : 0) + (p.spd_dump && p.spd_dump.crc_ok === false ? 1 : 0);
      const serials = Array.isArray(p.sticks) ? p.sticks.map(s => s.sn).filter(Boolean).join(',') : '';
      return {
        share_code: r.share_code,
        case_id: r.case_id,
        version: r.version,
        model: r.model,
        cpu: r.cpu,
        ram: ramSummary,
        serials,
        repair_state: r.repair_state || p.repair_state || 'open',
        tech_note: r.tech_note || p.tech_note || '',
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
        addr_suspect: Boolean(p.addr_fault && p.addr_fault.suspect),
        xmp_oc: Boolean(p.xmp_check && p.xmp_check.oc),
        bsod_ram: (p.bsod && p.bsod.ram_likely) ? Number(p.bsod.ram_likely) : 0,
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
