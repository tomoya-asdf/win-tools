using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Xml.Linq;
using UglyToad.PdfPig;
using System.Collections.Concurrent;

record SearchSettings {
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
record SearchRequest(string mode,string query,string? extension,string? path,string? source,string? kind,long? minBytes,long? maxBytes,long? modifiedAfter,long? modifiedBefore,string? sort,bool descending);
static class Program {
 static string DataDirectory="";
 static readonly StringComparer PathComparer=StringComparer.OrdinalIgnoreCase;
 static string PathInDataDirectory(string name)=>Path.Combine(DataDirectory,name);
 static long CurrentUnixTimeSeconds()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 static SearchSettings LoadSettings(){
  var c=File.Exists(PathInDataDirectory("SearchSettings.json"))?JsonSerializer.Deserialize<SearchSettings>(File.ReadAllText(PathInDataDirectory("SearchSettings.json")))??throw new InvalidDataException("Empty settings"):new SearchSettings();
  if(c.schemaVersion!=1||c.intervalMinutes is <1 or >1440||c.maxFileMB is <1 or >200||c.maxCacheMB is <64 or >1000000||c.scanBatchSize is <100 or >10000||c.scanDelayMs is <0 or >1000||c.maxResults is <1 or >10000)throw new InvalidDataException("Invalid search settings");
  if(c.dailyRefreshTime != null && !DailyRefresh.Valid(c.dailyRefreshTime)) throw new InvalidDataException("Invalid daily refresh time (HH:mm)");
  string[] Normalize(string[] roots)=>roots.Select(x=>Path.IsPathFullyQualified(x)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)):throw new InvalidDataException("Absolute root required")).Distinct(PathComparer).ToArray();
  return c with {fileRoots=Normalize(c.fileRoots),grepRoots=Normalize(c.grepRoots)};
 }
 static SqliteCommand CreateCommand(SqliteConnection db,string sql,params object?[] args){var cmd=db.CreateCommand();cmd.CommandText=sql;for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]??DBNull.Value);return cmd;}
 static void ExecuteNonQuery(SqliteConnection db,string sql,params object?[] args){using var cmd=CreateCommand(db,sql,args);cmd.ExecuteNonQuery();}
 static List<Dictionary<string,object?>> ReadRows(SqliteConnection db,string sql,params object?[] args){using var cmd=CreateCommand(db,sql,args);using var r=cmd.ExecuteReader();var list=new List<Dictionary<string,object?>>();while(r.Read()){var d=new Dictionary<string,object?>();for(int i=0;i<r.FieldCount;i++)d[r.GetName(i)]=r.IsDBNull(i)?null:r.GetValue(i);list.Add(d);}return list;}
 static SqliteConnection OpenIndex(){var db=IndexStorage.Connect(DataDirectory,false);ExecuteNonQuery(db,"PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA wal_autocheckpoint=2000; PRAGMA secure_delete=ON;");ExecuteNonQuery(db,"""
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
 static string[] GetContentSearchRoots(SearchSettings c)=>c.allowContentCache?c.grepRoots:[];
 static string[] GetAllRoots(SearchSettings c)=>c.fileRoots.Concat(GetContentSearchRoots(c)).Distinct(PathComparer).ToArray();
 static void SaveRootState(SqliteConnection db,string root,string status)=>ExecuteNonQuery(db,"INSERT OR REPLACE INTO states VALUES($p0,$p1,$p2)",root,CurrentUnixTimeSeconds(),status);
 static bool IsWithinDirectory(string path,string root)=>PathComparer.Equals(path,root)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 static IEnumerable<FileSystemInfo> EnumerateFileTree(string root,SearchSettings c,ICollection<string>? inaccessible=null)
 {
  var stack=new Stack<DirectoryInfo>(); stack.Push(new DirectoryInfo(root));
  while(stack.Count>0)
  {
   var directory=stack.Pop(); IEnumerator<FileSystemInfo>? iterator;
   try { iterator=directory.EnumerateFileSystemInfos("*",new EnumerationOptions { RecurseSubdirectories=false, IgnoreInaccessible=false, AttributesToSkip=0, BufferSize=65536 }).GetEnumerator(); }
   catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { if(inaccessible is null||PathComparer.Equals(directory.FullName,root)) throw; inaccessible.Add(directory.FullName); continue; }
   using(iterator)
   {
    while(true)
    {
     FileSystemInfo item;
     try { if(!iterator.MoveNext()) break; item=iterator.Current; }
     catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { if(inaccessible is null||PathComparer.Equals(directory.FullName,root)) throw; inaccessible.Add(directory.FullName); break; }
     bool skip;
     try { skip=c.excludeDirectories.Contains(item.Name,PathComparer)||IsWithinDirectory(item.FullName,DataDirectory)||(item.Attributes&FileAttributes.ReparsePoint)!=0; }
     catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { if(inaccessible is null) throw; inaccessible.Add(item.FullName); continue; }
     if(skip) continue;
     yield return item;
     if(item is DirectoryInfo child) stack.Push(child);
    }
   }
  }
 }
 sealed record IndexedFileEntry(long Id,long Size,long Modified,long Extracted,string Error,long IsDir);
 static (bool Eligible, bool Ready, bool Changed) IndexFileSystemEntry(SqliteConnection db, SearchSettings c, string root, FileSystemInfo item, long generation, bool grep)
 {
  bool directory = item is DirectoryInfo;
  long size = item is FileInfo file ? file.Length : 0;
  long modified = (item.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100;
  string extension = directory ? "" : item.Extension.ToLowerInvariant();
  IndexedFileEntry? old = null;
  using (var lookup=CreateCommand(db,"SELECT id,size,mtime,extracted,error,is_dir FROM files WHERE root=$p0 AND path=$p1",root,item.FullName))
  using (var row=lookup.ExecuteReader())
   if (row.Read()) old=new(row.GetInt64(0),row.GetInt64(1),row.GetInt64(2),row.GetInt64(3),row.GetString(4),row.GetInt64(5));
  bool changed = old == null || old.Size != size || old.Modified != modified || old.IsDir != (directory ? 1 : 0);
  bool eligible = !directory && grep && c.extensions.Contains(extension, PathComparer) && size <= c.maxFileMB * 1048576L;
  long id;
  if (old == null)
  {
   using var insert = CreateCommand(db, "INSERT INTO files(root,path,name,ext,size,mtime,is_dir,seen) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7) RETURNING id",
    root, item.FullName, item.Name, extension, size, modified, directory ? 1 : 0, generation);
   id = (long)insert.ExecuteScalar()!;
  }
  else
  {
   id = old.Id;
   if (changed)
    ExecuteNonQuery(db, "UPDATE files SET size=$p0,mtime=$p1,is_dir=$p2,ext=$p3,seen=$p4 WHERE id=$p5", size, modified, directory ? 1 : 0, extension, generation, id);
   else if (generation != 0)
    ExecuteNonQuery(db, "UPDATE files SET seen=$p0 WHERE id=$p1", generation, id);
  }
  int extractionVersion = extension == ".pdf" ? 2 : 1;
  long previousExtraction = old == null ? 0 : old.Extracted;
  bool extracted = previousExtraction == extractionVersion;
  if (old != null && (changed || previousExtraction != 0 && (!eligible || !extracted) ||
      (!eligible || !extracted) && !string.IsNullOrEmpty(old.Error)))
  {
   ExecuteNonQuery(db, "DELETE FROM chunks WHERE file_id=$p0", id);
   ExecuteNonQuery(db, "UPDATE files SET extracted=0,error='' WHERE id=$p0", id);
  }
  if (!eligible || !changed && extracted) return (eligible, eligible, changed);
  try
  {
   int total = 0;
   string? ocrError = null;
   foreach (var (location,text) in Extract.Read(item.FullName, extension, message => ocrError ??= message))
   {
    var body = text[..Math.Min(text.Length, DocumentOcr.MaxTextLength - total)];
    if (!string.IsNullOrWhiteSpace(body)) ExecuteNonQuery(db, "INSERT INTO chunks(file_id,location,body) VALUES($p0,$p1,$p2)", id, location, body);
    total += body.Length;
    if (total >= DocumentOcr.MaxTextLength) break;
   }
   ExecuteNonQuery(db, "UPDATE files SET extracted=$p0,error=$p1 WHERE id=$p2", ocrError == null ? extractionVersion : 0,
    ocrError ?? (total >= DocumentOcr.MaxTextLength ? "Text limit reached" : ""), id);
   return (true, ocrError == null, true);
  }
  catch (Exception e)
  {
   ExecuteNonQuery(db, "DELETE FROM chunks WHERE file_id=$p0", id);
   ExecuteNonQuery(db, "UPDATE files SET extracted=0,error=$p0 WHERE id=$p1", e.Message, id);
   return (true, false, true);
  }
 }

 static void ScanAllRoots(SqliteConnection database, SearchSettings settings)
 {
  var configuredRoots = GetAllRoots(settings);
  var contentRoots = GetContentSearchRoots(settings);
  var progress = new ScanProgress(DataDirectory, configuredRoots, settings.fileRoots, contentRoots);

  foreach (var row in ReadRows(database, "SELECT root FROM states UNION SELECT DISTINCT root FROM files"))
  {
   var existingRoot = (string)row["root"]!;
   if (!configuredRoots.Contains(existingRoot, PathComparer))
   {
    ExecuteNonQuery(database, "DELETE FROM files WHERE root=$p0", existingRoot);
    ExecuteNonQuery(database, "DELETE FROM states WHERE root=$p0", existingRoot);
   }
   else if (!contentRoots.Contains(existingRoot, PathComparer))
   {
    ExecuteNonQuery(database, "DELETE FROM chunks WHERE file_id IN (SELECT id FROM files WHERE root=$p0)", existingRoot);
    ExecuteNonQuery(database, "UPDATE files SET extracted=0 WHERE root=$p0", existingRoot);
   }
  }

  foreach (var root in configuredRoots)
  {
   long generation = DateTime.UtcNow.Ticks;
   long processedCount = 0;
   var inaccessiblePaths = new HashSet<string>(PathComparer);
   var batchTimer = System.Diagnostics.Stopwatch.StartNew();
   var rootProgress = progress.For(root);
   rootProgress.State = "Scanning";
   progress.Publish(true);
   SaveRootState(database, root, "Scanning: 0");
   bool transactionOpen = false;

   try
   {
    ExecuteNonQuery(database, "BEGIN IMMEDIATE");
    transactionOpen = true;
    foreach (var item in EnumerateFileTree(root, settings, inaccessiblePaths))
    {
     var result = IndexFileSystemEntry(database, settings, root, item, generation, contentRoots.Contains(root, PathComparer));
     if (result.Eligible)
     {
      rootProgress.Eligible++;
      if (result.Ready) rootProgress.GrepReady++;
      else rootProgress.GrepFailed++;
     }

     rootProgress.Processed = ++processedCount;
     progress.Publish();
     if (processedCount % settings.scanBatchSize == 0 || batchTimer.ElapsedMilliseconds >= 2000)
     {
      batchTimer.Restart();
      ExecuteNonQuery(database, "COMMIT");
      transactionOpen = false;
      rootProgress.Committed = processedCount;
      progress.Publish(true);
      SaveRootState(database, root, $"Scanning: {processedCount}");
      if (IndexStorage.Bytes(DataDirectory) >= settings.maxCacheMB * 1048576L)
       throw new IOException("Cache soft limit reached");
      ExecuteNonQuery(database, "BEGIN IMMEDIATE");
      transactionOpen = true;
     }

     if (result.Changed && settings.scanDelayMs > 0) Thread.Sleep(settings.scanDelayMs);
    }

    if (IndexStorage.Bytes(DataDirectory) >= settings.maxCacheMB * 1048576L)
     throw new IOException("Cache soft limit reached");
    foreach (var directory in inaccessiblePaths)
    {
     string prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
     ExecuteNonQuery(database,
      "UPDATE files SET seen=$p0 WHERE root=$p1 AND (path=$p2 OR substr(path,1,length($p3))=$p3)",
      generation, root, directory, prefix);
    }
    ExecuteNonQuery(database, "DELETE FROM files WHERE root=$p0 AND seen<>$p1", root, generation);
    ExecuteNonQuery(database, "COMMIT");
    transactionOpen = false;
    rootProgress.Committed = processedCount;
    rootProgress.SkippedPaths = inaccessiblePaths.Count;
    var extractionErrors = ReadRows(database,
     "SELECT count(*) n FROM files WHERE root=$p0 AND error<>''", root)[0]["n"];
    SaveRootState(database, root,
     $"Ready: {processedCount}; inaccessible paths: {inaccessiblePaths.Count}; extraction errors: {extractionErrors}");
    rootProgress.State = "Ready";
   }
   catch (Exception error)
   {
    if (transactionOpen) ExecuteNonQuery(database, "ROLLBACK");
    SaveRootState(database, root, "Incomplete: " + error.Message);
    rootProgress.State = "Incomplete";
    rootProgress.Error = error.Message;
   }
   progress.Publish(true);
  }

  progress.Publish(true, finished: true);
  ExecuteNonQuery(database, "PRAGMA wal_checkpoint(PASSIVE)");
 }

 static object SearchIndex(SqliteConnection database, SearchSettings settings, SearchRequest request, bool includeSummary = true)
 {
  if (request.mode is not ("files" or "grep")) throw new InvalidDataException("Invalid mode");
  bool contentSearch = request.mode == "grep";
  var roots = contentSearch ? GetContentSearchRoots(settings) : settings.fileRoots;
  var parameters = new List<object?>();
  string AddParameter(object? value)
  {
   parameters.Add(value);
   return "$p" + (parameters.Count - 1);
  }

  var predicates = new List<string>
  {
   roots.Length == 0 ? "0" : "f.root IN (" + string.Join(",", roots.Select(AddParameter)) + ")"
  };
  if (!string.IsNullOrWhiteSpace(request.source)) predicates.Add("f.root=" + AddParameter(request.source));
  if (!string.IsNullOrWhiteSpace(request.path)) predicates.Add("instr(lower(f.path),lower(" + AddParameter(request.path) + "))>0");
  if (!string.IsNullOrWhiteSpace(request.extension)) predicates.Add("f.ext=" + AddParameter("." + request.extension.TrimStart('.').ToLowerInvariant()));
  if (request.kind == "file") predicates.Add("f.is_dir=0");
  if (request.kind == "folder") predicates.Add("f.is_dir=1");
  if (request.minBytes.HasValue) predicates.Add("f.size>=" + AddParameter(request.minBytes));
  if (request.maxBytes.HasValue) predicates.Add("f.size<=" + AddParameter(request.maxBytes));
  if (request.modifiedAfter.HasValue) predicates.Add("f.mtime>=" + AddParameter(request.modifiedAfter.Value * 1_000_000_000L));
  if (request.modifiedBefore.HasValue) predicates.Add("f.mtime<" + AddParameter(request.modifiedBefore.Value * 1_000_000_000L));

  var terms = (request.query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
  foreach (var term in terms)
  {
   if (term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
   {
    predicates.Add("f.ext=" + AddParameter("." + term[4..].TrimStart('.').ToLowerInvariant()));
    continue;
   }
   if (term.Length >= 3)
   {
    string table = contentSearch ? "content" : "names";
    string rowId = contentSearch ? "c.id" : "f.id";
    string phrase = "\"" + term.Replace("\"", "\"\"") + "\"";
    predicates.Add(rowId + $" IN (SELECT rowid FROM {table} WHERE {table} MATCH " + AddParameter(phrase) + ")");
   }
   else
   {
    string parameter = AddParameter(term);
    predicates.Add(contentSearch
     ? $"instr(lower(c.body),lower({parameter}))>0"
     : $"(instr(lower(f.name),lower({parameter}))>0 OR instr(lower(f.path),lower({parameter}))>0)");
   }
  }

  // Without body terms, return one row per file instead of one row per indexed chunk.
  bool recentFiles = terms.Length == 0;
  bool includeBodyChunks = contentSearch && !recentFiles;
  if (contentSearch && recentFiles) predicates.Add("EXISTS (SELECT 1 FROM chunks c WHERE c.file_id=f.id)");
  string sortColumn = (recentFiles && string.IsNullOrEmpty(request.sort) ? "modified" : request.sort) switch
  {
   "path" => "f.path COLLATE NOCASE",
   "size" => "f.size",
   "modified" => "f.mtime",
   _ => "f.name COLLATE NOCASE"
  };
  string selectChunks = includeBodyChunks ? ",c.location,c.body" : "";
  string joinChunks = includeBodyChunks ? " JOIN chunks c ON c.file_id=f.id" : "";
  string direction = recentFiles && string.IsNullOrEmpty(request.sort) || request.descending ? " DESC" : " ASC";
  string sql = "SELECT DISTINCT f.path,f.name,f.ext,f.size,f.mtime,f.is_dir" + selectChunks +
   " FROM files f" + joinChunks + " WHERE " + string.Join(" AND ", predicates) +
   " ORDER BY " + sortColumn + direction + ",f.path,f.id LIMIT " + AddParameter(settings.maxResults);
  var rows = ReadRows(database, sql, parameters.ToArray());

  if (includeBodyChunks)
  {
   foreach (var row in rows)
   {
    string body = (string)row["body"]!;
    int matchPosition = terms
     .Where(term => !term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
     .Select(term => body.IndexOf(term, StringComparison.OrdinalIgnoreCase))
     .Where(position => position >= 0).DefaultIfEmpty(0).Min();
    int excerptStart = Math.Max(0, matchPosition - 70);
    row["body"] = body.Substring(excerptStart, Math.Min(320, body.Length - excerptStart));
   }
  }

  if (!includeSummary) return new { rows };
  return new
  {
   rows,
   states = ReadRows(database, "SELECT * FROM states"),
   count = ReadRows(database, "SELECT count(*) n FROM files")[0]["n"]
  };
 }
 static bool IsExcludedPath(string path, string root, SearchSettings config)
 {
  if (!IsWithinDirectory(path,root) || PathComparer.Equals(path,root) || IsWithinDirectory(path,DataDirectory)) return true;
  var relative = Path.GetRelativePath(root,path);
  return relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
      .Any(part => config.excludeDirectories.Contains(part,PathComparer));
 }

 static void RemoveIndexedPathAndChildren(SqliteConnection db, string root, string path)
 {
  var prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
  ExecuteNonQuery(db,"DELETE FROM files WHERE root=$p0 AND (path=$p1 OR (path >= $p2 AND path < $p3))",
   root,path,prefix,prefix[..^1] + (char)(Path.DirectorySeparatorChar + 1));
 }

 static void ApplyFileSystemChanges(SqliteConnection db, SearchSettings config, string root, ICollection<string> paths)
 {
  bool grep = GetContentSearchRoots(config).Contains(root,PathComparer);
  if (IndexStorage.Bytes(DataDirectory) >= config.maxCacheMB * 1048576L)
   throw new IOException("Cache soft limit reached");
  ExecuteNonQuery(db,"BEGIN IMMEDIATE");
  try
  {
   foreach (var path in paths.OrderBy(path => path.Length))
   {
    if (IsExcludedPath(path,root,config)) continue;
    FileAttributes attributes;
    try { attributes = File.GetAttributes(path); }
    catch (FileNotFoundException) { RemoveIndexedPathAndChildren(db,root,path); continue; }
    catch (DirectoryNotFoundException) { RemoveIndexedPathAndChildren(db,root,path); continue; }
    bool linked = (attributes & FileAttributes.ReparsePoint) != 0;
    for (var parent = Path.GetDirectoryName(path); !linked && parent != null && !PathComparer.Equals(parent,root); parent = Path.GetDirectoryName(parent))
     linked = (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0;
    if (linked) { RemoveIndexedPathAndChildren(db,root,path); continue; }
    if ((attributes & FileAttributes.Directory) != 0)
    {
     using var exists = CreateCommand(db,"SELECT is_dir FROM files WHERE root=$p0 AND path=$p1",root,path);
     bool knownDirectory = exists.ExecuteScalar() is long kind && kind == 1;
     IndexFileSystemEntry(db,config,root,new DirectoryInfo(path),0,grep);
     if (!knownDirectory)
      foreach (var item in EnumerateFileTree(path,config)) IndexFileSystemEntry(db,config,root,item,0,grep);
    }
    else
    {
     using var formerDirectory = CreateCommand(db,"SELECT is_dir FROM files WHERE root=$p0 AND path=$p1",root,path);
     if (formerDirectory.ExecuteScalar() is long kind && kind == 1) RemoveIndexedPathAndChildren(db,root,path);
     IndexFileSystemEntry(db,config,root,new FileInfo(path),0,grep);
    }
   }
   ExecuteNonQuery(db,"COMMIT");
  }
  catch { ExecuteNonQuery(db,"ROLLBACK"); throw; }
 }

 static bool IsNetworkPath(string root)
 {
  if (root.StartsWith(@"\\",StringComparison.Ordinal)) return true;
  try { return new DriveInfo(Path.GetPathRoot(root)!).DriveType==DriveType.Network; }
  catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return true; }
 }
 static void RunMonitorLoop()
 {
  while (true)
  {
   var config = LoadSettings();
   var configStamp = File.GetLastWriteTimeUtc(PathInDataDirectory("SearchSettings.json"));
   var refresh = PathInDataDirectory("refresh.request");
   File.Delete(refresh);
   var watchers = new List<FileSystemWatcher>();
   var pending = new ConcurrentQueue<(string Root,string Path)>();
   int invalid = 0, pendingCount = 0;
   try
   {
    var roots = GetAllRoots(config);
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
        if (IsExcludedPath(path,root,config)) return;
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
    RemoveExpiredRequests();
    using var db = OpenIndex();
    var daily = DailyRefresh.Next(config.dailyRefreshTime, DateTime.Now);
    ScanAllRoots(db,config);
    var deadline = DateTime.UtcNow.AddMinutes(config.intervalMinutes);
    bool allWatched = config.watchChanges && watchers.Count == roots.Length && !roots.Any(IsNetworkRoot) &&
     !ReadRows(db,"SELECT root FROM states WHERE status LIKE 'Incomplete:%'").Any();
    while (Volatile.Read(ref invalid) == 0 && !File.Exists(refresh) && File.GetLastWriteTimeUtc(PathInDataDirectory("SearchSettings.json")) == configStamp)
    {
     if (daily.HasValue && DateTime.Now >= daily.Value) break;
     if (DateTime.UtcNow >= deadline)
     {
      if (!allWatched || roots.Any(root => !Directory.Exists(root))) break;
      RemoveExpiredRequests();
      deadline = DateTime.UtcNow.AddMinutes(config.intervalMinutes);
     }
     Thread.Sleep(750);
     var changes = new Dictionary<string,HashSet<string>>(PathComparer);
     while (pending.TryDequeue(out var item))
     {
      Interlocked.Decrement(ref pendingCount);
      if (!changes.TryGetValue(item.Root,out var paths)) changes.Add(item.Root,paths = new HashSet<string>(StringComparer.Ordinal));
      paths.Add(item.Path);
     }
     foreach (var (root,paths) in changes)
      try { ApplyFileSystemChanges(db,config,root,paths); }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
      {
       SaveRootState(db,root,"Incomplete: " + e.Message);
       Interlocked.Exchange(ref invalid,1);
      }
    }
   }
   finally { foreach (var watcher in watchers) watcher.Dispose(); }
   if (Volatile.Read(ref invalid) != 0) Thread.Sleep(1500);
  }
 }
 static SqliteConnection OpenReadOnlyIndex()
 {
  if (!File.Exists(PathInDataDirectory(IndexStorage.Database))) return OpenIndex();
  return IndexStorage.Connect(DataDirectory,true);
 }

 static void ServeQueries()
 {
  Console.InputEncoding = Encoding.UTF8;
  Console.OutputEncoding = new UTF8Encoding(false);
  while (Console.ReadLine() is { } line)
  {
   object result;
   try
   {
    using var db = OpenReadOnlyIndex();
    var request = JsonSerializer.Deserialize<SearchRequest>(line) ?? throw new InvalidDataException("Request required");
    result = SearchIndex(db,LoadSettings(),request,false);
   }
   catch (Exception e) { result = new { error=e.Message }; }
   Console.WriteLine(JsonSerializer.Serialize(result));
  }
 }

 static void RemoveExpiredRequests(){var dir=PathInDataDirectory("requests");if(!Directory.Exists(dir))return;foreach(var f in Directory.EnumerateFiles(dir,"*.json")){try{if(File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-1))File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}}}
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
   DataDirectory=Path.GetFullPath(Opt("--base")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinTools","search"));
   Directory.CreateDirectory(DataDirectory);
   object result=new{ok=true};
   if(a[0] is "scan" or "loop" or "purge")
   {
    using var worker=new FileStream(PathInDataDirectory("worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    IndexStorage.RemoveLegacy(DataDirectory);
    if(a[0]=="loop")RunMonitorLoop();
    else if(a[0]=="purge")
    {
     using var db=OpenIndex();
     ExecuteNonQuery(db,"DELETE FROM files; DELETE FROM states; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
     File.Delete(PathInDataDirectory(ScanProgress.FileName));
    }
    else
    {
     File.Delete(PathInDataDirectory("refresh.request"));
     RemoveExpiredRequests();
     using var db=OpenIndex();
     ScanAllRoots(db,LoadSettings());
    }
   }
   else if(a[0]=="serve")ServeQueries();
   else if(a[0]=="query")
   {
    using var db=OpenReadOnlyIndex();
    result=SearchIndex(db,LoadSettings(),JsonSerializer.Deserialize<SearchRequest>(File.ReadAllText(Opt("--request")!))??throw new InvalidDataException("Request required"));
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
