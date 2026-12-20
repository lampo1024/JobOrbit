CREATE TABLE IF NOT EXISTS es_console (
    slot TINYINT NOT NULL PRIMARY KEY,
    document JSON NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS es_standby (
    session_id BIGINT UNSIGNED NOT NULL PRIMARY KEY,
    node_name VARCHAR(128) NOT NULL,
    started_utc DATETIME(6) NOT NULL,
    heartbeat_utc DATETIME(6) NOT NULL,
    KEY ix_standby_heartbeat (heartbeat_utc)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
