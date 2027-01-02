// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DryDock;

// IDs are snapshot-specific, independent of export date and enumeration order.
// Identical findings within a snapshot intentionally share one ID.
internal static class PostAnalysisContract
{
    internal const int SchemaVersion=2;
    internal static readonly JsonSerializerOptions Json=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition=JsonIgnoreCondition.Never
    };
    internal static string Id(string prefix,params string[] parts)
        =>prefix+"-"+Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts))).ToLowerInvariant();
    internal static string FindingId(ModAnalysis report,Finding finding)
        =>Id("finding",report.Id,report.Fingerprint,JsonSerializer.Serialize(finding,Json));
    internal static string SourceId(ModAnalysis report,string location,int endLine,string contentHash)
        =>Id("source",report.Id,report.Fingerprint,location,endLine.ToString(System.Globalization.CultureInfo.InvariantCulture),contentHash);
    internal static string OverlapId(string key,string firstFinding,string secondFinding)
        =>string.CompareOrdinal(firstFinding,secondFinding)<=0?Id("overlap",key,firstFinding,secondFinding):Id("overlap",key,secondFinding,firstFinding);
    internal static string SimilarityId(ModAnalysis first,ModAnalysis second,SimilarityHit hit)
    {
        var a=Id("block",first.Id,first.Fingerprint,hit.Location,hit.EndLine.ToString(System.Globalization.CultureInfo.InvariantCulture),hit.Block);
        var b=Id("block",second.Id,second.Fingerprint,hit.OtherLocation,hit.OtherEndLine.ToString(System.Globalization.CultureInfo.InvariantCulture),hit.OtherBlock);
        return string.CompareOrdinal(a,b)<=0?Id("similarity",hit.Kind,a,b):Id("similarity",hit.Kind,b,a);
    }
    internal static string CorpusId(IEnumerable<PostAnalysisMod> mods,string? comparisonFocusId,string exportScope="all")
        {
        var parts=new List<string>{SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),AnalysisEngine.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),comparisonFocusId??"",JsonSerializer.Serialize(mods.OrderBy(m=>m.ModId,StringComparer.Ordinal).ToArray(),Json)};
        parts.Add(exportScope);
        return Id("corpus",parts.ToArray());
    }
    internal static PostAnalysisMod[] SelectScope(IEnumerable<PostAnalysisMod> mods,string scope,IEnumerable<string> focused)=>mods.Where(m=>m.IsVanilla||scope=="all"||(scope=="active"&&m.LoadOrder.HasValue)||(scope=="focused"&&focused.Contains(m.ModId))).ToArray();
    internal static readonly string[] Classifications=["conflict","likely_conflict","conditional_conflict","related_functionality","dependency","compatible_overlap","benign_overlap","unknown"];
    internal static readonly string[] Severities=["none","low","medium","high","critical","unknown"];
}
internal sealed record PostAnalysisMod(string ModId,string Title,string Author,string AuthorId,string Fingerprint,bool Partial,bool Compared,bool IsVanilla,int? LoadOrder);
internal sealed record PostAnalysisManifest(int SchemaVersion,int AnalyzerRevision,string ExportId,string CreatedUtc,string CorpusId,string RepositoryScope,string? ComparisonFocusId,bool LoadOrderKnown,PostAnalysisMod[] Mods,string ExportScope="all",int? RequestedModCount=null,int? EnabledModCount=null);
internal sealed record PostAnalysisFinding(string FindingId,string ModId,Finding Finding,string[] SourceIds);
internal sealed record PostAnalysisOverlap(string OverlapId,string Key,string Category,string[] ModIds,string[] FindingIds);
internal sealed record PostAnalysisSimilarity(string SimilarityId,string FirstModId,string SecondModId,SimilarityHit Hit,string[] SourceIds);
internal sealed record PostAnalysisSource(string SourceId,string ModId,string Location,int EndLine,string ArchivePath,string ContentHash,string Origin,string Coverage);
internal sealed record PostAnalysisEvidence(string FindingId,string Reason);
internal sealed record PostAnalysisInteraction(string InteractionId,string[] ModIds,string[] OverlapIds,string[] SimilarityIds,string Classification,string Severity,double Confidence,string Title,string Summary,string Explanation,string[] Conditions,PostAnalysisEvidence[] Evidence,bool LoadOrderSensitive,string Recommendation,bool RuntimeVerified);
internal sealed record PostAnalysisCoverage(string[] ProcessedOverlapIds,string[] ProcessedSimilarityIds,int TotalOverlaps,int TotalSimilarities);
internal sealed record PostAnalysisReport(int SchemaVersion,string ExportId,string CorpusId,string Summary,PostAnalysisCoverage Coverage,PostAnalysisInteraction[] Interactions,string[] Recommendations);
