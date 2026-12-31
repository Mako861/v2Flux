using System.Diagnostics.CodeAnalysis;
using ServiceLib.V2Flux.Security;

namespace ServiceLib.Helper;

public sealed class SQLiteHelper
{
    private static readonly Lazy<SQLiteHelper> _instance = new(() => new());
    public static SQLiteHelper Instance => _instance.Value;
    private readonly string _connstr;
    private SQLiteConnection _db;
    private SQLiteAsyncConnection _dbAsync;
    private readonly string _configDB = "guiNDB.db";

    static SQLiteHelper()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public SQLiteHelper() : this(null, null)
    {
    }

    internal SQLiteHelper(string? dbPathOverride, string? sqlCipherKeyOverride)
    {
        _connstr = string.IsNullOrWhiteSpace(dbPathOverride) ? Utils.GetConfigPath(_configDB) : dbPathOverride;
        var sqlCipherKey = string.IsNullOrWhiteSpace(sqlCipherKeyOverride)
            ? MasterKeyStore.Default.GetSqlCipherKeyHex()
            : sqlCipherKeyOverride;

        SqlCipherMigrator.EnsureEncrypted(_connstr, sqlCipherKey);

        var connString = new SQLiteConnectionString(_connstr, storeDateTimeAsTicks: false, key: sqlCipherKey);
        _db = new SQLiteConnection(connString);
        // Fail fast on corrupt DB or mismatched key.
        _ = _db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master;");
        _dbAsync = new SQLiteAsyncConnection(connString);
        FileAclHelper.RestrictFileToCurrentUser(_connstr);
    }

    public CreateTableResult CreateTable<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>()
    {
        return _db.CreateTable<T>();
    }

    internal Task RunInTransactionAsync(Action<SQLiteConnection> action) => _dbAsync.RunInTransactionAsync(action);

    internal void EnsureSubscriptionSchema()
    {
        _db.RunInTransaction(() =>
        {
            // 0.1.9 did not distinguish custom names from titles obtained from headers.
            // Preserve existing labels until the user explicitly resets a name.
            var hasSubTable = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM pragma_table_info('SubItem')") > 0;
            var legacyRemarks = hasSubTable
                && _db.ExecuteScalar<int>("SELECT COUNT(*) FROM pragma_table_info('SubItem') WHERE name = 'RemarksUserSet' COLLATE NOCASE") == 0;
            var legacyInterval = hasSubTable
                && _db.ExecuteScalar<int>("SELECT COUNT(*) FROM pragma_table_info('SubItem') WHERE name = 'AutoUpdateIntervalUserSet' COLLATE NOCASE") == 0;
            _db.CreateTable<SubItem>();
            if (legacyRemarks)
                _db.Execute("UPDATE SubItem SET RemarksUserSet = CASE WHEN length(trim(Remarks)) > 0 THEN 1 ELSE 0 END");
            if (legacyInterval)
                _db.Execute("UPDATE SubItem SET AutoUpdateIntervalUserSet = CASE WHEN AutoUpdateInterval > 0 THEN 1 ELSE 0 END");
        });
    }

    public void MigrateV2FluxManagedFlag()
    {
        _db.RunInTransaction(() =>
        {
            _db.Execute("UPDATE SubItem SET IsV2FluxManaged = 1, PreSocksPort = NULL WHERE PreSocksPort = ?", ServiceLib.V2Flux.V2FluxConstants.PreSocksSentinel);
            _db.Execute("UPDATE ProfileItem SET IsV2FluxManaged = 1, PreSocksPort = NULL WHERE PreSocksPort = ?", ServiceLib.V2Flux.V2FluxConstants.PreSocksSentinel);
        });
    }

    internal int MigrateProfilesOnce(string configDir, byte[]? key = null)
        => V2FluxSecretFiles.MigrateLegacyProfileFiles(_db, GetCustomProfileAddresses, configDir, key);

    public List<string> GetCustomProfileAddresses()
    {
        return _db.Query<ProfileItem>(
                "SELECT Address FROM ProfileItem WHERE ConfigType = ? OR ConfigType = ?",
                (int)EConfigType.Custom,
                (int)EConfigType.Outbound)
            .Select(p => p.Address)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .ToList();
    }

    public async Task<int> InsertAllAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(IEnumerable<T> models)
    {
        var count = 0;
        await _dbAsync.RunInTransactionAsync(connection =>
        {
            foreach (var model in models)
            {
                count += connection.Insert(model, typeof(T));
            }
        }).ConfigureAwait(false);
        return count;
    }

    public async Task<int> ReplaceAllAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(IEnumerable<T> models)
    {
        var count = 0;
        await _dbAsync.RunInTransactionAsync(connection =>
        {
            foreach (var model in models)
            {
                count += connection.InsertOrReplace(model, typeof(T));
            }
        }).ConfigureAwait(false);
        return count;
    }

    public async Task<int> InsertAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(T model)
    {
        return await _dbAsync.InsertAsync(model, typeof(T));
    }

    public async Task<int> ReplaceAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(T model)
    {
        return await _dbAsync.InsertOrReplaceAsync(model, typeof(T));
    }

    public async Task<int> UpdateAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(T model)
    {
        return await _dbAsync.UpdateAsync(model, typeof(T));
    }

    public async Task<int> UpdateAllAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(IEnumerable<T> models)
    {
        var count = 0;
        await _dbAsync.RunInTransactionAsync(connection =>
        {
            foreach (var model in models)
            {
                count += connection.Update(model, typeof(T));
            }
        }).ConfigureAwait(false);
        return count;
    }

    public async Task<int> DeleteAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(T model)
    {
        var mapping = await _dbAsync.GetMappingAsync(typeof(T));
        var primaryKey = mapping.PK ?? throw new NotSupportedException($"Cannot delete {mapping.TableName}: it has no PK");
        return await _dbAsync.DeleteAsync(primaryKey.GetValue(model), mapping);
    }

    public async Task<int> DeleteAllAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>()
    {
        return await _dbAsync.DeleteAllAsync<T>();
    }

    public async Task<int> ExecuteAsync(string sql, params object[] args)
    {
        return await _dbAsync.ExecuteAsync(sql, args);
    }

    public async Task<List<T>> QueryAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(string sql, params object[] args) where T : new()
    {
        return await _dbAsync.QueryAsync<T>(sql, args);
    }

    public AsyncTableQuery<T> TableAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>() where T : new()
    {
        return _dbAsync.Table<T>();
    }

    public async Task DisposeDbConnectionAsync()
    {
        await Task.Run(() =>
        {
            try
            {
                _db?.Close();
                _db?.Dispose();
            }
            finally
            {
                _db = null;
            }

            try
            {
                if (_dbAsync is not null)
                {
                    _dbAsync.CloseAsync().GetAwaiter().GetResult();
                }
            }
            finally
            {
                _dbAsync = null;
            }
        });
    }
}
