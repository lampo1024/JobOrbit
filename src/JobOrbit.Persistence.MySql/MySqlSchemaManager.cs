using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>只在启动/独立运维命令执行；MySQL DDL 隐式提交，不伪装成跨 DDL 事务。</summary>
public static class MySqlSchemaManager
{
    public const int CurrentVersion = 10;
    private sealed record Migration(int Version, string Name, string Sql)
    {
        public string Checksum => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sql)));
    }
    private static readonly Migration[] Migrations =
    [new(1, "initial", ReadScript("001_init.sql")), new(2, "execution_integrity", ReadScript("002_execution_integrity.sql")),
        new(3, "retired_keys", ReadScript("003_retired_keys.sql")), new(4,"management",ReadScript("004_management.sql")),new(5,"archive",ReadScript("005_archive.sql")),new(6,"workflows",ReadScript("006_workflows.sql")),new(7,"owner",ReadScript("007_owner.sql")),
        new(8, "console", ReadScript("008_console.sql")), new(9, "delivery", ReadScript("009_delivery.sql")),
        new(10, "audit_client", ReadScript("010_audit_client.sql"))];

    private static string ReadScript(string name)
    {
        using var stream = typeof(MySqlSchemaManager).Assembly.GetManifestResourceStream("JobOrbit.Migrations." + name)
            ?? throw new InvalidOperationException("Missing embedded migration: " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>独立部署迁移入口；运行中的调度器持锁时直接失败。</summary>
    public static async Task MigrateAsync(string connectionString, MySqlSchemaOptions? options = null, CancellationToken ct = default)
    {
        options ??= new(); options.Validate();
        await using var connection = await MySqlSession.OpenOwnedAsync(connectionString, ct);
        await EnsureAsync(connection, options, ct);
    }

    internal static async Task EnsureAsync(MySqlConnection connection, MySqlSchemaOptions options, CancellationToken ct,
        SchedulerInitialization? progress = null)
    {
        options.Validate();
        var auto = options.Mode == SchemaMode.Auto;
        using var versionCommand = new MySqlCommand("SELECT VERSION()", connection);
        var serverVersion = Convert.ToString(await versionCommand.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) ?? "";
        if (serverVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(serverVersion.Split('-')[0], out var parsed) || parsed < new Version(8, 0, 16))
            throw new InvalidOperationException("JobOrbit requires MySQL 8.0.16+ (8.4 recommended).");
        var exists = await RowsAsync(connection, options, "SELECT ENGINE FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='es_schema_history'", ct);
        if (exists.Count == 0)
        {
            if (!auto) throw new InvalidOperationException("Scheduler schema history is absent. Run schema migration first.");
            await ExecuteAsync(connection, options, """
                CREATE TABLE IF NOT EXISTS es_schema_history (
                    version INT NOT NULL PRIMARY KEY,
                    name VARCHAR(100) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                    checksum CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                    applied_at_utc DATETIME(6) NOT NULL
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
                """, ct);
        }
        else if (exists.Count != 1 || !exists[0][0].Equals("InnoDB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid scheduler schema history table.");
        var applied = await RowsAsync(connection, options, "SELECT version,name,checksum FROM es_schema_history ORDER BY version", ct);
        if (applied.Count > CurrentVersion) throw new InvalidOperationException("Database schema is newer than this component.");
        for (var i = 0; i < applied.Count; i++)
        {
            var m = Migrations[i]; var row = applied[i];
            if (row[0] != m.Version.ToString(CultureInfo.InvariantCulture) || row[1] != m.Name || row[2] != m.Checksum)
                throw new InvalidOperationException("Scheduler schema history has an unknown version, gap or checksum mismatch. Restore the original migration or contact the administrator.");
        }
        if (!auto && applied.Count != CurrentVersion)
            throw new InvalidOperationException($"Scheduler schema requires upgrade to version {CurrentVersion}.");
        // 已记录的结构不允许静默重建（可能掩盖数据丢失）。
        if (applied.Count >= 1) await ValidateBaseAsync(connection, options, ct);
        if (applied.Count >= 2 && !await HasTerminalConstraintAsync(connection, options, ct))
            throw new InvalidOperationException("Recorded migration 2 is missing its CHECK constraint.");
        if (applied.Count >= 3) await ValidateRetiredKeysAsync(connection, options, ct);
        if (applied.Count >= 4) await ValidateManagementAsync(connection, options, ct);
        if (applied.Count >= 5) await ValidateArchiveAsync(connection, options, ct);
        if (applied.Count >= 7) await ValidateOwnerAsync(connection, options, ct);
        if (applied.Count >= 6) await ValidateWorkflowAsync(connection, options, ct);
        if (applied.Count >= 8) await ValidateConsoleAsync(connection, options, ct);
        if (applied.Count >= 9) await ValidateDeliveryAsync(connection, options, ct);
        if (applied.Count >= 10 && !await HasAuditClientAsync(connection, options, ct))
            throw new InvalidOperationException("Recorded migration 10 is missing the audit client column.");
        progress?.ReportSchema(applied.Count, CurrentVersion, $"已校验 {applied.Count} / {CurrentVersion} 个结构版本");
        foreach (var migration in Migrations.Skip(applied.Count))
        {
            switch (migration.Version)
            {
                case 1:
                    // 兼容旧版无版本表数据库；先检查已存在的表，拒绝错误同名表。
                    await ValidateBaseAsync(connection, options, ct, allowMissing: true);
                    // 仅当前受控的简单 SQL 脚本可按分号拆分；复杂脚本使用显式迁移步骤。
                    foreach (var statement in migration.Sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (!string.IsNullOrWhiteSpace(statement)) await ExecuteAsync(connection, options, statement, ct);
                    await ValidateBaseAsync(connection, options, ct);
                    break;
                case 2:
                    // DDL 已提交但版本未记录时，检查并跳过重复 ALTER。
                    if (!await HasTerminalConstraintAsync(connection, options, ct))
                        await ExecuteAsync(connection, options, migration.Sql, ct);
                    if (!await HasTerminalConstraintAsync(connection, options, ct))
                        throw new InvalidOperationException("Migration 2 did not produce the expected constraint.");
                    break;
                case 3:
                    await ExecuteAsync(connection, options, migration.Sql, ct);
                    await ValidateRetiredKeysAsync(connection, options, ct);
                    break;
                case 4:
                    await ExecuteAsync(connection, options, migration.Sql, ct);
                    await ValidateManagementAsync(connection, options, ct);
                    break;
                case 5:
                    await ExecuteAsync(connection, options, migration.Sql, ct);
                    await ValidateArchiveAsync(connection, options, ct);
                    break;
                case 6:
                    await ExecuteAsync(connection, options, migration.Sql, ct);
                    await ValidateWorkflowAsync(connection, options, ct);
                    break;
                case 7:
                    await ExecuteAsync(connection, options, migration.Sql, ct);
                    await ValidateOwnerAsync(connection, options, ct);
                    break;
                case 8:
                    foreach (var statement in migration.Sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        await ExecuteAsync(connection, options, statement, ct);
                    await ValidateConsoleAsync(connection, options, ct);
                    break;
                case 9:
                    foreach (var statement in migration.Sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        await ExecuteAsync(connection, options, statement, ct);
                    await ValidateDeliveryAsync(connection, options, ct);
                    break;
                case 10:
                    // DDL 会隐式提交。上次若在写版本号之前退出，复核已有列后即可续跑。
                    if (!await HasAuditClientAsync(connection, options, ct))
                        await ExecuteAsync(connection, options, migration.Sql, ct);
                    if (!await HasAuditClientAsync(connection, options, ct))
                        throw new InvalidOperationException("Migration 10 did not create the audit client column.");
                    break;
                default: throw new InvalidOperationException("Migration implementation missing.");
            }
            using var cmd = new MySqlCommand("INSERT INTO es_schema_history(version,name,checksum,applied_at_utc) VALUES(@v,@n,@c,UTC_TIMESTAMP(6))", connection)
            { CommandTimeout = options.CommandTimeoutSeconds };
            cmd.Parameters.AddWithValue("@v", migration.Version);
            cmd.Parameters.AddWithValue("@n", migration.Name);
            cmd.Parameters.AddWithValue("@c", migration.Checksum);
            await cmd.ExecuteNonQueryAsync(ct);
            // 只有 DDL、结果探针和迁移记录都成功后，才能向管理员报告该版本完成。
            var description = migration.Version switch
            {
                1 => "任务、触发器与执行记录", 2 => "执行完整性约束", 3 => "历史去重键",
                4 => "告警与审计", 5 => "执行归档", 6 => "工作流", 7 => "节点所有权", 8 => "系统配置与备机",
                9 => "提交凭据、业务事件、归档与操作日志",
                10 => "操作审计客户端信息",
                _ => migration.Name
            };
            progress?.ReportSchema(migration.Version, CurrentVersion, $"结构升级 {migration.Version} / {CurrentVersion} · {description}");
        }
    }

    private static async Task ValidateDeliveryAsync(MySqlConnection c, MySqlSchemaOptions options, CancellationToken ct)
    {
        var columns = await RowsAsync(c, options, """
            SELECT c.COLUMN_NAME FROM information_schema.COLUMNS c JOIN information_schema.TABLES t USING(TABLE_SCHEMA,TABLE_NAME)
            WHERE c.TABLE_SCHEMA=DATABASE() AND t.ENGINE='InnoDB' AND (
                c.TABLE_NAME='es_commit_receipt' AND ((c.COLUMN_NAME='slot' AND c.COLUMN_KEY='PRI' AND c.DATA_TYPE='tinyint')
                    OR (c.COLUMN_NAME='token' AND c.COLUMN_TYPE='char(32)' AND c.COLLATION_NAME='ascii_bin'))
                OR c.TABLE_NAME='es_operation_logs' AND (
                    (c.COLUMN_NAME='sequence_id' AND c.COLUMN_KEY='PRI' AND c.DATA_TYPE='bigint' AND c.EXTRA='auto_increment')
                    OR (c.COLUMN_NAME='at_ticks' AND c.DATA_TYPE='bigint')
                    OR (c.COLUMN_NAME IN ('run_id','entry_id') AND c.COLUMN_TYPE='char(32)' AND c.COLLATION_NAME='ascii_bin'
                        AND (c.COLUMN_NAME='run_id' OR c.COLUMN_KEY='UNI'))
                    OR (c.COLUMN_NAME='actor' AND c.COLUMN_TYPE='varchar(200)')
                    OR (c.COLUMN_NAME='action_name' AND c.COLUMN_TYPE='varchar(100)')
                    OR (c.COLUMN_NAME='success' AND c.DATA_TYPE='tinyint')
                    OR (c.COLUMN_NAME='reason' AND c.DATA_TYPE='text')
                    OR (c.COLUMN_NAME='details' AND c.DATA_TYPE='json'))
                OR c.TABLE_NAME='es_archive_clock' AND ((c.COLUMN_NAME='id' AND c.COLUMN_KEY='PRI'
                    AND c.COLUMN_TYPE='char(32)' AND c.COLLATION_NAME='ascii_bin')
                    OR (c.COLUMN_NAME='archived_at' AND c.DATA_TYPE='datetime'))
                OR c.TABLE_NAME='es_event_receipts' AND ((c.COLUMN_NAME='id' AND c.COLUMN_KEY='PRI'
                    AND c.COLUMN_TYPE='char(32)' AND c.COLLATION_NAME='ascii_bin')
                    OR (c.COLUMN_NAME IN ('version','next_ticks','settled_ticks') AND c.DATA_TYPE='bigint')
                    OR (c.COLUMN_NAME='document' AND c.DATA_TYPE='json'))
                OR c.TABLE_NAME='es_key_expiry' AND ((c.COLUMN_NAME='fire_key' AND c.COLUMN_KEY='PRI'
                    AND c.COLUMN_TYPE='varchar(200)' AND c.COLLATION_NAME='ascii_bin')
                    OR (c.COLUMN_NAME='expires_at' AND c.DATA_TYPE='datetime')))
                AND c.IS_NULLABLE=IF(c.COLUMN_NAME IN ('next_ticks','settled_ticks'),'YES','NO')
            """, ct);
        if (columns.Count != 20) throw new InvalidOperationException("投递、归档或操作日志表结构校验失败。");
        // 重投和过期回收只读时间索引头部，缺少索引会把一次唤醒放大成全表扫描。
        var indexes = await RowsAsync(c, options, """
            SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) AS parts,TABLE_NAME
            FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
                AND TABLE_NAME IN ('es_event_receipts','es_key_expiry','es_archive_clock','es_operation_logs') AND IS_VISIBLE='YES'
            GROUP BY TABLE_NAME,INDEX_NAME
            HAVING (TABLE_NAME='es_event_receipts' AND parts IN ('next_ticks,id','settled_ticks,id'))
                OR (TABLE_NAME='es_key_expiry' AND parts='expires_at,fire_key')
                OR (TABLE_NAME='es_archive_clock' AND parts='archived_at,id')
                OR (TABLE_NAME='es_operation_logs' AND parts IN ('at_ticks,sequence_id','run_id,sequence_id','action_name,sequence_id'))
            """, ct);
        if (indexes.Select(row => row[0]).Distinct().Count() != 7)
            throw new InvalidOperationException("缺少投递、归档、操作日志或去重期限索引。");
    }

    // 目录与成员共用事务，备机按会话登记。两张表都需要唯一主键。
    private static async Task ValidateConsoleAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT c.COLUMN_NAME FROM information_schema.COLUMNS c JOIN information_schema.TABLES t USING(TABLE_SCHEMA,TABLE_NAME)
            WHERE c.TABLE_SCHEMA=DATABASE() AND t.ENGINE='InnoDB' AND c.IS_NULLABLE='NO' AND (
                c.TABLE_NAME='es_console' AND (c.COLUMN_NAME='slot' AND c.COLUMN_KEY='PRI' AND c.DATA_TYPE='tinyint'
                    OR c.COLUMN_NAME='document' AND c.DATA_TYPE='json')
                OR c.TABLE_NAME='es_standby' AND (c.COLUMN_NAME='session_id' AND c.COLUMN_KEY='PRI' AND c.DATA_TYPE='bigint'
                    OR c.COLUMN_NAME='node_name' AND c.CHARACTER_MAXIMUM_LENGTH=128
                    OR c.COLUMN_NAME IN ('started_utc','heartbeat_utc') AND c.DATA_TYPE='datetime'))
            """, ct);
        if (rows.Count != 6) throw new InvalidOperationException("Invalid scheduler console schema.");
    }

    // 所有权依赖事务行锁和唯一主键，拒绝只有同名字段的旧表。
    private static async Task ValidateOwnerAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT c.COLUMN_NAME FROM information_schema.COLUMNS c JOIN information_schema.TABLES t USING(TABLE_SCHEMA,TABLE_NAME)
            WHERE c.TABLE_SCHEMA=DATABASE() AND c.TABLE_NAME='es_owner' AND t.ENGINE='InnoDB'
            AND ((c.COLUMN_NAME='slot' AND c.COLUMN_KEY='PRI') OR c.COLUMN_NAME IN ('epoch','node_name','session_id','heartbeat_utc'))
            """, ct);
        if (rows.Count != 5) throw new InvalidOperationException("Invalid es_owner schema.");
    }

    private static async Task ValidateWorkflowAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='es_workflows'
            AND COLUMN_NAME IN ('id','version','document','finished','created_ticks')
            """, ct);
        if (rows.Count != 5) throw new InvalidOperationException("Invalid es_workflows schema.");
    }

    private static async Task ValidateArchiveAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='es_archive'
            AND ((COLUMN_NAME='id' AND COLUMN_KEY='PRI' AND COLUMN_TYPE='char(32)') OR (COLUMN_NAME='document' AND DATA_TYPE='json'))
            """, ct);
        if (rows.Count != 2) throw new InvalidOperationException("Invalid es_archive schema.");
    }

    // 旧记录必须允许 NULL。拒绝使用同名但不兼容的列，避免在下一次用户登录时才发现异常。
    private static async Task<bool> HasAuditClientAsync(MySqlConnection connection, MySqlSchemaOptions options, CancellationToken ct)
    {
        var rows = await RowsAsync(connection, options, """
            SELECT DATA_TYPE, IS_NULLABLE FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='es_management' AND COLUMN_NAME='client_info'
            """, ct);
        if (rows.Count == 0) return false;
        if (rows.Count != 1 || rows[0][0] != "json" || rows[0][1] != "YES")
            throw new InvalidOperationException("Invalid es_management.client_info column.");
        return true;
    }

    // 审计随配置写入，已有迁移缺表时不得静默创建空历史。
    private static async Task ValidateManagementAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT c.COLUMN_NAME FROM information_schema.COLUMNS c JOIN information_schema.TABLES t
            ON t.TABLE_SCHEMA=c.TABLE_SCHEMA AND t.TABLE_NAME=c.TABLE_NAME
            WHERE c.TABLE_SCHEMA=DATABASE() AND c.TABLE_NAME='es_management' AND t.ENGINE='InnoDB'
            AND c.COLUMN_NAME IN ('sequence_id','entry_id','at_ticks','actor','action_name','target','success','reason','object_version','protected_config')
            """, ct);
        if (rows.Count != 10) throw new InvalidOperationException("Invalid es_management schema.");
    }

    // 已归档的去重键丢失会导致业务重复执行，因此启动时也要校验新表。
    private static async Task ValidateRetiredKeysAsync(MySqlConnection c, MySqlSchemaOptions options, CancellationToken ct)
    {
        var columns = await RowsAsync(c, options, """
            SELECT c.COLUMN_NAME FROM information_schema.COLUMNS c
            JOIN information_schema.TABLES t ON t.TABLE_SCHEMA=c.TABLE_SCHEMA AND t.TABLE_NAME=c.TABLE_NAME
            WHERE c.TABLE_SCHEMA=DATABASE() AND c.TABLE_NAME='es_retired_keys' AND t.ENGINE='InnoDB'
            AND c.IS_NULLABLE='NO' AND c.COLLATION_NAME='ascii_bin'
            AND ((c.COLUMN_NAME='fire_key' AND c.COLUMN_TYPE='varchar(200)' AND c.COLUMN_KEY='PRI')
              OR (c.COLUMN_NAME='execution_id' AND c.COLUMN_TYPE='char(32)'))
            """, ct);
        if (columns.Count != 2) throw new InvalidOperationException("Invalid es_retired_keys schema.");
    }

    private static async Task<bool> HasTerminalConstraintAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct)
    {
        var rows = await RowsAsync(c, o, """
            SELECT tc.ENFORCED, cc.CHECK_CLAUSE FROM information_schema.TABLE_CONSTRAINTS tc
            JOIN information_schema.CHECK_CONSTRAINTS cc ON cc.CONSTRAINT_SCHEMA=tc.CONSTRAINT_SCHEMA AND cc.CONSTRAINT_NAME=tc.CONSTRAINT_NAME
            WHERE tc.TABLE_SCHEMA=DATABASE() AND tc.TABLE_NAME='es_executions' AND tc.CONSTRAINT_NAME='ck_es_execution_terminal' AND tc.CONSTRAINT_TYPE='CHECK'
            """, ct);
        if (rows.Count == 0) return false;
        var clause = string.Concat(rows[0][1].Where(ch => !char.IsWhiteSpace(ch) && ch is not ('`' or '(' or ')'))).ToLowerInvariant();
        if (rows.Count != 1 || rows[0][0] != "YES" || clause != "is_terminalin0,1")
            throw new InvalidOperationException("Unexpected ck_es_execution_terminal definition.");
        return true;
    }

    // 结构探针：验证引擎、必需列的类型/长度/空值/排序规则、索引顺序及唯一性、外键。
    // 允许业务管理员添加额外兼容列/索引，但不允许改变已声明的结构。
    private static async Task ValidateBaseAsync(MySqlConnection c, MySqlSchemaOptions o, CancellationToken ct, bool allowMissing = false)
    {
        const string tables = "('es_jobs','es_triggers','es_executions')";
        var engines = await RowsAsync(c, o, $"SELECT TABLE_NAME,ENGINE FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN {tables}", ct);
        var columns = await RowsAsync(c, o, $"SELECT TABLE_NAME,COLUMN_NAME,DATA_TYPE,COALESCE(CHARACTER_MAXIMUM_LENGTH,0),IS_NULLABLE,COALESCE(COLLATION_NAME,''),COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN {tables}", ct);
        var indexes = await RowsAsync(c, o, $"SELECT TABLE_NAME,INDEX_NAME,NON_UNIQUE,SEQ_IN_INDEX,COALESCE(COLUMN_NAME,''),COALESCE(SUB_PART,0) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN {tables} ORDER BY TABLE_NAME,INDEX_NAME,SEQ_IN_INDEX", ct);
        var fks = await RowsAsync(c, o, $"SELECT TABLE_NAME,CONSTRAINT_NAME,COLUMN_NAME,REFERENCED_TABLE_NAME,REFERENCED_COLUMN_NAME,(REFERENCED_TABLE_SCHEMA=DATABASE()) FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN {tables} AND REFERENCED_TABLE_NAME IS NOT NULL", ct);
        foreach (var table in new[] { "es_jobs", "es_triggers", "es_executions" })
        {
            var engine = engines.SingleOrDefault(x => x[0] == table);
            if (engine is null && allowMissing) continue;
            if (engine is null || !engine[1].Equals("InnoDB", StringComparison.OrdinalIgnoreCase)) Bad(table);
            Column("id", "char", 32, "ascii_bin"); Column("version", "bigint"); Column("document", "json");
            Index("PRIMARY", true, "id");
            if (table == "es_jobs") { Column("job_key", "varchar", 128, "ascii_bin"); Index("uk_es_job_key", true, "job_key"); }
            else
            {
                Column("job_id", "char", 32, "ascii_bin");
                var fk = table == "es_triggers" ? "fk_es_trigger_job" : "fk_es_execution_job";
                var matches = fks.Where(x => x[0] == table && x[1] == fk).ToArray();
                if (matches.Length != 1 || !matches[0].Skip(2).SequenceEqual(new[] { "job_id", "es_jobs", "id", "1" })) Bad(table + "/" + fk);
                if (table == "es_triggers") Index("ix_es_trigger_job", false, "job_id");
                else
                {
                    Column("fire_key", "varchar", 200, "ascii_bin"); Column("is_terminal", "tinyint"); Column("created_ticks", "bigint");
                    Index("uk_es_fire_key", true, "fire_key"); Index("ix_es_recovery", false, "is_terminal", "created_ticks", "id");
                    Index("ix_es_job_history", false, "job_id", "created_ticks", "id"); Index("ix_es_history", false, "created_ticks", "id");
                }
            }
            void Column(string name, string type, int length = 0, string? collation = null)
            {
                var row = columns.SingleOrDefault(x => x[0] == table && x[1] == name);
                if (row is null || row[2] != type || row[4] != "NO" ||
                    (length > 0 && row[3] != length.ToString(CultureInfo.InvariantCulture)) ||
                    (collation is not null && row[5] != collation) || row[6].Contains("unsigned", StringComparison.OrdinalIgnoreCase)) Bad(table + "/" + name);
            }
            void Index(string name, bool unique, params string[] fields)
            {
                var rows = indexes.Where(x => x[0] == table && x[1] == name).ToArray();
                if (!rows.Select(x => x[4]).SequenceEqual(fields) || rows.Any(x => x[2] != (unique ? "0" : "1") || x[5] != "0")) Bad(table + "/" + name);
            }
        }
        static void Bad(string name) => throw new InvalidOperationException("Scheduler schema differs from expected definition: " + name);
    }

    private static async Task<List<string[]>> RowsAsync(MySqlConnection c, MySqlSchemaOptions o, string sql, CancellationToken ct)
    {
        using var cmd = new MySqlCommand(sql, c) { CommandTimeout = o.CommandTimeoutSeconds };
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<string[]>();
        while (await reader.ReadAsync(ct))
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "").ToArray());
        return rows;
    }
    private static async Task ExecuteAsync(MySqlConnection c, MySqlSchemaOptions o, string sql, CancellationToken ct)
    {
        using var cmd = new MySqlCommand(sql, c) { CommandTimeout = o.CommandTimeoutSeconds };
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
