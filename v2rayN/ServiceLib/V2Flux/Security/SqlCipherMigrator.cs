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
        catch
        {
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

        var tmpPath = dbPath + ".sqlcipher.tmp";
        try
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
            // Pre-create temp DB with owner-only permissions before SQLCipher writes to it.
            FileAclHelper.CreateEmptyOwnerOnlyFile(tmpPath);

            var escapedTmp = tmpPath.Replace("'", "''", StringComparison.Ordinal);
            var keySqlLiteral = $"\"{sqlCipherKey}\"";

            // Export legacy plaintext DB to encrypted copy via SQLCipher.
            using (var legacyConn = new SQLiteConnection(new SQLiteConnectionString(dbPath, storeDateTimeAsTicks: false)))
            {
                legacyConn.Execute($"ATTACH DATABASE '{escapedTmp}' AS encrypted KEY {keySqlLiteral};");
                // sqlcipher_export returns a result row (SQLITE_ROW), so ExecuteNonQuery fails with "not an error".
                _ = legacyConn.ExecuteScalar<string>("SELECT sqlcipher_export('encrypted');");
                legacyConn.Execute("DETACH DATABASE encrypted;");
            }

            // Verify encrypted copy is readable with the target key and no longer has the plaintext header.
            if (IsPlaintextSqliteFile(tmpPath))
            {
                throw new InvalidOperationException("SQLCipher export produced an unencrypted database.");
            }
            using (var verifyConn = new SQLiteConnection(new SQLiteConnectionString(tmpPath, storeDateTimeAsTicks: false, key: sqlCipherKey)))
            {
                _ = verifyConn.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master;");
            }

            // Remove stale WAL/SHM sidecars before swapping the database file.
            TryDeleteSidecar(dbPath + "-wal");
            TryDeleteSidecar(dbPath + "-shm");
            TryDeleteSidecar(dbPath + "-journal");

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
        catch
        {
            // Ignore cleanup errors for absent/locked sidecars.
        }
    }
}
