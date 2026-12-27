CREATE TABLE IF NOT EXISTS devices (
  id TEXT PRIMARY KEY NOT NULL CHECK (length(id) BETWEEN 1 AND 48 AND id NOT GLOB '*[^a-z0-9-]*'),
  agent_hash TEXT NOT NULL CHECK (length(agent_hash) = 64 AND agent_hash NOT GLOB '*[^0-9a-f]*'),
  device_hash TEXT NOT NULL CHECK (length(device_hash) = 64 AND device_hash NOT GLOB '*[^0-9a-f]*'),
  revision INTEGER NOT NULL DEFAULT 0 CHECK (revision >= 0),
  applied_revision INTEGER NOT NULL DEFAULT 0 CHECK (applied_revision BETWEEN 0 AND revision),
  last_seen TEXT,
  plan TEXT,
  CHECK (agent_hash <> device_hash),
  CHECK ((revision = 0 AND plan IS NULL) OR (revision > 0 AND plan IS NOT NULL))
);

-- 管理员只写入一次性授权码的 SHA-256 摘要。expires_at 使用 Unix 秒，
-- 已消费的记录置 0 并保留，避免删除设备后旧码复活或换钥时复用授权码。
CREATE TABLE IF NOT EXISTS enrollment_codes (
  code_hash TEXT PRIMARY KEY NOT NULL CHECK (length(code_hash) = 64 AND code_hash NOT GLOB '*[^0-9a-f]*'),
  device_id TEXT NOT NULL CHECK (length(device_id) BETWEEN 1 AND 48 AND device_id NOT GLOB '*[^a-z0-9-]*'),
  expires_at INTEGER NOT NULL CHECK (typeof(expires_at) = 'integer' AND expires_at >= 0)
);
CREATE INDEX IF NOT EXISTS enrollment_codes_device ON enrollment_codes(device_id);

-- 只有插入设备成功才消费授权码，任一步出错都会回滚整条 INSERT。
CREATE TRIGGER IF NOT EXISTS consume_enrollment AFTER INSERT ON devices
BEGIN
  UPDATE enrollment_codes SET expires_at = 0 WHERE device_id = NEW.id AND expires_at > 0;
END;

-- Device administration. Preserve existing credentials, receipts and plans.
CREATE TABLE IF NOT EXISTS device_admin (
  device_id TEXT PRIMARY KEY NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  note TEXT NOT NULL DEFAULT '' CHECK (length(note) <= 60),
  disabled INTEGER NOT NULL DEFAULT 0 CHECK (disabled IN (0, 1)),
  generation TEXT NOT NULL DEFAULT (lower(hex(randomblob(16))))
);
CREATE TRIGGER IF NOT EXISTS new_device_admin AFTER INSERT ON devices
BEGIN
  INSERT INTO device_admin(device_id) VALUES(NEW.id);
END;
CREATE TRIGGER IF NOT EXISTS refresh_device_admin AFTER UPDATE OF device_hash, agent_hash ON devices
BEGIN
  UPDATE device_admin SET generation=lower(hex(randomblob(16))) WHERE device_id=NEW.id;
END;
CREATE TRIGGER IF NOT EXISTS remove_device_admin AFTER DELETE ON devices
BEGIN
  DELETE FROM device_admin WHERE device_id=OLD.id;
  UPDATE enrollment_codes SET expires_at=0 WHERE device_id=OLD.id AND expires_at>0;
END;
INSERT OR IGNORE INTO device_admin(device_id) SELECT id FROM devices;

-- Admin sessions
-- 仅保存会话摘要和管理员密钥的二次摘要。过期时间为固定的 Unix 秒。
CREATE TABLE IF NOT EXISTS admin_sessions (
  session_hash TEXT PRIMARY KEY NOT NULL CHECK (length(session_hash) = 64 AND session_hash NOT GLOB '*[^0-9a-f]*'),
  admin_binding TEXT NOT NULL CHECK (length(admin_binding) = 64 AND admin_binding NOT GLOB '*[^0-9a-f]*'),
  expires_at INTEGER NOT NULL CHECK (typeof(expires_at) = 'integer' AND expires_at >= 0)
);
CREATE INDEX IF NOT EXISTS admin_sessions_expiry ON admin_sessions(expires_at);

-- Encrypted account delivery (1.6.0). No login or password columns.
CREATE TABLE IF NOT EXISTS device_delivery (
  device_id TEXT PRIMARY KEY NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  time_edit INTEGER NOT NULL DEFAULT 0 CHECK (time_edit IN (0,1)),
  modulus TEXT NOT NULL DEFAULT '',
  kid TEXT NOT NULL DEFAULT '',
  suffixes TEXT NOT NULL DEFAULT '{}',
  queue TEXT NOT NULL DEFAULT '[]'
);
CREATE TRIGGER IF NOT EXISTS new_device_delivery AFTER INSERT ON devices
BEGIN
  INSERT INTO device_delivery(device_id) VALUES(NEW.id);
END;
CREATE TRIGGER IF NOT EXISTS remove_device_delivery AFTER DELETE ON devices
BEGIN
  DELETE FROM device_delivery WHERE device_id=OLD.id;
END;
CREATE TRIGGER IF NOT EXISTS clear_device_delivery AFTER UPDATE OF device_hash, agent_hash ON devices
BEGIN
  UPDATE device_delivery SET time_edit=0,modulus='',kid='',suffixes='{}',queue='[]' WHERE device_id=NEW.id;
END;
CREATE TRIGGER IF NOT EXISTS guard_device_delivery AFTER UPDATE ON device_delivery
BEGIN
  UPDATE device_admin SET generation=lower(hex(randomblob(16))) WHERE device_id=NEW.device_id;
END;
INSERT OR IGNORE INTO device_delivery(device_id) SELECT id FROM devices;

-- Platform 2.0.0. Append-only migration for existing 1.6 databases.
CREATE TABLE IF NOT EXISTS delegated_keys (
  id TEXT PRIMARY KEY NOT NULL DEFAULT (lower(hex(randomblob(16)))),
  key_hash TEXT NOT NULL UNIQUE,
  admin_binding TEXT NOT NULL,
  role TEXT NOT NULL CHECK(role IN ('viewer','planner')),
  expires_at INTEGER NOT NULL
);
-- Never classify a session as a full administrator by absence of a grant.
CREATE TABLE IF NOT EXISTS delegated_sessions (
  session_hash TEXT PRIMARY KEY NOT NULL,
  grant_id TEXT NOT NULL REFERENCES delegated_keys(id) ON DELETE CASCADE,
  expires_at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS delegated_sessions_grant ON delegated_sessions(grant_id);
CREATE TRIGGER IF NOT EXISTS revoke_delegated_sessions AFTER DELETE ON delegated_keys
BEGIN
  DELETE FROM delegated_sessions WHERE grant_id=OLD.id;
END;

CREATE TABLE IF NOT EXISTS device_reports (
  device_id TEXT PRIMARY KEY NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  day TEXT NOT NULL,
  serial INTEGER NOT NULL CHECK (serial BETWEEN 1 AND 9007199254740991),
  items TEXT NOT NULL
);
CREATE TRIGGER IF NOT EXISTS reset_device_reports AFTER UPDATE OF device_hash,agent_hash ON devices
BEGIN
  DELETE FROM device_reports WHERE device_id=NEW.id;
END;

-- History is written in the same statement as the change. No labels, notes, suffixes,
-- raw account ids, login details, reports, keys or encrypted envelopes are copied.
CREATE TABLE IF NOT EXISTS device_history (
  seq INTEGER PRIMARY KEY,
  device_id TEXT NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
  at INTEGER NOT NULL DEFAULT (unixepoch()),
  kind TEXT NOT NULL,
  revision INTEGER,
  prior TEXT,
  current TEXT
);
CREATE INDEX IF NOT EXISTS history_device ON device_history(device_id,seq);
CREATE TRIGGER IF NOT EXISTS record_plan AFTER UPDATE OF plan ON devices
WHEN NEW.revision>OLD.revision AND NEW.plan IS NOT OLD.plan
BEGIN
  INSERT INTO device_history(device_id,kind,revision,prior,current)
  VALUES(NEW.id,'plan',NEW.revision,
    CASE WHEN OLD.plan IS NOT NULL THEN json_object('enabled',json_extract(OLD.plan,'$.enabled'),
      'accounts',(SELECT json_group_array(json_object('key',substr(json_extract(value,'$.id'),1,8),
        'enabled',json_extract(value,'$.enabled'),'time',json_extract(value,'$.time'),
        'plans',json_extract(value,'$.plans'),'dates',json_extract(value,'$.scheduledDates')))
        FROM json_each(OLD.plan,'$.accounts'))) END,
    json_object('enabled',json_extract(NEW.plan,'$.enabled'),
      'accounts',(SELECT json_group_array(json_object('key',substr(json_extract(value,'$.id'),1,8),
        'enabled',json_extract(value,'$.enabled'),'time',json_extract(value,'$.time'),
        'plans',json_extract(value,'$.plans'),'dates',json_extract(value,'$.scheduledDates')))
        FROM json_each(NEW.plan,'$.accounts'))));
END;
CREATE TRIGGER IF NOT EXISTS record_admin AFTER UPDATE OF disabled,note ON device_admin
WHEN OLD.disabled<>NEW.disabled OR OLD.note<>NEW.note
BEGIN
  INSERT INTO device_history(device_id,kind) VALUES(NEW.device_id,
    CASE WHEN OLD.disabled=NEW.disabled THEN 'note' WHEN NEW.disabled THEN 'disable' ELSE 'enable' END);
END;
CREATE TRIGGER IF NOT EXISTS record_rotation AFTER UPDATE OF device_hash,agent_hash ON devices
BEGIN
  INSERT INTO device_history(device_id,kind) VALUES(NEW.id,'rotate');
END;
CREATE TRIGGER IF NOT EXISTS record_queue AFTER UPDATE OF queue ON device_delivery
-- The receipt queue keeps expired entries briefly. Only changes to live
-- deliveries produce history, so history pruning cannot undo a scheduled purge.
WHEN NEW.queue<>OLD.queue AND
  (SELECT json_group_array(json(value)) FROM json_each(NEW.queue)
    WHERE json_extract(value,'$.expiresAt')>strftime('%Y-%m-%dT%H:%M:%fZ','now')) <>
  (SELECT json_group_array(json(value)) FROM json_each(OLD.queue)
    WHERE json_extract(value,'$.expiresAt')>strftime('%Y-%m-%dT%H:%M:%fZ','now'))
BEGIN
  INSERT INTO device_history(device_id,kind) VALUES(NEW.device_id,'delivery');
END;
CREATE TRIGGER IF NOT EXISTS trim_history AFTER INSERT ON device_history
BEGIN
  DELETE FROM device_history WHERE device_id=NEW.device_id AND seq IN
    (SELECT seq FROM device_history WHERE device_id=NEW.device_id ORDER BY seq DESC LIMIT -1 OFFSET 30);
END;
CREATE TRIGGER IF NOT EXISTS clear_platform AFTER DELETE ON devices
BEGIN
  DELETE FROM device_reports WHERE device_id=OLD.id;
  DELETE FROM device_history WHERE device_id=OLD.id;
END;

CREATE TABLE IF NOT EXISTS plan_templates (
  id TEXT PRIMARY KEY NOT NULL DEFAULT (lower(hex(randomblob(16)))),
  owner TEXT NOT NULL,
  week TEXT NOT NULL,
  span INTEGER NOT NULL CHECK (span BETWEEN 1 AND 366),
  time TEXT NOT NULL,
  UNIQUE (owner,week,span,time)
);
CREATE TRIGGER IF NOT EXISTS remove_grant_templates AFTER DELETE ON delegated_keys
BEGIN
  DELETE FROM plan_templates WHERE owner=OLD.id;
END;
