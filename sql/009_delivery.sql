CREATE TABLE IF NOT EXISTS es_archive_clock (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    archived_at DATETIME(6) NOT NULL,
    KEY ix_es_archive_age(archived_at,id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS es_commit_receipt (
    slot TINYINT NOT NULL PRIMARY KEY,
    token CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS es_event_receipts (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    version BIGINT NOT NULL,
    document JSON NOT NULL,
    next_ticks BIGINT NULL,
    settled_ticks BIGINT NULL,
    KEY ix_es_event_due(next_ticks,id),
    KEY ix_es_event_settled(settled_ticks,id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS es_key_expiry (
    fire_key VARCHAR(200) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    expires_at DATETIME(6) NOT NULL,
    KEY ix_es_key_expiry(expires_at,fire_key)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS es_operation_logs (
    sequence_id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    entry_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL UNIQUE,
    at_ticks BIGINT NOT NULL,
    actor VARCHAR(200) NOT NULL,
    action_name VARCHAR(100) NOT NULL,
    run_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    success TINYINT NOT NULL,
    reason TEXT NOT NULL,
    details JSON NOT NULL,
    KEY ix_es_operation_time(at_ticks,sequence_id),
    KEY ix_es_operation_run(run_id,sequence_id),
    KEY ix_es_operation_action(action_name,sequence_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
