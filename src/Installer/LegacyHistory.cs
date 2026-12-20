using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTranslate.Setup;

internal static class LegacyHistory
{
    internal const string HistoryTables = "cluster_keywords,cluster_visit_duplicates,clusters,clusters_and_visits,content_annotations,context_annotations,downloads,downloads_slices,downloads_url_chains,history_sync_metadata,keyword_search_terms,meta,segment_usage,segments,sqlite_sequence,urls,visit_source,visited_links,visits";
    internal const string UkmTables = "metrics,uma_metrics,urls";
    internal static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Steam","htmlcache");
    internal static readonly string BackupRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeadlockTranslate-HistoryBackup");
    static readonly string[] Files = [@"Default\History", @"segmentation_platform\ukm_db"];
    internal static bool Available => Files.Any(f => File.Exists(Path.Combine(Cache,f)));

    static bool Busy()
    {
        foreach (var name in new[]{"steam","steamwebhelper","deadlock","citadel"})
        {
            var processes=Process.GetProcessesByName(name);
            foreach (var p in processes) p.Dispose();
            if (processes.Length!=0) return true;
        }
        return false;
    }

    internal static string Run(Action<string> log,CancellationToken ct)
    {
        string folder=Path.Combine(BackupRoot,DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
        var messages=new List<string>();
        foreach (var file in Files)
        {
            var path=Path.Combine(Cache,file);
            if (!File.Exists(path)) continue;
            var label=Path.GetFileName(file);
            try
            {
                log("正在检查旧版同频通信记录 · "+label);
                var (n,reduction)=Clean(path,folder,Busy,log,ct);
                messages.Add(label+(n==0 ? " 未发现可安全清理的旧记录" : $" 已清理 {n:N0} 条网址，{DescribeSize(reduction)}"));
            }
            catch (OperationCanceledException) { messages.Add("已停止后续清理"); break; }
            catch (Skip e) { messages.Add(label+" 已跳过，"+e.Message); }
            catch (Exception e)
            {
                messages.Add(label+" 已跳过，"+(e is InvalidDataException ? "数据库结构或校验不符合要求" : "文件被占用、权限不足或系统组件不可用"));
            }
        }
        if (Directory.Exists(folder)) messages.Add("原库备份保存在 "+folder);
        return messages.Count==0 ? "未发现 Steam 历史库。" : string.Join("。",messages)+"。";
    }

    sealed class Skip(string reason) : IOException(reason);
    [StructLayout(LayoutKind.Sequential)]
    struct FileIdentity
    {
        public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,High,Low;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileIdentity info);
    static FileIdentity Identity(FileStream stream)
    {
        if (!GetFileInformationByHandle(stream.SafeFileHandle,out var id) || id.Links!=1)
            throw new Skip("无法确认文件归属");
        return id;
    }

    static string DescribeSize(long bytes)
    {
        if (bytes==0) return "主库大小未变";
        var size=Math.Abs(bytes);
        var value=size<1024*1024 ? $"{size:N0} 字节" : $"{size/1048576.0:N2} MiB";
        return (bytes>0 ? "主库缩小 " : "主库增大 ")+value+"（不含备份）";
    }

    // File.Exists also returns false on access errors. Only a missing file means absent.
    static bool SidecarExists(string path)
    {
        try
        {
            var attributes=File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new Skip("数据库附属文件路径异常，保留原库");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    // SQLite can truncate a rollback journal or invalidate its header instead of deleting it.
    // Hold a Windows read-only share until replacement so no writer can reuse that journal.
    static FileStream? HoldInactiveJournal(string path)
    {
        if (!SidecarExists(path)) return null;
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            Identity(stream);
            if (stream.Length==0) return stream;
            Span<byte> header=stackalloc byte[28];
            if (stream.Length>=header.Length)
            {
                stream.ReadExactly(header);
                if (!header.ContainsAnyExcept((byte)0)) return stream;
                // An unsynced header may retain a checksum seed, database size and geometry.
                // Require the magic AND record count to be zero and both sizes to be plausible.
                var sector=BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
                var page=BinaryPrimitives.ReadUInt32BigEndian(header[24..]);
                if (!header[..12].ContainsAnyExcept((byte)0) &&
                    uint.IsPow2(sector) && sector is >=512 and <=65536 &&
                    uint.IsPow2(page) && page is >=512 and <=65536 &&
                    stream.Length>=sector)
                    return stream;
            }
            throw new Skip("回滚日志可能需要恢复，请先正常启动并退出 Steam 后再试，保留原库");
        }
        catch { stream.Dispose(); throw; }
    }

    // Only the installer chooses real paths. Tests pass synthetic files and simulated process state.
    internal static (long Removed,long Reduction) Clean(string path,string folder,Func<bool> busy,Action<string> log,CancellationToken ct)
    {
        var name=Path.GetFileName(path);
        if (name is not ("History" or "ukm_db")) throw new InvalidDataException();
        void Guard()
        {
            ct.ThrowIfCancellationRequested();
            if (busy()) throw new Skip("请完整退出 Steam 和游戏后再覆盖更新");
            Package.NoLinks(path);
            Package.NoLinks(folder);
            if (SidecarExists(path+"-wal") || SidecarExists(path+"-shm"))
                throw new Skip("检测到 WAL 或共享内存文件，保留原库");
        }
        Guard();
        var journalPath=path+"-journal";
        using var journal=HoldInactiveJournal(journalPath);
        void Recheck()
        {
            Guard();
            if (SidecarExists(journalPath)!=(journal!=null))
                throw new Skip("检查期间回滚日志发生变化，保留原库");
        }
        using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,1024*1024,FileOptions.SequentialScan);
        var original=Identity(source);
        var drive=new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType!=DriveType.Fixed || drive.AvailableFreeSpace<checked(source.Length*3+256L*1024*1024))
            throw new Skip("本地磁盘的临时空间不足");
        var parent=Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(parent);
        var stage=Path.Combine(parent,".work-"+Guid.NewGuid().ToString("N"));
        var backup=Path.Combine(folder,name);
        try
        {
            using var originalHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var copy=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer=new byte[1024*1024];
                int n;
                while ((n=source.Read(buffer))>0) { ct.ThrowIfCancellationRequested(); originalHash.AppendData(buffer,0,n); copy.Write(buffer,0,n); }
                copy.Flush(true);
            }
            Recheck();
            var fingerprint=originalHash.GetHashAndReset();
            using (var snapshot=File.OpenRead(stage))
                if (!fingerprint.SequenceEqual(SHA256.HashData(snapshot))) throw new InvalidDataException();
            long removed;
            using (var db=new HistorySqlite(stage,ct)) removed=Filter(db,name=="History",log);
            if (removed==0) return (0,0);
            Recheck();
            log(name+" 校验通过，正在备份原库…");
            Directory.CreateDirectory(folder);
            Package.NoLinks(backup);
            File.Copy(path,backup,false);
            using var saved=File.OpenRead(backup);
            if (!fingerprint.SequenceEqual(SHA256.HashData(saved))) throw new InvalidDataException();
            using var current=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            var now=Identity(current);
            if ((now.Volume,now.High,now.Low)!=(original.Volume,original.High,original.Low)) throw new Skip("原库已变化");
            Package.NoLinks(stage);
            long reduction=source.Length-new FileInfo(stage).Length;
            Recheck();
            File.Replace(stage,path,null);
            return (removed,reduction);
        }
        finally
        {
            foreach (string suffix in new[]{"","-journal","-wal","-shm"})
                try { File.Delete(stage+suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static long Filter(HistorySqlite db,bool history,Action<string> log)
    {
        var tables=history ? HistoryTables : UkmTables;
        if (db.Single("SELECT group_concat(name,',') FROM (SELECT name FROM sqlite_master WHERE type='table' ORDER BY name)")!=tables ||
            db.Single("SELECT count(*) FROM sqlite_master WHERE type NOT IN ('table','index') OR upper(sql) LIKE 'CREATE VIRTUAL%'")!="0" ||
            db.Single("PRAGMA journal_mode")!="delete" || db.Single("PRAGMA integrity_check")!="ok")
            throw new InvalidDataException();
        // Pin table layout (name, field name, declared type and primary key order).
        // A new Chromium schema requires reviewing dependencies and updating the fixtures first.
        string layout=db.Single("""
            SELECT group_concat(field,';') FROM (
            SELECT m.name||'.'||p.name||':'||upper(p.type)||':'||p.pk AS field
            FROM sqlite_master m,pragma_table_info(m.name) p WHERE m.type='table' ORDER BY m.name,p.cid)
            """);
        string known=history ? "708A4EC465E6050E00084571D5C30D15E974E77530D1809959FA46EC1F5A29D0" : "4DA9DF9E9BBA3E4F530DD2E15E806A619499D776416AAD7CFFD3388AEEF02218";
        if (Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(layout)))!=known)
            throw new InvalidDataException();
        string id=history ? "id" : "url_id";
        if (db.Single($"SELECT count(*) FROM pragma_table_info('urls') WHERE name='{id}' AND pk=1 AND upper(type)='INTEGER'")!="1")
            throw new InvalidDataException();
        db.FindLegacy(id,n=>log($"已检查 {n:N0} 条网址…"));
        var remove=new Dictionary<string,string>();
        if (history)
        {
            // Never rewrite shared navigation chains, segments, cluster data, or synced visits.
            db.Run("DELETE FROM targets WHERE id IN (SELECT url_id FROM segments UNION SELECT link_url_id FROM visited_links UNION SELECT url_id FROM keyword_search_terms)");
            db.Run("""
                DELETE FROM targets WHERE id IN (
                  SELECT url FROM visits WHERE is_known_to_sync<>0 OR visited_link_id<>0 OR
                  coalesce(originator_cache_guid,'')<>'' OR id IN (
                    SELECT from_visit FROM visits WHERE from_visit>0
                    UNION SELECT opener_visit FROM visits WHERE opener_visit>0
                    UNION SELECT visit_id FROM clusters_and_visits
                    UNION SELECT visit_id FROM cluster_visit_duplicates
                    UNION SELECT duplicate_visit_id FROM cluster_visit_duplicates
                    UNION SELECT storage_key FROM history_sync_metadata))
                """);
            db.Run("CREATE TEMP TABLE selected_visits(id INTEGER PRIMARY KEY)");
            db.Run("INSERT INTO selected_visits SELECT id FROM visits WHERE url IN targets");
            remove["visit_source"]="id IN selected_visits";
            remove["content_annotations"]=remove["context_annotations"]="visit_id IN selected_visits";
            remove["visits"]="id IN selected_visits";
        }
        else remove["metrics"]="url_id IN targets";
        remove["urls"]=id+" IN targets";
        long count=long.Parse(db.Single("SELECT count(*) FROM targets"));
        if (count==0) return 0;

        log("正在核对保留数据…");
        var expected=new Dictionary<string,byte[]>();
        foreach (var table in tables.Split(','))
        {
            string query="SELECT * FROM main."+table+" NOT INDEXED";
            expected[query]=db.Digest(query+(remove.TryGetValue(table,out var predicate) ? " WHERE NOT ("+predicate+")" : ""));
        }
        // A failed transaction or VACUUM discards the whole scratch file.
        db.Run("BEGIN IMMEDIATE");
        foreach (var (table,condition) in remove) db.Run($"DELETE FROM main.{table} WHERE {condition}");
        db.Run("COMMIT");
        log("正在压缩副本并复核原有内容…");
        db.Run("VACUUM");
        if (db.Single("PRAGMA integrity_check")!="ok" || db.Single("SELECT count(*) FROM pragma_foreign_key_check")!="0")
            throw new InvalidDataException();
        foreach (var (query,digest) in expected)
            if (!db.Digest(query).SequenceEqual(digest)) throw new InvalidDataException();
        return count;
    }
}
