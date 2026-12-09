-- PCThinHelper 迁移 003：扫描结果快照（schema_version = 3）
-- 保存上次扫描的可复用结果（垃圾/重复/大文件/目录树），避免重启后必须重扫。
-- 不保存全部文件条目（几十万条 JSON 过大），只保存用户实际会处理的三类结果。

CREATE TABLE IF NOT EXISTS scan_snapshots (
  task_id TEXT PRIMARY KEY REFERENCES scan_tasks(id),
  created_at TEXT NOT NULL,
  preset_id TEXT,
  payload_json TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_scan_snapshots_created ON scan_snapshots(created_at DESC);

UPDATE meta SET value = '3' WHERE key = 'schema_version';
