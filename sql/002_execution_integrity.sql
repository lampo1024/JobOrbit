ALTER TABLE es_executions ADD CONSTRAINT ck_es_execution_terminal CHECK (is_terminal IN (0, 1));
