using DeadlockTranslate.Setup;
using System.Security.Cryptography;

static partial class HistoryFixture
{
    internal static void Run(string temp,Action<bool,string> check)
    {
        string host="https://localhost:17866/", key=new string('a',48);
        string chat=host+"bridge/"+key, build=host+"build-text/"+key;
        string packet=Uri.EscapeDataString("""{"clientVersion":"0.7.6.3","clientBuildId":"0.7.6.3-123456abcdef","session":"1797012345678-1234567","seq":1,"messages":[],"poll":[]}""");
        string legacy=chat+"#"+packet;
        string wire=build+"#"+Uri.EscapeDataString("""{"wire":1,"id":3,"read":0}""");
        string request=build+"#"+Uri.EscapeDataString("""{"id":7,"job":null,"texts":[],"context":"","revision":1,"build":"test","cursor":0}""");
        check(new[]{legacy,wire,request,chat+"?d="+packet+"#hint=test",legacy.Replace("localhost","127.0.0.1")}.All(LegacyPacket.Matches),"old chat, navigation and build packet formats");
        string[] keep=[chat,chat+"#dlt="+packet,chat+"#dlt-check",chat+"#%7B%22bad%22%7D",legacy+"bad",
            legacy.Replace("localhost","localhost.example.org"),legacy.Replace("17866","17867"),legacy.Replace("https:","http:"),
            legacy.Replace("localhost","user@localhost"),legacy.Replace(key,"key"),legacy.Replace("clientVersion","other"),
            chat+"?d="+packet+"&other=1",build+"#"+packet,chat+"#%7B%22seq%22%3A1%7D"];
        check(!keep.Any(LegacyPacket.Matches),"preserve new channel, ordinary pages, lookalikes and malformed packets");
        var folder=Path.Combine(temp,"隔离 测试-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string Create(string file,string schema)
        {
            string path=Path.Combine(folder,file);
            File.WriteAllBytes(path,[]);
            using var db=new HistorySqlite(path,default);
            foreach(var sql in schema.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)) db.Run(sql);
            return path;
        }
        var h=Create("History",HistorySchema);
        var u=Create("ukm_db",UkmSchema);
        var backup=Path.Combine(folder,"backup");
        static string Hash(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
        using(var db=new HistorySqlite(h,default))
        {
            db.Run($"INSERT INTO urls(id,url,last_visit_time) VALUES(1,'{legacy}',0),(2,'https://example.org/',1),(3,'{wire}',2),(4,'{request}',3),(5,'{legacy}',4),(6,'{chat}#dlt={packet}',5)");
            db.Run("INSERT INTO visits(id,url,visit_time,from_visit) VALUES(11,1,1,0),(12,2,2,15),(13,3,3,0),(14,4,4,0),(15,5,5,0),(16,6,6,0)");
            db.Run("INSERT INTO visit_source VALUES(11,3),(12,5)");
            db.Run("INSERT INTO context_annotations(visit_id,context_annotation_flags) VALUES(11,123),(12,456)");
            db.Run("INSERT INTO content_annotations(visit_id,annotation_flags,has_url_keyed_image) VALUES(11,1,0),(12,1,1)");
            db.Run("INSERT INTO segments VALUES(7,'shared',4)");
            db.Run("INSERT INTO segment_usage VALUES(3,7,0,3)");
            db.Run("INSERT INTO downloads_url_chains VALUES(12,1,'https://example.org/download')");
            db.Run("INSERT INTO meta VALUES('version','123')");
        }
        using(var db=new HistorySqlite(u,default))
        {
            db.Run($"INSERT INTO urls VALUES(1,'{legacy}',0,0,NULL,NULL),(2,'https://example.org',1,1,'test','profile')");
            db.Run("INSERT INTO metrics VALUES(1,1,2,1,4,'hash','test',3),(2,1,2,2,4,'hash','test',7)");
            db.Run("INSERT INTO uma_metrics VALUES(1,1,2,3,'test',4)");
        }
        var before=Hash(h);
        long Clean(string path, Func<bool>? busy=null, CancellationToken ct=default) =>
            LegacyHistory.Clean(path,backup,busy??(()=>false),_=>{},ct).Removed;
        void Blocked(Action action,string label)
        {
            bool stopped=false;
            try { action(); } catch(Exception e) when(e is IOException or InvalidDataException or OperationCanceledException) { stopped=true; }
            check(stopped && before==Hash(h) && !Directory.Exists(backup),label);
        }
        Blocked(()=>Clean(h,()=>true),"Steam running skips without touching source");
        Blocked(()=>Clean(h,null,new CancellationToken(true)),"cancel keeps original");
        File.WriteAllText(h+"-wal","fixture");
        Blocked(()=>Clean(h),"WAL blocks replacement");
        File.Delete(h+"-wal");
        File.WriteAllBytes(h+"-shm",[]);
        Blocked(()=>Clean(h),"even empty SHM blocks replacement");
        File.Delete(h+"-shm");
        var journal=h+"-journal";
        // Match a retained Chromium rollback file without copying any browser data.
        var idle=new byte[8720];
        Convert.FromHexString("123456780000000C0000020000001000").CopyTo(idle,12);
        idle[^1]=0x42;
        var active=(byte[])idle.Clone();
        Convert.FromHexString("D9D505F920A163D700000001").CopyTo(active,0);
        void Reject(byte[] bytes,string label)
        {
            File.WriteAllBytes(journal,bytes);
            Blocked(()=>Clean(h),label);
            check(File.ReadAllBytes(journal).SequenceEqual(bytes),label+" preserves journal bytes");
        }
        Reject(active,"valid rollback magic prevents replacing a recoverable database");
        Reject(new byte[27],"short rollback header is ambiguous");
        Reject([0x44,..new byte[511]],"unknown rollback header rejected");
        var bad=(byte[])idle.Clone();
        bad[11]=1;
        Reject(bad,"zero magic alone is insufficient");
        bad=(byte[])idle.Clone();
        bad[27]=3;
        Reject(bad,"invalid page geometry rejected");
        File.WriteAllBytes(journal,idle);
        using(var writer=new FileStream(journal,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
            Blocked(()=>Clean(h),"an in-use zero-magic journal blocks cleanup");
        File.Delete(journal);
        int rounds=0;
        Blocked(()=>Clean(h,()=>{if(++rounds==2)File.WriteAllBytes(journal,[]);return false;}),"journal appearing during staging blocks replacement");
        File.Delete(journal);
        rounds=0;
        Blocked(()=>Clean(h,()=>{if(++rounds==3)File.WriteAllBytes(h+"-wal",[]);return false;}),"late WAL aborts before backup");
        File.Delete(h+"-wal");
        int calls=0;
        Blocked(()=>Clean(h,()=>++calls==3),"Steam reopens after staging, original retained");
        File.WriteAllBytes(journal,idle);
        bool locked=false;
        var initial=new FileInfo(h).Length;
        var cleaned=LegacyHistory.Clean(h,backup,()=>false,_=>{
            try { using var attempt=new FileStream(journal,FileMode.Open,FileAccess.Write,FileShare.ReadWrite); }
            catch(IOException) { locked=true; }
        },default);
        check(cleaned.Removed==2 && Hash(Path.Combine(backup,"History"))==before,"only unshared legacy visits removed and exact backup retained");
        check(cleaned.Reduction==initial-new FileInfo(h).Length,"reported size difference excludes the backup");
        check(locked && File.ReadAllBytes(journal).SequenceEqual(idle),"8720-byte idle journal is guarded and retained unchanged");
        File.Delete(journal);
        using(var db=new HistorySqlite(h,default))
        {
            check(db.Single("SELECT group_concat(id) FROM (SELECT id FROM urls ORDER BY id)")=="2,4,5,6" &&
                db.Single("SELECT group_concat(id) FROM (SELECT id FROM visits ORDER BY id)")=="12,14,15,16" &&
                db.Single("SELECT from_visit FROM visits WHERE id=12")=="15" &&
                db.Single("SELECT visit_id FROM context_annotations")=="12" && db.Single("SELECT visit_id FROM content_annotations")=="12" &&
                db.Single("SELECT id FROM visit_source")=="12" && db.Single("SELECT visit_count FROM segment_usage")=="3" &&
                db.Single("SELECT url FROM downloads_url_chains")=="https://example.org/download","retained browsing chain, segment and download remain intact");
        }
        before=Hash(h);
        check(Clean(h)==0 && before==Hash(h),"second run performs no replacement");
        File.WriteAllBytes(journal,new byte[512]);
        check(Clean(h)==0 && Hash(h)==before && File.ReadAllBytes(journal).SequenceEqual(new byte[512]),"cleared header allows idempotent scan");
        File.Delete(journal);
        var ukmBefore=Hash(u);
        File.WriteAllBytes(u+"-journal",[]);
        check(Clean(u)==1 && Hash(Path.Combine(backup,"ukm_db"))==ukmBefore,"UKM exact backup");
        check(File.Exists(u+"-journal") && new FileInfo(u+"-journal").Length==0,"empty UKM journal retained");
        File.Delete(u+"-journal");
        using(var db=new HistorySqlite(u,default))
            check(db.Single("SELECT url_id FROM urls")=="2" && db.Single("SELECT metric_value FROM metrics")=="7" &&
                db.Single("SELECT metric_value FROM uma_metrics")=="4","only directly associated UKM metrics removed");
        using(var db=new HistorySqlite(h,default)) db.Run("CREATE TABLE unexpected(id INTEGER PRIMARY KEY)");
        before=Hash(h);
        backup=Path.Combine(folder,"unsupported");
        Blocked(()=>Clean(h),"unknown schema preserved");
    }
}
