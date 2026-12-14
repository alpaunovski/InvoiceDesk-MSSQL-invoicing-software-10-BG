using System.Data;
using System.IO;
using System.IO.Compression;
using InvoiceDesk.Helpers;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace InvoiceDesk.Services;

/// <summary>
/// Creates and restores compressed SQL Server backups for the InvoiceDesk database.
/// </summary>
public class DatabaseBackupService
{
    private readonly string _connectionString;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseBackupService> _logger;

    public DatabaseBackupService(IConfiguration configuration, ILogger<DatabaseBackupService> logger)
    {
        _configuration = configuration;
        _connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Missing connection string");
        _logger = logger;
    }

    public string GetDefaultBackupDirectory()
    {
        return ResolveBackupDirectory();
    }

    public async Task<string> BackupToZipAsync(string zipPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zipPath);
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);

        var databaseName = GetDatabaseName();
        var workDir = ResolveBackupDirectory();
        var tempBak = Path.Combine(workDir, $"{databaseName}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak");

        try
        {
            _logger.LogInformation("Starting database backup for {Database} to {Path}", databaseName, zipPath);
            await CreateBackupAsync(databaseName, tempBak, cancellationToken);

            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(tempBak, Path.GetFileName(tempBak), CompressionLevel.Optimal);
            }

            _logger.LogInformation("Database backup complete for {Database} at {Path}", databaseName, zipPath);
            return zipPath;
        }
        finally
        {
            SafeDelete(tempBak);
        }
    }

    public async Task RestoreFromZipAsync(string zipPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zipPath);
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("Backup zip not found", zipPath);
        }

        var databaseName = GetDatabaseName();
        var workDir = ResolveBackupDirectory();
        var tempBak = Path.Combine(workDir, $"{databaseName}-restore-{Guid.NewGuid():N}.bak");

        try
        {
            _logger.LogInformation("Restoring database {Database} from {Path}", databaseName, zipPath);
            await ExtractBakAsync(zipPath, tempBak, cancellationToken);
            await RestoreBackupAsync(databaseName, tempBak, cancellationToken);
            _logger.LogInformation("Database restore complete for {Database} from {Path}", databaseName, zipPath);
        }
        finally
        {
            SafeDelete(tempBak);
        }
    }

    private async Task CreateBackupAsync(string databaseName, string backupPath, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(BuildMasterConnectionString());
        await connection.OpenAsync(cancellationToken);

        var supportsCompression = await SupportsBackupCompressionAsync(connection, cancellationToken);
        // Use compression when supported to shrink backups and speed up downloads.
        var compressionClause = supportsCompression ? ", COMPRESSION" : string.Empty;
        var commandText = $"BACKUP DATABASE {QuoteIdentifier(databaseName)} TO DISK=@path WITH INIT, COPY_ONLY, FORMAT{compressionClause}";
        await ExecuteNonQueryAsync(connection, commandText, backupPath, cancellationToken);
    }

    private async Task RestoreBackupAsync(string databaseName, string backupPath, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(BuildMasterConnectionString());
        await connection.OpenAsync(cancellationToken);

        await EnsureBackupValidAsync(connection, backupPath, databaseName, cancellationToken);
        var moves = await GetRestoreFileMovesAsync(connection, databaseName, backupPath, cancellationToken);

        var quotedDatabase = QuoteIdentifier(databaseName);
        var setSingleUser = $"ALTER DATABASE {quotedDatabase} SET SINGLE_USER WITH ROLLBACK IMMEDIATE";
        var setMultiUser = $"ALTER DATABASE {quotedDatabase} SET MULTI_USER";

        Exception? restoreError = null;
        try
        {
            await ExecuteNonQueryAsync(connection, setSingleUser, null, cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 300;
            command.CommandText = $"RESTORE DATABASE {quotedDatabase} FROM DISK=@path WITH REPLACE, RECOVERY";
            command.Parameters.Add("@path", SqlDbType.NVarChar, 4000).Value = backupPath;
            for (var index = 0; index < moves.Count; index++)
            {
                command.CommandText += $", MOVE @logical{index} TO @physical{index}";
                command.Parameters.Add($"@logical{index}", SqlDbType.NVarChar, 128).Value = moves[index].LogicalName;
                command.Parameters.Add($"@physical{index}", SqlDbType.NVarChar, 4000).Value = moves[index].PhysicalPath;
            }
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            restoreError = ex;
            throw;
        }
        finally
        {
            try
            {
                await ExecuteNonQueryAsync(connection, setMultiUser, null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to set database {Database} back to MULTI_USER", databaseName);
                if (restoreError != null)
                    throw new AggregateException("Database restore and restoring MULTI_USER access both failed.", restoreError, ex);
                throw;
            }
        }
    }

    private static async Task<List<(string LogicalName, string PhysicalPath)>> GetRestoreFileMovesAsync(
        SqlConnection connection, string databaseName, string backupPath, CancellationToken cancellationToken)
    {
        var destinations = new Dictionary<string, Queue<string>>
        {
            ["D"] = new(),
            ["L"] = new()
        };
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT type, physical_name FROM sys.master_files WHERE database_id = DB_ID(@database) ORDER BY file_id";
            command.Parameters.Add("@database", SqlDbType.NVarChar, 128).Value = databaseName;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var type = reader.GetByte(0) switch { 0 => "D", 1 => "L", _ => "" };
                if (!destinations.TryGetValue(type, out var paths))
                    throw new InvalidOperationException("The destination database contains unsupported file types.");
                paths.Enqueue(reader.GetString(1));
            }
        }

        var moves = new List<(string LogicalName, string PhysicalPath)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "RESTORE FILELISTONLY FROM DISK=@path";
            command.CommandTimeout = 300;
            command.Parameters.Add("@path", SqlDbType.NVarChar, 4000).Value = backupPath;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var type = reader.GetString(reader.GetOrdinal("Type"));
                if (!destinations.TryGetValue(type, out var paths) || paths.Count == 0)
                    throw new InvalidOperationException("Backup and destination database have incompatible file layouts.");
                moves.Add((reader.GetString(reader.GetOrdinal("LogicalName")), paths.Dequeue()));
            }
        }

        if (moves.Count == 0 || destinations.Values.Any(paths => paths.Count != 0))
            throw new InvalidOperationException("Backup and destination database have incompatible file layouts.");
        return moves;
    }

    private static string QuoteIdentifier(string value) => $"[{value.Replace("]", "]]")}]";

    private static async Task ExecuteNonQueryAsync(SqlConnection connection, string commandText, string? backupPath, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;
        command.CommandText = commandText;
        if (!string.IsNullOrWhiteSpace(backupPath))
        {
            command.Parameters.AddWithValue("@path", backupPath);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> SupportsBackupCompressionAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(SERVERPROPERTY('EngineEdition') AS INT)";
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is int edition)
        {
            // EngineEdition 4 = Express (no compression support)
            return edition != 4;
        }
        return false;
    }

    private async Task EnsureBackupValidAsync(SqlConnection connection, string backupPath, string expectedDatabase, CancellationToken cancellationToken)
    {
        var info = new FileInfo(backupPath);
        if (!info.Exists || info.Length < 1024)
        {
            throw new InvalidOperationException($"Backup file {backupPath} is missing or too small.");
        }

        int sourceVersion;
        await using (var headerCmd = connection.CreateCommand())
        {
            headerCmd.CommandText = "RESTORE HEADERONLY FROM DISK=@path";
            headerCmd.CommandTimeout = 300;
            headerCmd.Parameters.AddWithValue("@path", backupPath);
            await using var reader = await headerCmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("Cannot read backup header; backup may be corrupted.");
            }

            var sourceDb = reader["DatabaseName"] as string ?? string.Empty;
            if (!string.Equals(sourceDb, expectedDatabase, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Backup is for database '{sourceDb}', expected '{expectedDatabase}'. Aborting restore.");
            }
            if (Convert.ToInt32(reader["BackupType"]) != 1)
                throw new InvalidOperationException("The selected archive does not contain a full database backup.");
            sourceVersion = Convert.ToInt32(reader["SoftwareVersionMajor"]);
        }

        await using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.CommandText = "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)";
            var destinationVersion = Convert.ToInt32(await versionCmd.ExecuteScalarAsync(cancellationToken));
            if (sourceVersion > destinationVersion)
                throw new InvalidOperationException($"The backup requires SQL Server version {sourceVersion} or newer; the current instance is version {destinationVersion}.");
        }

        await using (var verifyCmd = connection.CreateCommand())
        {
            verifyCmd.CommandText = "RESTORE VERIFYONLY FROM DISK=@path";
            verifyCmd.CommandTimeout = 300;
            verifyCmd.Parameters.AddWithValue("@path", backupPath);
            await verifyCmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task ExtractBakAsync(string zipPath, string bakDestination, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.SingleOrDefault(e => e.FullName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));

        if (entry == null)
        {
            throw new InvalidOperationException("Backup zip does not contain a .bak file");
        }

        await using var entryStream = entry.Open();
        await using var targetStream = File.Create(bakDestination);
        await entryStream.CopyToAsync(targetStream, cancellationToken);
    }

    private string BuildMasterConnectionString()
    {
        var builder = new SqlConnectionStringBuilder(_connectionString)
        {
            InitialCatalog = "master"
        };
        return builder.ConnectionString;
    }

    private string GetDatabaseName()
    {
        var builder = new SqlConnectionStringBuilder(_connectionString);
        if (string.IsNullOrWhiteSpace(builder.InitialCatalog))
        {
            throw new InvalidOperationException("Connection string must specify a database name (Initial Catalog)");
        }

        return builder.InitialCatalog;
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private string ResolveBackupDirectory()
    {
        var configured = _configuration.GetSection("Backup")?["Directory"];
        var path = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "SqlBackups", "InvoiceDesk")
            : Environment.ExpandEnvironmentVariables(configured);

        try
        {
            Directory.CreateDirectory(path);
            var testFile = Path.Combine(path, $".perm_test_{Guid.NewGuid():N}.tmp");
            try
            {
                using (File.Create(testFile, 1, FileOptions.DeleteOnClose)) { }
            }
            finally
            {
                if (File.Exists(testFile))
                {
                    try { File.Delete(testFile); } catch { }
                }
            }
            return path;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return AppPaths.ResolvePath("Backups");
        }
    }
}
