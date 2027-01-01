// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace DryDock;
// The legacy 64-bit hex hashes remain identical in memory. In storage each is packed into eight bytes.
internal sealed class ShingleConverter : JsonConverter<string[]>
{
    public ShingleConverter() {}
    public override string[] Read(ref Utf8JsonReader reader,Type typeToConvert,JsonSerializerOptions options)
    {
        if(reader.TokenType==JsonTokenType.StartArray){var list=new List<string>();while(reader.Read()&&reader.TokenType!=JsonTokenType.EndArray)list.Add(reader.GetString()??throw new JsonException("Missing shingle"));if(reader.TokenType!=JsonTokenType.EndArray)throw new JsonException("Unclosed shingle array");return list.ToArray();}
        var bytes=reader.GetBytesFromBase64();if(bytes.Length%8!=0)throw new JsonException("Invalid packed shingles");var result=new string[bytes.Length/8];for(int i=0;i<result.Length;i++)result[i]=Convert.ToHexString(bytes.AsSpan(i*8,8));return result;
    }
    public override void Write(Utf8JsonWriter writer,string[] value,JsonSerializerOptions options)
    {
        var bytes=new byte[checked(value.Length*8)];for(int i=0;i<value.Length;i++){var part=Convert.FromHexString(value[i]);if(part.Length!=8)throw new JsonException("Invalid shingle length");part.CopyTo(bytes,i*8);}writer.WriteBase64StringValue(bytes);
    }
}
internal sealed record SavedComparison(Dictionary<string,string> Fingerprints,string? SelectedId,Dictionary<string,List<SimilarityHit>> Hits);
internal static class AnalysisStorage
{
    private static readonly JsonSerializerOptions Compact=new(){PropertyNameCaseInsensitive=true};
    internal static byte[] Encode(ModAnalysis report){using var buffer=new MemoryStream();using(var stream=new BrotliStream(buffer,CompressionLevel.Optimal,true))JsonSerializer.Serialize(stream,report,Compact);return buffer.ToArray();}
    internal static ModAnalysis? Decode(object? payload){if(payload is string json)return JsonSerializer.Deserialize<ModAnalysis>(json,Compact);if(payload is byte[] bytes){using var buffer=new MemoryStream(bytes,false);using var stream=new BrotliStream(buffer,CompressionMode.Decompress);return JsonSerializer.Deserialize<ModAnalysis>(stream,Compact);}return null;}
    private static SqliteConnection Open(Store store){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(store.Root,"database.sqlite"),DefaultTimeout=10,Pooling=false}.ToString());db.Open();return db;}
    internal static string Scope(Store store)=>(store.Settings.UseSteamWorkshop?"steam":"drydock")+(store.Settings.IncludeLocalMods?"+local":"");
    internal static void SaveComparison(Store store,IReadOnlyList<ModAnalysis> reports,string? selected,Dictionary<string,List<SimilarityHit>> hits)
    {
        var snapshot=new SavedComparison(reports.ToDictionary(r=>r.Id,r=>r.Fingerprint),selected,hits);
        using var buffer=new MemoryStream();using(var stream=new BrotliStream(buffer,CompressionLevel.Optimal,true))JsonSerializer.Serialize(stream,snapshot,Compact);
        using var db=Open(store);using var cmd=db.CreateCommand();cmd.CommandText="INSERT INTO comparison_cache(scope,revision,payload) VALUES($scope,$rev,$payload) ON CONFLICT(scope) DO UPDATE SET revision=$rev,payload=$payload";cmd.Parameters.AddWithValue("$scope",Scope(store));cmd.Parameters.AddWithValue("$rev",AnalysisEngine.Revision);cmd.Parameters.Add("$payload",SqliteType.Blob).Value=buffer.ToArray();cmd.ExecuteNonQuery();
    }
    internal static bool ValidComparison(SavedComparison? saved,IReadOnlyDictionary<string,ModAnalysis> reports)
        => !(saved==null||saved.Fingerprints==null||saved.Hits==null||saved.Fingerprints.Count<2||saved.Fingerprints.Any(p=>!reports.TryGetValue(p.Key,out var r)||r.Fingerprint!=p.Value)||!saved.Fingerprints.Keys.ToHashSet().SetEquals(saved.Hits.Keys)||saved.SelectedId!=null&&!saved.Hits.ContainsKey(saved.SelectedId)||saved.Hits.Values.Any(h=>h==null||h.Any(v=>!saved.Hits.ContainsKey(v.OtherId))));
    internal static SavedComparison? RestoreComparison(Store store,IReadOnlyDictionary<string,ModAnalysis> reports)
    {
        using var db=Open(store);using var cmd=db.CreateCommand();cmd.CommandText="SELECT payload FROM comparison_cache WHERE scope=$scope AND revision=$rev";cmd.Parameters.AddWithValue("$scope",Scope(store));cmd.Parameters.AddWithValue("$rev",AnalysisEngine.Revision);
        if(cmd.ExecuteScalar() is not byte[] data)return null;
        try
        {
            using var buffer=new MemoryStream(data,false);using var stream=new BrotliStream(buffer,CompressionMode.Decompress);
            var saved=JsonSerializer.Deserialize<SavedComparison>(stream,Compact);
            // Similarity depends on the entire compared corpus, including the
            // frequency of code shingles. Never restore only individual pairs.
            if(!ValidComparison(saved,reports))return null;
            return saved;
        }catch(Exception ex) when(ex is IOException or JsonException or InvalidDataException or FormatException){store.Log("[Comparison cache] "+ex.Message);return null;}
    }
    private static long Number(SqliteConnection db,string sql){using var cmd=db.CreateCommand();cmd.CommandText=sql;return Convert.ToInt64(cmd.ExecuteScalar());}
    internal static string Stats(Store store){using var db=Open(store);long page=Number(db,"PRAGMA page_size"),count=Number(db,"PRAGMA page_count"),free=Number(db,"PRAGMA freelist_count");string Size(long n)=>$"{n/1048576d:N2} MiB";using var cmd=db.CreateCommand();cmd.CommandText="SELECT a.id, CASE WHEN a.id='vanilla:uboat' THEN 'UBOAT Vanilla' ELSE COALESCE(m.title,a.id) END, length(CAST(a.payload AS BLOB)), typeof(a.payload) FROM (SELECT * FROM static_analysis UNION ALL SELECT * FROM steam_static_analysis) a LEFT JOIN mods m ON m.id=a.id ORDER BY 3 DESC";using var reader=cmd.ExecuteReader();var rows=new List<string>();long total=0;int legacy=0;while(reader.Read()){long n=reader.GetInt64(2);total+=n;bool old=reader.GetString(3)=="text";if(old)legacy++;rows.Add($"{Size(n)} | {reader.GetString(1)} ({reader.GetString(0)})"+(old?" [Legacy]":""));}return $"Database size: {Size(new FileInfo(Path.Combine(store.Root,"database.sqlite")).Length)}\nUsed pages: {Size((count-free)*page)}\nUnused pages: {Size(free*page)}\nAnalysis payloads: {Size(total)}\nCached mods: {rows.Count}\nUncompressed reports: {legacy}\n\nAnalysis size by mod\n"+string.Join("\n",rows);}
    internal static int Optimize(Store store,IProgress<string> progress,CancellationToken ct)
    {
        using var db=Open(store);var path=Path.Combine(store.Root,"database.sqlite");var before=new FileInfo(path).Length;
        ct.ThrowIfCancellationRequested();
        // Only discard reports for incompatible analyzer versions or mods known to have no local snapshot.
        using(var prune=db.CreateCommand()){prune.CommandText="DELETE FROM static_analysis WHERE revision<>$rev OR (id<>'vanilla:uboat' AND id NOT LIKE 'local:%' AND NOT EXISTS (SELECT 1 FROM mods WHERE mods.id=static_analysis.id AND folder<>''))";prune.Parameters.AddWithValue("$rev",AnalysisEngine.Revision);store.Log($"[Database] Removed {prune.ExecuteNonQuery()} obsolete analysis reports");prune.CommandText="DELETE FROM steam_static_analysis WHERE revision<>$rev; DELETE FROM comparison_cache WHERE revision<>$rev;";prune.ExecuteNonQuery();}
        var ids=new List<string>();using(var query=db.CreateCommand()){query.CommandText="SELECT id FROM static_analysis WHERE typeof(payload)='text' ORDER BY id";using var reader=query.ExecuteReader();while(reader.Read())ids.Add(reader.GetString(0));}
        long oldBytes=0,newBytes=0;int i=0,failed=0;
        foreach(var id in ids){ct.ThrowIfCancellationRequested();progress.Report($"Compressing analysis {++i}/{ids.Count}");try{
            object? original;using(var read=db.CreateCommand()){read.CommandText="SELECT payload FROM static_analysis WHERE id=$id AND typeof(payload)='text'";read.Parameters.AddWithValue("$id",id);original=read.ExecuteScalar();}
            if(original is not string json)continue;var report=Decode(json)??throw new InvalidDataException("Empty cached report");if(report.Id!=id)throw new InvalidDataException("Cached report ID mismatch");var packed=Encode(report);ct.ThrowIfCancellationRequested();
            using var write=db.CreateCommand();write.CommandText="UPDATE static_analysis SET payload=$p WHERE id=$id AND typeof(payload)='text' AND fingerprint=$hash";write.Parameters.Add("$p",SqliteType.Blob).Value=packed;write.Parameters.AddWithValue("$id",id);write.Parameters.AddWithValue("$hash",report.Fingerprint);if(write.ExecuteNonQuery()==1){oldBytes+=System.Text.Encoding.UTF8.GetByteCount(json);newBytes+=packed.Length;}
        }catch(Exception ex) when(ex is JsonException or FormatException or InvalidDataException){failed++;store.Log($"[Database] {id}: compression skipped: {ex.Message}");}}
        ct.ThrowIfCancellationRequested();progress.Report("Reclaiming unused database space. This step cannot be cancelled.");
        using(var vacuum=db.CreateCommand()){vacuum.CommandTimeout=0;vacuum.CommandText="VACUUM";vacuum.ExecuteNonQuery();}
        store.Log($"[Database] Optimization complete: file {before:N0} -> {new FileInfo(path).Length:N0} bytes; converted payloads {oldBytes:N0} -> {newBytes:N0} bytes; skipped {failed}");
        return failed;
    }
}
