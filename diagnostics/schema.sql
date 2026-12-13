CREATE TABLE IF NOT EXISTS events (
  id TEXT PRIMARY KEY,
  code TEXT NOT NULL,
  version TEXT NOT NULL,
  build INTEGER NOT NULL,
  model TEXT NOT NULL,
  cpu TEXT NOT NULL DEFAULT '',
  ram TEXT NOT NULL DEFAULT '',
  board TEXT NOT NULL DEFAULT '',
  chip_lanes TEXT NOT NULL DEFAULT '',
  ram_errors INTEGER NOT NULL DEFAULT 0,
  whea_errors INTEGER NOT NULL DEFAULT 0,
  health_score INTEGER NOT NULL DEFAULT 100,
  awe_active INTEGER NOT NULL DEFAULT 0,
  cache_bypass INTEGER NOT NULL DEFAULT 0,
  detail TEXT NOT NULL DEFAULT '',
  at INTEGER NOT NULL,
  line INTEGER NOT NULL DEFAULT 0,
  received INTEGER DEFAULT (unixepoch())
);
CREATE INDEX IF NOT EXISTS idx_events_at ON events(at);
CREATE INDEX IF NOT EXISTS idx_events_code ON events(code);

CREATE TABLE IF NOT EXISTS issues (
  code TEXT NOT NULL,
  line INTEGER NOT NULL,
  version TEXT NOT NULL,
  state TEXT NOT NULL,
  changed INTEGER DEFAULT (unixepoch()),
  PRIMARY KEY(code, line, version)
);

CREATE TABLE IF NOT EXISTS reports (
  share_code TEXT PRIMARY KEY,
  case_id TEXT NOT NULL DEFAULT '',
  version TEXT NOT NULL,
  model TEXT NOT NULL,
  cpu TEXT NOT NULL DEFAULT '',
  os TEXT NOT NULL DEFAULT '',
  total_gb REAL NOT NULL DEFAULT 0,
  tested_mb INTEGER NOT NULL DEFAULT 0,
  coverage_pct REAL NOT NULL DEFAULT 0,
  health_score INTEGER NOT NULL DEFAULT 100,
  total_errors INTEGER NOT NULL DEFAULT 0,
  whea_errors INTEGER NOT NULL DEFAULT 0,
  classification TEXT NOT NULL DEFAULT '',
  verdict TEXT NOT NULL DEFAULT '',
  payload_json TEXT NOT NULL,
  created_at INTEGER DEFAULT (unixepoch())
);
CREATE INDEX IF NOT EXISTS idx_reports_created ON reports(created_at);
CREATE INDEX IF NOT EXISTS idx_reports_case ON reports(case_id);
CREATE INDEX IF NOT EXISTS idx_reports_model ON reports(model);
