// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.Net.Http;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DryDock;
public sealed record Mod(string Id, string Title, long UpdatedUnix, long Size, string Status, string Folder = "", long InstalledUnix = 0, string Author = "", string AuthorId = "", bool SteamManaged = false, bool GameLocal = false)
{
    public bool Matches(string query)=>Title.Contains(query,StringComparison.OrdinalIgnoreCase)||Author.Contains(query,StringComparison.OrdinalIgnoreCase)||Id.Contains(query,StringComparison.OrdinalIgnoreCase)||AuthorId.Contains(query,StringComparison.OrdinalIgnoreCase);
    public string Updated => UpdatedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(UpdatedUnix).UtcDateTime.ToString("yyyy-MM-dd HH:mm") : "Unknown";
    public string SizeMiB => Size > 0 ? (Size / 1048576d).ToString("F1") : "Unknown";
}
public sealed class Settings { public string SteamPath { get; set; } = ""; public bool UseSteamWorkshop { get; set; } public bool IncludeLocalMods { get; set; } public bool MapExcludeVanilla { get; set; } public string GameDataPath { get; set; } = "";  public bool ExcludeSameAuthor { get; set; } public bool CompareMaximized { get; set; } public double? CompareLeft { get; set; } public double? CompareTop { get; set; } public int SimilarityMinimum { get; set; } = 2; public int MapConfidence { get; set; } = 2; public int MapMinimum { get; set; } = 1; public string[] MapCategories { get; set; } = ["Harmony"]; public bool MapFocused { get; set; } public bool MapSharedOnly { get; set; } = true; public double CompareWidth { get; set; } = 1250; public double CompareHeight { get; set; } = 740; public double CompareFraction { get; set; } = .5; public WindowLayout? Layout { get; set; } [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string,JsonElement>? Extra { get; set; }  public string GamePath { get; set; } = ""; public string LocalModsPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Deep Water Studio", "UBOAT", "Mods"); }
public sealed record ColumnLayout(double Value, string Unit);
public sealed class WindowLayout { public double Width { get; set; } public double Height { get; set; } public bool Maximized { get; set; } public double AnalysisListWidth { get; set; } = 390; public double AnalysisDetailFraction { get; set; } = 0.25; public Dictionary<string,ColumnLayout> Columns { get; set; } = new(); }
public sealed class Store
{
    public string Root { get; }
    public Settings Settings { get; }
    public static readonly string[] Folders = ["workshop", "steamcmd", "staging", "profiles", "exports", "logs"];
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public Store(string root)
    {
        Root = Path.GetFullPath(root); Directory.CreateDirectory(Root);
        foreach (var dir in Folders) Directory.CreateDirectory(Path.Combine(Root, dir));
        var settings = Path.Combine(Root, "settings.json");
        if (!File.Exists(settings)) WriteJson(settings, new Settings());
        Settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings), JsonOptions) ?? throw new InvalidDataException("Invalid settings.json");
        EnsureSchema();
    }
    private void EnsureSchema()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS mods (id TEXT PRIMARY KEY,title TEXT NOT NULL,updated INTEGER NOT NULL,size INTEGER NOT NULL,status TEXT NOT NULL,folder TEXT NOT NULL DEFAULT '',installed INTEGER NOT NULL DEFAULT 0); CREATE TABLE IF NOT EXISTS static_analysis (id TEXT PRIMARY KEY, revision INTEGER NOT NULL, fingerprint TEXT NOT NULL, payload TEXT NOT NULL); CREATE TRIGGER IF NOT EXISTS invalidate_static_analysis AFTER UPDATE OF folder,installed ON mods WHEN OLD.folder<>NEW.folder OR OLD.installed<>NEW.installed BEGIN DELETE FROM static_analysis WHERE id=NEW.id; END; PRAGMA user_version=1;"; cmd.ExecuteNonQuery();
        var columns=new HashSet<string>();cmd.CommandText="PRAGMA table_info(mods)";using(var r=cmd.ExecuteReader())while(r.Read())columns.Add(r.GetString(1));
        foreach(var name in new[]{"author","author_id"})if(!columns.Contains(name)){cmd.CommandText=$"ALTER TABLE mods ADD COLUMN {name} TEXT NOT NULL DEFAULT ''";cmd.ExecuteNonQuery();}
        cmd.CommandText="CREATE TABLE IF NOT EXISTS focused_mods (id TEXT PRIMARY KEY); CREATE TABLE IF NOT EXISTS steam_static_analysis (id TEXT PRIMARY KEY, revision INTEGER NOT NULL, fingerprint TEXT NOT NULL, payload BLOB NOT NULL); CREATE TABLE IF NOT EXISTS comparison_cache (scope TEXT PRIMARY KEY, revision INTEGER NOT NULL, payload BLOB NOT NULL); CREATE TABLE IF NOT EXISTS file_fingerprint (path TEXT PRIMARY KEY COLLATE NOCASE, size INTEGER NOT NULL, stamp INTEGER NOT NULL, created INTEGER NOT NULL, hash BLOB NOT NULL); CREATE TABLE IF NOT EXISTS post_analysis_reports (scope TEXT PRIMARY KEY, schema_version INTEGER NOT NULL, analyzer_revision INTEGER NOT NULL, export_id TEXT NOT NULL, imported_utc TEXT NOT NULL, payload BLOB NOT NULL); PRAGMA user_version=5;";cmd.ExecuteNonQuery();
    }
    public HashSet<string> ReadFocus(){using var db=Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT id FROM focused_mods";using var r=cmd.ExecuteReader();var ids=new HashSet<string>();while(r.Read())ids.Add(r.GetString(0));return ids;}
    public void SetFocus(IEnumerable<string> ids,bool focused){using var db=Open();using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=focused?"INSERT OR IGNORE INTO focused_mods(id) VALUES($id)":"DELETE FROM focused_mods WHERE id=$id";var id=cmd.Parameters.Add("$id",SqliteType.Text);foreach(var value in ids.Distinct()){if(value!=VanillaIndex.Id&&!GameLocalMods.ValidId(value)&&(!ulong.TryParse(value,out var n)||n==0))continue;id.Value=value;cmd.ExecuteNonQuery();}tx.Commit();}
    public int ReconcileRepository(CancellationToken ct)
    {
        EnsureSchema();
        var existing=Read().ToDictionary(m=>m.Id);
        var local=new Dictionary<string,Mod>(); var ambiguous=new HashSet<string>(); var seen=new HashSet<string>();
        var workshop=Path.Combine(Root,"workshop");
        static bool Safe(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
        if(!Safe(workshop))throw new IOException("Unsafe repository link.");
        foreach(var folder in Directory.EnumerateDirectories(workshop))
        {
            ct.ThrowIfCancellationRequested();
            var name=Path.GetFileName(folder); var match=Regex.Match(name,@"^(\d+) - (.+)$");
            if(!match.Success||!ulong.TryParse(match.Groups[1].Value,out var numeric)||numeric==0)continue;
            var id=match.Groups[1].Value; seen.Add(id); var current=Path.Combine(folder,"current");
            try
            {
                if(!Safe(folder)||!Directory.Exists(current)||!Safe(current)||!Directory.EnumerateFileSystemEntries(current).Any()){Log($"[Repository] No usable current snapshot for {id}");continue;}
                if(ambiguous.Contains(id))continue;
                if(local.ContainsKey(id)){local.Remove(id);ambiguous.Add(id);Log("[Repository] Duplicate directories for "+id);continue;}
                var title=match.Groups[2].Value; long installed=0,size=0; string author="",authorId="";
                var metadata=Path.Combine(folder,"metadata.json");
                if(File.Exists(metadata)&&Safe(metadata))
                {
                    try
                    {
                        using var doc=JsonDocument.Parse(File.ReadAllText(metadata)); var m=doc.RootElement;
                        if(m.GetProperty("workshopId").ToString()!=id)throw new InvalidDataException("Metadata ID mismatch");
                        var label=m.GetProperty("title").GetString(); var stamp=m.GetProperty("updatedUnix").GetInt64(); var bytes=m.GetProperty("size").GetInt64();
                        if(!string.IsNullOrWhiteSpace(label))title=label;
                        author=m.TryGetProperty("author",out var au)?au.ToString():"";authorId=m.TryGetProperty("authorId",out var aid)?aid.ToString():"";
                        installed=stamp is >0 and <=253402300799?stamp:0;size=Math.Max(0,bytes);
                    }
                    catch(Exception ex) when(ex is JsonException or IOException or InvalidOperationException or KeyNotFoundException or FormatException){Log($"[Repository] Metadata unavailable for {id}: {ex.Message}");}
                }
                existing.TryGetValue(id,out var prior);
                if(string.IsNullOrWhiteSpace(author))try{var manifest=Path.Combine(current,"manifest.json");if(File.Exists(manifest)&&Safe(manifest)&&new FileInfo(manifest).Length<2_000_000){using var doc=JsonDocument.Parse(File.ReadAllText(manifest));author=doc.RootElement.EnumerateObject().FirstOrDefault(x=>x.Name.Equals("author",StringComparison.OrdinalIgnoreCase)).Value.ToString();}}catch(Exception){}
                var updated=Math.Max(prior?.UpdatedUnix??0,installed);
                local[id]=new Mod(id,prior?.Title??title,updated,prior is { Size: >0 }?prior.Size:size,installed>0&&updated>installed?"Update available":"Downloaded",Path.GetRelativePath(Root,folder),installed,string.IsNullOrWhiteSpace(prior?.Author)?author:prior.Author,string.IsNullOrWhiteSpace(prior?.AuthorId)?authorId:prior.AuthorId);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Log($"[Repository] Skipped {id}: {ex.Message}");}
        }
        var changes=local.Values.Concat(existing.Values.Where(m=>m.Folder.Length>0&&!seen.Contains(m.Id)).Select(m=>m with {Folder="",InstalledUnix=0,Status="Not downloaded"})).ToList();
        UpsertBatch(changes,ct); Log($"[Repository] Reconciled {local.Count} local mods; {ambiguous.Count} duplicate IDs."); return local.Count;
    }
    public void DeleteLocalSnapshots(Mod mod,CancellationToken ct)
    {
        if(Settings.UseSteamWorkshop||(mod.SteamManaged||mod.GameLocal))throw new IOException("Steam Workshop is read-only.");
        if(!ulong.TryParse(mod.Id,out var id)||id==0)throw new IOException("Invalid Workshop ID.");
        var repository=Path.GetFullPath(Path.Combine(Root,"workshop"));
        var folder=Path.GetFullPath(Path.Combine(Root,mod.Folder));
        if(!string.Equals(Path.GetDirectoryName(folder),repository,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(folder).StartsWith(mod.Id+" - ",StringComparison.Ordinal)||!Directory.Exists(folder))throw new IOException("Invalid local repository folder.");
        static void Safe(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unsafe filesystem link: "+path);}
        void CheckTree(string path){ct.ThrowIfCancellationRequested();Safe(path);foreach(var entry in Directory.EnumerateFileSystemEntries(path)){Safe(entry);if(Directory.Exists(entry))CheckTree(entry);}}
        Safe(repository);Safe(folder);
        var snapshots=new[]{Path.Combine(folder,"current"),Path.Combine(folder,"previous")}.Where(Directory.Exists).ToArray();
        foreach(var path in snapshots)CheckTree(path);
        ct.ThrowIfCancellationRequested();
        // Finish the local mutation without cancellation; preserve config and online metadata.
        try { foreach(var path in snapshots)Directory.Delete(path,true); }
        finally { if(!Directory.Exists(Path.Combine(folder,"current")))Upsert(mod with{Folder="",InstalledUnix=0,Status="Not downloaded"}); }
        Log($"[Repository] {mod.Id}: deleted {snapshots.Length} snapshots; configuration retained.");
    }
    public static string ResolveRoot()
    {
        // Development builds resolve the parent of the marked source tree; published EXE uses its own directory.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, ".drydock-dev-root"))) return dir.Parent!.FullName;
        return AppContext.BaseDirectory;
    }
    private SqliteConnection Open() { var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "database.sqlite"), DefaultTimeout = 10, Pooling = false }.ToString()); c.Open(); return c; }
    public List<Mod> Read()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,title,updated,size,status,folder,installed,author,author_id FROM mods ORDER BY title"; using var r = cmd.ExecuteReader(); var result = new List<Mod>();
        while (r.Read()) result.Add(new(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetString(4),r.GetString(5),r.GetInt64(6),r.GetString(7),r.GetString(8))); return result;
    }
    public List<Mod> ReadActive()
    {
        var catalog=Read();
        var result=Settings.UseSteamWorkshop?SteamRepository.Read(this,catalog):catalog;
        if(Settings.IncludeLocalMods)result.AddRange(GameLocalMods.Read(this));
        return result;
    }
    public void Upsert(Mod m) => UpsertBatch(new[] { m }, CancellationToken.None);
    public void UpsertBatch(IEnumerable<Mod> mods, CancellationToken ct)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO mods(id,title,updated,size,status,folder,installed,author,author_id) VALUES($id,$title,$updated,$size,$status,$folder,$installed,$author,$author_id) ON CONFLICT(id) DO UPDATE SET title=$title,updated=$updated,size=$size,status=$status,folder=$folder,installed=$installed,author=COALESCE(NULLIF($author,''),mods.author),author_id=COALESCE(NULLIF($author_id,''),mods.author_id)";
        var id=cmd.Parameters.Add("$id",SqliteType.Text); var title=cmd.Parameters.Add("$title",SqliteType.Text);
        var updated=cmd.Parameters.Add("$updated",SqliteType.Integer); var size=cmd.Parameters.Add("$size",SqliteType.Integer);
        var status=cmd.Parameters.Add("$status",SqliteType.Text); var folder=cmd.Parameters.Add("$folder",SqliteType.Text); var installed=cmd.Parameters.Add("$installed",SqliteType.Integer);
        var author=cmd.Parameters.Add("$author",SqliteType.Text);var authorId=cmd.Parameters.Add("$author_id",SqliteType.Text);
        cmd.Prepare();
        foreach(var m in mods)
        {
            ct.ThrowIfCancellationRequested();
            id.Value=m.Id; title.Value=m.Title; updated.Value=m.UpdatedUnix; size.Value=m.Size; status.Value=m.Status; folder.Value=m.Folder; installed.Value=m.InstalledUnix;author.Value=m.Author;authorId.Value=m.AuthorId;
            cmd.ExecuteNonQuery();
        }
        ct.ThrowIfCancellationRequested(); tx.Commit();
    }
    public static void WriteJson(string path, object data) { var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"; File.WriteAllText(tmp,JsonSerializer.Serialize(data,JsonOptions)); File.Move(tmp,path,true); }
    private static readonly object logGate = new();
    public void Log(string message) => WriteLog(Root,message);
    internal static void WriteLog(string root,string message) { lock(logGate) { var dir=Path.Combine(root,"logs"); Directory.CreateDirectory(dir); File.AppendAllText(Path.Combine(dir,"drydock.log"),$"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}"); } }
}
public sealed class WorkshopClient(Store store) : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(45) };
    private readonly SemaphoreSlim requestGate = new(1);
    private long nextRequest;
    public void Dispose(){http.Dispose();requestGate.Dispose();}
    private async Task<string> Get(string url, CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            try {
                await requestGate.WaitAsync(ct);
                try { var delay=nextRequest-Environment.TickCount64; if(delay>0)await Task.Delay((int)delay,ct); nextRequest=Environment.TickCount64+250; } finally {requestGate.Release();}
                var timer=Stopwatch.StartNew();
                using var request=new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DryDock/0.1");
                request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                using var response=await http.SendAsync(request,ct);
                var body=await response.Content.ReadAsStringAsync(ct);
                var page=Regex.Match(url,@"[?&]p=(\d+)").Groups[1].Value;
                store.Log($"[Scan] HTTP {(int)response.StatusCode}; page={page}; chars={body.Length}; elapsed={timer.ElapsedMilliseconds}ms; attempt={attempt+1}");
                response.EnsureSuccessStatusCode(); return body;
            } catch(HttpRequestException ex) when(attempt<2 && (ex.StatusCode==null || (int)ex.StatusCode==429 || (int)ex.StatusCode>=500)) {store.Log($"Workshop retry {attempt+1}: {url}; {ex.Message}"); await Task.Delay(TimeSpan.FromSeconds(3*(attempt+1)),ct);}
        }
    }
    public sealed record BrowsePage(int Total, int Page, int Pages, List<Mod> Items);
    public static BrowsePage ParsePage(string html, int requestedPage)
    {
        var match=Regex.Match(html, @"<script\b[^>]*\bid\s*=\s*[""']valve-ssr-data[""'][^>]*>(.*?)</script\s*>", RegexOptions.Singleline|RegexOptions.IgnoreCase);
        if(!match.Success) throw new InvalidDataException("Workshop structured data not found.");
        using var outer=JsonDocument.Parse(match.Groups[1].Value);
        var raw=outer.RootElement.GetProperty("renderContext").GetProperty("queryData");
        using var inner=JsonDocument.Parse(raw.ValueKind==JsonValueKind.String?raw.GetString()!:raw.GetRawText());
        static string Str(JsonElement obj,string key)=>obj.TryGetProperty(key,out var v)?v.ToString():"";
        static long Num(JsonElement obj,string key)=>long.TryParse(Str(obj,key),out var n)?n:0;
        var queries=inner.RootElement.GetProperty("queries");var authors=new Dictionary<string,string>();
        foreach(var q in queries.EnumerateArray())if(q.TryGetProperty("queryKey",out var k)&&k.ValueKind==JsonValueKind.Array&&k.GetArrayLength()>=2&&k[0].ToString()=="PlayerLinkDetails"&&q.TryGetProperty("state",out var state)&&state.TryGetProperty("data",out var pd)&&pd.ValueKind==JsonValueKind.Object&&pd.TryGetProperty("public_data",out var pub)&&pub.ValueKind==JsonValueKind.Object){var sid=Str(pub,"steamid");if(sid==k[1].ToString())authors[sid]=Str(pub,"persona_name");}
        foreach(var query in queries.EnumerateArray())
        {
            if(!query.TryGetProperty("queryKey",out var key)||key.ValueKind!=JsonValueKind.Array||key.GetArrayLength()<2||key[0].ToString()!="workshop_browse")continue;
            var filter=key[1];
            if(Num(filter,"appid")!=494840||Num(filter,"page")!=requestedPage||Str(filter,"section")!="readytouseitems"||Str(filter,"browse_sort")!="mostrecent"||Num(filter,"num_per_page")!=30||Str(filter,"search_text")!="")continue;
            var data=query.GetProperty("state").GetProperty("data");
            if(Num(data,"eresult")!=1||Num(data,"current_page")!=requestedPage)throw new InvalidDataException("Invalid Workshop results page.");
            int total=data.GetProperty("total_count").GetInt32(), pages=data.GetProperty("total_pages").GetInt32();
            if(total<0||pages<0||pages!=Math.Max(0,(total+29L)/30) && !(total==0&&pages==1))throw new InvalidDataException("Invalid Workshop pagination.");
            var items=new List<Mod>(); var ids=new HashSet<string>();
            foreach(var item in data.GetProperty("results").EnumerateArray())
            {
                var id=Str(item,"publishedfileid"); var title=Str(item,"title");
                if(Num(item,"consumer_appid")!=494840||!ulong.TryParse(id,out var numericId)||numericId==0||!ids.Add(id)||string.IsNullOrWhiteSpace(title))throw new InvalidDataException("Invalid or duplicate Workshop item.");
                var creator=Str(item,"creator");items.Add(new(id,title,Num(item,"time_updated"),Num(item,"file_size"),"Not downloaded",Author:authors.GetValueOrDefault(creator,""),AuthorId:creator));
            }
            if(items.Count!=Math.Clamp(total-(requestedPage-1L)*30,0,30))throw new InvalidDataException("Workshop page item count differs from expected count.");
            return new(total,requestedPage,pages,items);
        }
        throw new InvalidDataException("Matching UBOAT Workshop search results not found.");
    }
    public async Task<List<Mod>> Scan(IProgress<string> progress,CancellationToken ct)
    {
        var timer=Stopwatch.StartNew();
        async Task<BrowsePage> Fetch(int p){var t=Stopwatch.StartNew();var html=await Get($"https://steamcommunity.com/workshop/browse/?appid=494840&browsesort=mostrecent&section=readytouseitems&numperpage=30&p={p}&l=english",ct);BrowsePage parsed;try{parsed=ParsePage(html,p);}catch(Exception ex){store.Log($"[Scan] Parse failure page {p}: {ex.Message}; response length={html.Length}");throw;}store.Log($"Workshop page {p}: {parsed.Items.Count} results, {t.ElapsedMilliseconds} ms including HTTP and parse.");return parsed;}
        progress.Report("0% | Scanning Workshop: 0 mods found");
        var first=await Fetch(1); int pages=Math.Max(1,first.Pages), expected=first.Total;
        if(pages>1000)throw new InvalidDataException("Workshop page limit exceeded.");
        var result=new Dictionary<string,Mod>();
        void Merge(BrowsePage parsed){if(parsed.Total!=expected||parsed.Pages!=first.Pages)throw new InvalidDataException("Workshop changed during scan. Please retry.");foreach(var item in parsed.Items)if(!result.TryAdd(item.Id,item))throw new InvalidDataException("Duplicate mod across Workshop pages. Please retry.");}
        Merge(first);
        progress.Report($"{100d*result.Count/Math.Max(1,expected):F0}% | Scanning Workshop: {result.Count}/{expected} mods found");
        foreach(var group in Enumerable.Range(2,pages-1).Chunk(3))
        {
            ct.ThrowIfCancellationRequested();
            foreach(var parsed in await Task.WhenAll(group.Select(Fetch)))Merge(parsed);
            progress.Report($"{100d*result.Count/Math.Max(1,expected):F0}% | Scanning Workshop: {result.Count}/{expected} mods found");
        }
        if(result.Count!=expected)throw new InvalidDataException($"Scan incomplete: {result.Count}/{expected} mods. Please retry.");
        store.Log($"Workshop scan complete: {result.Count} items in {timer.ElapsedMilliseconds} ms.");
        return result.Values.ToList();
    }

}
public sealed class Downloader(Store store) : IDisposable
{
    public void Dispose() { } // Each runscript process is owned by its download operation.
    public async Task<(int Succeeded,int Failed)> DownloadBatch(Mod[] mods,IProgress<string> progress,CancellationToken ct,bool force=false)
    {
        if(mods.Any(m=>m.SteamManaged||m.GameLocal))throw new IOException("Steam Workshop is read-only.");
        var exe=Path.Combine(store.Root,"steamcmd","steamcmd.exe");
        if(!File.Exists(exe))throw new FileNotFoundException("Install official SteamCMD into steamcmd/ first.",exe);
        if(mods.Any(m=>!Regex.IsMatch(m.Id,@"^\d+$")))throw new InvalidDataException("Invalid Workshop ID");
        mods=mods.DistinctBy(m=>m.Id).ToArray();
        int succeeded=0,failed=0,downloaded=0,batchIndex=0; long reportedBytes=0;
        var queueTimer=Stopwatch.StartNew();
        store.Log($"[Download] Queue start: {mods.Length} items; known bytes={mods.Sum(m=>Math.Max(0d,m.Size))}; runscript batches of 50");
        void Report(string stage)=>progress.Report($"Downloaded {downloaded}/{mods.Length} | Saved {succeeded}/{mods.Length} | Failed {failed} | {reportedBytes/1048576d:F1} MiB reported | {stage} | Elapsed {queueTimer.Elapsed:mm\\:ss}");
        try {
            foreach(var batch in mods.Chunk(50))
            {
                ct.ThrowIfCancellationRequested(); batchIndex++;
                if(force)foreach(var mod in batch)ClearSteamCache(mod.Id,ct);
                var script=Path.Combine(store.Root,"staging","download-"+Guid.NewGuid().ToString("N")+".txt");
                File.WriteAllLines(script,new[]{"@ShutdownOnFailedCommand 0","@NoPromptForPassword 1","login anonymous"}.Concat(batch.Select(m=>"workshop_download_item 494840 "+m.Id+(force?" validate":""))).Append("quit"));
                var reader=new SteamLogReader(store); var names=batch.ToDictionary(m=>m.Id); var confirmed=new HashSet<string>(); var requested=new HashSet<string>();
                var gate=new object(); var timer=Stopwatch.StartNew(); string stage="Connecting to Steam"; bool cancelled=false; bool startupTimeout=false; bool itemTimeout=false; long warning=30000; long lastResult=0;
                var psi=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe)!,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
                psi.ArgumentList.Add("+runscript");psi.ArgumentList.Add(script);
                using var process=new Process{StartInfo=psi};
                void Confirm(string id,long bytes){if(!names.ContainsKey(id)||!confirmed.Add(id))return;downloaded++;reportedBytes+=Math.Max(0,bytes);lastResult=timer.ElapsedMilliseconds;stage="Downloaded "+names[id].Title;store.Log($"[Download] {id}: confirmed; batch elapsed={lastResult}ms; bytes={bytes}");}
                void Receive(string? line,bool error){if(string.IsNullOrWhiteSpace(line))return;lock(gate){
                    if(error||Regex.IsMatch(line,@"error|failed|timeout|connecting anonymously|waiting for|loading steam api|checking for available updates",RegexOptions.IgnoreCase))store.Log("[Steam console] "+SteamLogReader.Redact(line));
                    foreach(Match m in Regex.Matches(line,@"Success\. Downloaded item\s+(\d+)\b[^\r\n]*?\((\d+) bytes\)",RegexOptions.IgnoreCase))Confirm(m.Groups[1].Value,long.TryParse(m.Groups[2].Value,out var bytes)?bytes:0);
                    var match=Regex.Match(line,@"Downloading item\s+(\d+)\b",RegexOptions.IgnoreCase);if(match.Success&&names.TryGetValue(match.Groups[1].Value,out var mod)&&!confirmed.Contains(mod.Id)){requested.Add(mod.Id);stage="Downloading "+mod.Title;}
                }}
                void Poll(){foreach(var line in reader.Read()){var req=Regex.Match(line,@"Download item (\d+) requested by app");if(req.Success&&names.TryGetValue(req.Groups[1].Value,out var mod)){requested.Add(mod.Id);stage="Downloading "+mod.Title;lastResult=timer.ElapsedMilliseconds;}
                    var result=Regex.Match(line,@"Download item (\d+) result\s*:\s*(.+)$");if(result.Success&&requested.Contains(result.Groups[1].Value)){lastResult=timer.ElapsedMilliseconds;if(result.Groups[2].Value.Trim()=="OK"&&names.TryGetValue(result.Groups[1].Value,out var done))Confirm(done.Id,done.Size);}}
                }
                try {
                    process.OutputDataReceived+=(_,e)=>Receive(e.Data,false);process.ErrorDataReceived+=(_,e)=>Receive(e.Data,true);
                    store.Log($"[Steam] Batch {batchIndex} start: {string.Join(",",batch.Select(m=>m.Id))}");Report(stage);
                    process.Start();process.BeginOutputReadLine();process.BeginErrorReadLine();
                    try {
                        while(!process.HasExited){
                            lock(gate){Poll();Report(stage);if(timer.ElapsedMilliseconds>=warning){store.Log($"[Steam] Batch {batchIndex}: {stage}; elapsed={timer.ElapsedMilliseconds}ms; confirmed={confirmed.Count}/{batch.Length}");warning+=30000;}
                                startupTimeout=requested.Count==0&&confirmed.Count==0&&timer.Elapsed>=TimeSpan.FromSeconds(60);
                                itemTimeout=requested.Count>0&&timer.ElapsedMilliseconds-lastResult>=3600000;
                            }
                            if(startupTimeout||itemTimeout||ct.IsCancellationRequested){cancelled=ct.IsCancellationRequested;try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}break;}
                            await Task.Delay(350);
                        }
                    } finally {if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();process.WaitForExit();lock(gate)Poll();}
                    store.Log($"[Steam] Batch {batchIndex} exit={process.ExitCode}; elapsed={timer.ElapsedMilliseconds}ms; confirmed={confirmed.Count}/{batch.Length}; startupTimeout={startupTimeout}; itemTimeout={itemTimeout}; cancelled={cancelled}");
                    foreach(var mod in batch){
                        if((cancelled||ct.IsCancellationRequested)&&!confirmed.Contains(mod.Id))continue;
                        try {if(!confirmed.Contains(mod.Id))throw new IOException(startupTimeout?"SteamCMD did not acknowledge a download within 60 seconds.":itemTimeout?"SteamCMD item timeout.":"SteamCMD did not confirm this item.");
                            var source=Path.Combine(store.Root,"steamcmd","steamapps","workshop","content","494840",mod.Id);if(!Directory.Exists(source))throw new DirectoryNotFoundException(source);
                            Report("Saving "+mod.Title);var importTimer=Stopwatch.StartNew();Import(mod,source,CancellationToken.None);succeeded++;store.Log($"[Repository] {mod.Id}: saved in {importTimer.ElapsedMilliseconds}ms");Report("Saved "+mod.Title);
                        }catch(Exception ex){failed++;store.Log($"[Download] {mod.Id}: {ex}");store.Upsert(mod with{Status="Failed"});Report("Failed "+mod.Title);}
                    }
                    ct.ThrowIfCancellationRequested();if(startupTimeout)throw new TimeoutException("SteamCMD did not start a download within 60 seconds. See Logs.");
                } finally {File.Delete(script);}
            }
            return(succeeded,failed);
        } finally {store.Log($"[Download] Queue ended: {succeeded} saved, {failed} failed, {downloaded} confirmed; elapsed={queueTimer.ElapsedMilliseconds}ms; reported bytes={reportedBytes}");}
    }
    // Force download invalidates only SteamCMD's disposable item cache, never repository snapshots.
    private void ClearSteamCache(string id,CancellationToken ct)
    {
        var path=store.Root;
        foreach(var part in new[]{"steamcmd","steamapps","workshop","content","494840",id})
        {
            ct.ThrowIfCancellationRequested();path=Path.Combine(path,part);
            if(!Directory.Exists(path))return;
            RejectLink(path);
        }
        void Check(string dir)
        {
            ct.ThrowIfCancellationRequested();RejectLink(dir);
            foreach(var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                RejectLink(entry);if(Directory.Exists(entry))Check(entry);
            }
        }
        Check(path);ct.ThrowIfCancellationRequested();Directory.Delete(path,true);
        store.Log($"[Download] {id}: SteamCMD cache cleared for forced download.");
    }
    private Mod Import(Mod mod,string source,CancellationToken ct)
    {
        var workshop=Path.Combine(store.Root,"workshop"); var existing=Directory.EnumerateDirectories(workshop,mod.Id+" - *").ToArray(); if(existing.Length>1) throw new IOException("Duplicate repository directories for ID "+mod.Id);
        var safe=string.Concat(mod.Title.Select(c=>Path.GetInvalidFileNameChars().Contains(c)||c<32?'_':c)).Trim().TrimEnd('.'); if(safe.Length>80)safe=safe[..80].TrimEnd(' ','.'); if(safe.Length==0)safe="Untitled";
        var folder=existing.FirstOrDefault()??Path.Combine(workshop,$"{mod.Id} - {safe}"); Directory.CreateDirectory(folder); RejectLink(folder);
        var current=Path.Combine(folder,"current"); var previous=Path.Combine(folder,"previous"); var stage=Path.Combine(store.Root,"staging",Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        var oldPrevious=Path.Combine(stage,"old-previous"); var fresh=Path.Combine(stage,"new"); Directory.CreateDirectory(fresh);
        try
        {
            Copy(source,fresh,ct); var hash=Hash(fresh,ct); if(!Directory.EnumerateFiles(fresh,"*",SearchOption.AllDirectories).Any())throw new IOException("Empty download");
            if(Directory.Exists(current))RejectLink(current); if(Directory.Exists(previous))RejectLink(previous);
            var changed=!Directory.Exists(current)||Hash(current,ct)!=hash;
            var config=Path.Combine(folder,"config.json"); if(!File.Exists(config))Store.WriteJson(config,new { schemaVersion=1,workshopId=mod.Id,patchOverrides=Array.Empty<object>(),constantOverrides=Array.Empty<object>(),dataSheetOverrides=Array.Empty<object>(),assetOverrides=Array.Empty<object>(),customSourceEdits=Array.Empty<object>() });
            ct.ThrowIfCancellationRequested();
            if(changed)
            {
                // No cancellation during the rotation; rollback on synchronous failure. Crash recovery remains a roadmap item.
                bool movedPrevious=false,movedCurrent=false,movedNew=false;
                try { if(Directory.Exists(previous)){Directory.Move(previous,oldPrevious);movedPrevious=true;} if(Directory.Exists(current)){Directory.Move(current,previous);movedCurrent=true;} Directory.Move(fresh,current);movedNew=true; }
                catch { if(movedNew)Directory.Move(current,fresh); if(movedCurrent)Directory.Move(previous,current); if(movedPrevious)Directory.Move(oldPrevious,previous); throw; }
            }
            var updated=mod with { Folder=Path.GetRelativePath(store.Root,folder),InstalledUnix=mod.UpdatedUnix,Status="Downloaded" };
            Store.WriteJson(Path.Combine(folder,"metadata.json"),new { workshopId=mod.Id,title=mod.Title,author=mod.Author,authorId=mod.AuthorId,updatedUnix=mod.UpdatedUnix,size=mod.Size,contentHash=hash,downloadedAt=DateTimeOffset.UtcNow,hasPrevious=Directory.Exists(previous),configValidation="Not implemented" }); store.Upsert(updated);
            Directory.Delete(stage,true); return updated;
        }
        catch { store.Log("Import failed; staging preserved: "+stage); throw; }
    }
    private static void RejectLink(string path) { if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("Unsafe filesystem link: "+path); }
    private static void Copy(string source,string dest,CancellationToken ct)
    {
        RejectLink(source); foreach(var f in Directory.EnumerateFiles(source)){ct.ThrowIfCancellationRequested();RejectLink(f);File.Copy(f,Path.Combine(dest,Path.GetFileName(f)));} foreach(var d in Directory.EnumerateDirectories(source)){ct.ThrowIfCancellationRequested();RejectLink(d);var target=Path.Combine(dest,Path.GetFileName(d));Directory.CreateDirectory(target);Copy(d,target,ct);}
    }
    private static string Hash(string root,CancellationToken ct)
    {
        using var aggregate=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        IEnumerable<string> Walk(string dir){RejectLink(dir);foreach(var f in Directory.EnumerateFiles(dir)){RejectLink(f);yield return f;}foreach(var d in Directory.EnumerateDirectories(dir))foreach(var f in Walk(d))yield return f;}
        foreach(var f in Walk(root).OrderBy(f=>Path.GetRelativePath(root,f),StringComparer.Ordinal)){ct.ThrowIfCancellationRequested();aggregate.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root,f).Replace('\\','/')+"\0"));using var stream=File.OpenRead(f);aggregate.AppendData(SHA256.HashData(stream));}return Convert.ToHexString(aggregate.GetHashAndReset());
    }
}
