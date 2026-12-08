using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Xml.Linq;
using UglyToad.PdfPig;
using System.Collections.Concurrent;

record Settings {
 public int schemaVersion {get;init;}=1;
 public string[] fileRoots {get;init;}=[];
 public string[] grepRoots {get;init;}=[];
 public bool allowContentCache {get;init;}
 public int intervalMinutes {get;init;}=60;
 public int maxFileMB {get;init;}=50;
 public int maxCacheMB {get;init;}=5120;
 public int scanDelayMs {get;init;}=2;
 public int maxResults {get;init;}=1000;
 public bool watchChanges {get;init;}=true;
 public string[] excludeDirectories {get;init;}=[".git","node_modules","$RECYCLE.BIN","System Volume Information"];
 public string[] extensions {get;init;}=Extract.TextExt.Concat(Extract.OfficeExt).Append(".pdf").ToArray();
}
record Request(string mode,string query,string? extension,string? path,string? source,string? kind,long? minBytes,long? maxBytes,long? modifiedAfter,long? modifiedBefore,string? sort,bool descending);
static class Program {
 static string BaseDir="";
 static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
 static string P(string name)=>Path.Combine(BaseDir,name);
 static long Now()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 static Settings Config(){
  var c=File.Exists(P("SearchSettings.json"))?JsonSerializer.Deserialize<Settings>(File.ReadAllText(P("SearchSettings.json")))??throw new InvalidDataException("Empty settings"):new Settings();
  if(c.schemaVersion!=1||c.intervalMinutes is <1 or >1440||c.maxFileMB is <1 or >200||c.maxCacheMB is <64 or >100000||c.scanDelayMs is <0 or >1000||c.maxResults is <1 or >10000)throw new InvalidDataException("Invalid search settings");
  string[] Normalize(string[] roots)=>roots.Select(x=>Path.IsPathFullyQualified(x)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)):throw new InvalidDataException("Absolute root required")).Distinct(CI).ToArray();
  return c with {fileRoots=Normalize(c.fileRoots),grepRoots=Normalize(c.grepRoots)};
 }
 static SqliteCommand Cmd(SqliteConnection db,string sql,params object?[] args){var cmd=db.CreateCommand();cmd.CommandText=sql;for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]??DBNull.Value);return cmd;}
 static void Exec(SqliteConnection db,string sql,params object?[] args){using var cmd=Cmd(db,sql,args);cmd.ExecuteNonQuery();}
 static List<Dictionary<string,object?>> Rows(SqliteConnection db,string sql,params object?[] args){using var cmd=Cmd(db,sql,args);using var r=cmd.ExecuteReader();var list=new List<Dictionary<string,object?>>();while(r.Read()){var d=new Dictionary<string,object?>();for(int i=0;i<r.FieldCount;i++)d[r.GetName(i)]=r.IsDBNull(i)?null:r.GetValue(i);list.Add(d);}return list;}
 static SqliteConnection Open(){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=P("index.db"),DefaultTimeout=15,Pooling=false}.ToString());db.Open();Exec(db,"PRAGMA journal_mode=WAL; PRAGMA secure_delete=ON;");Exec(db,"""
 CREATE TABLE IF NOT EXISTS files(id INTEGER PRIMARY KEY,root TEXT,path TEXT,name TEXT,ext TEXT,size INTEGER,mtime INTEGER,is_dir INTEGER,seen INTEGER,extracted INTEGER DEFAULT 0,error TEXT DEFAULT '',UNIQUE(root,path));
 CREATE INDEX IF NOT EXISTS files_root_seen ON files(root,seen);
 CREATE VIRTUAL TABLE IF NOT EXISTS names USING fts5(name,path,tokenize='trigram');
 CREATE TABLE IF NOT EXISTS chunks(id INTEGER PRIMARY KEY,file_id INTEGER,location TEXT,body TEXT);
 CREATE INDEX IF NOT EXISTS chunks_file ON chunks(file_id);
 CREATE VIRTUAL TABLE IF NOT EXISTS content USING fts5(body,tokenize='trigram');
 CREATE TABLE IF NOT EXISTS states(root TEXT PRIMARY KEY,updated INTEGER,status TEXT);
 CREATE TRIGGER IF NOT EXISTS files_insert AFTER INSERT ON files BEGIN INSERT INTO names(rowid,name,path) VALUES(new.id,new.name,new.path); END;
 CREATE TRIGGER IF NOT EXISTS files_delete AFTER DELETE ON files BEGIN DELETE FROM names WHERE rowid=old.id; DELETE FROM chunks WHERE file_id=old.id; END;
 CREATE TRIGGER IF NOT EXISTS chunks_insert AFTER INSERT ON chunks BEGIN INSERT INTO content(rowid,body) VALUES(new.id,new.body); END;
 CREATE TRIGGER IF NOT EXISTS chunks_delete AFTER DELETE ON chunks BEGIN DELETE FROM content WHERE rowid=old.id; END;
 """);return db;}
 static string[] GrepRoots(Settings c)=>c.allowContentCache?c.grepRoots:[];
 static string[] Roots(Settings c)=>c.fileRoots.Concat(GrepRoots(c)).Distinct(CI).ToArray();
 static void State(SqliteConnection db,string root,string status)=>Exec(db,"INSERT OR REPLACE INTO states VALUES($p0,$p1,$p2)",root,Now(),status);
 static bool Inside(string path,string root)=>CI.Equals(path,root)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 static IEnumerable<FileSystemInfo> Walk(string root,Settings c){var stack=new Stack<DirectoryInfo>();stack.Push(new DirectoryInfo(root));while(stack.Count>0){foreach(var f in stack.Pop().EnumerateFileSystemInfos()){if(c.excludeDirectories.Contains(f.Name,CI)||Inside(f.FullName,BaseDir)||(f.Attributes&FileAttributes.ReparsePoint)!=0)continue;yield return f;if(f is DirectoryInfo d)stack.Push(d);}}}
 static void Scan(SqliteConnection db,Settings c){var roots=Roots(c);var grep=GrepRoots(c);var progress=new ScanProgress(BaseDir,roots,c.fileRoots,grep);foreach(var r in Rows(db,"SELECT root FROM states UNION SELECT DISTINCT root FROM files")){var root=(string)r["root"]!;if(!roots.Contains(root,CI)){Exec(db,"DELETE FROM files WHERE root=$p0",root);Exec(db,"DELETE FROM states WHERE root=$p0",root);}else if(!grep.Contains(root,CI)){Exec(db,"DELETE FROM chunks WHERE file_id IN (SELECT id FROM files WHERE root=$p0)",root);Exec(db,"UPDATE files SET extracted=0 WHERE root=$p0",root);}}
 foreach(var root in roots){long gen=DateTime.UtcNow.Ticks;long count=0;var current=progress.For(root);current.State="Scanning";progress.Publish(true);State(db,root,"Scanning: 0");bool tx=false;try{Exec(db,"BEGIN IMMEDIATE");tx=true;foreach(var f in Walk(root,c)){bool dir=f is DirectoryInfo;long size=f is FileInfo fi?fi.Length:0;long mtime=(f.LastWriteTimeUtc.Ticks-DateTime.UnixEpoch.Ticks)*100;string ext=dir?"":f.Extension.ToLowerInvariant();var old=Rows(db,"SELECT id,size,mtime,extracted FROM files WHERE root=$p0 AND path=$p1",root,f.FullName).FirstOrDefault();bool changed=old==null||(long)old["size"]! !=size||(long)old["mtime"]! !=mtime;
 Exec(db,"INSERT INTO files(root,path,name,ext,size,mtime,is_dir,seen) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7) ON CONFLICT(root,path) DO UPDATE SET size=excluded.size,mtime=excluded.mtime,is_dir=excluded.is_dir,seen=excluded.seen",root,f.FullName,f.Name,ext,size,mtime,dir?1:0,gen);
 long id=(long)Rows(db,"SELECT id FROM files WHERE root=$p0 AND path=$p1",root,f.FullName)[0]["id"]!;bool eligible=!dir&&grep.Contains(root,CI)&&c.extensions.Contains(ext,CI)&&size<=c.maxFileMB*1048576L;
 if(changed||!eligible){Exec(db,"DELETE FROM chunks WHERE file_id=$p0",id);Exec(db,"UPDATE files SET extracted=0,error='' WHERE id=$p0",id);}
 if(eligible)current.Eligible++;
 if(eligible&&(changed||old==null||(long)old["extracted"]! ==0)){try{int total=0;foreach(var (location,text) in Extract.Read(f.FullName,ext)){var body=text[..Math.Min(text.Length,2_000_000-total)];if(!string.IsNullOrWhiteSpace(body))Exec(db,"INSERT INTO chunks(file_id,location,body) VALUES($p0,$p1,$p2)",id,location,body);total+=body.Length;if(total>=2_000_000)break;}Exec(db,"UPDATE files SET extracted=1,error=$p0 WHERE id=$p1",total>=2_000_000?"Text limit reached":"",id);current.GrepReady++;}catch(Exception e){Exec(db,"DELETE FROM chunks WHERE file_id=$p0",id);Exec(db,"UPDATE files SET extracted=0,error=$p0 WHERE id=$p1",e.Message,id);current.GrepFailed++;}}else if(eligible)current.GrepReady++;
 current.Processed=++count;progress.Publish();
 if(count%100==0){Exec(db,"COMMIT");tx=false;current.Committed=count;progress.Publish(true);State(db,root,$"Scanning: {count}");if(Directory.EnumerateFiles(BaseDir,"index.db*").Sum(x=>new FileInfo(x).Length)>=c.maxCacheMB*1048576L)throw new IOException("Cache soft limit reached");Exec(db,"BEGIN IMMEDIATE");tx=true;}if(c.scanDelayMs>0)Thread.Sleep(c.scanDelayMs);}
 Exec(db,"DELETE FROM files WHERE root=$p0 AND seen<>$p1",root,gen);Exec(db,"COMMIT");tx=false;current.Committed=count;State(db,root,$"Ready: {count}; extraction errors: {Rows(db,"SELECT count(*) n FROM files WHERE root=$p0 AND error<>''",root)[0]["n"]}");current.State="Ready";}catch(Exception e){if(tx)Exec(db,"ROLLBACK");State(db,root,"Incomplete: "+e.Message);current.State="Incomplete";current.Error=e.Message;}progress.Publish(true);}
 progress.Publish(true,finished:true);Exec(db,"PRAGMA wal_checkpoint(PASSIVE)");}
 static object Query(SqliteConnection db,Settings c,Request r){if(r.mode is not ("files" or "grep"))throw new InvalidDataException("Invalid mode");bool grep=r.mode=="grep";var roots=grep?GrepRoots(c):c.fileRoots;var args=new List<object?>();string Arg(object? o){args.Add(o);return "$p"+(args.Count-1);}var where=new List<string>();where.Add(roots.Length==0?"0":"f.root IN ("+string.Join(",",roots.Select(x=>Arg(x)))+")");
 if(!string.IsNullOrWhiteSpace(r.source))where.Add("f.root="+Arg(r.source));if(!string.IsNullOrWhiteSpace(r.path))where.Add("instr(lower(f.path),lower("+Arg(r.path)+"))>0");if(!string.IsNullOrWhiteSpace(r.extension))where.Add("f.ext="+Arg("."+r.extension.TrimStart('.').ToLowerInvariant()));if(r.kind=="file")where.Add("f.is_dir=0");if(r.kind=="folder")where.Add("f.is_dir=1");if(r.minBytes.HasValue)where.Add("f.size>="+Arg(r.minBytes));if(r.maxBytes.HasValue)where.Add("f.size<="+Arg(r.maxBytes));if(r.modifiedAfter.HasValue)where.Add("f.mtime>="+Arg(r.modifiedAfter.Value*1_000_000_000L));if(r.modifiedBefore.HasValue)where.Add("f.mtime<"+Arg(r.modifiedBefore.Value*1_000_000_000L));
 var terms=(r.query??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);foreach(var t in terms){if(t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)){where.Add("f.ext="+Arg("."+t[4..].TrimStart('.').ToLowerInvariant()));continue;}if(t.Length>=3){string table=grep?"content":"names";where.Add((grep?"c.id":"f.id")+$" IN (SELECT rowid FROM {table} WHERE {table} MATCH "+Arg("\""+t.Replace("\"","\"\"")+"\"")+")");}else{string p=Arg(t);where.Add(grep?$"instr(lower(c.body),lower({p}))>0":$"(instr(lower(f.name),lower({p}))>0 OR instr(lower(f.path),lower({p}))>0)");}}
 if(terms.Length==0&&string.IsNullOrWhiteSpace(r.extension)&&string.IsNullOrWhiteSpace(r.path)&&string.IsNullOrWhiteSpace(r.source)&&string.IsNullOrWhiteSpace(r.kind)&&!r.minBytes.HasValue&&!r.maxBytes.HasValue&&!r.modifiedAfter.HasValue&&!r.modifiedBefore.HasValue)where.Add("0");
 string sort=r.sort switch{"path"=>"f.path COLLATE NOCASE","size"=>"f.size","modified"=>"f.mtime",_=>"f.name COLLATE NOCASE"};var rows=Rows(db,"SELECT DISTINCT f.path,f.name,f.ext,f.size,f.mtime,f.is_dir"+(grep?",c.location,c.body":"")+" FROM files f"+(grep?" JOIN chunks c ON c.file_id=f.id":"")+" WHERE "+string.Join(" AND ",where)+" ORDER BY "+sort+(r.descending?" DESC":" ASC")+",f.path,f.id"+" LIMIT "+Arg(c.maxResults),args.ToArray());if(grep)foreach(var row in rows){string body=(string)row["body"]!;int pos=terms.Where(t=>!t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)).Select(t=>body.IndexOf(t,StringComparison.OrdinalIgnoreCase)).Where(i=>i>=0).DefaultIfEmpty(0).Min();int start=Math.Max(0,pos-70);row["body"]=body.Substring(start,Math.Min(320,body.Length-start));}return new {rows,states=Rows(db,"SELECT * FROM states"),count=Rows(db,"SELECT count(*) n FROM files")[0]["n"]};}
 static void Loop(){while(true){var c=Config();var watchers=new List<FileSystemWatcher>();long dirty=0;try{if(c.watchChanges)foreach(var root in Roots(c)){try{var w=new FileSystemWatcher(root){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};FileSystemEventHandler change=(_,e)=>{if(!Inside(e.FullPath,BaseDir))Interlocked.Exchange(ref dirty,DateTime.UtcNow.Ticks);};w.Changed+=change;w.Created+=change;w.Deleted+=change;w.Renamed+=(sender,e)=>change(sender,e);w.Error+=(_,_)=>Interlocked.Exchange(ref dirty,DateTime.UtcNow.Ticks);w.EnableRaisingEvents=true;watchers.Add(w);}catch(IOException){}catch(UnauthorizedAccessException){} }File.Delete(P("refresh.request"));CleanRequests();using(var db=Open())Scan(db,c);var deadline=DateTime.UtcNow.AddMinutes(c.intervalMinutes);var earliest=DateTime.UtcNow.AddSeconds(30);while(DateTime.UtcNow<deadline&&!File.Exists(P("refresh.request"))){long d=Interlocked.Read(ref dirty);if(d!=0&&DateTime.UtcNow>=earliest&&DateTime.UtcNow.Ticks-d>TimeSpan.FromSeconds(5).Ticks)break;Thread.Sleep(1000);}}finally{foreach(var w in watchers)w.Dispose();}}}
 static void CleanRequests(){var dir=P("requests");if(!Directory.Exists(dir))return;foreach(var f in Directory.EnumerateFiles(dir,"*.json")){try{if(File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-1))File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}}}
 static int Main(string[] a){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);string? output=null;try{if(a.Length==0)throw new ArgumentException("Command required");string? Opt(string k){int i=Array.IndexOf(a,k);return i>=0&&i+1<a.Length?a[i+1]:null;}output=Opt("--output");BaseDir=Path.GetFullPath(Opt("--base")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinTools","search"));Directory.CreateDirectory(BaseDir);object result=new{ok=true};if(a[0] is "scan" or "loop" or "purge"){using var worker=new FileStream(P("worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);if(a[0]=="loop")Loop();else if(a[0]=="purge"){using var db=Open();Exec(db,"DELETE FROM files; DELETE FROM states; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");File.Delete(P(ScanProgress.FileName));}else{File.Delete(P("refresh.request"));CleanRequests();using var db=Open();Scan(db,Config());}}else if(a[0]=="query"){using var db=Open();result=Query(db,Config(),JsonSerializer.Deserialize<Request>(File.ReadAllText(Opt("--request")!))??throw new InvalidDataException("Request required"));}else throw new ArgumentException("Unknown command");if(output!=null)File.WriteAllText(output,JsonSerializer.Serialize(result));return 0;}catch(Exception e){if(output!=null)File.WriteAllText(output,JsonSerializer.Serialize(new{error=e.Message}));else Console.Error.WriteLine(e.Message);return 1;}}
}
