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
 public string? dailyRefreshTime {get;init;}
 public int maxFileMB {get;init;}=50;
 public int maxCacheMB {get;init;}=5120;
 public int scanBatchSize {get;init;}=1000;
 public int scanDelayMs {get;init;}=0;
 public int maxResults {get;init;}=1000;
 public bool watchChanges {get;init;}=true;
 public string[] excludeDirectories {get;init;}=[".git","node_modules","$RECYCLE.BIN","System Volume Information"];
 public string[] extensions {get;init;}=Extract.TextExt.Concat(Extract.OfficeExt).Append(".pdf").Concat(DocumentOcr.ImageExtensions).ToArray();
}
record Request(string mode,string query,string? extension,string? path,string? source,string? kind,long? minBytes,long? maxBytes,long? modifiedAfter,long? modifiedBefore,string? sort,bool descending);
static class Program {
 static string BaseDir="";
 static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
 static string P(string name)=>Path.Combine(BaseDir,name);
 static long Now()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 static Settings Config(){
  var c=File.Exists(P("SearchSettings.json"))?JsonSerializer.Deserialize<Settings>(File.ReadAllText(P("SearchSettings.json")))??throw new InvalidDataException("Empty settings"):new Settings();
  if(c.schemaVersion!=1||c.intervalMinutes is <1 or >1440||c.maxFileMB is <1 or >200||c.maxCacheMB is <64 or >1000000||c.scanBatchSize is <100 or >10000||c.scanDelayMs is <0 or >1000||c.maxResults is <1 or >10000)throw new InvalidDataException("Invalid search settings");
  if(c.dailyRefreshTime != null && !DailyRefresh.Valid(c.dailyRefreshTime)) throw new InvalidDataException("Invalid daily refresh time (HH:mm)");
  string[] Normalize(string[] roots)=>roots.Select(x=>Path.IsPathFullyQualified(x)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)):throw new InvalidDataException("Absolute root required")).Distinct(CI).ToArray();
  return c with {fileRoots=Normalize(c.fileRoots),grepRoots=Normalize(c.grepRoots)};
 }
 static SqliteCommand Cmd(SqliteConnection db,string sql,params object?[] args){var cmd=db.CreateCommand();cmd.CommandText=sql;for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]??DBNull.Value);return cmd;}
 static void Exec(SqliteConnection db,string sql,params object?[] args){using var cmd=Cmd(db,sql,args);cmd.ExecuteNonQuery();}
 static List<Dictionary<string,object?>> Rows(SqliteConnection db,string sql,params object?[] args){using var cmd=Cmd(db,sql,args);using var r=cmd.ExecuteReader();var list=new List<Dictionary<string,object?>>();while(r.Read()){var d=new Dictionary<string,object?>();for(int i=0;i<r.FieldCount;i++)d[r.GetName(i)]=r.IsDBNull(i)?null:r.GetValue(i);list.Add(d);}return list;}
 static SqliteConnection Open(){var db=IndexStorage.Connect(BaseDir,false);Exec(db,"PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA wal_autocheckpoint=2000; PRAGMA secure_delete=ON;");Exec(db,"""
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
 static IEnumerable<FileSystemInfo> Walk(string root,Settings c,ICollection<string>? inaccessible=null)
 {
  var stack=new Stack<DirectoryInfo>(); stack.Push(new DirectoryInfo(root));
  while(stack.Count>0)
  {
   var directory=stack.Pop(); IEnumerator<FileSystemInfo>? iterator;
   try { iterator=directory.EnumerateFileSystemInfos("*",new EnumerationOptions { RecurseSubdirectories=false, IgnoreInaccessible=false, AttributesToSkip=0, BufferSize=65536 }).GetEnumerator(); }
   catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { inaccessible?.Add(directory.FullName); continue; }
   using(iterator)
   {
    while(true)
    {
     FileSystemInfo item;
     try { if(!iterator.MoveNext()) break; item=iterator.Current; }
     catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { inaccessible?.Add(directory.FullName); break; }
     bool skip;
     try { skip=c.excludeDirectories.Contains(item.Name,CI)||Inside(item.FullName,BaseDir)||(item.Attributes&FileAttributes.ReparsePoint)!=0; }
     catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { inaccessible?.Add(item.FullName); continue; }
     if(skip) continue;
     yield return item;
     if(item is DirectoryInfo child) stack.Push(child);
    }
   }
  }
 }
 sealed record Entry(long Id,long Size,long Modified,long Extracted,string Error,long IsDir);
 static (bool Eligible, bool Ready, bool Changed) IndexEntry(SqliteConnection db, Settings c, string root, FileSystemInfo item, long generation, bool grep)
 {
  bool directory = item is DirectoryInfo;
  long size = item is FileInfo file ? file.Length : 0;
  long modified = (item.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100;
  string extension = directory ? "" : item.Extension.ToLowerInvariant();
  Entry? old = null;
  using (var lookup=Cmd(db,"SELECT id,size,mtime,extracted,error,is_dir FROM files WHERE root=$p0 AND path=$p1",root,item.FullName))
  using (var row=lookup.ExecuteReader())
   if (row.Read()) old=new(row.GetInt64(0),row.GetInt64(1),row.GetInt64(2),row.GetInt64(3),row.GetString(4),row.GetInt64(5));
  bool changed = old == null || old.Size != size || old.Modified != modified || old.IsDir != (directory ? 1 : 0);
  bool eligible = !directory && grep && c.extensions.Contains(extension, CI) && size <= c.maxFileMB * 1048576L;
  long id;
  if (old == null)
  {
   using var insert = Cmd(db, "INSERT INTO files(root,path,name,ext,size,mtime,is_dir,seen) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7) RETURNING id",
    root, item.FullName, item.Name, extension, size, modified, directory ? 1 : 0, generation);
   id = (long)insert.ExecuteScalar()!;
  }
  else
  {
   id = old.Id;
   if (changed)
    Exec(db, "UPDATE files SET size=$p0,mtime=$p1,is_dir=$p2,ext=$p3,seen=$p4 WHERE id=$p5", size, modified, directory ? 1 : 0, extension, generation, id);
   else if (generation != 0)
    Exec(db, "UPDATE files SET seen=$p0 WHERE id=$p1", generation, id);
  }
  int extractionVersion = extension == ".pdf" ? 2 : 1;
  long previousExtraction = old == null ? 0 : old.Extracted;
  bool extracted = previousExtraction == extractionVersion;
  if (old != null && (changed || previousExtraction != 0 && (!eligible || !extracted) ||
      (!eligible || !extracted) && !string.IsNullOrEmpty(old.Error)))
  {
   Exec(db, "DELETE FROM chunks WHERE file_id=$p0", id);
   Exec(db, "UPDATE files SET extracted=0,error='' WHERE id=$p0", id);
  }
  if (!eligible || !changed && extracted) return (eligible, eligible, changed);
  try
  {
   int total = 0;
   string? ocrError = null;
   foreach (var (location,text) in Extract.Read(item.FullName, extension, message => ocrError ??= message))
   {
    var body = text[..Math.Min(text.Length, DocumentOcr.MaxTextLength - total)];
    if (!string.IsNullOrWhiteSpace(body)) Exec(db, "INSERT INTO chunks(file_id,location,body) VALUES($p0,$p1,$p2)", id, location, body);
    total += body.Length;
    if (total >= DocumentOcr.MaxTextLength) break;
   }
   Exec(db, "UPDATE files SET extracted=$p0,error=$p1 WHERE id=$p2", ocrError == null ? extractionVersion : 0,
    ocrError ?? (total >= DocumentOcr.MaxTextLength ? "Text limit reached" : ""), id);
   return (true, ocrError == null, true);
  }
  catch (Exception e)
  {
   Exec(db, "DELETE FROM chunks WHERE file_id=$p0", id);
   Exec(db, "UPDATE files SET extracted=0,error=$p0 WHERE id=$p1", e.Message, id);
   return (true, false, true);
  }
 }

 static void Scan(SqliteConnection db,Settings c){var roots=Roots(c);var grep=GrepRoots(c);var progress=new ScanProgress(BaseDir,roots,c.fileRoots,grep);foreach(var r in Rows(db,"SELECT root FROM states UNION SELECT DISTINCT root FROM files")){var root=(string)r["root"]!;if(!roots.Contains(root,CI)){Exec(db,"DELETE FROM files WHERE root=$p0",root);Exec(db,"DELETE FROM states WHERE root=$p0",root);}else if(!grep.Contains(root,CI)){Exec(db,"DELETE FROM chunks WHERE file_id IN (SELECT id FROM files WHERE root=$p0)",root);Exec(db,"UPDATE files SET extracted=0 WHERE root=$p0",root);}}
 foreach(var root in roots){long gen=DateTime.UtcNow.Ticks;long count=0;var inaccessible=new HashSet<string>(CI);var batch=System.Diagnostics.Stopwatch.StartNew();var current=progress.For(root);current.State="Scanning";progress.Publish(true);State(db,root,"Scanning: 0");bool tx=false;try{Exec(db,"BEGIN IMMEDIATE");tx=true;foreach(var f in Walk(root,c,inaccessible)){   var result = IndexEntry(db,c,root,f,gen,grep.Contains(root,CI));
   if(result.Eligible){current.Eligible++;if(result.Ready)current.GrepReady++;else current.GrepFailed++;}
 current.Processed=++count;progress.Publish();
 if(count%c.scanBatchSize==0||batch.ElapsedMilliseconds>=2000){batch.Restart();Exec(db,"COMMIT");tx=false;current.Committed=count;progress.Publish(true);State(db,root,$"Scanning: {count}");if(IndexStorage.Bytes(BaseDir)>=c.maxCacheMB*1048576L)throw new IOException("Cache soft limit reached");Exec(db,"BEGIN IMMEDIATE");tx=true;}if(result.Changed&&c.scanDelayMs>0)Thread.Sleep(c.scanDelayMs);}
 if(IndexStorage.Bytes(BaseDir)>=c.maxCacheMB*1048576L)throw new IOException("Cache soft limit reached");
 foreach(var path in inaccessible){string prefix=Path.TrimEndingDirectorySeparator(path)+Path.DirectorySeparatorChar;Exec(db,"UPDATE files SET seen=$p0 WHERE root=$p1 AND (path=$p2 OR substr(path,1,length($p3))=$p3)",gen,root,path,prefix);}Exec(db,"DELETE FROM files WHERE root=$p0 AND seen<>$p1",root,gen);Exec(db,"COMMIT");tx=false;current.Committed=count;current.Error=inaccessible.Count==0?null:$"アクセス不能フォルダをスキップ: {inaccessible.Count} 件";State(db,root,$"Ready: {count}; inaccessible folders: {inaccessible.Count}; extraction errors: {Rows(db,"SELECT count(*) n FROM files WHERE root=$p0 AND error<>''",root)[0]["n"]}");current.State="Ready";}catch(Exception e){if(tx)Exec(db,"ROLLBACK");State(db,root,"Incomplete: "+e.Message);current.State="Incomplete";current.Error=e.Message;}progress.Publish(true);}
 progress.Publish(true,finished:true);Exec(db,"PRAGMA wal_checkpoint(PASSIVE)");}
 static object Query(SqliteConnection db,Settings c,Request r,bool summary=true){if(r.mode is not ("files" or "grep"))throw new InvalidDataException("Invalid mode");bool grep=r.mode=="grep";var roots=grep?GrepRoots(c):c.fileRoots;var args=new List<object?>();string Arg(object? o){args.Add(o);return "$p"+(args.Count-1);}var where=new List<string>();where.Add(roots.Length==0?"0":"f.root IN ("+string.Join(",",roots.Select(x=>Arg(x)))+")");
 if(!string.IsNullOrWhiteSpace(r.source))where.Add("f.root="+Arg(r.source));if(!string.IsNullOrWhiteSpace(r.path))where.Add("instr(lower(f.path),lower("+Arg(r.path)+"))>0");if(!string.IsNullOrWhiteSpace(r.extension))where.Add("f.ext="+Arg("."+r.extension.TrimStart('.').ToLowerInvariant()));if(r.kind=="file")where.Add("f.is_dir=0");if(r.kind=="folder")where.Add("f.is_dir=1");if(r.minBytes.HasValue)where.Add("f.size>="+Arg(r.minBytes));if(r.maxBytes.HasValue)where.Add("f.size<="+Arg(r.maxBytes));if(r.modifiedAfter.HasValue)where.Add("f.mtime>="+Arg(r.modifiedAfter.Value*1_000_000_000L));if(r.modifiedBefore.HasValue)where.Add("f.mtime<"+Arg(r.modifiedBefore.Value*1_000_000_000L));
 var terms=(r.query??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);foreach(var t in terms){if(t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)){where.Add("f.ext="+Arg("."+t[4..].TrimStart('.').ToLowerInvariant()));continue;}if(t.Length>=3){string table=grep?"content":"names";where.Add((grep?"c.id":"f.id")+$" IN (SELECT rowid FROM {table} WHERE {table} MATCH "+Arg("\""+t.Replace("\"","\"\"")+"\"")+")");}else{string p=Arg(t);where.Add(grep?$"instr(lower(c.body),lower({p}))>0":$"(instr(lower(f.name),lower({p}))>0 OR instr(lower(f.path),lower({p}))>0)");}}
 // No body terms: one row per file, not one row per indexed chunk.
 bool recent=terms.Length==0;
 bool chunks=grep && !recent;
 if(grep && recent) where.Add("EXISTS (SELECT 1 FROM chunks c WHERE c.file_id=f.id)");
 string sort=(recent && string.IsNullOrEmpty(r.sort)?"modified":r.sort) switch{"path"=>"f.path COLLATE NOCASE","size"=>"f.size","modified"=>"f.mtime",_=>"f.name COLLATE NOCASE"};var rows=Rows(db,"SELECT DISTINCT f.path,f.name,f.ext,f.size,f.mtime,f.is_dir"+(chunks?",c.location,c.body":"")+" FROM files f"+(chunks?" JOIN chunks c ON c.file_id=f.id":"")+" WHERE "+string.Join(" AND ",where)+" ORDER BY "+sort+((recent && string.IsNullOrEmpty(r.sort) || r.descending)?" DESC":" ASC")+",f.path,f.id"+" LIMIT "+Arg(c.maxResults),args.ToArray());if(chunks)foreach(var row in rows){string body=(string)row["body"]!;int pos=terms.Where(t=>!t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)).Select(t=>body.IndexOf(t,StringComparison.OrdinalIgnoreCase)).Where(i=>i>=0).DefaultIfEmpty(0).Min();int start=Math.Max(0,pos-70);row["body"]=body.Substring(start,Math.Min(320,body.Length-start));}if(!summary)return new {rows};return new {rows,states=Rows(db,"SELECT * FROM states"),count=Rows(db,"SELECT count(*) n FROM files")[0]["n"]};}
 static bool IsExcluded(string path, string root, Settings config)
 {
  if (!Inside(path,root) || CI.Equals(path,root) || Inside(path,BaseDir)) return true;
  var relative = Path.GetRelativePath(root,path);
  return relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
      .Any(part => config.excludeDirectories.Contains(part,CI));
 }

 static void RemovePath(SqliteConnection db, string root, string path)
 {
  var prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
  Exec(db,"DELETE FROM files WHERE root=$p0 AND (path=$p1 OR (path >= $p2 AND path < $p3))",
   root,path,prefix,prefix[..^1] + (char)(Path.DirectorySeparatorChar + 1));
 }

 static void ApplyChanges(SqliteConnection db, Settings config, string root, ICollection<string> paths)
 {
  bool grep = GrepRoots(config).Contains(root,CI);
  if (IndexStorage.Bytes(BaseDir) >= config.maxCacheMB * 1048576L)
   throw new IOException("Cache soft limit reached");
  Exec(db,"BEGIN IMMEDIATE");
  try
  {
   foreach (var path in paths.OrderBy(path => path.Length))
   {
    if (IsExcluded(path,root,config)) continue;
    FileAttributes attributes;
    try { attributes = File.GetAttributes(path); }
    catch (FileNotFoundException) { RemovePath(db,root,path); continue; }
    catch (DirectoryNotFoundException) { RemovePath(db,root,path); continue; }
    bool linked = (attributes & FileAttributes.ReparsePoint) != 0;
    for (var parent = Path.GetDirectoryName(path); !linked && parent != null && !CI.Equals(parent,root); parent = Path.GetDirectoryName(parent))
     linked = (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0;
    if (linked) { RemovePath(db,root,path); continue; }
    if ((attributes & FileAttributes.Directory) != 0)
    {
     using var exists = Cmd(db,"SELECT is_dir FROM files WHERE root=$p0 AND path=$p1",root,path);
     bool knownDirectory = exists.ExecuteScalar() is long kind && kind == 1;
     IndexEntry(db,config,root,new DirectoryInfo(path),0,grep);
     if (!knownDirectory)
      foreach (var item in Walk(path,config)) IndexEntry(db,config,root,item,0,grep);
    }
    else
    {
     using var formerDirectory = Cmd(db,"SELECT is_dir FROM files WHERE root=$p0 AND path=$p1",root,path);
     if (formerDirectory.ExecuteScalar() is long kind && kind == 1) RemovePath(db,root,path);
     IndexEntry(db,config,root,new FileInfo(path),0,grep);
    }
   }
   Exec(db,"COMMIT");
  }
  catch { Exec(db,"ROLLBACK"); throw; }
 }

 static bool IsNetworkRoot(string root)
 {
  if (root.StartsWith(@"\\",StringComparison.Ordinal)) return true;
  try { return new DriveInfo(Path.GetPathRoot(root)!).DriveType==DriveType.Network; }
  catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return true; }
 }
 static void Loop()
 {
  while (true)
  {
   var config = Config();
   var configStamp = File.GetLastWriteTimeUtc(P("SearchSettings.json"));
   var refresh = P("refresh.request");
   File.Delete(refresh);
   var watchers = new List<FileSystemWatcher>();
   var pending = new ConcurrentQueue<(string Root,string Path)>();
   int invalid = 0, pendingCount = 0;
   try
   {
    var roots = Roots(config);
    if (config.watchChanges)
     foreach (var root in roots)
     {
      FileSystemWatcher? watcher = null;
      try
      {
       watcher = new FileSystemWatcher(root)
       {
        IncludeSubdirectories = true,
        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        InternalBufferSize = 32768
       };
       void Add(string path)
       {
        if (IsExcluded(path,root,config)) return;
        if (Interlocked.Increment(ref pendingCount)>20000) { Interlocked.Decrement(ref pendingCount); Interlocked.Exchange(ref invalid,1); }
        else pending.Enqueue((root,path));
       }
       FileSystemEventHandler changed = (_,e) => Add(e.FullPath);
       watcher.Changed += changed;
       watcher.Created += changed;
       watcher.Deleted += changed;
       watcher.Renamed += (_,e) => { Add(e.OldFullPath); Add(e.FullPath); };
       watcher.Error += (_,_) => Interlocked.Exchange(ref invalid,1);
       watcher.EnableRaisingEvents = true;
       watchers.Add(watcher);
      }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { watcher?.Dispose(); }
     }
    CleanRequests();
    using var db = Open();
    var daily = DailyRefresh.Next(config.dailyRefreshTime, DateTime.Now);
    Scan(db,config);
    var deadline = DateTime.UtcNow.AddMinutes(config.intervalMinutes);
    bool allWatched = config.watchChanges && watchers.Count == roots.Length && !roots.Any(IsNetworkRoot) &&
     !Rows(db,"SELECT root FROM states WHERE status LIKE 'Incomplete:%'").Any();
    while (Volatile.Read(ref invalid) == 0 && !File.Exists(refresh) && File.GetLastWriteTimeUtc(P("SearchSettings.json")) == configStamp)
    {
     if (daily.HasValue && DateTime.Now >= daily.Value) break;
     if (DateTime.UtcNow >= deadline)
     {
      if (!allWatched || roots.Any(root => !Directory.Exists(root))) break;
      CleanRequests();
      deadline = DateTime.UtcNow.AddMinutes(config.intervalMinutes);
     }
     Thread.Sleep(750);
     var changes = new Dictionary<string,HashSet<string>>(CI);
     while (pending.TryDequeue(out var item))
     {
      Interlocked.Decrement(ref pendingCount);
      if (!changes.TryGetValue(item.Root,out var paths)) changes.Add(item.Root,paths = new HashSet<string>(StringComparer.Ordinal));
      paths.Add(item.Path);
     }
     foreach (var (root,paths) in changes)
      try { ApplyChanges(db,config,root,paths); }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
      {
       State(db,root,"Incomplete: " + e.Message);
       Interlocked.Exchange(ref invalid,1);
      }
    }
   }
   finally { foreach (var watcher in watchers) watcher.Dispose(); }
   if (Volatile.Read(ref invalid) != 0) Thread.Sleep(1500);
  }
 }
 static SqliteConnection OpenQuery()
 {
  if (!File.Exists(P(IndexStorage.Database))) return Open();
  return IndexStorage.Connect(BaseDir,true);
 }

 static void Serve()
 {
  Console.InputEncoding = Encoding.UTF8;
  Console.OutputEncoding = new UTF8Encoding(false);
  while (Console.ReadLine() is { } line)
  {
   object result;
   try
   {
    using var db = OpenQuery();
    var request = JsonSerializer.Deserialize<Request>(line) ?? throw new InvalidDataException("Request required");
    result = Query(db,Config(),request,false);
   }
   catch (Exception e) { result = new { error=e.Message }; }
   Console.WriteLine(JsonSerializer.Serialize(result));
  }
 }

 static void CleanRequests(){var dir=P("requests");if(!Directory.Exists(dir))return;foreach(var f in Directory.EnumerateFiles(dir,"*.json")){try{if(File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-1))File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}}}
 static int Main(string[] a)
 {
  Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
  if(a is ["--self-test"])
  {
   var day=new DateTime(2026,12,12,8,0,0);
   return DailyRefresh.Valid("03:00") && !DailyRefresh.Valid("24:00") && !DailyRefresh.Valid("3:00") &&
    DailyRefresh.Next(null,day)==null && DailyRefresh.Next("09:30",day)==day.Date.AddHours(9.5) &&
    DailyRefresh.Next("08:00",day)==day.AddDays(1) && DailyRefresh.Next("07:00",day)==day.Date.AddDays(1).AddHours(7) ? 0:2;
  }
  if ((a.Length is 2 or 3) && a[0] == "ocr")
  {
   Console.OutputEncoding = new UTF8Encoding(false);
   try
   {
    string? warning = null;
    var mode = a.Length == 2 ? PdfReadMode.Auto : a[2] switch { "text" => PdfReadMode.Text, "ocr" => PdfReadMode.Ocr, _ => throw new ArgumentException("Invalid PDF read mode") };
    var text = DocumentOcr.ToText(Path.GetFullPath(a[1]), message => warning ??= message, mode);
    if (warning != null) Console.Error.WriteLine(warning);
    Console.Write(text);
    return warning != null && text.Length == 0 ? 1 : 0;
   }
   catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
  }
  string? output=null;
  try
  {
   if(a.Length==0)throw new ArgumentException("Command required");
   string? Opt(string k){int i=Array.IndexOf(a,k);return i>=0&&i+1<a.Length?a[i+1]:null;}
   output=Opt("--output");
   BaseDir=Path.GetFullPath(Opt("--base")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinTools","search"));
   Directory.CreateDirectory(BaseDir);
   object result=new{ok=true};
   if(a[0] is "scan" or "loop" or "purge")
   {
    using var worker=new FileStream(P("worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    IndexStorage.RemoveLegacy(BaseDir);
    if(a[0]=="loop")Loop();
    else if(a[0]=="purge")
    {
     using var db=Open();
     Exec(db,"DELETE FROM files; DELETE FROM states; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
     File.Delete(P(ScanProgress.FileName));
    }
    else
    {
     File.Delete(P("refresh.request"));
     CleanRequests();
     using var db=Open();
     Scan(db,Config());
    }
   }
   else if(a[0]=="serve")Serve();
   else if(a[0]=="query")
   {
    using var db=OpenQuery();
    result=Query(db,Config(),JsonSerializer.Deserialize<Request>(File.ReadAllText(Opt("--request")!))??throw new InvalidDataException("Request required"));
   }
   else throw new ArgumentException("Unknown command");
   if(output!=null)File.WriteAllText(output,JsonSerializer.Serialize(result));
   return 0;
  }
  catch(Exception e)
  {
   if(output!=null)File.WriteAllText(output,JsonSerializer.Serialize(new{error=e.Message}));
   else Console.Error.WriteLine(e.Message);
   return 1;
  }
 }
}
