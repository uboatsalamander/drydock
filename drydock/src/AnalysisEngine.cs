// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Data.Sqlite;

namespace DryDock;
internal sealed record Finding(string Category,string Name,string Detail,string Location,string Target="",string OtherId="",string OtherLocation="",int EndLine=0,int OtherEndLine=0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Author { get; init; } = "";
    public string AssetKind { get; init; } = "";
    public string AssetIdentity { get; init; } = "";
    public string AssetHash { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string OverlapKey { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string DetailSummary => Category=="Similarity" ? string.Join(". ",Detail.Split('\n').Take(2)) : Detail.Split('\n')[0];
}
internal sealed record CodeUnit(string Name,string Location,string Exact,string Normalized,int TokenCount,[property: System.Text.Json.Serialization.JsonConverter(typeof(ShingleConverter))] string[] Shingles,int EndLine=0,int Complexity=0,bool Boilerplate=false,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(ShingleConverter))] string[]? ExactShingles=null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(ShingleConverter))] string[]? StructuralShingles=null,
    string[]? Api=null,string[]? Literals=null);
internal sealed record ModAnalysis(string Id,string Title,string Fingerprint,List<Finding> Findings,List<CodeUnit> Code,bool Partial);
internal sealed record SimilarityHit(string OtherId,string OtherMod,string Kind,string Score,string Location,string OtherLocation,string Block,string OtherBlock,int Confidence=0,int EndLine=0,int OtherEndLine=0);
internal static class SimilarityConfidence { public static string Label(int level)=>level switch{4=>"Very high",3=>"High",2=>"Medium",1=>"Low",_=>"Boilerplate"}; }
internal sealed class AnalysisEngine(Store store)
{
    internal const int Revision=6;
    internal static bool CommonMember(string name)=>System.Text.RegularExpressions.Regex.IsMatch(name,@"^(?:(?:global::)?System\.Reflection\.)?BindingFlags\.|^(?:System\.)?(?:StringComparison|StringSplitOptions|Math|MathF|Environment|DateTime|TimeSpan|Console)\.|^(?:System\.Reflection\.Emit\.)?OpCodes\.");
    internal Action<string>? Diagnostic {get;set;}
    private SqliteConnection Open(){var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(store.Root,"database.sqlite"),DefaultTimeout=10,Pooling=false}.ToString());c.Open();return c;}
    private static string Table(bool steam)=>steam?"steam_static_analysis":"static_analysis";
    private ModAnalysis? CachedIn(string id,string? fingerprint,bool steam)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText=$"SELECT payload FROM {Table(steam)} WHERE id=$id AND revision=$revision AND ($hash IS NULL OR fingerprint=$hash)";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$revision",Revision);cmd.Parameters.AddWithValue("$hash",(object?)fingerprint??DBNull.Value);
        try{return AnalysisStorage.Decode(cmd.ExecuteScalar());}
        catch(Exception ex) when(ex is JsonException or IOException or FormatException or InvalidDataException){store.Log("[Cache] Invalid report "+id+": "+ex.Message);return null;}
    }
    private ModAnalysis? Cached(string id,string? fingerprint=null,bool steam=false)
    {
        var report=CachedIn(id,fingerprint,steam);
        if(report==null&&fingerprint!=null&&id!=VanillaIndex.Id)report=CachedIn(id,fingerprint,!steam);
        return report;
    }
    private bool HasCandidate(string id)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT EXISTS(SELECT 1 FROM static_analysis WHERE id=$id AND revision=$rev UNION ALL SELECT 1 FROM steam_static_analysis WHERE id=$id AND revision=$rev)";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$rev",Revision);return Convert.ToInt32(cmd.ExecuteScalar())!=0;
    }
    private void Save(ModAnalysis a,bool steam=false){var timer=System.Diagnostics.Stopwatch.StartNew();var payload=AnalysisStorage.Encode(a);Diagnostic?.Invoke($"Encode {a.Id}: {timer.ElapsedMilliseconds} ms, {payload.Length} bytes");timer.Restart();using var db=Open();using var cmd=db.CreateCommand();cmd.CommandText=$"INSERT INTO {Table(steam)} VALUES ($id,$rev,$hash,$payload) ON CONFLICT(id) DO UPDATE SET revision=$rev,fingerprint=$hash,payload=$payload";cmd.Parameters.AddWithValue("$id",a.Id);cmd.Parameters.AddWithValue("$rev",Revision);cmd.Parameters.AddWithValue("$hash",a.Fingerprint);cmd.Parameters.Add("$payload",SqliteType.Blob).Value=payload;cmd.ExecuteNonQuery();Diagnostic?.Invoke($"SQLite write {a.Id}: {timer.ElapsedMilliseconds} ms");store.Log($"[Database] {a.Id}: analysis payload {payload.Length:N0} bytes (compressed)");}
    private static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    internal static IEnumerable<string> Files(string root,CancellationToken ct){var pending=new Stack<string>();pending.Push(root);while(pending.Count>0){ct.ThrowIfCancellationRequested();var dir=pending.Pop();if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;foreach(var entry in Directory.EnumerateFileSystemEntries(dir)){ct.ThrowIfCancellationRequested();var attr=File.GetAttributes(entry);if((attr&FileAttributes.ReparsePoint)!=0)continue;if((attr&FileAttributes.Directory)!=0)pending.Push(entry);else yield return entry;}}}
    private static string FingerprintFiles(string root,string[] files,CancellationToken ct,FingerprintCache cache)
    {
        using var fingerprint=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var file in files){ct.ThrowIfCancellationRequested();fingerprint.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root,file)+"\0"));fingerprint.AppendData(cache.Hash(file,ct));}
        return Convert.ToHexString(fingerprint.GetHashAndReset());
    }
    public ModAnalysis? RestoreCached(Mod mod,CancellationToken ct,bool full=false,IReadOnlyDictionary<string,ModAnalysis>? memory=null)
    {
        if(!HasCandidate(mod.Id))return null;
        if(mod.Id==VanillaIndex.Id)
        {
            var path=Path.GetFullPath(mod.Folder);
            // Validate actual assembly contents against the persisted baseline,
            // without rebuilding the index or running the decompiler.
            using var cache=new FingerprintCache(store.Root,full);
            if(!VanillaIndex.MatchesFiles(store.Root,path,ct,cache)){cache.Complete();return null;}
            var sheetRoot=Path.Combine(path,"UBOAT_Data","Data Sheets");
            var sheets=Directory.Exists(sheetRoot)?Files(sheetRoot,ct).Where(f=>Path.GetExtension(f).Equals(".xlsx",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f,StringComparer.Ordinal).ToArray():Array.Empty<string>();
            var parts=new List<string>{"vanilla-analysis-v1",path,VanillaIndex.BuildId(path),VanillaIndex.Fingerprint(store.Root)};
            foreach(var sheet in sheets){ct.ThrowIfCancellationRequested();parts.Add(Path.GetRelativePath(sheetRoot,sheet)+"="+Convert.ToHexString(cache.Hash(sheet,ct)));}cache.Complete();
            var hash=Hash(string.Join("\n",parts));var cacheRoot=Path.Combine(store.Root,"vanilla-cache");
            var report=memory!=null&&memory.TryGetValue(mod.Id,out var vanillaPrior)&&vanillaPrior.Fingerprint==hash?vanillaPrior:Cached(mod.Id,hash);
            if(report==null||!File.Exists(Path.Combine(cacheRoot,hash,"complete"))||!report.Code.Select(u=>u.Location.Split(':')[0]).Distinct().All(f=>File.Exists(Path.Combine(cacheRoot,f))))return null;
            return report with{Title=mod.Title};
        }
        var root=ModDetails.LocalDirectory(mod,store.Root);if(root==null)return null;
        var files=Files(root,ct).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        string fingerprint;using(var cache=new FingerprintCache(store.Root,full)){fingerprint=FingerprintFiles(root,files,ct,cache);cache.Complete();}
        var cached=memory!=null&&memory.TryGetValue(mod.Id,out var prior)&&prior.Fingerprint==fingerprint?prior:Cached(mod.Id,fingerprint,mod.SteamManaged);
        return cached==null?null:cached with{Title=mod.Title};
    }
    private static string HashRange(Stream stream,long offset,long length,CancellationToken ct)
    {
        if(offset<0||length<0||offset>stream.Length||length>stream.Length-offset)throw new IOException("Invalid asset byte range.");
        long original=stream.Position;
        try{
            stream.Position=offset;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try{while(length>0){ct.ThrowIfCancellationRequested();int n=stream.Read(buffer,0,(int)Math.Min(length,65536));if(n==0)throw new EndOfStreamException();hash.AppendData(buffer,0,n);length-=n;}return Convert.ToHexString(hash.GetHashAndReset());}
            finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
        }finally{stream.Position=original;}
    }
    private static void ReadBundle(string file,string rel,string signature,List<Finding> rows,CancellationToken ct)
    {
        rows.Add(new("Assets",Path.GetFileName(file),$"Unity bundle signature: {signature}\nSize: {new FileInfo(file).Length:N0} bytes",rel));
        if(signature!="UnityFS")throw new IOException("Legacy Unity bundle format identified but not inspected.");
        if(new FileInfo(file).Length>256L*1024*1024)throw new IOException("Bundle exceeds 256 MiB inspection limit.");
        var manager=new AssetsTools.NET.Extra.AssetsManager();
        try{
            ct.ThrowIfCancellationRequested();
            string bundleHash;using(var input=File.OpenRead(file))bundleHash=HashRange(input,0,input.Length,ct);
            using(var probeStream=File.OpenRead(file)){
                var probe=new AssetsTools.NET.AssetBundleFile();
                probe.Read(new AssetsTools.NET.AssetsFileReader(probeStream));
                if(probe.BlockAndDirInfo.BlockInfos.Sum(b=>(long)b.DecompressedSize)>512L*1024*1024)throw new IOException("Bundle exceeds 512 MiB decompressed inspection limit.");
            }
            ct.ThrowIfCancellationRequested();
            var bundle=manager.LoadBundleFile(file,true);
            var names=bundle.file.GetAllFileNames();
            rows.Add(new("Assets",Path.GetFileName(file),$"Unity bundle: {signature}\nEngine: {bundle.file.Header.EngineVersion}\nEntries: {names.Count}\nSHA-256: {bundleHash}",rel){AssetKind="Bundle",AssetIdentity=Path.GetFileName(file),AssetHash=bundleHash});
            if(names.Count>10000)throw new IOException("Bundle entry count exceeds limit.");
            int total=0;
            for(int i=0;i<names.Count;i++){
                ct.ThrowIfCancellationRequested();
                bundle.file.GetFileRange(i,out long offset,out long length);
                rows.Add(new("Assets",names[i],$"Bundle entry\nSize: {length:N0} bytes",rel){AssetKind="Entry",AssetIdentity=names[i]});
                if(!bundle.file.IsAssetsFile(i))continue;
                var instance=manager.LoadAssetsFileFromBundle(bundle,i,false);
                var metadata=instance.file.Metadata;
                var paths=new Dictionary<long,List<string>>();
                if(metadata.TypeTreeEnabled)foreach(var containerInfo in metadata.AssetInfos.Where(a=>a.GetTypeId(instance.file)==142&&a.ByteSize<=8*1024*1024)){
                    ct.ThrowIfCancellationRequested();
                    try{var container=manager.GetBaseField(instance,containerInfo)["m_Container"]["Array"];if(container.IsDummy)continue;foreach(var pair in container.Children){ct.ThrowIfCancellationRequested();var path=pair["first"];var pointer=pair["second"]["asset"];if(path.IsDummy||pointer.IsDummy||pointer["m_FileID"].AsInt!=0)continue;long id=pointer["m_PathID"].AsLong;if(!paths.TryGetValue(id,out var list))paths[id]=list=new();list.Add(path.AsString);}}
                    catch(Exception ex) when(ex is not OperationCanceledException){rows.Add(new("Summary","Parse warning","AssetBundle container: "+ex.Message,rel));}
                }
                foreach(var external in metadata.Externals)
                    rows.Add(new("Dependencies",external.PathName,"Unity serialized file external reference",rel));
                foreach(var info in metadata.AssetInfos){
                    ct.ThrowIfCancellationRequested();
                    if(++total>100000)throw new IOException("Bundle object count exceeds limit.");
                    int type=info.GetTypeId(instance.file);
                    string name="";
                    if(metadata.TypeTreeEnabled&&info.ByteSize<=1024*1024){
                        try{var field=manager.GetBaseField(instance,info)["m_Name"];if(!field.IsDummy)name=field.AsString;}
                        catch(Exception ex) when(ex is not OperationCanceledException){name="";}
                    }
                    var objectHash=info.ByteSize==0?"":HashRange(instance.file.Reader.BaseStream,info.GetAbsoluteByteOffset(instance.file),info.ByteSize,ct);
                    var objectPaths=paths.GetValueOrDefault(info.PathId)??new List<string>();
                    rows.Add(new("Assets",string.IsNullOrWhiteSpace(name)?$"Object {info.PathId}":name,$"Unity object\nEntry: {names[i]}\nClass ID: {type}\nPath ID: {info.PathId}\nSize: {info.ByteSize:N0} bytes\nUnity: {metadata.UnityVersion}\nSerialized SHA-256: {objectHash}",rel){AssetKind="Object",AssetHash=objectHash});
                    foreach(var assetPath in objectPaths.Distinct(StringComparer.Ordinal))rows.Add(new("Assets",assetPath,$"Container asset\nClass ID: {type}\nSerialized SHA-256: {objectHash}",rel){AssetKind="ContainerPath",AssetIdentity=assetPath,AssetHash=objectHash});
                }
            }
        }finally{manager.UnloadAll();}
    }
    private static string? DetectBundleSignature(string file,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stream=File.OpenRead(file);
        Span<byte> header=stackalloc byte[64];
        int length=0;
        while(length<header.Length){int n=stream.Read(header[length..]);if(n==0)break;length+=n;}
        int end=header[..length].IndexOf((byte)0);
        if(end<0)return null;
        var signature=System.Text.Encoding.ASCII.GetString(header[..end]);
        return signature is "UnityFS" or "UnityRaw" or "UnityWeb" or "UnityArchive"?signature:null;
    }
    public ModAnalysis Analyze(Mod mod,bool force,CancellationToken ct)
    {
        var timer=System.Diagnostics.Stopwatch.StartNew();var root=ModDetails.LocalDirectory(mod,store.Root)??throw new IOException("Local snapshot unavailable.");
        var files=Files(root,ct).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        string hash;using(var cache=new FingerprintCache(store.Root,true)){hash=FingerprintFiles(root,files,ct,cache);cache.Complete();}Diagnostic?.Invoke($"{mod.Id}: fingerprint {timer.ElapsedMilliseconds} ms; files={files.Length}; bytes={files.Sum(f=>new FileInfo(f).Length)}");timer.Restart();if(!force&&Cached(mod.Id,hash,mod.SteamManaged) is {} cached){Diagnostic?.Invoke($"Cache hit {mod.Id}: {timer.ElapsedMilliseconds} ms");return cached with{Title=mod.Title};}Diagnostic?.Invoke($"Cache miss {mod.Id}: force={force}; lookup {timer.ElapsedMilliseconds} ms");var timings=new Dictionary<string,long>();
        var findings=new List<Finding>();var units=new List<CodeUnit>();bool partial=false;
        foreach(var file in files){ct.ThrowIfCancellationRequested();var rel=Path.GetRelativePath(root,file);var ext=Path.GetExtension(file).ToLowerInvariant();var ft=System.Diagnostics.Stopwatch.StartNew();try{
            var bundleSignature=DetectBundleSignature(file,ct);
            if(bundleSignature!=null)ReadBundle(file,rel,bundleSignature,findings,ct);
            else if(ext==".cs"){if(new FileInfo(file).Length>8_000_000)throw new IOException("Source exceeds 8 MB limit.");ParseSource(File.ReadAllText(file),rel,findings,units,ct);}
            else if(ext==".dll") ReadDll(file,rel,findings);
            else if(Path.GetFileName(file).Equals("manifest.json",StringComparison.OrdinalIgnoreCase)){if(new FileInfo(file).Length>2_000_000)throw new IOException("Manifest exceeds 2 MB limit.");using var manifest=JsonDocument.Parse(File.ReadAllText(file));foreach(var field in manifest.RootElement.EnumerateObject().Where(f=>f.Name.Contains("depend",StringComparison.OrdinalIgnoreCase)||f.Name.Contains("requiredMod",StringComparison.OrdinalIgnoreCase)))findings.Add(new("Dependencies",field.Name,field.Value.ToString(),rel));}
            else if(ext==".xlsx") ReadWorkbook(file,rel,findings,ct);
            else if(ext is ".png" or ".jpg" or ".jpeg" or ".dds" or ".tga" or ".wav" or ".ogg" or ".mp3" or ".bundle" or ".unity3d" or ".asset" or ".assets" or ".prefab" or ".fbx" or ".obj" or ".mat" or ".shader" or ".xml" or ".json" or ".csv" || ext=="")findings.Add(new("Assets",Path.GetFileName(file),$"Size: {new FileInfo(file).Length:N0} bytes\nType: {(ext.Length>0?ext:"No extension")}\nScope: File inventory only",rel));
        }catch(Exception ex) when(ex is not OperationCanceledException){partial=true;findings.Add(new("Summary","Skipped file",ex.Message,rel));store.Log($"[Analysis] {mod.Id} {rel}: {ex.Message}");Diagnostic?.Invoke($"Skipped {rel}: {ex}");}finally{timings[ext]=timings.GetValueOrDefault(ext)+ft.ElapsedMilliseconds;}}
        Diagnostic?.Invoke("File processing ms by extension: "+string.Join(", ",timings.Select(x=>$"{x.Key}={x.Value}")));
        partial|=findings.Any(x=>x.Category=="Summary"&&x.Name=="Parse warning");
        findings.Insert(0,new("Summary","Coverage",$"Files scanned: {files.Length}\nEligible code blocks: {units.Count}\nScope: Syntax, file inventory and Unity bundle inspection\nGame symbols: Not resolved",""));
        var result=new ModAnalysis(mod.Id,mod.Title,hash,findings,units,partial);ct.ThrowIfCancellationRequested();Save(result,mod.SteamManaged);store.Log($"[Analysis] {mod.Id}: {findings.Count} results, {units.Count} code blocks, partial={partial}");return result;
    }
    public ModAnalysis AnalyzeVanilla(Mod mod,bool force,IProgress<string> progress,CancellationToken ct)
    {
        var path=Path.GetFullPath(mod.Folder);var status=VanillaIndex.Build(store,path,progress,ct);
        var sheetRoot=Path.Combine(path,"UBOAT_Data","Data Sheets");
        var sheets=Directory.Exists(sheetRoot)?Files(sheetRoot,ct).Where(f=>Path.GetExtension(f).Equals(".xlsx",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f,StringComparer.Ordinal).ToArray():Array.Empty<string>();
        var parts=new List<string>{"vanilla-analysis-v1",path,VanillaIndex.BuildId(path),VanillaIndex.Fingerprint(store.Root)};
        foreach(var sheet in sheets){ct.ThrowIfCancellationRequested();using var fs=File.OpenRead(sheet);parts.Add(Path.GetRelativePath(sheetRoot,sheet)+"="+Convert.ToHexString(SHA256.HashData(fs)));}
        var hash=Hash(string.Join("\n",parts));var cacheRoot=Path.Combine(store.Root,"vanilla-cache");var target=Path.Combine(cacheRoot,hash);var marker=Path.Combine(target,"complete");
        if(!force&&File.Exists(marker)&&Cached(mod.Id,hash) is {} cached&&cached.Code.Select(u=>u.Location.Split(':')[0]).Distinct().All(f=>File.Exists(Path.Combine(cacheRoot,f)))){Diagnostic?.Invoke("Vanilla analysis cache hit: "+hash);return cached;}
        Directory.CreateDirectory(target);if(File.Exists(marker))File.Delete(marker);
        var rows=new List<Finding>();var units=new List<CodeUnit>();bool partial=status.StartsWith("Possibly outdated",StringComparison.Ordinal);int count=0;
        var managed=Path.Combine(path,"UBOAT_Data","Managed");
        var modules=Directory.GetFiles(managed,"*.dll").Where(VanillaIndex.IsGameAssembly).OrderBy(f=>f,StringComparer.Ordinal).ToArray();
        if(modules.Length==0){partial=true;rows.Add(new("Summary","No game-specific modules found","Managed metadata is indexed, but no com.uboat.* or Assembly-CSharp assemblies were found.",""));}
        foreach(var file in modules){
            ct.ThrowIfCancellationRequested();var module=Path.GetFileNameWithoutExtension(file);
            try{
                using var stream=File.OpenRead(file);using var pe=new PEReader(stream);if(!pe.HasMetadata)throw new BadImageFormatException("Managed metadata missing.");
                var md=pe.GetMetadataReader();var types=md.TypeDefinitions.Where(h=>{var d=md.GetTypeDefinition(h);var name=md.GetString(d.Name);return d.GetDeclaringType().IsNil&&!name.StartsWith("<",StringComparison.Ordinal);}).ToArray();
                var decompiler=new ICSharpCode.Decompiler.CSharp.CSharpDecompiler(file,new ICSharpCode.Decompiler.DecompilerSettings{ThrowOnAssemblyResolveErrors=false}){CancellationToken=ct};
                int i=0;
                foreach(var handle in types){
                    ct.ThrowIfCancellationRequested();progress.Report($"Decompiling {module}: {++i}/{types.Length} types");
                    var d=md.GetTypeDefinition(handle);var name=md.GetString(d.Namespace)+"."+md.GetString(d.Name);
                    var rel=Path.Combine(hash,module,System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle).ToString("X8")+".cs");
                    try{
                        var source=decompiler.DecompileTypesAsString(new[]{handle});ct.ThrowIfCancellationRequested();
                        if(source.Length>8_000_000)throw new IOException("Decompiled type exceeds 8 MB character limit.");
                        var output=Path.Combine(cacheRoot,rel);Directory.CreateDirectory(Path.GetDirectoryName(output)!);File.WriteAllText(output,source);
                        ParseSource(source,rel,rows,units,ct,true);count++;
                    }catch(Exception ex) when(ex is not OperationCanceledException){partial=true;rows.Add(new("Summary","Skipped vanilla type",name+": "+ex.Message,Path.GetRelativePath(path,file)));Diagnostic?.Invoke("Skipped vanilla type "+name+": "+ex.Message);}
                }
            }catch(Exception ex) when(ex is not OperationCanceledException){partial=true;rows.Add(new("Summary","Skipped vanilla assembly",ex.Message,Path.GetRelativePath(path,file)));Diagnostic?.Invoke("Skipped vanilla assembly "+module+": "+ex.Message);}
        }
        progress.Report("Preparing vanilla metadata findings…");VanillaIndex.AddMetadataFindings(store.Root,rows,ct);
        foreach(var sheet in sheets){ct.ThrowIfCancellationRequested();var rel=Path.Combine("Data Sheets",Path.GetRelativePath(sheetRoot,sheet));progress.Report("Reading "+rel);try{ReadWorkbook(sheet,rel,rows,ct,true);}catch(Exception ex) when(ex is not OperationCanceledException){partial=true;rows.Add(new("Summary","Skipped vanilla data sheet",ex.Message,rel));}}
        partial|=rows.Any(f=>f.Category=="Summary"&&f.Name=="Parse warning");
        rows.Insert(0,new("Summary","Vanilla coverage",$"{status}\nDecompiled game modules: {modules.Length}; types: {count}\nEligible code blocks: {units.Count}\nBase Data Sheets workbooks: {sheets.Length}\nGame metadata includes all indexed managed DLLs. Code similarity uses reconstructed C# from game-specific assemblies, not original source. Harmony target matches are candidates; overload resolution and semantic Data Sheets diffs are not established.",""));
        ct.ThrowIfCancellationRequested();var report=new ModAnalysis(mod.Id,mod.Title,hash,rows,units,partial);Save(report);File.WriteAllText(marker,hash);store.Log($"[Vanilla analysis] {count} types, {units.Count} blocks, {rows.Count} findings, partial={partial}");return report;
    }
    private static void ParseSource(string text,string file,List<Finding> rows,List<CodeUnit> units,CancellationToken ct,bool vanilla=false)
    {
        var tree=CSharpSyntaxTree.ParseText(text,cancellationToken:ct);var root=tree.GetRoot(ct);string Loc(SyntaxNode n)=>file+":"+(n.GetLocation().GetLineSpan().StartLinePosition.Line+1);
        var errors=tree.GetDiagnostics(ct).Count(d=>d.Severity==DiagnosticSeverity.Error);if(errors>0)rows.Add(new("Summary","Parse warning",$"Syntax errors: {errors}\nResults may be incomplete.",file));
        foreach(var u in root.DescendantNodes().OfType<UsingDirectiveSyntax>())rows.Add(new("Dependencies",u.Name?.ToString()??"", "Namespace import (unresolved dependency)",Loc(u)));
        foreach(var t in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())rows.Add(new("Source",t.Identifier.ValueText,t.Kind() switch{SyntaxKind.ClassDeclaration=>"Class",SyntaxKind.StructDeclaration=>"Struct",SyntaxKind.InterfaceDeclaration=>"Interface",SyntaxKind.EnumDeclaration=>"Enum",SyntaxKind.RecordDeclaration=>"Record",SyntaxKind.RecordStructDeclaration=>"Record struct",_=>"Type declaration"},Loc(t)));
        foreach(var method in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>()){
            ct.ThrowIfCancellationRequested();string name=method switch{MethodDeclarationSyntax m=>m.Identifier.ValueText,ConstructorDeclarationSyntax c=>c.Identifier.ValueText,_=>method.Kind().ToString()};
            name=string.Join(".",method.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t=>t.Identifier.ValueText).Append(name));
            rows.Add(new("Source",name,method.ParameterList.ToString(),Loc(method)));
            if(vanilla&&method is MethodDeclarationSyntax vanillaMethod){
                var ns=string.Join(".",method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n=>n.Name.ToString()));
                var full=ns.Length==0?name:ns+"."+name;
                var shortType=method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                var vanillaShortName=shortType==null?name:shortType+"."+vanillaMethod.Identifier.ValueText;
                int end=method.GetLocation().GetLineSpan().EndLinePosition.Line+1;
                foreach(var target in new[]{name,full,vanillaShortName}.Distinct())rows.Add(new("Harmony",full,"Vanilla method definition (decompiled; candidate target, not a patch)\n"+method.ParameterList,Loc(method),target,EndLine:end));
            }
            var own=method.AttributeLists.SelectMany(x=>x.Attributes).Select(a=>a.ToString()).ToArray();var parent=method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();var inherited=parent?.AttributeLists.SelectMany(x=>x.Attributes).Select(a=>a.ToString()).ToArray()??[];
            var methodAttrs=method.AttributeLists.SelectMany(x=>x.Attributes).ToArray();
            var classAttrs=parent?.AttributeLists.SelectMany(x=>x.Attributes).ToArray()??[];
            string AttributeName(AttributeSyntax a)=>a.Name.ToString().Split('.').Last().Replace("Attribute", "",StringComparison.Ordinal);
            string[] patchKinds=["Prefix","Postfix","Transpiler","Finalizer"];
            string[] helperKinds=["TargetMethod","TargetMethods","Prepare","Cleanup"];
            var kind=patchKinds.FirstOrDefault(k=>methodAttrs.Any(a=>AttributeName(a)=="Harmony"+k));
            bool patchClass=classAttrs.Any(a=>AttributeName(a)=="HarmonyPatch")||methodAttrs.Any(a=>AttributeName(a)=="HarmonyPatch");
            var shortName=name.Split('.').Last();
            if(kind==null&&patchClass&&patchKinds.Contains(shortName))kind=shortName;
            bool helper=helperKinds.Any(k=>methodAttrs.Any(a=>AttributeName(a)=="Harmony"+k)||patchClass&&shortName==k);
            if(kind!=null||helper||methodAttrs.Any(a=>AttributeName(a)=="HarmonyPatch")){
                var target=PatchTarget(classAttrs.Concat(methodAttrs));
                if(target.Length==0&&parent!=null){var targets=parent.Members.OfType<MethodDeclarationSyntax>().Where(m=>m.Identifier.ValueText=="TargetMethod"||m.AttributeLists.SelectMany(a=>a.Attributes).Any(a=>AttributeName(a)=="HarmonyTargetMethod")).SelectMany(m=>m.DescendantNodes().OfType<InvocationExpressionSyntax>()).Where(i=>i.Expression.ToString() is "AccessTools.Method" or "AccessTools.DeclaredMethod").Select(i=>{var args=i.ArgumentList.Arguments;return args.Count>=2&&args[0].Expression is TypeOfExpressionSyntax t?args[1].Expression switch{LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression)=>t.Type+"."+l.Token.ValueText,InvocationExpressionSyntax n when n.Expression.ToString()=="nameof"&&n.ArgumentList.Arguments.Count==1=>t.Type+"."+n.ArgumentList.Arguments[0].Expression.ToString().Split('.').Last(),_=>""}:"";}).Where(t=>t.Length>0).Distinct().ToArray();if(targets.Length==1)target=targets[0];}
                rows.Add(new("Harmony",name,(target.Length>0?"Target: "+target:"Target: Unresolved")+"\nRole: "+(kind??(helper?"Patch helper":"Unresolved patch role"))+"\nAttributes:\n"+string.Join("\n",inherited.Concat(own))+"\nResolution: Syntax only",Loc(method),kind!=null&&!helper?target:""));
            }
            var body=(SyntaxNode?)method.Body??method.ExpressionBody;if(body!=null)AddUnit(name,Loc(method),body,units);
        }
        foreach(var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(x=>x.Expression.ToString().EndsWith(".Patch")||x.Expression.ToString().EndsWith(".PatchAll")))rows.Add(new("Harmony",call.Expression.ToString(),"Registration candidate\nExpression: "+call,Loc(call)));
        foreach(var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())foreach(var v in field.Declaration.Variables.Where(v=>v.Initializer!=null))rows.Add(new("Parameters",v.Identifier.ValueText,field.Declaration.Type+" = "+v.Initializer!.Value,Loc(v)));
        foreach(var p in root.DescendantNodes().OfType<PropertyDeclarationSyntax>().Where(p=>p.Initializer!=null))rows.Add(new("Parameters",p.Identifier.ValueText,p.Type+" = "+p.Initializer!.Value,Loc(p)));
        foreach(var l in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l=>l.IsKind(SyntaxKind.NumericLiteralExpression)||l.IsKind(SyntaxKind.TrueLiteralExpression)||l.IsKind(SyntaxKind.FalseLiteralExpression)))rows.Add(new("Parameters",l.Token.Text,"Literal candidate",Loc(l)));
        foreach(var m in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()){
            if(CommonMember(m.ToString()))continue;
            if(m.Parent is InvocationExpressionSyntax invocation&&invocation.Expression==m)continue;
            var write=m.Parent is AssignmentExpressionSyntax a&&a.Left==m||m.Parent is PrefixUnaryExpressionSyntax pre&&(pre.IsKind(SyntaxKind.PreIncrementExpression)||pre.IsKind(SyntaxKind.PreDecrementExpression))||m.Parent is PostfixUnaryExpressionSyntax post&&(post.IsKind(SyntaxKind.PostIncrementExpression)||post.IsKind(SyntaxKind.PostDecrementExpression));
            rows.Add(new("Fields",m.ToString(),write?"Possible write (syntax only)":"Member reference (type unresolved)",Loc(m)));}
    }
    private static string PatchTarget(IEnumerable<AttributeSyntax> attributes)
    {
        string type="",method="";
        foreach(var attr in attributes.Where(a=>a.Name.ToString().Split('.').Last() is "HarmonyPatch" or "HarmonyPatchAttribute")){
            if(attr.ArgumentList==null)continue;
            foreach(var arg in attr.ArgumentList.Arguments){var exp=arg.Expression;if(exp is TypeOfExpressionSyntax t&&type.Length==0)type=t.Type.ToString();else if(exp is LiteralExpressionSyntax lit&&lit.IsKind(SyntaxKind.StringLiteralExpression)&&method.Length==0)method=lit.Token.ValueText;else if(exp is InvocationExpressionSyntax inv&&inv.Expression.ToString()=="nameof"&&inv.ArgumentList.Arguments.Count==1&&method.Length==0)method=inv.ArgumentList.Arguments[0].Expression.ToString().Split('.').Last();}
        }
        return type.Length>0&&method.Length>0?type+"."+method:"";
    }
    internal static void AddUnit(string name,string loc,SyntaxNode body,List<CodeUnit> units)
    {
        var tokens=body.DescendantTokens().Where(t=>!t.IsMissing).ToArray();if(tokens.Length<30||tokens.Length>200000)return;
        var locals=body.DescendantNodes().OfType<VariableDeclaratorSyntax>().Select(x=>x.Identifier.ValueText)
            .Concat(body.DescendantNodes().OfType<ForEachStatementSyntax>().Select(x=>x.Identifier.ValueText))
            .Concat(body.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Select(x=>x.Identifier.ValueText))
            .Concat(body.DescendantNodes().OfType<CatchDeclarationSyntax>().Select(x=>x.Identifier.ValueText))
            .Concat(body.DescendantNodes().OfType<ParameterSyntax>().Select(x=>x.Identifier.ValueText))
            .Concat(body.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault()?.ParameterList.Parameters.Select(x=>x.Identifier.ValueText)??Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        var localMap=new Dictionary<string,int>();var shapeMap=new Dictionary<string,int>();
        string Rename(SyntaxToken t,Dictionary<string,int> map){if(!map.TryGetValue(t.ValueText,out int n))map[t.ValueText]=n=map.Count;return "id"+n;}
        string Raw(SyntaxToken t)=>t.RawKind+":"+t.Text;
        bool IsLocal(SyntaxToken t)=>t.IsKind(SyntaxKind.IdentifierToken)&&locals.Contains(t.ValueText)&&!(t.Parent is SimpleNameSyntax n&&n.Parent is MemberAccessExpressionSyntax ma&&ma.Name==n)&&!(t.Parent is SimpleNameSyntax sn&&sn.Parent is QualifiedNameSyntax);
        var exact=tokens.Select(Raw).ToArray();var norm=tokens.Select(t=>IsLocal(t)?Rename(t,localMap):Raw(t)).ToArray();var shape=tokens.Select(t=>t.IsKind(SyntaxKind.IdentifierToken)?Rename(t,shapeMap):Raw(t)).ToArray();
        string[] Sequences(string[] a,bool unique)=> (unique?Enumerable.Range(0,a.Length-6).Select(i=>Hash(string.Join("\u001f",a.AsSpan(i,7).ToArray()))[..16]).Distinct():Enumerable.Range(0,a.Length-6).Select(i=>Hash(string.Join("\u001f",a.AsSpan(i,7).ToArray()))[..16])).ToArray();
        var api=body.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Select(x=>x.Name.Identifier.ValueText)
            .Concat(body.DescendantNodes().OfType<TypeOfExpressionSyntax>().Select(x=>x.Type.ToString())).Distinct().OrderBy(x=>x).ToArray();
        var literals=body.DescendantNodes().OfType<LiteralExpressionSyntax>().Select(x=>x.Token.ValueText).Distinct().OrderBy(x=>x).ToArray();
        int complexity=body.DescendantNodes().Count(x=>x is IfStatementSyntax or SwitchStatementSyntax or SwitchExpressionSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ConditionalExpressionSyntax or CatchClauseSyntax);
        bool enumChain=complexity==0&&tokens.Count(t=>t.IsKind(SyntaxKind.EqualsEqualsToken))>=2&&tokens.Count(t=>t.IsKind(SyntaxKind.BarBarToken)||t.IsKind(SyntaxKind.AmpersandAmpersandToken))>=1&&body.DescendantNodes().OfType<InvocationExpressionSyntax>().Count()==0;
        bool replacementTemplate=complexity<=2&&body.DescendantNodes().OfType<YieldStatementSyntax>().Any()&&api.Contains("opcode")&&api.Contains("operand")&&api.Contains("Calls")&&body.DescendantNodes().OfType<StatementSyntax>().Count()<=12;
        bool boilerplate=enumChain||replacementTemplate||tokens.Length<60||complexity==0&&tokens.Length<100;
        units.Add(new(name,loc,Hash(string.Join("\u001f",exact)),Hash(string.Join("\u001f",shape)),tokens.Length,Sequences(norm,false),body.GetLocation().GetLineSpan().EndLinePosition.Line+1,complexity,boilerplate,Sequences(exact,true),Sequences(shape,true),api,literals));
    }
    private static void ReadDll(string file,string rel,List<Finding> rows){using var stream=File.OpenRead(file);using var pe=new PEReader(stream);if(!pe.HasMetadata){rows.Add(new("Assets",Path.GetFileName(file),"Native DLL (not inspected)",rel));return;}var md=pe.GetMetadataReader();foreach(var h in md.AssemblyReferences){var a=md.GetAssemblyReference(h);rows.Add(new("Dependencies",md.GetString(a.Name),"Assembly version: "+a.Version,rel));}foreach(var h in md.TypeDefinitions){var t=md.GetTypeDefinition(h);var name=md.GetString(t.Namespace)+"."+md.GetString(t.Name);rows.Add(new("Source",name,"DLL type metadata",rel));foreach(var mh in t.GetMethods()){var m=md.GetMethodDefinition(mh);rows.Add(new("Source",name+"."+md.GetString(m.Name),"DLL method metadata (IL not analyzed)",rel));}}}
    private static void ReadWorkbook(string file,string rel,List<Finding> rows,CancellationToken ct,bool vanilla=false)
    {
        using var zip=ZipFile.OpenRead(file);
        XDocument Load(ZipArchiveEntry entry){if(entry.Length>32_000_000)throw new IOException("Workbook XML exceeds limit.");using var stream=entry.Open();using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32_000_000});return XDocument.Load(reader);}
        var workbook=Load(zip.GetEntry("xl/workbook.xml")??throw new InvalidDataException("Workbook metadata missing."));
        var relationships=Load(zip.GetEntry("xl/_rels/workbook.xml.rels")??throw new InvalidDataException("Workbook relationships missing."));
        XNamespace ns=workbook.Root?.Name.Namespace??throw new InvalidDataException("Empty workbook metadata.");
        var relationNs=relationships.Root?.Name.Namespace??throw new InvalidDataException("Empty workbook relationships.");
        ZipArchiveEntry Part(XElement relation){
            var target=(string?)relation.Attribute("Target")??throw new InvalidDataException("Missing workbook part target.");
            if(string.Equals((string?)relation.Attribute("TargetMode"),"External",StringComparison.OrdinalIgnoreCase)||target.Contains('\\'))throw new InvalidDataException("Unsupported workbook part target.");
            var baseUri=new Uri("https://workbook.invalid/xl/workbook.xml");
            if(!Uri.TryCreate(baseUri,target,out var uri)||uri.Scheme!=baseUri.Scheme||uri.Host!=baseUri.Host||uri.Port!=baseUri.Port||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0)throw new InvalidDataException("Invalid workbook part target.");
            var path=Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            if(path.Split('/').Any(x=>x is ".." or ".")||path.Contains('\\'))throw new InvalidDataException("Invalid workbook part path.");
            return zip.GetEntry(path)??throw new InvalidDataException("Workbook part missing: "+path);
        }
        var relations=relationships.Root!.Elements(relationNs+"Relationship").ToArray();
        bool IsType(XElement r,string type)=>((string?)r.Attribute("Type"))?.EndsWith("/"+type,StringComparison.Ordinal)==true;
        var shared=relations.FirstOrDefault(r=>IsType(r,"sharedStrings"));
        var strings=shared!=null?Load(Part(shared)).Descendants(ns+"si").Select(e=>string.Concat(e.Descendants(ns+"t").Select(x=>x.Value))).ToArray():[];
        foreach(var sheet in workbook.Root!.Element(ns+"sheets")?.Elements(ns+"sheet")??Enumerable.Empty<XElement>()){
            ct.ThrowIfCancellationRequested();
            var name=(string?)sheet.Attribute("name")??throw new InvalidDataException("Worksheet name missing.");
            var id=sheet.Attributes().FirstOrDefault(a=>a.Name.LocalName=="id"&&a.Name.NamespaceName.EndsWith("/relationships",StringComparison.Ordinal))?.Value??throw new InvalidDataException("Worksheet relationship ID missing.");
            var relation=relations.SingleOrDefault(r=>(string?)r.Attribute("Id")==id)??throw new InvalidDataException("Worksheet relationship missing: "+name);
            if(!IsType(relation,"worksheet"))continue;
            var worksheet=Load(Part(relation));
            if(worksheet.Root?.Name!=ns+"worksheet")throw new InvalidDataException("Invalid worksheet: "+name);
            foreach(var c in worksheet.Root.Element(ns+"sheetData")?.Descendants(ns+"c")??Enumerable.Empty<XElement>()){
                ct.ThrowIfCancellationRequested();var value=c.Element(ns+"v")?.Value??string.Concat(c.Descendants(ns+"t").Select(x=>x.Value));
                if((string?)c.Attribute("t")=="s"){
                    if(!int.TryParse(value,out int n)||n<0||n>=strings.Length)throw new InvalidDataException("Invalid shared string index: "+name);
                    value=strings[n];
                }
                var formula=c.Element(ns+"f")?.Value;if(formula!=null)value="="+formula;
                if(value.Length>0)rows.Add(new("Data Sheets",name+" / "+(string?)c.Attribute("r"),value+(vanilla?"\nScope: Vanilla cell inventory":"\nScope: Cell inventory (not compared with vanilla)"),rel));
            }
        }
    }
    // Rare semantic shingles propose candidates; structural hashes retain diagnostic matches.
    // Common shingles cannot, by themselves, create a high-confidence finding.
    public static Dictionary<string,List<SimilarityHit>> ComparePairs(IReadOnlyList<ModAnalysis> reports,string? selectedId,IProgress<string> progress,CancellationToken ct,Action<string>? diagnostic=null)
    {
        var phase=System.Diagnostics.Stopwatch.StartNew();long proposed=0,scored=0,aligned=0,boiler=0,weak=0,lowOverlap=0,removed=0;
        if(selectedId!=null&&!reports.Any(x=>x.Id==selectedId))throw new InvalidOperationException("Selected mod analysis is unavailable.");
        var result=reports.ToDictionary(x=>x.Id,_=>new List<SimilarityHit>());
        var blocks=reports.SelectMany((r,i)=>r.Code.Select(c=>(Report:r,Mod:i,Unit:c))).ToArray();
        var postings=new Dictionary<string,int>(StringComparer.Ordinal);var multiple=new Dictionary<string,List<int>>(StringComparer.Ordinal);var shapes=new Dictionary<string,List<int>>(StringComparer.Ordinal);
        for(int i=0;i<blocks.Length;i++){
            ct.ThrowIfCancellationRequested();var unit=blocks[i].Unit;
            foreach(var key in unit.Shingles.Distinct()){if(postings.TryAdd(key,i))continue;if(!multiple.TryGetValue(key,out var list))multiple[key]=list=[postings[key]];if(list.Count<=128)list.Add(i);}
            if(!shapes.TryGetValue(unit.Normalized,out var group))shapes[unit.Normalized]=group=[];group.Add(i);
            if(i%200==0)progress.Report($"Indexing code: {i}/{blocks.Length} blocks.");
        }
        int rareLimit=Math.Max(2,Math.Min(12,(int)Math.Ceiling(reports.Count*.10)));
        int singleton=postings.Count-multiple.Count;postings.Clear();postings.TrimExcess();foreach(var key in multiple.Keys.ToArray()){ct.ThrowIfCancellationRequested();var list=multiple[key];if(list.Count>128||list.Select(i=>blocks[i].Mod).Distinct().Count()>rareLimit){multiple.Remove(key);removed++;}}
        diagnostic?.Invoke($"Index: {phase.ElapsedMilliseconds} ms; blocks={blocks.Length}; rare keys={multiple.Count}; singleton keys discarded={singleton}; frequent keys discarded={removed}; managed bytes={GC.GetTotalMemory(false)}; shape keys={shapes.Count}; rare limit={rareLimit}");phase.Restart();
        static double Jaccard(IEnumerable<string> a,IEnumerable<string> b){var aa=a.ToHashSet();var bb=b.ToHashSet();int n=aa.Intersect(bb).Count();return aa.Count+bb.Count-n==0?0:(double)n/(aa.Count+bb.Count-n);}
        static int LongestRun(string[] a,string[] b){var positions=new Dictionary<string,List<int>>();for(int i=0;i<b.Length;i++){if(!positions.TryGetValue(b[i],out var list))positions[b[i]]=list=[];if(list.Count<64)list.Add(i);}var prev=new Dictionary<int,int>();int best=0;foreach(var key in a){var next=new Dictionary<int,int>();if(positions.TryGetValue(key,out var list))foreach(int i in list){int len=prev.GetValueOrDefault(i-1)+1;next[i]=len;best=Math.Max(best,len);}prev=next;}return best==0?0:best+6;}
        var timer=System.Diagnostics.Stopwatch.StartNew();int done=0,total=selectedId==null?blocks.Length:blocks.Count(x=>x.Report.Id==selectedId);
        for(int i=0;i<blocks.Length;i++){
            ct.ThrowIfCancellationRequested();var left=blocks[i];if(selectedId!=null&&left.Report.Id!=selectedId)continue;
            var a=left.Unit;var candidates=new Dictionary<int,int>();
            bool Eligible(int j)=>blocks[j].Mod!=left.Mod&&(selectedId!=null||j>i);
            foreach(var key in a.Shingles.Distinct()){ct.ThrowIfCancellationRequested();if(multiple.TryGetValue(key,out var list))foreach(int j in list)if(Eligible(j))candidates[j]=candidates.GetValueOrDefault(j)+1;}
            if(shapes.TryGetValue(a.Normalized,out var group))foreach(int j in group)if(Eligible(j))candidates.TryAdd(j,0);
            proposed+=candidates.Count;foreach(var pair in candidates){
                ct.ThrowIfCancellationRequested();var right=blocks[pair.Key];var b=right.Unit;bool exact=a.Exact==b.Exact,shape=a.Normalized==b.Normalized;
                if(!shape&&pair.Value<10){weak++;continue;}
                scored++;int shared=a.Shingles.Distinct().Intersect(b.Shingles).Count();int min=Math.Min(a.Shingles.Distinct().Count(),b.Shingles.Distinct().Count());
                double normalized=Jaccard(a.Shingles,b.Shingles),coverage=min==0?0:(double)shared/min,structural=Jaccard(a.StructuralShingles??[],b.StructuralShingles??[]);
                double literal=Jaccard(a.Literals??[],b.Literals??[]),api=Jaccard(a.Api??[],b.Api??[]),exactScore=Jaccard(a.ExactShingles??[],b.ExactShingles??[]);
                bool boilerplate=a.Boilerplate&&b.Boilerplate; if(!shape&&!exact&&normalized<.50&&coverage<.70){lowOverlap++;continue;}
                aligned++;int run=LongestRun(a.Shingles,b.Shingles);double rarity=min==0?0:(double)pair.Value/min;int confidence=0;
                if(!boilerplate){if(Math.Min(a.TokenCount,b.TokenCount)>=60&&pair.Value>=18&&run>=24&&coverage>=.55&&(normalized>=.40||coverage>=.85&&run>=40))confidence=2;
                    if(confidence>=2&&pair.Value>=25&&run>=40&&coverage>=.75&&(api>=.45||exactScore>=.60)&&rarity>=.15)confidence=3;
                    if(confidence>=3&&Math.Min(a.TokenCount,b.TokenCount)>=100&&run>=80&&coverage>=.90&&normalized>=.80&&rarity>=.25&&(exact||api>=.65))confidence=4;
                    if(confidence==0)confidence=1;}
                if(boilerplate){boiler++;continue;}
                string kind=boilerplate?"Common or simple pattern":exact?"Exact tokens":shape?"Structural match":normalized>=.65?"Similar code":"Possible contained code";
                string score=$"Exact token sequence similarity: {exactScore:P0}\nLocal-normalized similarity: {normalized:P0}\nStructural similarity: {structural:P0}\nShared sequence coverage: {coverage:P0}\nAPI candidate similarity: {api:P0}\nLiteral similarity: {literal:P0}\nRare shared sequences: {pair.Value}\nLongest aligned span: {run} tokens\nComplexity (control-flow nodes): {a.Complexity} / {b.Complexity}\nConfidence is a heuristic, not a probability.";
                result[left.Report.Id].Add(new(right.Report.Id,right.Report.Title,kind,score,a.Location,b.Location,a.Name,b.Name,confidence,a.EndLine,b.EndLine));
                result[right.Report.Id].Add(new(left.Report.Id,left.Report.Title,kind,score,b.Location,a.Location,b.Name,a.Name,confidence,b.EndLine,a.EndLine));
            }
            done++;if(timer.ElapsedMilliseconds>=200){progress.Report($"Comparing code: {done} of {total} blocks.");timer.Restart();}
        }
        diagnostic?.Invoke($"Scoring: {phase.ElapsedMilliseconds} ms; candidates={proposed}; scored={scored}; aligned={aligned}; boilerplate excluded={boiler}; insufficient rare keys={weak}; insufficient overlap={lowOverlap}; managed bytes={GC.GetTotalMemory(false)}");
        foreach(var id in result.Keys.ToArray())result[id]=result[id].OrderByDescending(x=>x.Confidence).ThenBy(x=>x.OtherMod).ThenBy(x=>x.Location).ToList();
        progress.Report($"Comparison complete: {result.Values.Sum(x=>(long)x.Count)/2} candidate block pairs.");return result;
    }
}
