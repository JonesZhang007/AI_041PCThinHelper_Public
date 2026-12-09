-- PCThinHelper 初始迁移（schema_version = 1）
-- 幂等：可重复执行；用户设置与历史数据不会被清空。

CREATE TABLE IF NOT EXISTS meta (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);
INSERT OR IGNORE INTO meta(key, value) VALUES ('schema_version', '1');

CREATE TABLE IF NOT EXISTS settings (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS scan_tasks (
  id TEXT PRIMARY KEY,
  started_at TEXT NOT NULL,
  finished_at TEXT,
  status TEXT NOT NULL,
  scope_json TEXT NOT NULL,
  file_count INTEGER NOT NULL DEFAULT 0,
  total_bytes INTEGER NOT NULL DEFAULT 0,
  unique_bytes INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS scan_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES scan_tasks(id),
  full_path TEXT NOT NULL,
  category TEXT NOT NULL,
  bytes INTEGER NOT NULL,
  risk TEXT NOT NULL,
  sha256 TEXT,
  flags_json TEXT,
  skipped_reason TEXT
);
CREATE INDEX IF NOT EXISTS ix_scan_items_task ON scan_items(task_id);
CREATE INDEX IF NOT EXISTS ix_scan_items_cat  ON scan_items(category);

CREATE TABLE IF NOT EXISTS large_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES scan_tasks(id),
  kind TEXT NOT NULL,
  full_path TEXT NOT NULL,
  bytes INTEGER NOT NULL,
  ratio_disk REAL,
  ratio_scope REAL,
  ratio_parent REAL,
  file_count INTEGER NOT NULL DEFAULT 0,
  dir_count INTEGER NOT NULL DEFAULT 0,
  modified_utc TEXT,
  overlap_json TEXT,
  excluded INTEGER NOT NULL DEFAULT 0,
  acknowledged INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_large_task_kind ON large_items(task_id, kind);

CREATE TABLE IF NOT EXISTS cleanup_tasks (
  id TEXT PRIMARY KEY,
  created_at TEXT NOT NULL,
  finished_at TEXT,
  status TEXT NOT NULL,
  destination TEXT NOT NULL,
  estimated_bytes INTEGER NOT NULL,
  actual_bytes INTEGER,
  item_count INTEGER NOT NULL,
  confirm1_at TEXT,
  confirm1_count INTEGER,
  confirm2_at TEXT,
  confirm2_count INTEGER,
  typed_check_ok INTEGER NOT NULL DEFAULT 0,
  permanent_warning INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS cleanup_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES cleanup_tasks(id),
  source_path TEXT NOT NULL,
  bytes INTEGER NOT NULL,
  category TEXT,
  risk TEXT,
  keep_mark INTEGER NOT NULL DEFAULT 0,
  destination TEXT NOT NULL,
  result TEXT,
  error_code TEXT,
  result_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_cleanup_items_task ON cleanup_items(task_id);

CREATE TABLE IF NOT EXISTS notifications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  category TEXT NOT NULL,
  shown_date TEXT NOT NULL,
  suppressed INTEGER NOT NULL DEFAULT 0,
  UNIQUE(category, shown_date)
);

CREATE TABLE IF NOT EXISTS app_logs (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  ts TEXT NOT NULL,
  level TEXT NOT NULL,
  stage TEXT,
  message TEXT NOT NULL,
  path TEXT,
  error_code TEXT
);
CREATE INDEX IF NOT EXISTS ix_logs_ts ON app_logs(ts);
