// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DryDock;
internal static class PostAnalysisImport
{
    private const long MaxReport=128L*1024*1024, MaxExport=4L*1024*1024*1024;
    private static readonly JsonSerializerOptions Strict=new(PostAnalysisContract.Json){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=48};
    private static void Require(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
    private static T Parse<T>(JsonElement element) where T:class
    {
        CheckDuplicates(element);
        return element.Deserialize<T>(Strict)??throw new InvalidDataException("Null JSON record.");
    }
    private static void CheckDuplicates(JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject()){Require(names.Add(p.Name),"Duplicate JSON property: "+p.Name);CheckDuplicates(p.Value);}}
        else if(e.ValueKind==JsonValueKind.Array)foreach(var v in e.EnumerateArray())CheckDuplicates(v);
    }
    private static void Shape(JsonElement e,params string[] names)
    {
        Require(e.ValueKind==JsonValueKind.Object,"Expected JSON object.");
        Require(e.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(names),"Missing or unexpected JSON properties.");
    }
    private static JsonDocument Read(ZipArchiveEntry entry,long limit)
    {
        Require(entry.Length<=limit,"ZIP entry exceeds size limit.");
        using var stream=entry.Open();using var buffer=new MemoryStream();var bytes=new byte[65536];int n;
        while((n=stream.Read(bytes,0,bytes.Length))>0){Require(buffer.Length+n<=limit,"Expanded ZIP entry exceeds size limit.");buffer.Write(bytes,0,n);}
        return JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=48});
    }
    private static IEnumerable<T> Lines<T>(ZipArchive zip,string name,CancellationToken ct) where T:class
    {
        var entry=zip.GetEntry(name)??throw new InvalidDataException("Missing export entry: "+name);
        Require(entry.Length<=MaxExport,"Export entry exceeds size limit.");
        using var stream=entry.Open();using var reader=new StreamReader(stream);string? line;
        while((line=reader.ReadLine())!=null){ct.ThrowIfCancellationRequested();Require(line.Length<=8_000_000,"Export JSONL record too large.");using var doc=JsonDocument.Parse(line);yield return Parse<T>(doc.RootElement);}
    }
    internal static (PostAnalysisManifest Manifest,PostAnalysisReport Report) ReadReport(string reportPath,string exportPath,IReadOnlyDictionary<string,ModAnalysis> current,CancellationToken ct)
    {
        Require(new FileInfo(reportPath).Length<=MaxReport,"Report ZIP too large.");
        using var reportZip=ZipFile.OpenRead(reportPath);
        Require(reportZip.Entries.Count==1&&reportZip.Entries[0].FullName=="report.json","Report ZIP must contain exactly one root report.json.");
        using var doc=Read(reportZip.Entries[0],MaxReport);var root=doc.RootElement;
        Shape(root,"schema_version","export_id","corpus_id","summary","coverage","interactions","recommendations");
        Shape(root.GetProperty("coverage"),"processed_overlap_ids","processed_similarity_ids","unprocessed_overlap_ids","unprocessed_similarity_ids");
        foreach(var i in root.GetProperty("interactions").EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            Shape(i,"interaction_id","mod_ids","overlap_ids","similarity_ids","classification","severity","confidence","title","summary","explanation","conditions","evidence","load_order_sensitive","recommendation","runtime_verified");
            foreach(var e in i.GetProperty("evidence").EnumerateArray())Shape(e,"finding_id","reason");
        }
        var report=Parse<PostAnalysisReport>(root);
        Require(new FileInfo(exportPath).Length<=MaxExport,"Export ZIP too large.");
        using var export=ZipFile.OpenRead(exportPath);
        Require(export.Entries.Select(e=>e.FullName).Distinct(StringComparer.Ordinal).Count()==export.Entries.Count,"Duplicate export ZIP entries.");
        using var manifestDoc=Read(export.GetEntry("manifest.json")??throw new InvalidDataException("Missing manifest."),16*1024*1024);
        var manifest=Parse<PostAnalysisManifest>(manifestDoc.RootElement);
        Require(report.SchemaVersion==PostAnalysisContract.SchemaVersion&&manifest.SchemaVersion==report.SchemaVersion&&manifest.AnalyzerRevision==AnalysisEngine.Revision,"Unsupported schema or analyzer revision.");
        Require(!string.IsNullOrWhiteSpace(report.ExportId)&&report.ExportId==manifest.ExportId&&report.CorpusId==manifest.CorpusId,"Report does not match export.");
        Require(manifest.CorpusId==PostAnalysisContract.CorpusId(manifest.Mods,manifest.ComparisonFocusId),"Invalid export corpus ID.");
        var mods=manifest.Mods.ToDictionary(m=>m.ModId,StringComparer.Ordinal);
        Require(mods.Values.All(m=>current.TryGetValue(m.ModId,out var a)&&a.Fingerprint==m.Fingerprint),"Export contains changed or unavailable mod snapshots.");
        var findings=Lines<PostAnalysisFinding>(export,"findings.jsonl",ct).ToDictionary(f=>f.FindingId,f=>f.ModId,StringComparer.Ordinal);
        var overlaps=Lines<PostAnalysisOverlap>(export,"overlaps.jsonl",ct).ToDictionary(o=>o.OverlapId,o=>o.ModIds,StringComparer.Ordinal);
        var similarities=Lines<PostAnalysisSimilarity>(export,"similarity.jsonl",ct).ToDictionary(s=>s.SimilarityId,s=>new[]{s.FirstModId,s.SecondModId},StringComparer.Ordinal);
        HashSet<string> Set(string[] values,string label)
        {
            Require(values!=null&&values.All(v=>!string.IsNullOrWhiteSpace(v)), "Invalid "+label);
            var set=values!.ToHashSet(StringComparer.Ordinal);Require(set.Count==values.Length,"Duplicate "+label);return set;
        }
        HashSet<string> Coverage(string[] done,string[] pending,IEnumerable<string> all)
        {
            var a=Set(done,"processed IDs");var b=Set(pending,"unprocessed IDs");
            Require(!a.Overlaps(b)&&a.Concat(b).ToHashSet(StringComparer.Ordinal).SetEquals(all),"Coverage does not partition exported candidates.");return a;
        }
        Require(report.Coverage!=null&&report.Interactions!=null&&report.Summary!=null&&report.Recommendations!=null&&report.Recommendations.All(x=>x!=null),"Missing report content.");
        var processedO=Coverage(report.Coverage.ProcessedOverlapIds,report.Coverage.UnprocessedOverlapIds,overlaps.Keys);
        var processedS=Coverage(report.Coverage.ProcessedSimilarityIds,report.Coverage.UnprocessedSimilarityIds,similarities.Keys);
        var usedO=new HashSet<string>();var usedS=new HashSet<string>();var interactionIds=new HashSet<string>();
        foreach(var i in report.Interactions)
        {
            ct.ThrowIfCancellationRequested();
            Require(i!=null&&!string.IsNullOrWhiteSpace(i.InteractionId)&&interactionIds.Add(i.InteractionId),"Invalid or duplicate interaction ID.");
            var participants=Set(i.ModIds,"interaction mods");
            Require(participants.Count>=2&&participants.All(id=>mods.TryGetValue(id,out var m)&&!m.IsVanilla&&id!=VanillaIndex.Id),"Invalid interaction participants.");
            var os=Set(i.OverlapIds,"overlap IDs");var ss=Set(i.SimilarityIds,"similarity IDs");
            Require(os.Count+ss.Count>0&&os.IsSubsetOf(processedO)&&ss.IsSubsetOf(processedS),"Interaction references unprocessed or unknown candidates.");
            Require(os.All(id=>overlaps[id].All(participants.Contains))&&ss.All(id=>similarities[id].Where(id=>id!=VanillaIndex.Id).All(participants.Contains)),"Candidate participants do not match interaction.");
            Require(PostAnalysisContract.Classifications.Contains(i.Classification)&&PostAnalysisContract.Severities.Contains(i.Severity)&&double.IsFinite(i.Confidence)&&i.Confidence>=0&&i.Confidence<=1&&!i.RuntimeVerified,"Invalid classification, severity, confidence or runtime verification.");
            Require(i.Title!=null&&i.Summary!=null&&i.Explanation!=null&&i.Recommendation!=null&&i.Conditions!=null&&i.Conditions.All(x=>x!=null)&&i.Evidence!=null,"Missing interaction content.");
            Require(i.Evidence.All(e=>e!=null&&e.Reason!=null&&e.FindingId!=null&&findings.TryGetValue(e.FindingId,out var mod)&&(participants.Contains(mod)||mod==VanillaIndex.Id)),"Unknown or unrelated evidence.");
            Require(os.Count==0||i.Evidence.Length>0,"Overlap interaction requires finding evidence.");
            usedO.UnionWith(os);usedS.UnionWith(ss);
        }
        Require(usedO.SetEquals(processedO)&&usedS.SetEquals(processedS),"Processed candidates lack interactions.");
        return(manifest,report);
    }
}
