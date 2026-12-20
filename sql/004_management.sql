CREATE TABLE IF NOT EXISTS es_management (
    sequence_id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    entry_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL UNIQUE,
    at_ticks BIGINT NOT NULL,
    actor VARCHAR(200) NOT NULL,
    action_name VARCHAR(100) NOT NULL,
    target CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NULL,
    success TINYINT NOT NULL,
    reason VARCHAR(512) NULL,
    object_version BIGINT NULL,
    protected_config LONGTEXT NULL,
    INDEX ix_management_target (target,sequence_id),
    INDEX ix_management_time (at_ticks)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
