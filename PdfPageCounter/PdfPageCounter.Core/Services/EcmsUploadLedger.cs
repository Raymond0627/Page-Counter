using System.Globalization;
using Microsoft.Data.Sqlite;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Durable SQLite ledger for ECMS uploads. It records one row per
/// SHA-256 + destination file, plus runs, attempt events and imported ECMS
/// report files. This is what lets a re-dropped folder skip completed uploads
/// while still retrying failures.
/// </summary>
public sealed class EcmsUploadLedger
{
    private readonly string _databasePath;

    public EcmsUploadLedger(string? databasePath = null)
    {
        _databasePath = databasePath ?? DefaultDatabasePath;
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        Initialize();
    }

    public static string DefaultDatabasePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumeedPcount",
        "ecms-uploads",
        "uploads.db");

    public string DatabasePath => _databasePath;

    // --------------------------------------------------------------------
    // Schema
    // --------------------------------------------------------------------

    private void Initialize()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS uploads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_path TEXT NOT NULL,
                source_size INTEGER NOT NULL,
                source_mtime_utc TEXT NOT NULL,
                sha256 TEXT NOT NULL,
                local_root TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                ecms_folder TEXT NOT NULL,
                file_name TEXT NOT NULL,
                status INTEGER NOT NULL,
                verification TEXT NOT NULL DEFAULT '',
                remarks TEXT NOT NULL DEFAULT '',
                ecms_remarks TEXT NOT NULL DEFAULT '',
                ecms_report_status TEXT NOT NULL DEFAULT '',
                last_error TEXT NOT NULL DEFAULT '',
                attempts INTEGER NOT NULL DEFAULT 0,
                run_id TEXT NOT NULL DEFAULT '',
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                uploaded_utc TEXT NULL,
                verified_utc TEXT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_uploads_content_target
                ON uploads (sha256, ecms_folder, file_name);

            CREATE INDEX IF NOT EXISTS ix_uploads_source
                ON uploads (source_path, source_size, source_mtime_utc);

            CREATE INDEX IF NOT EXISTS ix_uploads_target
                ON uploads (ecms_folder, file_name);

            CREATE INDEX IF NOT EXISTS ix_uploads_status
                ON uploads (status);

            CREATE TABLE IF NOT EXISTS runs (
                id TEXT PRIMARY KEY,
                started_utc TEXT NOT NULL,
                finished_utc TEXT NULL,
                destination TEXT NOT NULL,
                dropped_roots TEXT NOT NULL,
                total_files INTEGER NOT NULL DEFAULT 0,
                uploaded INTEGER NOT NULL DEFAULT 0,
                verified INTEGER NOT NULL DEFAULT 0,
                skipped INTEGER NOT NULL DEFAULT 0,
                failed INTEGER NOT NULL DEFAULT 0,
                report_path TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS upload_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                upload_id INTEGER NOT NULL,
                run_id TEXT NOT NULL,
                at_utc TEXT NOT NULL,
                status INTEGER NOT NULL,
                remarks TEXT NOT NULL DEFAULT '',
                duration_ms INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (upload_id) REFERENCES uploads (id)
            );

            CREATE INDEX IF NOT EXISTS ix_upload_events_run
                ON upload_events (run_id);

            CREATE TABLE IF NOT EXISTS report_imports (
                path TEXT PRIMARY KEY,
                imported_utc TEXT NOT NULL,
                rows INTEGER NOT NULL DEFAULT 0,
                matched INTEGER NOT NULL DEFAULT 0,
                unmatched INTEGER NOT NULL DEFAULT 0,
                conflicts INTEGER NOT NULL DEFAULT 0
            );
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 10,
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    // --------------------------------------------------------------------
    // Upload rows
    // --------------------------------------------------------------------

    public Task<long> UpsertAsync(EcmsUploadRecord record, CancellationToken cancellationToken = default)
        => Task.Run(() => Upsert(record), cancellationToken);

    /// <summary>
    /// Inserts or updates several records inside one transaction. Used by the
    /// pre-upload check when a large drop already exists in ECMS; opening one
    /// SQLite connection per document would make checking needlessly slow.
    /// </summary>
    public Task<IReadOnlyList<long>> UpsertManyAsync(
        IReadOnlyList<EcmsUploadRecord> records,
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<long>>(() =>
        {
            if (records.Count == 0)
            {
                return Array.Empty<long>();
            }

            var ids = new long[records.Count];
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();

            for (var i = 0; i < records.Count; i++)
            {
                ids[i] = Upsert(records[i], connection, transaction);
            }

            transaction.Commit();
            return ids;
        }, cancellationToken);

    private long Upsert(EcmsUploadRecord record)
    {
        using var connection = OpenConnection();
        return Upsert(record, connection, null);
    }

    private static long Upsert(
        EcmsUploadRecord record,
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        var now = DateTime.UtcNow;
        if (record.CreatedUtc == default)
        {
            record.CreatedUtc = now;
        }

        record.UpdatedUtc = now;

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO uploads
                (source_path, source_size, source_mtime_utc, sha256, local_root,
                 relative_path, ecms_folder, file_name, status, verification,
                 remarks, ecms_remarks, ecms_report_status, last_error, attempts,
                 run_id, created_utc, updated_utc, uploaded_utc, verified_utc)
            VALUES
                (@source_path, @source_size, @source_mtime_utc, @sha256, @local_root,
                 @relative_path, @ecms_folder, @file_name, @status, @verification,
                 @remarks, @ecms_remarks, @ecms_report_status, @last_error, @attempts,
                 @run_id, @created_utc, @updated_utc, @uploaded_utc, @verified_utc)
            ON CONFLICT (sha256, ecms_folder, file_name) DO UPDATE SET
                source_path = excluded.source_path,
                source_size = excluded.source_size,
                source_mtime_utc = excluded.source_mtime_utc,
                local_root = excluded.local_root,
                relative_path = excluded.relative_path,
                status = excluded.status,
                verification = excluded.verification,
                remarks = excluded.remarks,
                ecms_remarks = excluded.ecms_remarks,
                ecms_report_status = excluded.ecms_report_status,
                last_error = excluded.last_error,
                attempts = excluded.attempts,
                run_id = excluded.run_id,
                updated_utc = excluded.updated_utc,
                uploaded_utc = COALESCE(excluded.uploaded_utc, uploads.uploaded_utc),
                verified_utc = COALESCE(excluded.verified_utc, uploads.verified_utc);

            SELECT id FROM uploads
            WHERE sha256 = @sha256 AND ecms_folder = @ecms_folder AND file_name = @file_name;
            """;

        Add(command, "@source_path", record.SourcePath);
        Add(command, "@source_size", record.SourceSize);
        Add(command, "@source_mtime_utc", ToText(record.SourceMtimeUtc));
        Add(command, "@sha256", record.Sha256);
        Add(command, "@local_root", record.LocalRoot);
        Add(command, "@relative_path", record.RelativePath);
        Add(command, "@ecms_folder", record.EcmsFolder);
        Add(command, "@file_name", record.FileName);
        Add(command, "@status", (int)record.Status);
        Add(command, "@verification", record.Verification);
        Add(command, "@remarks", record.Remarks);
        Add(command, "@ecms_remarks", record.EcmsRemarks);
        Add(command, "@ecms_report_status", record.EcmsReportStatus);
        Add(command, "@last_error", record.LastError);
        Add(command, "@attempts", record.Attempts);
        Add(command, "@run_id", record.RunId);
        Add(command, "@created_utc", ToText(record.CreatedUtc));
        Add(command, "@updated_utc", ToText(record.UpdatedUtc));
        Add(command, "@uploaded_utc", ToNullableText(record.UploadedUtc));
        Add(command, "@verified_utc", ToNullableText(record.VerifiedUtc));

        var result = command.ExecuteScalar();
        record.Id = Convert.ToInt64(result, CultureInfo.InvariantCulture);
        return record.Id;
    }

    public Task<EcmsUploadRecord?> FindBySourceAsync(
        string sourcePath,
        long size,
        DateTime lastWriteUtc,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                WHERE source_path = @path AND source_size = @size AND source_mtime_utc = @mtime
                ORDER BY updated_utc DESC
                LIMIT 1;
                """;
            Add(command, "@path", sourcePath);
            Add(command, "@size", size);
            Add(command, "@mtime", ToText(lastWriteUtc));
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRecord(reader) : null;
        }, cancellationToken);

    public Task<EcmsUploadRecord?> GetAsync(
        long id,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM uploads WHERE id = @id LIMIT 1;";
            Add(command, "@id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRecord(reader) : null;
        }, cancellationToken);

    public Task UpdateStatusAsync(
        long id,
        EcmsUploadStatus status,
        string verification,
        string remarks,
        string lastError,
        int attempts,
        DateTime? uploadedUtc,
        DateTime? verifiedUtc,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE uploads SET
                    status = @status,
                    verification = @verification,
                    remarks = @remarks,
                    last_error = @last_error,
                    attempts = @attempts,
                    updated_utc = @updated,
                    uploaded_utc = COALESCE(@uploaded, uploaded_utc),
                    verified_utc = COALESCE(@verified, verified_utc)
                WHERE id = @id;
                """;
            Add(command, "@status", (int)status);
            Add(command, "@verification", verification);
            Add(command, "@remarks", remarks);
            Add(command, "@last_error", lastError);
            Add(command, "@attempts", attempts);
            Add(command, "@updated", ToText(DateTime.UtcNow));
            Add(command, "@uploaded", ToNullableText(uploadedUtc));
            Add(command, "@verified", ToNullableText(verifiedUtc));
            Add(command, "@id", id);
            command.ExecuteNonQuery();
        }, cancellationToken);

    /// <summary>Updates only the report-related fields for an imported ECMS CSV row.</summary>
    public Task UpdateReportAsync(
        long id,
        EcmsUploadStatus status,
        string verification,
        string remarks,
        string ecmsRemarks,
        string ecmsReportStatus,
        string lastError,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE uploads SET
                    status = @status,
                    verification = @verification,
                    remarks = @remarks,
                    ecms_remarks = @ecms_remarks,
                    ecms_report_status = @ecms_report_status,
                    last_error = @last_error,
                    updated_utc = @updated
                WHERE id = @id;
                """;
            Add(command, "@status", (int)status);
            Add(command, "@verification", verification);
            Add(command, "@remarks", remarks);
            Add(command, "@ecms_remarks", ecmsRemarks);
            Add(command, "@ecms_report_status", ecmsReportStatus);
            Add(command, "@last_error", lastError);
            Add(command, "@updated", ToText(DateTime.UtcNow));
            Add(command, "@id", id);
            command.ExecuteNonQuery();
        }, cancellationToken);

    /// <summary>
    /// Marks the latest ledger entry for a document as removed in ECMS after a
    /// successful API 9 delete. A future drop will then retry it instead of
    /// treating the deleted file as still uploaded.
    /// </summary>
    public Task MarkDeletedAsync(
        string ecmsFolder,
        string fileName,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE uploads SET
                    status = @status,
                    verification = @verification,
                    remarks = @remarks,
                    last_error = '',
                    updated_utc = @updated
                WHERE id = (
                    SELECT id FROM uploads
                    WHERE lower(ecms_folder) = lower(@folder)
                      AND lower(file_name) = lower(@file)
                    ORDER BY updated_utc DESC
                    LIMIT 1
                );
                """;
            Add(command, "@status", (int)EcmsUploadStatus.Interrupted);
            Add(command, "@verification", "Deleted");
            Add(command, "@remarks", "Deleted through the ECMS Drive tab.");
            Add(command, "@updated", ToText(DateTime.UtcNow));
            Add(command, "@folder", ecmsFolder);
            Add(command, "@file", fileName);
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<EcmsUploadRecord?> FindByContentAsync(
        string sha256,
        string ecmsFolder,
        string fileName,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                WHERE sha256 = @sha256 AND lower(ecms_folder) = lower(@folder) AND file_name = @file
                LIMIT 1;
                """;
            Add(command, "@sha256", sha256);
            Add(command, "@folder", ecmsFolder);
            Add(command, "@file", fileName);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRecord(reader) : null;
        }, cancellationToken);

    public Task<EcmsUploadRecord?> FindByTargetAsync(
        string ecmsFolder,
        string fileName,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                WHERE lower(ecms_folder) = lower(@folder) AND lower(file_name) = lower(@file)
                ORDER BY updated_utc DESC
                LIMIT 1;
                """;
            Add(command, "@folder", ecmsFolder);
            Add(command, "@file", fileName);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRecord(reader) : null;
        }, cancellationToken);

    public Task<IReadOnlyList<EcmsUploadRecord>> FindByFileNameAsync(
        string fileName,
        string? preferredRunId = null,
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<EcmsUploadRecord>>(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = preferredRunId is { Length: > 0 }
                ? """
                  SELECT * FROM uploads
                  WHERE lower(file_name) = lower(@file) AND run_id = @run_id
                  ORDER BY updated_utc DESC;
                  """
                : """
                  SELECT * FROM uploads
                  WHERE lower(file_name) = lower(@file)
                  ORDER BY updated_utc DESC;
                  """;
            Add(command, "@file", fileName);
            if (preferredRunId is { Length: > 0 })
            {
                Add(command, "@run_id", preferredRunId);
            }

            var rows = new List<EcmsUploadRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecord(reader));
            }

            return rows;
        }, cancellationToken);

    public Task UpdateAsync(EcmsUploadRecord record, CancellationToken cancellationToken = default)
        => Task.Run(() => Upsert(record), cancellationToken);

    public Task TouchSourceAsync(
        long id,
        string sourcePath,
        long size,
        DateTime lastWriteUtc,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE uploads
                SET source_path = @path,
                    source_size = @size,
                    source_mtime_utc = @mtime,
                    updated_utc = @updated
                WHERE id = @id;
                """;
            Add(command, "@path", sourcePath);
            Add(command, "@size", size);
            Add(command, "@mtime", ToText(lastWriteUtc));
            Add(command, "@updated", ToText(DateTime.UtcNow));
            Add(command, "@id", id);
            command.ExecuteNonQuery();
        }, cancellationToken);

    /// <summary>
    /// Marks rows that were mid-flight when the app closed. The next drop or
    /// manual re-check verifies them against ECMS before retrying.
    /// </summary>
    public Task<int> MarkInterruptedAsync(CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE uploads
                SET status = @interrupted,
                    remarks = CASE WHEN remarks = '' THEN @note ELSE remarks END,
                    updated_utc = @updated
                WHERE status IN (@queued, @checking, @hashing, @uploading, @verifying);
                """;
            Add(command, "@interrupted", (int)EcmsUploadStatus.Interrupted);
            Add(command, "@note", "The app closed before this upload finished.");
            Add(command, "@updated", ToText(DateTime.UtcNow));
            Add(command, "@queued", (int)EcmsUploadStatus.Queued);
            Add(command, "@checking", (int)EcmsUploadStatus.Checking);
            Add(command, "@hashing", (int)EcmsUploadStatus.Hashing);
            Add(command, "@uploading", (int)EcmsUploadStatus.Uploading);
            Add(command, "@verifying", (int)EcmsUploadStatus.Verifying);
            return command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<IReadOnlyList<EcmsUploadRecord>> GetHistoryAsync(
        int limit = 500,
        EcmsUploadStatus? status = null,
        string? search = null,
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<EcmsUploadRecord>>(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                WHERE (@status IS NULL OR status = @status)
                  AND (@search = '' OR source_path LIKE @like OR file_name LIKE @like OR ecms_folder LIKE @like)
                ORDER BY updated_utc DESC
                LIMIT @limit;
                """;
            Add(command, "@status", status is null ? DBNull.Value : (int)status.Value);
            var term = (search ?? string.Empty).Trim();
            Add(command, "@search", term);
            Add(command, "@like", $"%{term}%");
            Add(command, "@limit", Math.Clamp(limit, 1, 5000));

            var rows = new List<EcmsUploadRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecord(reader));
            }

            return rows;
        }, cancellationToken);

    /// <summary>
    /// Loads the ledger once for bulk planning. Records are ordered newest-first
    /// so the first entry for each source/target key is the current one.
    /// </summary>
    public Task<EcmsUploadLedgerSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                ORDER BY updated_utc DESC;
                """;

            var rows = new List<EcmsUploadRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecord(reader));
            }

            return EcmsUploadLedgerSnapshot.Create(rows);
        }, cancellationToken);

    public Task<IReadOnlyList<EcmsUploadRecord>> GetRunItemsAsync(
        string runId,
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<EcmsUploadRecord>>(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM uploads
                WHERE run_id = @run
                ORDER BY source_path;
                """;
            Add(command, "@run", runId);
            var rows = new List<EcmsUploadRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecord(reader));
            }

            return rows;
        }, cancellationToken);

    // --------------------------------------------------------------------
    // Runs and events
    // --------------------------------------------------------------------

    public Task CreateRunAsync(EcmsUploadRun run, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO runs
                    (id, started_utc, destination, dropped_roots, total_files)
                VALUES (@id, @started, @destination, @roots, @total);
                """;
            Add(command, "@id", run.Id);
            Add(command, "@started", ToText(run.StartedUtc));
            Add(command, "@destination", run.Destination);
            Add(command, "@roots", string.Join("|", run.DroppedPaths));
            Add(command, "@total", run.Items.Count);
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task FinishRunAsync(
        EcmsUploadRun run,
        EcmsUploadSummary summary,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE runs SET
                    finished_utc = @finished,
                    total_files = @total,
                    uploaded = @uploaded,
                    verified = @verified,
                    skipped = @skipped,
                    failed = @failed,
                    report_path = @report
                WHERE id = @id;
                """;
            Add(command, "@finished", ToText(run.FinishedUtc ?? DateTime.UtcNow));
            Add(command, "@total", summary.Total);
            Add(command, "@uploaded", summary.Uploaded);
            Add(command, "@verified", summary.Verified);
            Add(command, "@skipped", summary.Skipped);
            Add(command, "@failed", summary.Failed);
            Add(command, "@report", summary.ReportPath);
            Add(command, "@id", run.Id);
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task AddEventAsync(
        long uploadId,
        string runId,
        EcmsUploadStatus status,
        string remarks,
        long durationMs,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO upload_events (upload_id, run_id, at_utc, status, remarks, duration_ms)
                VALUES (@upload_id, @run_id, @at, @status, @remarks, @duration);
                """;
            Add(command, "@upload_id", uploadId);
            Add(command, "@run_id", runId);
            Add(command, "@at", ToText(DateTime.UtcNow));
            Add(command, "@status", (int)status);
            Add(command, "@remarks", remarks);
            Add(command, "@duration", durationMs);
            command.ExecuteNonQuery();
        }, cancellationToken);

    // --------------------------------------------------------------------
    // Report imports
    // --------------------------------------------------------------------

    public Task<bool> HasImportedReportAsync(string path, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM report_imports WHERE path = @path LIMIT 1;";
            Add(command, "@path", path);
            return command.ExecuteScalar() is not null;
        }, cancellationToken);

    public Task RecordReportImportAsync(
        string path,
        int rows,
        int matched,
        int unmatched,
        int conflicts,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO report_imports
                    (path, imported_utc, rows, matched, unmatched, conflicts)
                VALUES (@path, @imported, @rows, @matched, @unmatched, @conflicts);
                """;
            Add(command, "@path", path);
            Add(command, "@imported", ToText(DateTime.UtcNow));
            Add(command, "@rows", rows);
            Add(command, "@matched", matched);
            Add(command, "@unmatched", unmatched);
            Add(command, "@conflicts", conflicts);
            command.ExecuteNonQuery();
        }, cancellationToken);

    // --------------------------------------------------------------------
    // Mapping
    // --------------------------------------------------------------------

    private static void Add(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static string ToText(DateTime value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string? ToNullableText(DateTime? value) =>
        value is null ? null : ToText(value.Value);

    private static DateTime FromText(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    private static DateTime? FromNullableText(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : FromText(reader.GetString(ordinal));

    private static EcmsUploadRecord ReadRecord(SqliteDataReader reader)
    {
        return new EcmsUploadRecord
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")),
            SourcePath = reader.GetString(reader.GetOrdinal("source_path")),
            SourceSize = reader.GetInt64(reader.GetOrdinal("source_size")),
            SourceMtimeUtc = FromText(reader.GetString(reader.GetOrdinal("source_mtime_utc"))),
            Sha256 = reader.GetString(reader.GetOrdinal("sha256")),
            LocalRoot = reader.GetString(reader.GetOrdinal("local_root")),
            RelativePath = reader.GetString(reader.GetOrdinal("relative_path")),
            EcmsFolder = reader.GetString(reader.GetOrdinal("ecms_folder")),
            FileName = reader.GetString(reader.GetOrdinal("file_name")),
            Status = (EcmsUploadStatus)reader.GetInt32(reader.GetOrdinal("status")),
            Verification = reader.GetString(reader.GetOrdinal("verification")),
            Remarks = reader.GetString(reader.GetOrdinal("remarks")),
            EcmsRemarks = reader.GetString(reader.GetOrdinal("ecms_remarks")),
            EcmsReportStatus = reader.GetString(reader.GetOrdinal("ecms_report_status")),
            LastError = reader.GetString(reader.GetOrdinal("last_error")),
            Attempts = reader.GetInt32(reader.GetOrdinal("attempts")),
            RunId = reader.GetString(reader.GetOrdinal("run_id")),
            CreatedUtc = FromText(reader.GetString(reader.GetOrdinal("created_utc"))),
            UpdatedUtc = FromText(reader.GetString(reader.GetOrdinal("updated_utc"))),
            UploadedUtc = FromNullableText(reader, reader.GetOrdinal("uploaded_utc")),
            VerifiedUtc = FromNullableText(reader, reader.GetOrdinal("verified_utc")),
        };
    }
}
