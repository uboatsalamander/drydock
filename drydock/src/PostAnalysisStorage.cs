// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DryDock;
internal sealed record SavedPostAnalysis(PostAnalysisManifest Manifest,PostAnalysisReport Report,string ImportedUtc);
internal sealed record PostAnalysisState(SavedPostAnalysis Saved,bool CorpusChanged,HashSet<string> StaleModIds,HashSet<string> StaleInteractionIds)
{
    internal bool Stale=>CorpusChanged||StaleModIds.Count>0;
    internal IEnumerable<PostAnalysisInteraction> CurrentInteractions=>Saved.Report.Interactions.Where(i=>!StaleInteractionIds.Contains(i.InteractionId));
}
internal static class PostAnalysisStorage
{
    private static SqliteConnection Open(Store store)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(store.Root,"database.sqlite"),DefaultTimeout=10,Pooling=false}.ToString());db.Open();return db;
    }
    internal static void Save(Store store,PostAnalysisManifest manifest,PostAnalysisReport report)
    {
        if(manifest.RepositoryScope!=AnalysisStorage.Scope(store)||manifest.ExportId!=report.ExportId||manifest.CorpusId!=report.CorpusId)throw new InvalidDataException("Post-analysis scope or export mismatch.");
        var saved=new SavedPostAnalysis(manifest,report,DateTime.UtcNow.ToString("O"));
        using var buffer=new MemoryStream();
        using(var stream=new BrotliStream(buffer,CompressionLevel.Optimal,true))JsonSerializer.Serialize(stream,saved,PostAnalysisContract.Json);
        using var db=Open(store);using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO post_analysis_reports(scope,schema_version,analyzer_revision,export_id,imported_utc,payload) VALUES($scope,$schema,$rev,$export,$utc,$payload) ON CONFLICT(scope) DO UPDATE SET schema_version=$schema,analyzer_revision=$rev,export_id=$export,imported_utc=$utc,payload=$payload";
        cmd.Parameters.AddWithValue("$scope",manifest.RepositoryScope);cmd.Parameters.AddWithValue("$schema",manifest.SchemaVersion);cmd.Parameters.AddWithValue("$rev",manifest.AnalyzerRevision);cmd.Parameters.AddWithValue("$export",manifest.ExportId);cmd.Parameters.AddWithValue("$utc",saved.ImportedUtc);cmd.Parameters.Add("$payload",SqliteType.Blob).Value=buffer.ToArray();cmd.ExecuteNonQuery();
    }
    internal static SavedPostAnalysis? Load(Store store)
    {
        using var db=Open(store);using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT payload FROM post_analysis_reports WHERE scope=$scope AND schema_version=$schema AND analyzer_revision=$rev";
        cmd.Parameters.AddWithValue("$scope",AnalysisStorage.Scope(store));cmd.Parameters.AddWithValue("$schema",PostAnalysisContract.SchemaVersion);cmd.Parameters.AddWithValue("$rev",AnalysisEngine.Revision);
        if(cmd.ExecuteScalar() is not byte[] bytes)return null;
        using var buffer=new MemoryStream(bytes,false);using var stream=new BrotliStream(buffer,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<SavedPostAnalysis>(stream,PostAnalysisContract.Json);
    }
    internal static PostAnalysisState Evaluate(SavedPostAnalysis saved,PostAnalysisMod[] current,string? comparisonFocusId,bool loadOrderKnown,IEnumerable<string>? focused=null,int? enabledCount=null)
    {
        var scope=saved.Manifest.ExportScope;
        current=PostAnalysisContract.SelectScope(current,scope,focused??Array.Empty<string>());
        var now=current.ToDictionary(m=>m.ModId,StringComparer.Ordinal);
        var before=saved.Manifest.Mods.ToDictionary(m=>m.ModId,StringComparer.Ordinal);
        var stale=new HashSet<string>(StringComparer.Ordinal);
        foreach(var m in before.Values)
            if(!now.TryGetValue(m.ModId,out var n)||m.Fingerprint!=n.Fingerprint||m.Partial!=n.Partial||m.Compared!=n.Compared||m.LoadOrder!=n.LoadOrder)stale.Add(m.ModId);
        bool added=now.Keys.Any(id=>!before.ContainsKey(id))||(scope=="active"&&saved.Manifest.EnabledModCount!=enabledCount);
        bool orderChanged=saved.Manifest.LoadOrderKnown!=loadOrderKnown||before.Values.Any(m=>now.TryGetValue(m.ModId,out var n)&&m.LoadOrder!=n.LoadOrder);
        bool comparisonChanged=saved.Manifest.ComparisonFocusId!=comparisonFocusId;
        bool vanillaChanged=stale.Contains(VanillaIndex.Id);
        var staleInteractions=saved.Report.Interactions.Where(i=>vanillaChanged||i.ModIds.Any(stale.Contains)||(i.LoadOrderSensitive&&(orderChanged||added||stale.Count>0))||(i.SimilarityIds.Length>0&&(comparisonChanged||added||stale.Count>0))).Select(i=>i.InteractionId).ToHashSet(StringComparer.Ordinal);
        bool corpusChanged=added||orderChanged||comparisonChanged||saved.Manifest.CorpusId!=PostAnalysisContract.CorpusId(current,comparisonFocusId,scope);
        return new(saved,corpusChanged,stale,staleInteractions);
    }
}
