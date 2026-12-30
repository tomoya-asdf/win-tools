using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

// Only the current Windows account can unwrap the random database passphrase.
// Never create a replacement key for an existing index: fail closed instead.
static class IndexStorage
{
    internal const string Database = "files.v2.encrypted.db";
    internal const string GrepDatabase = "grep.v2.encrypted.db";
    internal const string PreviousDatabase = "index.encrypted.db";
    const string KeyFile = "index.key.dpapi";
    static readonly byte[] Entropy = "WinTools.Search.Index.v1"u8.ToArray();
    internal static byte[] ReadProtectedKey(string directory) => File.ReadAllBytes(Path.Combine(directory, KeyFile));
    static string Password(string directory, byte[]? protectedKey)
    {
        var path = Path.Combine(directory, KeyFile);
        if (protectedKey == null && !File.Exists(path))
        {
            if (new[]{Database,GrepDatabase,PreviousDatabase}.Any(name => File.Exists(Path.Combine(directory,name))))
                throw new InvalidDataException("Encrypted index key is missing. Stop Win Tools and remove the cache to rebuild it.");
            byte[] random = RandomNumberGenerator.GetBytes(32);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, ProtectedData.Protect(random,Entropy,DataProtectionScope.CurrentUser));
                try { File.Move(temp,path); }
                catch (IOException) when (File.Exists(path)) { } // another process won key creation
            }
            finally { CryptographicOperations.ZeroMemory(random); File.Delete(temp); }
        }
        var key = ProtectedData.Unprotect(protectedKey ?? ReadProtectedKey(directory),Entropy,DataProtectionScope.CurrentUser);
        try
        {
            if (key.Length!=32) throw new InvalidDataException("Invalid index key.");
            return Convert.ToHexString(key);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    internal static SqliteConnection Connect(string directory, bool readOnly, bool grep = false, byte[]? protectedKey = null)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(directory,grep ? GrepDatabase : Database), Password=Password(directory,protectedKey),
            Mode=readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout=readOnly ? 5 : 15, Pooling=false
        }.ToString());
        try
        {
            db.Open();
            using var cmd=db.CreateCommand();
            // No plaintext temp tables/sorts. Confirm the encryption-capable provider and key.
            cmd.CommandText="PRAGMA temp_store=MEMORY; PRAGMA cache_size=-16384;"; cmd.ExecuteNonQuery();
            cmd.CommandText="SELECT sqlite3mc_version();";
            if (cmd.ExecuteScalar() is not string version || string.IsNullOrEmpty(version)) throw new InvalidOperationException("Encrypted SQLite provider unavailable.");
            cmd.CommandText="SELECT count(*) FROM sqlite_master"; cmd.ExecuteScalar();
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    // The database is derived data. Remove the old plaintext cache only under worker.lock;
    // do not retain a plaintext migration backup. The source documents are never changed.
    internal static void RemoveLegacy(string directory)
    {
        foreach (var suffix in new[]{"-wal","-shm","-journal",""})
            foreach(var name in new[]{"index.db",PreviousDatabase}) File.Delete(Path.Combine(directory,name+suffix));
    }
    internal static long Bytes(string directory)
    {
        long total=0;
        foreach(var name in new[]{Database,GrepDatabase})
        foreach(var suffix in new[]{"","-wal","-shm","-journal"})
        {
            var info=new FileInfo(Path.Combine(directory,name+suffix));
            if(info.Exists) total+=info.Length;
        }
        return total;
    }
}
