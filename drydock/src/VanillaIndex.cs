// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
namespace DryDock;
internal static class VanillaIndex
{
    internal const string Id="vanilla:uboat";
    const int Revision=1;
    internal static bool Valid(string p)=>!string.IsNullOrWhiteSpace(p)&&File.Exists(Path.Combine(p,"UBOAT.exe"))&&Directory.Exists(Path.Combine(p,"UBOAT_Data","Managed"));
    static string? Match(string text,string key)=>Regex.Match(text,"\""+Regex.Escape(key)+"\"\\s*\"([^\"]*)\"",RegexOptions.IgnoreCase) is {Success:true} m?m.Groups[1].Value.Replace("\\\\","\\"):null;
    internal static string BuildId(string p)=>ReadManifest(Path.Combine(p,"..","..","appmanifest_494840.acf"),"buildid")??"Unknown";
    static string? ReadManifest(string p,string key)=>File.Exists(p)?Match(File.ReadAllText(p),key):null;
    internal static string? Detect(string configured)
    {
        if(Valid(configured))return Path.GetFullPath(configured);
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var key in new[]{@"HKEY_CURRENT_USER\Software\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam"})
            foreach(var name in new[]{"SteamPath","InstallPath"})if(Registry.GetValue(key,name,null) is string s)roots.Add(s);
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"));
        foreach(var root in roots.ToArray()) {var f=Path.Combine(root,"steamapps","libraryfolders.vdf");if(File.Exists(f))foreach(System.Text.RegularExpressions.Match m in Regex.Matches(File.ReadAllText(f),"\"path\"\\s*\"([^\"]+)\""))roots.Add(m.Groups[1].Value.Replace("\\\\","\\"));}
        foreach(var root in roots){var apps=Path.Combine(root,"steamapps");var dir=ReadManifest(Path.Combine(apps,"appmanifest_494840.acf"),"installdir")??"UBOAT";var p=Path.Combine(apps,"common",dir);if(Valid(p))return Path.GetFullPath(p);}return null;
    }
    static SqliteConnection Open(string root){var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"vanilla.sqlite")}.ToString());c.Open();return c;}
    static object? Exec(SqliteConnection c,SqliteTransaction? t,string sql,params object[] args){using var q=c.CreateCommand();q.Transaction=t;q.CommandText=sql;for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$p"+i,args[i]);return q.ExecuteScalar();}
    internal static string Build(Store store,string path,IProgress<string> progress,CancellationToken ct)
    {
        if(!Valid(path))throw new InvalidDataException("Invalid UBOAT installation.");var timer=System.Diagnostics.Stopwatch.StartNew();var build=BuildId(path);using var c=Open(store.Root);using var t=c.BeginTransaction();
        if(Convert.ToInt32(Exec(c,t,"PRAGMA user_version"))!=Revision){Exec(c,t,"DROP TABLE IF EXISTS symbols; DROP TABLE IF EXISTS assemblies; DROP TABLE IF EXISTS baseline;");Exec(c,t,"PRAGMA user_version=1");}
        Exec(c,t,"CREATE TABLE IF NOT EXISTS assemblies(path TEXT PRIMARY KEY,name TEXT,hash TEXT,size INTEGER,stamp INTEGER,mvid TEXT); CREATE TABLE IF NOT EXISTS symbols(path TEXT,kind TEXT,type TEXT,name TEXT,signature TEXT,flags TEXT,token INTEGER); CREATE INDEX IF NOT EXISTS symbol_path ON symbols(path); CREATE TABLE IF NOT EXISTS baseline(path TEXT,build TEXT,indexed TEXT,skipped INTEGER);");
        var files=Directory.GetFiles(Path.Combine(path,"UBOAT_Data","Managed"),"*.dll").OrderBy(x=>x).ToArray();var seen=new HashSet<string>();int skipped=0,reused=0,done=0;
        foreach(var file in files){ct.ThrowIfCancellationRequested();var rel=Path.GetRelativePath(path,file);seen.Add(rel);progress.Report($"Vanilla index {++done}/{files.Length}: {Path.GetFileName(file)}");using var stream=File.OpenRead(file);var hash=Convert.ToHexString(SHA256.HashData(stream));stream.Position=0;var info=new FileInfo(file);
            if(Equals(Exec(c,t,"SELECT hash FROM assemblies WHERE path=$p0",rel),hash)){reused++;Exec(c,t,"UPDATE assemblies SET stamp=$p1,size=$p2 WHERE path=$p0",rel,info.LastWriteTimeUtc.Ticks,info.Length);continue;}
            Exec(c,t,"DELETE FROM symbols WHERE path=$p0; DELETE FROM assemblies WHERE path=$p0",rel);
            try{using var pe=new PEReader(stream);if(!pe.HasMetadata)throw new BadImageFormatException("No managed metadata");var r=pe.GetMetadataReader();var provider=new Names();var name=r.IsAssembly?r.GetString(r.GetAssemblyDefinition().Name):Path.GetFileName(file);var mvid=r.GetGuid(r.GetModuleDefinition().Mvid).ToString();
                Exec(c,t,"INSERT INTO assemblies VALUES($p0,$p1,$p2,$p3,$p4,$p5)",rel,name,hash,info.Length,info.LastWriteTimeUtc.Ticks,mvid);
                using var insert=c.CreateCommand();insert.Transaction=t;insert.CommandText="INSERT INTO symbols VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)";for(int i=0;i<7;i++)insert.Parameters.AddWithValue("$p"+i,"");
                void Add(string kind,string type,string n,string sig,string flags,EntityHandle h){object[] values={rel,kind,type,n,sig,flags,System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(h)};for(int i=0;i<7;i++)insert.Parameters[i].Value=values[i];insert.ExecuteNonQuery();}
                foreach(var h in r.TypeDefinitions){ct.ThrowIfCancellationRequested();var d=r.GetTypeDefinition(h);var type=provider.GetTypeFromDefinition(r,h,0);var bases=new[]{d.BaseType}.Concat(d.GetInterfaceImplementations().Select(i=>r.GetInterfaceImplementation(i).Interface)).Where(x=>!x.IsNil).Select(x=>provider.Resolve(r,x));Add("Type",type,r.GetString(d.Name),string.Join(", ",bases),d.Attributes.ToString(),h);
                    foreach(var mh in d.GetMethods()){var m=r.GetMethodDefinition(mh);var s=m.DecodeSignature(provider,null);var n=r.GetString(m.Name);var parameters=m.GetParameters().Select(x=>r.GetParameter(x)).Where(x=>x.SequenceNumber>0).ToDictionary(x=>(int)x.SequenceNumber,x=>r.GetString(x.Name));Add(n is ".ctor" or ".cctor"?"Constructor":"Method",type,n,$"{s.ReturnType} {n}`{s.GenericParameterCount}({string.Join(", ",s.ParameterTypes.Select((x,i)=>x+" "+parameters.GetValueOrDefault(i+1,"")))})",m.Attributes.ToString(),mh);}
                    foreach(var fh in d.GetFields()){var f=r.GetFieldDefinition(fh);Add("Field",type,r.GetString(f.Name),f.DecodeSignature(provider,null),f.Attributes.ToString(),fh);}
                    foreach(var ph in d.GetProperties()){var p=r.GetPropertyDefinition(ph);var s=p.DecodeSignature(provider,null);var a=p.GetAccessors();var flags=string.Join(" / ",new[]{a.Getter,a.Setter}.Where(x=>!x.IsNil).Select(x=>r.GetMethodDefinition(x).Attributes.ToString()));Add("Property",type,r.GetString(p.Name),s.ReturnType+" ("+string.Join(", ",s.ParameterTypes)+")",flags,ph);}
                }
            }catch(BadImageFormatException ex){skipped++;Exec(c,t,"DELETE FROM symbols WHERE path=$p0; DELETE FROM assemblies WHERE path=$p0",rel);store.Log($"[Vanilla] Skipped {rel}: {ex.Message}");}
        }
        var old=new List<string>();using(var q=c.CreateCommand()){q.Transaction=t;q.CommandText="SELECT path FROM assemblies";using var rd=q.ExecuteReader();while(rd.Read())old.Add(rd.GetString(0));}foreach(var p in old.Where(x=>!seen.Contains(x)))Exec(c,t,"DELETE FROM symbols WHERE path=$p0; DELETE FROM assemblies WHERE path=$p0",p);
        Exec(c,t,"DELETE FROM baseline; INSERT INTO baseline VALUES($p0,$p1,$p2,$p3)",path,build,DateTimeOffset.UtcNow.ToString("O"),skipped);ct.ThrowIfCancellationRequested();t.Commit();var result=Status(store.Root,path);store.Log($"[Vanilla] {timer.ElapsedMilliseconds}ms; reused={reused}; bytes={new FileInfo(Path.Combine(store.Root,"vanilla.sqlite")).Length}; {result}");return result;
    }
    internal static string Status(string root,string path){if(!File.Exists(Path.Combine(root,"vanilla.sqlite")))return "Not indexed";using var c=Open(root);if(Convert.ToInt32(Exec(c,null,"PRAGMA user_version"))!=Revision)return "Index schema outdated";using var q=c.CreateCommand();q.CommandText="SELECT path,build,indexed,skipped FROM baseline";using var r=q.ExecuteReader();if(!r.Read())return "Not indexed";var stale=!Valid(path)||!string.Equals(path,r.GetString(0),StringComparison.OrdinalIgnoreCase)||BuildId(path)!=r.GetString(1);var result=$"Build {r.GetString(1)} | Indexed {r.GetString(2)} | Skipped {r.GetInt32(3)}";r.Close();q.CommandText="SELECT path,size,stamp FROM assemblies";using(var a=q.ExecuteReader()){int count=0;while(a.Read()){count++;var f=new FileInfo(Path.Combine(path,a.GetString(0)));if(!f.Exists||f.Length!=a.GetInt64(1)||f.LastWriteTimeUtc.Ticks!=a.GetInt64(2))stale=true;}if(Valid(path)&&Directory.GetFiles(Path.Combine(path,"UBOAT_Data","Managed"),"*.dll").Length!=count)stale=true;result+=$" | {count} assemblies";}q.CommandText="SELECT kind,count(*) FROM symbols GROUP BY kind";using(var s=q.ExecuteReader())while(s.Read())result+=$" | {s.GetInt64(1)} {s.GetString(0)}";return (stale?"Possibly outdated / incomplete | ":"Index available | ")+result;}
    internal static bool IsGameAssembly(string path){var name=Path.GetFileName(path);return name.StartsWith("com.uboat.",StringComparison.OrdinalIgnoreCase)||name.StartsWith("Assembly-CSharp",StringComparison.OrdinalIgnoreCase);}
    internal static bool MatchesFiles(string root,string path,CancellationToken ct)
    {
        if(!Valid(path)||!File.Exists(Path.Combine(root,"vanilla.sqlite")))return false;
        using var c=Open(root);if(Convert.ToInt32(Exec(c,null,"PRAGMA user_version"))!=Revision)return false;
        using var q=c.CreateCommand();q.CommandText="SELECT path,build,skipped FROM baseline";
        using(var rd=q.ExecuteReader()){if(!rd.Read()||!string.Equals(path,rd.GetString(0),StringComparison.OrdinalIgnoreCase)||BuildId(path)!=rd.GetString(1)||rd.GetInt32(2)!=0)return false;}
        q.CommandText="SELECT path,hash FROM assemblies";var known=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using(var rd=q.ExecuteReader())while(rd.Read())known.Add(rd.GetString(0),rd.GetString(1));
        var files=Directory.GetFiles(Path.Combine(path,"UBOAT_Data","Managed"),"*.dll");
        if(files.Length!=known.Count)return false;
        foreach(var file in files){ct.ThrowIfCancellationRequested();if(!known.TryGetValue(Path.GetRelativePath(path,file),out var hash))return false;using var stream=File.OpenRead(file);if(Convert.ToHexString(SHA256.HashData(stream))!=hash)return false;}
        return true;
    }
    internal static string Fingerprint(string root){using var c=Open(root);using var q=c.CreateCommand();q.CommandText="SELECT path,hash FROM assemblies ORDER BY path";using var rd=q.ExecuteReader();var items=new List<string>();while(rd.Read())items.Add(rd.GetString(0)+"="+rd.GetString(1));return string.Join("\n",items);}
    internal static void AddMetadataFindings(string root,List<Finding> rows,CancellationToken ct){
        using var c=Open(root);using var q=c.CreateCommand();q.CommandText="SELECT path,kind,type,name,signature,flags,token FROM symbols ORDER BY path,token";using var rd=q.ExecuteReader();
        var targets=rows.Where(f=>f.Category=="Harmony"&&f.Target.Length>0).Select(f=>f.Target).ToHashSet(StringComparer.Ordinal);
        while(rd.Read()){
            ct.ThrowIfCancellationRequested();var path=rd.GetString(0);var kind=rd.GetString(1);var type=rd.GetString(2);var name=rd.GetString(3);var signature=rd.GetString(4);var detail=$"{kind}: {signature}\nFlags: {rd.GetString(5)}\nMetadata token: 0x{rd.GetInt32(6):X8}\nAssembly: {path}";
            var qualified=kind=="Type"?type:type+"."+name;
            rows.Add(new Finding("Source",qualified,detail,path));
            if(!IsGameAssembly(path))continue;
            var shortType=type.Split('.').Last().Replace('+','.');
            var fullType=type.Replace('+','.');
            if(kind=="Method"&&name.Length>0&&!name.StartsWith("<",StringComparison.Ordinal)){
                foreach(var target in new[]{fullType+"."+name,shortType+"."+name}.Distinct())if(targets.Add(target))rows.Add(new Finding("Harmony",qualified,"Vanilla method definition (metadata fallback; overload resolution not established)\n"+detail,path,target));
            }else if(kind is "Field" or "Property"){
                rows.Add(new Finding("Fields",fullType+"."+name,"Vanilla member declaration\n"+detail,path));
                if(shortType!=fullType)rows.Add(new Finding("Fields",shortType+"."+name,"Vanilla member declaration\n"+detail,path));
            }
        }
    }
    sealed class Names:ISignatureTypeProvider<string,object?>
    {
        public string Resolve(MetadataReader r,EntityHandle h)=>h.Kind switch{HandleKind.TypeDefinition=>GetTypeFromDefinition(r,(TypeDefinitionHandle)h,0),HandleKind.TypeReference=>GetTypeFromReference(r,(TypeReferenceHandle)h,0),HandleKind.TypeSpecification=>GetTypeFromSpecification(r,null,(TypeSpecificationHandle)h,0),_=>"?"};
        public string GetTypeFromDefinition(MetadataReader r,TypeDefinitionHandle h,byte k){var d=r.GetTypeDefinition(h);var n=r.GetString(d.Name);var parent=d.GetDeclaringType();return !parent.IsNil?GetTypeFromDefinition(r,parent,k)+"+"+n:Join(r.GetString(d.Namespace),n);}
        public string GetTypeFromReference(MetadataReader r,TypeReferenceHandle h,byte k){var d=r.GetTypeReference(h);var n=r.GetString(d.Name);return d.ResolutionScope.Kind==HandleKind.TypeReference?GetTypeFromReference(r,(TypeReferenceHandle)d.ResolutionScope,k)+"+"+n:Join(r.GetString(d.Namespace),n);}
        static string Join(string ns,string n)=>ns.Length==0?n:ns+"."+n;
        public string GetTypeFromSpecification(MetadataReader r,object? c,TypeSpecificationHandle h,byte k)=>r.GetTypeSpecification(h).DecodeSignature(this,c);
        public string GetArrayType(string e,ArrayShape s)=>e+"["+new string(',',s.Rank-1)+"]";
        public string GetSZArrayType(string e)=>e+"[]";public string GetByReferenceType(string e)=>e+"&";public string GetPointerType(string e)=>e+"*";public string GetPinnedType(string e)=>e+" pinned";
        public string GetPrimitiveType(PrimitiveTypeCode t)=>"System."+t;public string GetGenericMethodParameter(object? c,int i)=>"!!"+i;public string GetGenericTypeParameter(object? c,int i)=>"!"+i;
        public string GetGenericInstantiation(string g,ImmutableArray<string> a)=>g+"<"+string.Join(",",a)+">";
        public string GetModifiedType(string m,string u,bool required)=>u+(required?" modreq(":" modopt(")+m+")";
        public string GetFunctionPointerType(MethodSignature<string> s)=>"fnptr "+s.ReturnType+"("+string.Join(",",s.ParameterTypes)+")";
    }
}
