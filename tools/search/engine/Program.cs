using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Xml.Linq;
using UglyToad.PdfPig;
using System.Collections.Concurrent;
using WinTools;

record SearchSettings {
 public int schemaVersion {get;init;}=1;
 public string[] fileRoots {get;init;}=[];
 public string[] grepRoots {get;init;}=[];
 public bool allowContentCache {get;init;}
 public int intervalMinutes {get;init;}=60;
 public string? dailyRefreshTime {get;init;}
 public int maxFileMB {get;init;}=50;
 public int maxCacheMB {get;init;}=0; // 0: no configured cache cap; disk reserve still applies
 public int minFreeGiB {get;init;}=10; // soft reserve on the index volume
 public int scanBatchSize {get;init;}=1000;
 public int scanDelayMs {get;init;}=0;
 public int maxResults {get;init;}=1000;
 public bool watchChanges {get;init;}=true;
 public string[] excludeDirectories {get;init;}=[".git","node_modules","$RECYCLE.BIN","System Volume Information"];
 public string[] extensions {get;init;}=Extract.TextExt.Concat(Extract.OfficeExt).Append(".pdf").Concat(DocumentOcr.ImageExtensions).ToArray();
}
record SearchRequest(string mode,string query,string? extension,string? path,string? source,string? kind,long? minBytes,long? maxBytes,long? modifiedAfter,long? modifiedBefore,string? sort,bool descending,bool regex=false,string? backend=null);
static class Program {
 static string DataDirectory="";
 static readonly StringComparer PathComparer=StringComparer.OrdinalIgnoreCase;
 static string PathInDataDirectory(string name)=>Path.Combine(DataDirectory,name);
 static long CurrentUnixTimeSeconds()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 static SearchSettings LoadSettings(){
  var c=File.Exists(PathInDataDirectory("SearchSettings.json"))?JsonSerializer.Deserialize<SearchSettings>(File.ReadAllText(PathInDataDirectory("SearchSettings.json")))??throw new InvalidDataException("Empty settings"):new SearchSettings();
  if(c.schemaVersion!=1||c.intervalMinutes is <1 or >1440||c.maxFileMB is <1 or >200||(c.maxCacheMB != 0 && (c.maxCacheMB is <64 or >2000000))||c.minFreeGiB is <1 or >1024||c.scanBatchSize is <100 or >10000||c.scanDelayMs is <0 or >1000||c.maxResults is <1 or >10000)throw new InvalidDataException("Invalid search settings");
  if(c.dailyRefreshTime != null && !DailyRefresh.Valid(c.dailyRefreshTime)) throw new InvalidDataException("Invalid daily refresh time (HH:mm)");
  string[] Normalize(string[] roots)=>roots.Select(x=>Path.IsPathFullyQualified(x)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)):throw new InvalidDataException("Absolute root required")).Distinct(PathComparer).ToArray();
  return c with {fileRoots=Normalize(c.fileRoots),grepRoots=Normalize(c.grepRoots)};
 }
 static SqliteCommand CreateCommand(SqliteConnection db,string sql,params object?[] args){var cmd=db.CreateCommand();cmd.CommandText=sql;for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]??DBNull.Value);return cmd;}
 static void ExecuteNonQuery(SqliteConnection db,string sql,params object?[] args){using var cmd=CreateCommand(db,sql,args);cmd.ExecuteNonQuery();}
 static List<Dictionary<string,object?>> ReadRows(SqliteConnection db,string sql,params object?[] args)=>ReadRowsTransform(db,sql,null,args);
 static List<Dictionary<string,object?>> ReadRowsTransform(SqliteConnection db,string sql,Func<string,string>? excerpt,params object?[] args)
 {
  using var cmd=CreateCommand(db,sql,args);
  using var r=cmd.ExecuteReader();
  var names=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
  int body=excerpt==null ? -1 : Array.IndexOf(names,"body");
  var list=new List<Dictionary<string,object?>>();
  while(r.Read())
  {
   var row=new Dictionary<string,object?>(names.Length);
   for(int i=0;i<names.Length;i++)
    row[names[i]]=r.IsDBNull(i)?null:i==body?excerpt!(r.GetString(i)):r.GetValue(i);
   list.Add(row);
  }
  return list;
 }
 static SqliteConnection OpenIndex(bool grep=false){var db=IndexStorage.Connect(DataDirectory,false,grep);ExecuteNonQuery(db,"PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA wal_autocheckpoint=1000; PRAGMA journal_size_limit=67108864; PRAGMA secure_delete=ON;");ExecuteNonQuery(db,"""
 CREATE TABLE IF NOT EXISTS files(id INTEGER PRIMARY KEY,root TEXT,path TEXT,name TEXT,ext TEXT,size INTEGER,mtime INTEGER,is_dir INTEGER,seen INTEGER,extracted INTEGER DEFAULT 0,error TEXT DEFAULT '',UNIQUE(root,path));
 CREATE INDEX IF NOT EXISTS files_root_seen ON files(root,seen);
 CREATE INDEX IF NOT EXISTS files_root_mtime ON files(root,mtime DESC);
 CREATE VIRTUAL TABLE IF NOT EXISTS names USING fts5(path,content='files',content_rowid='id',columnsize=0,tokenize='trigram');
 CREATE TABLE IF NOT EXISTS chunks(id INTEGER PRIMARY KEY,file_id INTEGER,location TEXT,body TEXT);
 CREATE INDEX IF NOT EXISTS chunks_file ON chunks(file_id);
 CREATE VIRTUAL TABLE IF NOT EXISTS content USING fts5(body,content='chunks',content_rowid='id',columnsize=0,tokenize='trigram');
 CREATE TABLE IF NOT EXISTS states(root TEXT PRIMARY KEY,updated INTEGER,status TEXT);
 CREATE TABLE IF NOT EXISTS usn_checkpoints(root TEXT PRIMARY KEY,checkpoint TEXT NOT NULL);
 CREATE TRIGGER IF NOT EXISTS chunks_insert AFTER INSERT ON chunks BEGIN INSERT INTO content(rowid,body) VALUES(new.id,new.body); END;
 CREATE TRIGGER IF NOT EXISTS chunks_delete AFTER DELETE ON chunks BEGIN INSERT INTO content(content,rowid,body) VALUES('delete',old.id,old.body); END;
 """);
 if(grep) ExecuteNonQuery(db,"DROP TRIGGER IF EXISTS files_insert; DROP TRIGGER IF EXISTS files_update_names; DROP TRIGGER IF EXISTS files_delete; CREATE TRIGGER IF NOT EXISTS grep_files_delete AFTER DELETE ON files BEGIN DELETE FROM chunks WHERE file_id=old.id; END;");
 else ExecuteNonQuery(db,"""
 CREATE TRIGGER IF NOT EXISTS files_insert AFTER INSERT ON files BEGIN INSERT INTO names(rowid,path) VALUES(new.id,new.path); END;
 CREATE TRIGGER IF NOT EXISTS files_update_names AFTER UPDATE OF name,path ON files BEGIN INSERT INTO names(names,rowid,path) VALUES('delete',old.id,old.path); INSERT INTO names(rowid,path) VALUES(new.id,new.path); END;
 CREATE TRIGGER IF NOT EXISTS files_delete AFTER DELETE ON files BEGIN INSERT INTO names(names,rowid,path) VALUES('delete',old.id,old.path); DELETE FROM chunks WHERE file_id=old.id; END;
 """);
 return db;}
 static void CheckCapacity(SearchSettings settings)
 {
  if(settings.maxCacheMB>0 && IndexStorage.Bytes(DataDirectory)>=settings.maxCacheMB*1048576L) throw new IOException("Cache soft limit reached");
  if(new DriveInfo(Path.GetPathRoot(DataDirectory)!).AvailableFreeSpace<settings.minFreeGiB*1073741824L) throw new IOException($"Index disk free space below {settings.minFreeGiB} GiB");
 }
 static void Maintain(SqliteConnection db,bool compact=false)
 {
  ExecuteNonQuery(db,"PRAGMA optimize; PRAGMA incremental_vacuum(4096); PRAGMA wal_checkpoint(TRUNCATE);");
  if(compact)
  {
   var settings=LoadSettings();
   CheckCapacity(settings with {maxCacheMB=0});
   ExecuteNonQuery(db,"INSERT INTO names(names) VALUES('optimize'); INSERT INTO content(content) VALUES('optimize'); PRAGMA wal_checkpoint(TRUNCATE);");
   // Incremental auto-vacuum avoids a full database-sized temporary copy.
   while(true)
   {
    using var beforeCommand=CreateCommand(db,"PRAGMA freelist_count");
    long before=Convert.ToInt64(beforeCommand.ExecuteScalar());if(before==0)break;
    ExecuteNonQuery(db,"PRAGMA incremental_vacuum(4096); PRAGMA wal_checkpoint(TRUNCATE);");
    using var afterCommand=CreateCommand(db,"PRAGMA freelist_count");
    if(Convert.ToInt64(afterCommand.ExecuteScalar())>=before)break;
   }
  }
 }
 static void ScanBoth(SqliteConnection files,SqliteConnection grep,SearchSettings config)
 {
  var progress=new ScanProgress(DataDirectory,config.fileRoots,GetContentSearchRoots(config));
  if(!config.allowContentCache) ScanAllRoots(grep,config with {fileRoots=[]},progress,true);
  ScanAllRoots(files,config with {grepRoots=[]},progress,false);
  if(config.allowContentCache) ScanAllRoots(grep,config with {fileRoots=[]},progress,true);
  Maintain(files); Maintain(grep);
  progress.Publish(true,finished:true);
 }
 static string[] GetContentSearchRoots(SearchSettings c)=>c.allowContentCache?c.grepRoots:[];
 static string[] GetAllRoots(SearchSettings c)=>c.fileRoots.Concat(GetContentSearchRoots(c)).Distinct(PathComparer).ToArray();
 static void SaveRootState(SqliteConnection db,string root,string status)=>ExecuteNonQuery(db,"INSERT OR REPLACE INTO states VALUES($p0,$p1,$p2)",root,CurrentUnixTimeSeconds(),status);
 static string DirectoryPrefix(string root) => Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
 static bool IsWithinDirectory(string path,string root)=>PathComparer.Equals(path,root)||path.StartsWith(DirectoryPrefix(root),StringComparison.OrdinalIgnoreCase);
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
 // Retain hot commands across the entire root scan, including batch commits.
 sealed class EntryLookup : IDisposable
 {
  readonly SqliteCommand lookup, seen, insert, update, addChunk, clearChunks, extraction;
  internal EntryLookup(SqliteConnection db, string root, long generation)
  {
   lookup = CreateCommand(db,"SELECT id,size,mtime,extracted,error,is_dir FROM files WHERE root=$p0 AND path=$p1",root,"");
   seen = CreateCommand(db,"UPDATE files SET seen=$p0 WHERE id=$p1",generation,0L);
   insert = CreateCommand(db,"INSERT INTO files(root,path,name,ext,size,mtime,is_dir,seen) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7) RETURNING id",root,"","","",0L,0L,0,generation);
   update = CreateCommand(db,"UPDATE files SET size=$p0,mtime=$p1,is_dir=$p2,ext=$p3,seen=$p4 WHERE id=$p5",0L,0L,0,"",generation,0L);
   addChunk = CreateCommand(db,"INSERT INTO chunks(file_id,location,body) VALUES($p0,$p1,$p2)",0L,"","");
   clearChunks = CreateCommand(db,"DELETE FROM chunks WHERE file_id=$p0",0L);
   extraction = CreateCommand(db,"UPDATE files SET extracted=$p0,error=$p1 WHERE id=$p2",0,"",0L);
   lookup.Prepare(); seen.Prepare(); insert.Prepare(); update.Prepare();
  }
  internal IndexedFileEntry? Find(string path)
  {
   lookup.Parameters[1].Value = path;
   using var row = lookup.ExecuteReader();
   return row.Read() ? new(row.GetInt64(0),row.GetInt64(1),row.GetInt64(2),row.GetInt64(3),row.GetString(4),row.GetInt64(5)) : null;
  }
  internal void Mark(long id) { seen.Parameters[1].Value = id; seen.ExecuteNonQuery(); }
  internal long Insert(string path,string name,string extension,long size,long modified,bool directory) {
   insert.Parameters[1].Value=path; insert.Parameters[2].Value=name; insert.Parameters[3].Value=extension;
   insert.Parameters[4].Value=size; insert.Parameters[5].Value=modified; insert.Parameters[6].Value=directory?1:0;
   return (long)insert.ExecuteScalar()!;
  }
  internal void Update(long id,long size,long modified,bool directory,string extension) {
   update.Parameters[0].Value=size;update.Parameters[1].Value=modified;update.Parameters[2].Value=directory?1:0;
   update.Parameters[3].Value=extension;update.Parameters[5].Value=id;update.ExecuteNonQuery();
  }
  internal void AddChunk(long id,string location,string body)
  {
   addChunk.Parameters[0].Value=id; addChunk.Parameters[1].Value=location; addChunk.Parameters[2].Value=body;
   try { addChunk.ExecuteNonQuery(); }
   finally { addChunk.Parameters[2].Value=""; }
  }
  internal void ClearChunks(long id)
  {
   clearChunks.Parameters[0].Value=id; clearChunks.ExecuteNonQuery();
  }
  internal void SetExtraction(long id,int version,string error)
  {
   extraction.Parameters[0].Value=version; extraction.Parameters[1].Value=error; extraction.Parameters[2].Value=id;
   extraction.ExecuteNonQuery();
  }
  public void Dispose()
  {
   lookup.Dispose(); seen.Dispose(); insert.Dispose(); update.Dispose();
   addChunk.Dispose(); clearChunks.Dispose(); extraction.Dispose();
  }
 }
 static (bool Eligible, bool Ready, bool Changed) IndexFileSystemEntry(SearchSettings c, FileSystemInfo item, long generation, bool grep, EntryLookup lookup, bool journalChange = false)
 {
  bool directory = item is DirectoryInfo;
  long size = item is FileInfo file ? file.Length : 0;
  long modified = (item.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100;
  string extension = directory ? "" : item.Extension.ToLowerInvariant();
  var old = lookup.Find(item.FullName);
  bool changed = old == null || old.Size != size || old.Modified != modified || old.IsDir != (directory ? 1 : 0) || journalChange && grep && !directory;
  bool eligible = !directory && grep && c.extensions.Contains(extension, PathComparer) && size <= c.maxFileMB * 1048576L;
  long id;
  if (old == null)
  {
   id = lookup.Insert(item.FullName,item.Name,extension,size,modified,directory);
  }
  else
  {
   id = old.Id;
   if (changed)
    lookup.Update(id,size,modified,directory,extension);
   else if (generation != 0)
    lookup.Mark(id);
  }
  int extractionVersion = extension == ".pdf" ? 2 : 1;
  long previousExtraction = old == null ? 0 : old.Extracted;
  bool extracted = previousExtraction == extractionVersion;
  if (old != null && (changed || previousExtraction != 0 && (!eligible || !extracted) ||
      (!eligible || !extracted) && !string.IsNullOrEmpty(old.Error)))
  {
   lookup.ClearChunks(id);
   lookup.SetExtraction(id,0,"");
  }
  if (!eligible || !changed && extracted) return (eligible, eligible, changed);
  try
  {
   int total = 0;
   string? ocrError = null;
   foreach (var (location,text) in Extract.Read(item.FullName, extension, message => ocrError ??= message))
   {
    var body = text[..Math.Min(text.Length, DocumentOcr.MaxTextLength - total)];
    if (!string.IsNullOrWhiteSpace(body)) lookup.AddChunk(id, location, body);
    total += body.Length;
    if (total >= DocumentOcr.MaxTextLength) break;
   }
   lookup.SetExtraction(id, ocrError == null ? extractionVersion : 0,
    ocrError ?? (total >= DocumentOcr.MaxTextLength ? "Text limit reached" : ""));
   return (true, ocrError == null, true);
  }
  catch (Exception e)
  {
   lookup.ClearChunks(id);
   lookup.SetExtraction(id,0,e.Message);
   return (true, false, true);
  }
 }

 sealed record UsnCheckpoint(UsnJournal.Position Position, string Configuration, DateTime FullScan,
  Dictionary<ulong,string> Directories, HashSet<ulong> Ancestors);
 static HashSet<ulong> AncestorIds(string root)
 {
  var ids = new HashSet<ulong>();
  for (DirectoryInfo? directory = new(root); directory != null; directory = directory.Parent)
   ids.Add(UsnJournal.DirectoryId(directory.FullName));
  return ids;
 }
 static string? NtfsDrive(string root)
 {
  try
  {
   string? drive = Path.GetPathRoot(root);
   if (drive == null || drive.Length != 3 || drive[1] != ':' || new DriveInfo(drive).DriveFormat != "NTFS") return null;
   for (DirectoryInfo? directory = new(root); directory != null; directory = directory.Parent)
    if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0) return null;
   return drive[..2];
  }
  catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
 }
 static void SaveCheckpoint(SqliteConnection db, string root, UsnCheckpoint checkpoint) =>
  ExecuteNonQuery(db,"INSERT OR REPLACE INTO usn_checkpoints VALUES($p0,$p1)",root,JsonSerializer.Serialize(checkpoint));

 static bool TryUpdateFromJournal(SqliteConnection db, SearchSettings settings, string root, string drive, string signature, ScanProgress.RootProgress progress)
 {
  var row = ReadRows(db,"SELECT checkpoint FROM usn_checkpoints WHERE root=$p0",root).FirstOrDefault();
  if (row == null) return false;
  try
  {
   var previous = JsonSerializer.Deserialize<UsnCheckpoint>((string)row["checkpoint"]!);
   if (previous == null || previous.Configuration != signature || previous.Directories == null || previous.Ancestors == null ||
       DateTime.UtcNow - previous.FullScan >= TimeSpan.FromDays(1) || !previous.Ancestors.SetEquals(AncestorIds(root))) return false;
   var (paths,next) = UsnJournal.IndexChanges(drive,root,previous.Position,previous.Directories,previous.Ancestors);
   if (paths == null || paths.Length > 10000) return false;
   if (paths.Length > 0) ApplyFileSystemChanges(db,settings,root,paths,journalChange:true);
   var counts = ReadRows(db,"SELECT count(*) n, count(CASE WHEN extracted<>0 THEN 1 END) ready, count(CASE WHEN error<>'' THEN 1 END) failed FROM files WHERE root=$p0",root)[0];
   progress.Processed = progress.Committed = (long)counts["n"]!;
   progress.GrepReady = (long)counts["ready"]!;
   progress.GrepFailed = (long)counts["failed"]!;
   progress.Eligible = progress.GrepReady + progress.GrepFailed;
   if (progress.GrepFailed != 0) return false;
   SaveCheckpoint(db,root,previous with { Position=next });
   SaveRootState(db,root,$"Ready: {progress.Processed}; NTFS/USN delta: {paths.Length}");
   progress.State = "Ready";
   progress.Method = "NTFS/USN";
   return true;
  }
  catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or SqliteException or ArgumentException) { return false; }
 }

 static void ScanAllRoots(SqliteConnection database, SearchSettings settings, ScanProgress progress,bool grepMode)
 {
  var configuredRoots = GetAllRoots(settings);
  var contentRoots = GetContentSearchRoots(settings);


  foreach (var row in ReadRows(database, "SELECT root FROM states UNION SELECT DISTINCT root FROM files"))
  {
   var existingRoot = (string)row["root"]!;
   if (!configuredRoots.Contains(existingRoot, PathComparer))
   {
    ExecuteNonQuery(database, "DELETE FROM files WHERE root=$p0", existingRoot);
    ExecuteNonQuery(database, "DELETE FROM states WHERE root=$p0", existingRoot);
    ExecuteNonQuery(database, "DELETE FROM usn_checkpoints WHERE root=$p0", existingRoot);
   }
   else if (!contentRoots.Contains(existingRoot, PathComparer))
   {
    ExecuteNonQuery(database, "DELETE FROM chunks WHERE file_id IN (SELECT id FROM files WHERE root=$p0)", existingRoot);
    ExecuteNonQuery(database, "UPDATE files SET extracted=0,error='' WHERE root=$p0 AND (extracted<>0 OR error<>'')", existingRoot);
   }
  }

  foreach (var root in configuredRoots)
  {
   long generation = DateTime.UtcNow.Ticks;
   long processedCount = 0;
   var inaccessiblePaths = new HashSet<string>(PathComparer);
   var batchTimer = System.Diagnostics.Stopwatch.StartNew();
   var rootProgress = progress.For(root,grepMode);
   rootProgress.State = "Scanning";
   progress.Publish(true);
   SaveRootState(database, root, "Scanning: 0");
   bool transactionOpen = false;

   try
   {
    string? drive = NtfsDrive(root);
    string signature = JsonSerializer.Serialize(new { Grep = contentRoots.Contains(root, PathComparer), settings.extensions, settings.excludeDirectories, settings.maxFileMB, Version = 2 });
    if (drive != null && TryUpdateFromJournal(database,settings,root,drive,signature,rootProgress))
    {
     progress.Publish(true);
     continue;
    }
    ExecuteNonQuery(database,"DELETE FROM usn_checkpoints WHERE root=$p0",root);
    rootProgress.Method = "Full";
    rootProgress.Eligible = rootProgress.GrepReady = rootProgress.GrepFailed = 0;
    UsnJournal.Position? position = null;
    var directoryIds = new Dictionary<ulong,string>();
    var ancestorIds = new HashSet<ulong>();
    if (drive != null)
     try { position = UsnJournal.IndexPosition(drive); ancestorIds = AncestorIds(root); directoryIds.Add(UsnJournal.DirectoryId(root),root); }
     catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    if (ancestorIds.Count == 0 || directoryIds.Count == 0) position = null;
    Dictionary<string,ulong>? mft=null;
    if(position.HasValue && !grepMode)
     try { mft=UsnJournal.MftDirectoryIds(drive!,root,UsnJournal.DirectoryId(root)); }
     catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException) { }
    CheckCapacity(settings);
    ExecuteNonQuery(database, "BEGIN IMMEDIATE");
    transactionOpen = true;
    using var lookup = new EntryLookup(database,root,generation);
    foreach (var item in EnumerateFileTree(root, settings, inaccessiblePaths))
    {
     var result = IndexFileSystemEntry(settings, item, generation, grepMode, lookup);
     if (position.HasValue && item is DirectoryInfo)
      try { directoryIds[mft!=null && mft.TryGetValue(item.FullName,out ulong hint)?hint:UsnJournal.DirectoryId(item.FullName)] = item.FullName; }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { position = null; directoryIds.Clear(); }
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
      CheckCapacity(settings);
      ExecuteNonQuery(database, "BEGIN IMMEDIATE");
      transactionOpen = true;
     }

     if (result.Changed && settings.scanDelayMs > 0) Thread.Sleep(settings.scanDelayMs);
    }

    CheckCapacity(settings);
    foreach (var directory in inaccessiblePaths)
    {
     string prefix = DirectoryPrefix(directory);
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
    if (position.HasValue && inaccessiblePaths.Count == 0 && (long)extractionErrors! == 0)
    {
     SaveCheckpoint(database,root,new(position.Value,signature,DateTime.UtcNow,directoryIds,ancestorIds));
     rootProgress.Method = mft!=null ? "NTFS/MFT+USN baseline" : "NTFS/USN baseline";
    }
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

  Regex? pattern = request.regex && !string.IsNullOrEmpty(request.query)
   ? new Regex(request.query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)) : null;
  if (pattern != null)
  {
   database.CreateFunction<string,string,bool>("regex_match", (name, path) => pattern.IsMatch(name) || pattern.IsMatch(path), isDeterministic:true);
   database.CreateFunction<string,bool>("regex_body", body => pattern.IsMatch(body), isDeterministic:true);
   predicates.Add(contentSearch ? "regex_body(c.body)" : "regex_match(f.name,f.path)");
  }
  var terms = pattern == null ? (request.query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
  var ftsTerms = new List<string>();
  foreach (var term in terms)
  {
   if (term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
   {
    predicates.Add("f.ext=" + AddParameter("." + term[4..].TrimStart('.').ToLowerInvariant()));
    continue;
   }
   if (term.EnumerateRunes().Count() >= 3)
   {
    ftsTerms.Add("\"" + term.Replace("\"", "\"\"") + "\"");
   }
   else
   {
    string parameter = AddParameter(term);
    predicates.Add(contentSearch
     ? $"instr(lower(c.body),lower({parameter}))>0"
     : $"instr(lower(f.path),lower({parameter}))>0");
   }
  }

  if (ftsTerms.Count > 0)
  {
   string table = contentSearch ? "content" : "names";
   string rowId = contentSearch ? "c.id" : "f.id";
   predicates.Add(rowId + $" IN (SELECT rowid FROM {table} WHERE {table} MATCH " + AddParameter(string.Join(" AND ", ftsTerms)) + ")");
  }

  // Without body terms, return one row per file instead of one row per indexed chunk.
  bool recentFiles = terms.Length == 0 && pattern == null;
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
  // UNIQUE(root,path) already guarantees one result per path for a single root.
  string distinct = includeBodyChunks || roots.Length > 1 ? "DISTINCT " : "";
  string sql = "SELECT " + distinct + "f.path,f.name,f.ext,f.size,f.mtime,f.is_dir" + selectChunks +
   " FROM files f" + joinChunks + " WHERE " + string.Join(" AND ", predicates) +
   " ORDER BY " + sortColumn + direction + ",f.path,f.id LIMIT " + AddParameter(settings.maxResults);
  var excerptTerms = terms.Where(t=>!t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)).ToArray();
  string Excerpt(string body)
  {
    int matchPosition = pattern?.Match(body).Index ?? int.MaxValue;
    foreach (string term in excerptTerms)
    {
     int position = body.IndexOf(term,StringComparison.OrdinalIgnoreCase);
     if (position >= 0 && position < matchPosition) matchPosition = position;
     if (matchPosition <= 70) break;
    }
    if (matchPosition == int.MaxValue) matchPosition = 0;
    int excerptStart = Math.Max(0, matchPosition - 70);
    return body.Substring(excerptStart, Math.Min(320, body.Length - excerptStart));
  }
  var rows=ReadRowsTransform(database,sql,includeBodyChunks?Excerpt:null,parameters.ToArray());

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
  var prefix = DirectoryPrefix(path);
  ExecuteNonQuery(db,"DELETE FROM files WHERE root=$p0 AND (path=$p1 OR (path >= $p2 AND path < $p3))",
   root,path,prefix,prefix[..^1] + (char)(Path.DirectorySeparatorChar + 1));
 }

 static void ApplyFileSystemChanges(SqliteConnection db, SearchSettings config, string root, ICollection<string> paths, bool journalChange = false)
 {
  bool grep = GetContentSearchRoots(config).Contains(root,PathComparer);
  CheckCapacity(config);
  ExecuteNonQuery(db,"BEGIN IMMEDIATE");
  try
  {
   using var lookup = new EntryLookup(db,root,0);
   int checkedPaths=0;
   foreach (var path in paths.OrderBy(path => path.Length))
   {
    if(++checkedPaths%128==0)CheckCapacity(config);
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
     IndexFileSystemEntry(config,new DirectoryInfo(path),0,grep,lookup);
     if (!knownDirectory)
      foreach (var item in EnumerateFileTree(path,config)) IndexFileSystemEntry(config,item,0,grep,lookup);
    }
    else
    {
     using var formerDirectory = CreateCommand(db,"SELECT is_dir FROM files WHERE root=$p0 AND path=$p1",root,path);
     if (formerDirectory.ExecuteScalar() is long kind && kind == 1) RemoveIndexedPathAndChildren(db,root,path);
     IndexFileSystemEntry(config,new FileInfo(path),0,grep,lookup,journalChange);
    }
   }
   CheckCapacity(config);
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
 static void MonitorUntilRefresh(SqliteConnection db, SqliteConnection grepDb)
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
    var daily = DailyRefresh.Next(config.dailyRefreshTime, DateTime.Now);
    ScanBoth(db,grepDb,config);
    var deadline = DateTime.UtcNow.AddMinutes(config.intervalMinutes);
    bool allWatched = config.watchChanges && watchers.Count == roots.Length && !roots.Any(IsNetworkPath) &&
     !ReadRows(db,"SELECT root FROM states WHERE status LIKE 'Incomplete:%'").Any() && !ReadRows(grepDb,"SELECT root FROM states WHERE status LIKE 'Incomplete:%'").Any();
    while (Volatile.Read(ref invalid) == 0 && !File.Exists(refresh) && File.GetLastWriteTimeUtc(PathInDataDirectory("SearchSettings.json")) == configStamp)
    {
     if (daily.HasValue && DateTime.Now >= daily.Value) break;
     if (DateTime.UtcNow >= deadline)
     {
      if (!allWatched || roots.Any(root => !Directory.Exists(root)) || roots.Any(root => NtfsDrive(root)!=null)) break;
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
      try {
       if(config.fileRoots.Contains(root,PathComparer)) ApplyFileSystemChanges(db,config with {grepRoots=[]},root,paths);
       if(GetContentSearchRoots(config).Contains(root,PathComparer)) ApplyFileSystemChanges(grepDb,config with {fileRoots=[]},root,paths);
      }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
      {
       SaveRootState(db,root,"Incomplete: " + e.Message);
       SaveRootState(grepDb,root,"Incomplete: " + e.Message);
       Interlocked.Exchange(ref invalid,1);
      }
    }
   }
   finally { foreach (var watcher in watchers) watcher.Dispose(); }
   if (Volatile.Read(ref invalid) != 0) Thread.Sleep(1500);
  }
 // One serial request stream. Never keep a reader or a transaction between
 // requests, so WAL commits and changes to the configured roots remain visible.
 sealed class QuerySession : IDisposable
 {
  readonly SqliteConnection?[] readers = new SqliteConnection?[2];
  byte[]? protectedKey;
  public SqliteConnection Open(bool grep)
  {
   var current = IndexStorage.ReadProtectedKey(DataDirectory);
   if (!current.AsSpan().SequenceEqual(protectedKey))
   {
    Reset();
    protectedKey = current;
   }
   return readers[grep ? 1 : 0] ??= IndexStorage.Connect(DataDirectory,true,grep,current);
  }
  public void Dispose() => Reset();
  public void Reset()
  {
   foreach (var db in readers) db?.Dispose();
   Array.Clear(readers);
   protectedKey = null;
  }
 }

 static void ServeQueries()
 {
  Console.InputEncoding = Encoding.UTF8;
  Console.OutputEncoding = new UTF8Encoding(false);
  using var session = new QuerySession();
  while (Console.ReadLine() is { } line)
  {
   object result;
   try
   {
    var request = JsonSerializer.Deserialize<SearchRequest>(line) ?? throw new InvalidDataException("Request required");
    result = Query(request,false,session);
   }
   catch (Exception e) { session.Reset(); result = new { error=e.Message }; }
   Console.WriteLine(JsonSerializer.Serialize(result));
  }
 }

 static object Query(SearchRequest request, bool summary, QuerySession session)
 {
  var settings = LoadSettings();
  if (request.mode == "files" && request.backend == "everything") return EverythingSearch.Query(request, settings.maxResults);
  if(request.mode is not ("files" or "grep"))throw new InvalidDataException("Invalid mode");
  bool grep=request.mode=="grep";
  if(!File.Exists(PathInDataDirectory(grep?IndexStorage.GrepDatabase:IndexStorage.Database)))
  {
   session.Reset();
   return new { rows=Array.Empty<object>(),states=Array.Empty<object>(),count=0 };
  }
  return SearchIndex(session.Open(grep),settings,request,summary);
 }

 static void RemoveExpiredRequests(){var dir=PathInDataDirectory("requests");if(!Directory.Exists(dir))return;foreach(var f in Directory.EnumerateFiles(dir,"*.json")){try{if(File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-1))File.Delete(f);}catch(IOException){}catch(UnauthorizedAccessException){}}}
 static int Main(string[] a)
 {
  Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
  if(a is ["--self-test"])
  {
   var day=new DateTime(2026,12,12,8,0,0);
   return new SearchSettings().minFreeGiB==10 && DailyRefresh.Valid("03:00") && !DailyRefresh.Valid("24:00") && !DailyRefresh.Valid("3:00") &&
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
   if(a[0] is "scan" or "loop" or "purge" or "optimize")
   {
    using var worker=new FileStream(PathInDataDirectory("worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    bool first = true;
    do
    {
     using var db=OpenIndex();
     using var grep=OpenIndex(true);
     // Verify both indexes before removing legacy data.
     if(first) { IndexStorage.RemoveLegacy(DataDirectory); first=false; }
     if(a[0]=="loop") MonitorUntilRefresh(db,grep);
     else if(a[0]=="optimize") { Maintain(db,true); Maintain(grep,true); }
     else if(a[0]=="purge")
     {
      foreach(var index in new[]{db,grep}) ExecuteNonQuery(index,"DELETE FROM files; DELETE FROM states; DELETE FROM usn_checkpoints; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
      File.Delete(PathInDataDirectory(ScanProgress.FileName));
     }
     else
     {
      File.Delete(PathInDataDirectory("refresh.request"));
      RemoveExpiredRequests();
      ScanBoth(db,grep,LoadSettings());
     }
    } while(a[0]=="loop");
   }
   else if(a[0]=="serve")ServeQueries();
   else if(a[0]=="query")
   {
    using var session = new QuerySession();
    result=Query(JsonSerializer.Deserialize<SearchRequest>(File.ReadAllText(Opt("--request")!))??throw new InvalidDataException("Request required"),true,session);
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
