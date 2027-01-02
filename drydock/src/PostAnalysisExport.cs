// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DryDock;
internal static class PostAnalysisExport
{
    internal sealed record ExportResult(string Path,long ArchiveBytes,long UncompressedBytes,long Findings,long Overlaps,long Similarities,long Snippets,TimeSpan Elapsed);
    internal static ExportResult Write(Store store,PostAnalysisManifest manifest,ModAnalysis[] reports,Dictionary<string,List<SimilarityHit>> similarity,Dictionary<string,Mod> mods,bool includeVanillaSource,CancellationToken ct,IProgress<string>? progress=null)
    {
        var folder=Path.Combine(store.Root,"exports");Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"post_analysis_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".zip");
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        var clock=System.Diagnostics.Stopwatch.StartNew();var counts=new Dictionary<string,long>();var sizes=new Dictionary<string,long>();long possiblePreviewFindings=0;var findingCategories=new Dictionary<string,long>();var overlapCategories=new Dictionary<string,long>();var findingMods=new Dictionary<string,long>();var similarityKinds=new Dictionary<string,long>();
        void Increment(Dictionary<string,long> map,string key)=>map[key]=map.GetValueOrDefault(key)+1;
        var lookup=reports.ToDictionary(r=>r.Id);
        var sources=new Dictionary<string,PostAnalysisSource>();
        var sourceRequests=new Dictionary<(string,string,int),string[]>();
        var sourceFiles=new Dictionary<string,(string Text,SyntaxNode Root)>(StringComparer.OrdinalIgnoreCase);
        var groups=new Dictionary<string,Dictionary<string,HashSet<string>>>(StringComparer.Ordinal);
        try
        {
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                void Entry(string name,string content){ct.ThrowIfCancellationRequested();using var w=new StreamWriter(zip.CreateEntry(name,CompressionLevel.Optimal).Open(),new UTF8Encoding(false));w.Write(content);sizes[name]=Encoding.UTF8.GetByteCount(content);}
                void Json(string name,object value)=>Entry(name,JsonSerializer.Serialize(value,PostAnalysisContract.Json));
                // ZipArchive create mode permits only one open entry at a time.
                // Stage JSONL on disk so source entries can be emitted independently.
                void Lines<T>(string name,IEnumerable<T> rows)
                {
                    var staging=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                    try{long count=0;progress?.Report("Writing "+name);using(var w=new StreamWriter(staging,false,new UTF8Encoding(false)))foreach(var row in rows){ct.ThrowIfCancellationRequested();w.WriteLine(JsonSerializer.Serialize(row,PostAnalysisContract.Json));if(++count%4096==0)progress?.Report($"Writing {name}: {count:N0} records; {sources.Count:N0} snippets");}
                    counts[name]=count;sizes[name]=new FileInfo(staging).Length;progress?.Report($"Compressing {name}: {count:N0} records");using var input=File.OpenRead(staging);using var output=zip.CreateEntry(name,CompressionLevel.Optimal).Open();var buffer=new byte[65536];int n;while((n=input.Read(buffer,0,buffer.Length))>0){ct.ThrowIfCancellationRequested();output.Write(buffer,0,n);}}
                    finally{File.Delete(staging);}
                }
                string[] Source(ModAnalysis report,string location,int end)
                {
                    var request=(report.Id,location,end);
                    if(sourceRequests.TryGetValue(request,out var prior))return prior;
                    string[] result=[];
                    try
                    {
                        if(report.Id==VanillaIndex.Id&&!includeVanillaSource)return result;
                        if(!mods.TryGetValue(report.Id,out var mod))return result;
                        var match=Regex.Match(location,@"^(.+\.cs):(\d+)$",RegexOptions.IgnoreCase);
                        if(!match.Success||!int.TryParse(match.Groups[2].Value,out int line)||line<1)return result;
                        var root=report.Id==VanillaIndex.Id?Path.Combine(store.Root,"vanilla-cache"):ModDetails.LocalDirectory(mod,store.Root);
                        if(root==null)return result;
                        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                        var file=Path.GetFullPath(Path.Combine(root,match.Groups[1].Value));
                        if(!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(file)||new FileInfo(file).Length>8_000_000)return result;
                        for(string? p=file;p!=null;p=Path.GetDirectoryName(p))if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return result;
                        if(!sourceFiles.TryGetValue(file,out var parsed))
                        {
                            var text=File.ReadAllText(file);parsed=(text,CSharpSyntaxTree.ParseText(text,cancellationToken:ct).GetRoot(ct));
                            if(sourceFiles.Count>=16)sourceFiles.Clear();sourceFiles[file]=parsed;
                        }
                        var tree=parsed.Root.SyntaxTree;var lines=tree.GetText(ct).Lines;
                        if(line>lines.Count)return result;
                        var token=parsed.Root.FindToken(lines[line-1].Start);
                        var method=token.Parent?.AncestorsAndSelf().FirstOrDefault(n=>n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
                        int start=method==null?Math.Max(1,line-8):tree.GetLineSpan(method.Span).StartLinePosition.Line+1;
                        int finish=method==null?Math.Min(lines.Count,Math.Max(end,line+35)):tree.GetLineSpan(method.Span).EndLinePosition.Line+1;
                        finish=Math.Min(lines.Count,Math.Max(finish,end));
                        bool capped=finish-start>=1500;finish=Math.Min(finish,start+1499);
                        var code=parsed.Text.Substring(lines[start-1].Start,lines[finish-1].End-lines[start-1].Start);
                        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code))).ToLowerInvariant();
                        var loc=match.Groups[1].Value+":"+start;
                        var id=PostAnalysisContract.SourceId(report,loc,finish,hash);
                        if(!sources.ContainsKey(id))
                        {
                            var archive="source/"+PostAnalysisContract.Id("mod",report.Id)+"/"+id+".cs";
                            Entry(archive,code);
                            sources[id]=new(id,report.Id,loc,finish,archive,hash,report.Id==VanillaIndex.Id?"decompiled":"local_source_or_decompiled",capped?"truncated":method==null?"context_window":"method_context");
                        }
                        result=[id];return result;
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return result;}
                    finally{sourceRequests[request]=result;}
                }
                IEnumerable<PostAnalysisFinding> Findings()
                {
                    int modNumber=0;foreach(var report in reports.OrderBy(r=>r.Id,StringComparer.Ordinal))
                    {
                        progress?.Report($"Extracting findings: {++modNumber}/{reports.Length} — {report.Title}");var seen=new HashSet<string>();
                        foreach(var f in report.Findings)
                        {
                            ct.ThrowIfCancellationRequested();
                            var id=PostAnalysisContract.FindingId(report,f);if(!seen.Add(id))continue;
                            if(report.Id!=VanillaIndex.Id&&OverlapIndex.Key(f) is string key)
                            {
                                if(!groups.TryGetValue(key,out var group))groups[key]=group=new(StringComparer.Ordinal);
                                if(!group.TryGetValue(report.Id,out var ids))group[report.Id]=ids=new(StringComparer.Ordinal);
                                ids.Add(id);
                            }
                            if(OverlapIndex.PossibleWorkshopPreview(f))possiblePreviewFindings++;Increment(findingCategories,f.Category);Increment(findingMods,report.Id);yield return new(id,report.Id,f,Source(report,f.Location,f.EndLine));
                        }
                    }
                }
                IEnumerable<PostAnalysisOverlap> Overlaps()
                {
                    foreach(var pair in groups.OrderBy(p=>p.Key,StringComparer.Ordinal))
                    {
                        var ids=pair.Value.Keys.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                        for(int i=0;i<ids.Length;i++)for(int j=i+1;j<ids.Length;j++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var findings=pair.Value[ids[i]].Concat(pair.Value[ids[j]]).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                            Increment(overlapCategories,OverlapIndex.Category(pair.Key));yield return new(PostAnalysisContract.Id("overlap-group",pair.Key,ids[i],ids[j],string.Join(",",findings)),pair.Key,OverlapIndex.Category(pair.Key),[ids[i],ids[j]],findings);
                        }
                    }
                }
                IEnumerable<PostAnalysisSimilarity> Similarities()
                {
                    var seen=new HashSet<string>();
                    foreach(var pair in similarity)foreach(var hit in pair.Value)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(!lookup.TryGetValue(pair.Key,out var a)||!lookup.TryGetValue(hit.OtherId,out var b))continue;
                        // Vanilla comparisons are reference evidence, not inter-mod candidates.
                        if(a.Id==VanillaIndex.Id||b.Id==VanillaIndex.Id)continue;
                        var id=PostAnalysisContract.SimilarityId(a,b,hit);if(!seen.Add(id))continue;
                        Increment(similarityKinds,hit.Kind);yield return new(id,a.Id,b.Id,hit,Source(a,hit.Location,hit.EndLine).Concat(Source(b,hit.OtherLocation,hit.OtherEndLine)).Distinct().ToArray());
                    }
                }
                foreach(var doc in PostAnalysisInstructions.Files)Entry(doc.Key,doc.Value);
                Json("manifest.json",manifest);Json("mods.json",manifest.Mods);
                Lines("findings.jsonl",Findings());Lines("overlaps.jsonl",Overlaps());Lines("similarity.jsonl",Similarities());
                Lines("dependencies.jsonl",reports.SelectMany(r=>r.Findings.Where(f=>f.Category=="Dependencies").DistinctBy(f=>PostAnalysisContract.FindingId(r,f)).Select(f=>new PostAnalysisFinding(PostAnalysisContract.FindingId(r,f),r.Id,f,Source(r,f.Location,f.EndLine)))));
                Lines("source/index.jsonl",sources.Values.OrderBy(x=>x.SourceId,StringComparer.Ordinal));
                var sourceBytes=sizes.Where(p=>p.Key.StartsWith("source/",StringComparison.Ordinal)&&p.Key!="source/index.jsonl").Sum(p=>p.Value);
                Json("statistics.json",new {manifest.ExportId, ModCount=manifest.Mods.Length,NonVanillaModCount=manifest.Mods.Count(m=>!m.IsVanilla),PartialModCount=manifest.Mods.Count(m=>m.Partial),ComparedModCount=manifest.Mods.Count(m=>m.Compared),RecordCounts=counts,FindingCategories=findingCategories,FindingsByMod=findingMods,OverlapCategories=overlapCategories,SimilarityKinds=similarityKinds,PossibleWorkshopPreviewFindings=possiblePreviewFindings,SourceSnippets=sources.Count,SourceBytes=sourceBytes,SourceCoverage=sources.Values.GroupBy(x=>x.Coverage).ToDictionary(g=>g.Key,g=>g.Count()),UniqueSharedTargets=groups.Count(g=>g.Value.Count>1),UncompressedBytesBeforeStatistics=sizes.Values.Sum(),ElapsedSecondsBeforeFinalization=clock.Elapsed.TotalSeconds});
            }
            ct.ThrowIfCancellationRequested();File.WriteAllText(Path.Combine(folder,"post_analysis_instructions.txt"),PostAnalysisInstructions.External,new UTF8Encoding(false));File.Move(temp,path);return new(path,new FileInfo(path).Length,sizes.Values.Sum(),counts.GetValueOrDefault("findings.jsonl"),counts.GetValueOrDefault("overlaps.jsonl"),counts.GetValueOrDefault("similarity.jsonl"),sources.Count,clock.Elapsed);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
