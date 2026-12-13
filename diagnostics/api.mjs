const CODES = new Set([
  'panic', 'startup', 'admin', 'awe_error', 'cache_bypass_error',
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
  if (!intOk(e.at, now - 604860, now + 300)) return false;
  if (!textOk(e.model, 64) || !e.model.length) return false;
  if (!textOk(e.cpu || '', 80) || !textOk(e.ram || '', 48) || !textOk(e.board || '', 64)) return false;
  if (!textOk(e.chip_lanes || '', 32) || !textOk(e.detail || '', 400)) return false;
  if (!intOk(e.ram_errors ?? 0, 0, 100000000)) return false;
  if (!intOk(e.whea_errors ?? 0, 0, 1000000)) return false;
  if (!intOk(e.health_score ?? 100, 0, 100)) return false;
  return true;
}

async function readJson(req) {
  if (!req.headers.get('content-type')?.startsWith('application/json') || !req.body) return null;
  const reader = req.body.getReader();
  const dec = new TextDecoder();
  let total = 0;
  let str = '';
  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    if ((total += value.length) > 4096) {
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
  if (!key || key.length < 32) return false;
  const hash = async (s) => new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(s)));
  const a = await hash(req.headers.get('Authorization') || '');
  const b = await hash('Bearer ' + key);
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
  return diff === 0;
}

export async function handle(req, env, page) {
  const url = new URL(req.url);
  const path = url.pathname;

  if (req.method === 'GET' && path === '/') {
    return new Response(page, { headers: { ...HEADERS, 'Content-Type': 'text/html; charset=utf-8' } });
  }

  const isIngest = path === '/v1/events' && req.method === 'POST';
  const isOverview = path === '/api/overview' && req.method === 'GET';
  const isSummary = path === '/api/summary' && req.method === 'GET';
  const isState = path === '/api/state' && req.method === 'POST';

  if (!isIngest && !isOverview && !isSummary && !isState) return reply(404);

  if (env.LIMIT) {
    const ip = req.headers.get('CF-Connecting-IP') || 'local';
    const rl = await env.LIMIT.limit({ key: (isIngest ? 'report:' : 'api:') + ip });
    if (!rl.success) return reply(429);
  }

  if ((isSummary || isState) && !(await authorized(req, env.ADMIN_KEY))) {
    return reply(401);
  }

  const db = env.DB;

  if (isIngest) {
    const e = await readJson(req);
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
    const body = await readJson(req);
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
