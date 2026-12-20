using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeadlockTranslate.Setup;

// The only database opened by SQLite is a disposable, closed-Steam snapshot.
// No raw SQLite errors, URLs, titles or query results go to diagnostic logs.
internal sealed class HistorySqlite : IDisposable
{
    const string Library = "winsqlite3.dll";
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr stmt, IntPtr tail);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr sqlite3_column_text(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr sqlite3_column_blob(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_column_bytes(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_column_type(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern long sqlite3_column_int64(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern double sqlite3_column_double(IntPtr stmt,int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_bind_int64(IntPtr stmt,int col,long value);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int sqlite3_reset(IntPtr stmt);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Progress(IntPtr arg);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern void sqlite3_progress_handler(IntPtr db,int frequency,Progress callback,IntPtr arg);

    IntPtr handle;
    readonly Progress progress;
    readonly CancellationToken token;
    internal HistorySqlite(string path, CancellationToken ct)
    {
        token = ct;
        progress = _ => ct.IsCancellationRequested ? 1 : 0;
        try
        {
            Check(sqlite3_open_v2(path, out handle, 2 /* READWRITE, never create */, IntPtr.Zero));
            sqlite3_progress_handler(handle, 10000, progress, IntPtr.Zero);
            Run("PRAGMA trusted_schema=OFF");
            Run("PRAGMA cache_size=-16384");
            Run("PRAGMA temp_store=FILE");
        }
        catch { Dispose(); throw; }
    }
    public void Dispose()
    {
        if (handle != IntPtr.Zero) sqlite3_close(handle);
        handle = IntPtr.Zero;
        GC.KeepAlive(progress);
    }
    void Check(int code)
    {
        if (code == 0) return;
        token.ThrowIfCancellationRequested();
        throw new InvalidDataException("SQLite " + code);
    }
    IntPtr Prepare(string sql)
    {
        Check(sqlite3_prepare_v2(handle,sql,-1,out var stmt,IntPtr.Zero));
        return stmt;
    }
    void Rows(string sql, Action<IntPtr>? read)
    {
        token.ThrowIfCancellationRequested();
        var stmt = Prepare(sql);
        try
        {
            int rc;
            while ((rc=sqlite3_step(stmt))==100) read?.Invoke(stmt);
            if (rc!=101) Check(rc);
        }
        finally { sqlite3_finalize(stmt); }
    }
    static string Text(IntPtr stmt,int col)
    {
        var ptr=sqlite3_column_text(stmt,col);
        return ptr==IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(ptr,sqlite3_column_bytes(stmt,col))!;
    }
    internal void Run(string sql) => Rows(sql, null);
    internal string Single(string sql)
    {
        string? value=null;
        Rows(sql,s => value=value==null ? Text(s,0) : throw new InvalidDataException());
        return value ?? throw new InvalidDataException();
    }
    internal void FindLegacy(string id, Action<int> count)
    {
        Run("CREATE TEMP TABLE targets(id INTEGER PRIMARY KEY)");
        var insert=Prepare("INSERT INTO temp.targets VALUES(?)");
        try
        {
            int n=0;
            Rows($"SELECT {id},url FROM main.urls NOT INDEXED WHERE typeof(url)='text' AND length(cast(url as blob)) BETWEEN 85 AND 32768", s =>
            {
                if (++n%25000==0) count(n);
                if (sqlite3_column_type(s,0)!=1 || !LegacyPacket.Matches(Text(s,1))) return;
                Check(sqlite3_bind_int64(insert,1,sqlite3_column_int64(s,0)));
                int rc=sqlite3_step(insert);
                if (rc!=101) Check(rc);
                Check(sqlite3_reset(insert));
            });
        }
        finally { sqlite3_finalize(insert); }
    }

    // Compare every retained field, including nulls, numeric types and raw bytes.
    internal byte[] Digest(string sql)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];
        Rows(sql, s =>
        {
            Span<byte> word=stackalloc byte[8];
            int width=sqlite3_column_count(s);
            for (int i=0;i<width;i++)
            {
                int type=sqlite3_column_type(s,i);
                word[0]=(byte)type;
                hash.AppendData(word[..1]);
                if (type==5) continue;
                if (type==1 || type==2)
                {
                    if (type==1) BitConverter.TryWriteBytes(word,sqlite3_column_int64(s,i));
                    else BitConverter.TryWriteBytes(word,sqlite3_column_double(s,i));
                    hash.AppendData(word);
                    continue;
                }
                var p=sqlite3_column_blob(s,i);
                int size=sqlite3_column_bytes(s,i);
                BitConverter.TryWriteBytes(word,size);
                hash.AppendData(word[..4]);
                for (int left=size;left>0;)
                {
                    int chunk=Math.Min(left,buffer.Length);
                    Marshal.Copy(p,buffer,0,chunk);
                    hash.AppendData(buffer,0,chunk);
                    p+=chunk;
                    left-=chunk;
                }
            }
        });
        return hash.GetHashAndReset();
    }
}
