-- MySQL 8.0+；请先创建并选择专用数据库。可重复执行（不替代后续 schema 迁移）。
CREATE TABLE IF NOT EXISTS es_jobs (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    job_key VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    version BIGINT NOT NULL,
    document JSON NOT NULL,
    PRIMARY KEY (id), UNIQUE KEY uk_es_job_key (job_key)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS es_triggers (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    job_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    version BIGINT NOT NULL,
    document JSON NOT NULL,
    PRIMARY KEY (id), KEY ix_es_trigger_job (job_id),
    CONSTRAINT fk_es_trigger_job FOREIGN KEY (job_id) REFERENCES es_jobs(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS es_executions (
    id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    job_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    fire_key VARCHAR(200) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    version BIGINT NOT NULL,
    is_terminal TINYINT(1) NOT NULL,
    created_ticks BIGINT NOT NULL,
    document JSON NOT NULL,
    PRIMARY KEY (id), UNIQUE KEY uk_es_fire_key (fire_key),
    KEY ix_es_recovery (is_terminal, created_ticks, id),
    KEY ix_es_job_history (job_id, created_ticks, id),
    KEY ix_es_history (created_ticks, id),
    CONSTRAINT fk_es_execution_job FOREIGN KEY (job_id) REFERENCES es_jobs(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
