CREATE TABLE IF NOT EXISTS es_workflows (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    version BIGINT NOT NULL,
    document JSON NOT NULL,
    finished TINYINT NOT NULL,
    created_ticks BIGINT NOT NULL,
    INDEX ix_workflow_recent(finished,created_ticks,id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
