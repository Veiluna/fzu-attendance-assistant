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
