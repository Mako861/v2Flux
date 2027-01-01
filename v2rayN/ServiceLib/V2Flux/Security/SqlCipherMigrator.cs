#nullable enable
using System.Text.RegularExpressions;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Detects legacy plaintext SQLite databases and migrates them in-place to SQLCipher.
/// </summary>
public static class SqlCipherMigrator
{
    private static ReadOnlySpan<byte> SqlitePlaintextHeader => "SQLite format 3\0"u8;
    private static readonly Regex HexKeyRegex = new(
        @"^x'[0-9A-Fa-f]{64}'$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    public static bool IsPlaintextSqliteFile(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return false;
        }
        try
        {
            using var stream = File.OpenRead(dbPath);
            if (stream.Length < SqlitePlaintextHeader.Length)
            {
                return false;
            }
            Span<byte> header = stackalloc byte[16];
            return stream.Read(header) == 16 && header.SequenceEqual(SqlitePlaintextHeader);
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux database header read failed: {ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// If <paramref name="dbPath"/> is a legacy plaintext SQLite database, exports all tables
    /// into a new SQLCipher-encrypted database using <paramref name="sqlCipherKey"/>, verifies
    /// it can be read back, and atomically replaces the original file.
    /// </summary>
    public static bool EnsureEncrypted(string dbPath, string sqlCipherKey)
    {
        if (string.IsNullOrWhiteSpace(sqlCipherKey) || !HexKeyRegex.IsMatch(sqlCipherKey))
        {
            throw new ArgumentException("SQLCipher key must be a 64-character hex literal x'...'.", nameof(sqlCipherKey));
        }
        if (!IsPlaintextSqliteFile(dbPath))
        {
            return false;
        }

        var tmpPath = $"{dbPath}.{Guid.NewGuid():N}.sqlcipher.tmp";
        try
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
            // Pre-create temp DB with owner-only permissions before SQLCipher writes to it.
            FileAclHelper.CreateEmptyOwnerOnlyFile(tmpPath);

            var escapedTmp = tmpPath.Replace("'", "''", StringComparison.Ordinal);
            var rowCounts = new Dictionary<string, long>();
            var keySqlLiteral = $"'{sqlCipherKey.Replace("'", "''", StringComparison.Ordinal)}'";

            // Export legacy plaintext DB to encrypted copy via SQLCipher.
            using (var legacyConn = new SQLiteConnection(new SQLiteConnectionString(dbPath, storeDateTimeAsTicks: false)))
            {
                // Let SQLite checkpoint committed WAL frames. Another WAL client prevents
                // the mode switch, so defer migration instead of unlinking its journal.
                if (!string.Equals(legacyConn.ExecuteScalar<string>("PRAGMA journal_mode=DELETE"), "delete", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Cannot close legacy database journal.");
                var version = legacyConn.ExecuteScalar<int>("PRAGMA user_version");
                var application = legacyConn.ExecuteScalar<int>("PRAGMA application_id");
                foreach (var table in legacyConn.QueryScalars<string>(
                    "SELECT name FROM sqlite_master WHERE type='table' AND name NOT GLOB 'sqlite_*'"))
                {
                    var quoted = "\"" + table.Replace("\"", "\"\"") + "\"";
                    rowCounts[quoted] = legacyConn.ExecuteScalar<long>($"SELECT COUNT(*) FROM {quoted}");
                }
                legacyConn.Execute($"ATTACH DATABASE '{escapedTmp}' AS encrypted KEY {keySqlLiteral};");
                // sqlcipher_export returns a result row (SQLITE_ROW), so ExecuteNonQuery fails with "not an error".
                _ = legacyConn.ExecuteScalar<string>("SELECT sqlcipher_export('encrypted');");
                legacyConn.Execute($"PRAGMA encrypted.user_version = {version}");
                legacyConn.Execute($"PRAGMA encrypted.application_id = {application}");
                legacyConn.Execute("DETACH DATABASE encrypted;");
            }

            // Verify encrypted copy is readable with the target key and no longer has the plaintext header.
            if (IsPlaintextSqliteFile(tmpPath))
            {
                throw new InvalidOperationException("SQLCipher export produced an unencrypted database.");
            }
            using (var verifyConn = new SQLiteConnection(new SQLiteConnectionString(tmpPath, storeDateTimeAsTicks: false, key: sqlCipherKey)))
            {
                if (verifyConn.ExecuteScalar<string>("PRAGMA quick_check") != "ok")
                    throw new InvalidDataException("SQLCipher integrity check failed.");
                foreach (var (table, count) in rowCounts)
                {
                    if (verifyConn.ExecuteScalar<long>($"SELECT COUNT(*) FROM {table}") != count)
                        throw new InvalidDataException("SQLCipher export changed a table row count.");
                }
            }

            if (File.Exists(dbPath + "-wal") || File.Exists(dbPath + "-shm") || File.Exists(dbPath + "-journal"))
                throw new IOException("Legacy database still has an active journal.");

            FileAclHelper.RestrictFileToCurrentUser(tmpPath);
            File.Move(tmpPath, dbPath, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(dbPath);
            Logging.SaveLog($"v2Flux: migrated {Path.GetFileName(dbPath)} to SQLCipher encryption");
            return true;
        }
        catch
        {
            TryDeleteSidecar(tmpPath);
            throw;
        }
    }

    private static void TryDeleteSidecar(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"v2Flux database sidecar cleanup failed: {ex.GetType().Name}");
        }
    }
}
