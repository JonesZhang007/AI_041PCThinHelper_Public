-- PCThinHelper 迁移 002：持久化 SHA-256 缓存（schema_version = 2）
-- 键 = 完整路径 + 文件大小 + 最后写入 UTC ticks；文件未变时跨扫描复用哈希。

CREATE TABLE IF NOT EXISTS file_hashes (
  full_path TEXT PRIMARY KEY,
  length INTEGER NOT NULL,
  last_write_utc_ticks INTEGER NOT NULL,
  sha256 TEXT NOT NULL,
  computed_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_file_hashes_mtime ON file_hashes(last_write_utc_ticks);

UPDATE meta SET value = '2' WHERE key = 'schema_version';
