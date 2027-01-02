// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Text.Json;

namespace DryDock;
internal sealed class GameModOrder
{
    internal string Root {get;init;}="";
    internal string Status {get;init;}="Configuration unavailable.";
    internal bool Known {get;init;}
    private readonly Dictionary<string,int> ranks=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,List<string>> localKeys=new(StringComparer.OrdinalIgnoreCase);
    internal static string DefaultRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"AppData","LocalLow","Deep Water Studio","UBOAT");
    internal static string Resolve(Settings settings)
    {
        if(!string.IsNullOrWhiteSpace(settings.GameDataPath))return Path.GetFullPath(settings.GameDataPath);
        return Detect();
    }
    internal static string Detect()
    {
        // Prefer normal game configuration. A custom Flotilla folder is used only
        // when there is no normal modlist and the custom location is unambiguous.
        if(File.Exists(Path.Combine(DefaultRoot,"modlist.txt")))return DefaultRoot;
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var app in new[]{"Flotilla","FlotillaImportTest"})
        {
            try
            {
                var file=Path.Combine(local,app,"settings.json");
                if(!File.Exists(file))continue;
                using var doc=JsonDocument.Parse(File.ReadAllText(file));
                if(doc.RootElement.TryGetProperty("DataFolder",out var field)&&field.ValueKind==JsonValueKind.String&&field.GetString() is {Length:>0} path&&Path.IsPathFullyQualified(path)&&File.Exists(Path.Combine(path,"modlist.txt")))candidates.Add(Path.GetFullPath(path));
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException){}
        }
        return candidates.Count==1?candidates.Single():DefaultRoot;
    }
    internal static GameModOrder Read(Store store)
    {
        string root="";
        try
        {
            root=Resolve(store.Settings);var file=Path.Combine(root,"modlist.txt");
            if(!File.Exists(file))return new(){Root=root,Status="modlist.txt not found. Order is unknown."};
            var result=new GameModOrder{Root=root,Known=true,Status="Mod list available."};
            int index=0;
            foreach(var raw in File.ReadLines(file))
            {
                var key=raw.Trim();if(key.Length==0)continue;
                if(key.Any(char.IsControl)||key.Contains('/')||key.Contains('\\'))throw new InvalidDataException("Invalid modlist entry: "+key);
                if(key.StartsWith("#",StringComparison.Ordinal)||key.StartsWith("//",StringComparison.Ordinal)||key.StartsWith(";",StringComparison.Ordinal))throw new InvalidDataException("Unsupported modlist entry: "+key);
                if(!result.ranks.TryAdd(key,++index))throw new InvalidDataException("Duplicate modlist entry: "+key);
            }
            // Named local folders can be associated with a Workshop ID only
            // through explicit manifest metadata, never through title matching.
            var mods=Path.Combine(root,"Mods");
            if(Directory.Exists(mods))
                foreach(var folder in Directory.EnumerateDirectories(mods))
                {
                    var key=Path.GetFileName(folder);
                    if(!result.ranks.ContainsKey(key))continue;
                    try
                    {
                        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
                        var manifest=Path.Combine(folder,"manifest.json");
                        if(!File.Exists(manifest)||(File.GetAttributes(manifest)&FileAttributes.ReparsePoint)!=0||new FileInfo(manifest).Length>2_000_000)continue;
                        using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
                        foreach(var prop in doc.RootElement.EnumerateObject())
                        {
                            if(!prop.Name.Equals("steamId",StringComparison.OrdinalIgnoreCase)&&!prop.Name.Equals("workshopId",StringComparison.OrdinalIgnoreCase))continue;
                            if(!ulong.TryParse(prop.Value.ToString(),out var id)||id==0)continue;
                            var sid=id.ToString();
                            if(!result.localKeys.TryGetValue(sid,out var keys))result.localKeys[sid]=keys=[];
                            if(!keys.Contains(key,StringComparer.OrdinalIgnoreCase))keys.Add(key);
                        }
                    }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){}
                }
            return result;
        }
        catch(Exception ex){store.Log("[Mod order] "+ex.Message);return new(){Root=root,Status="Could not read modlist: "+ex.Message};}
    }
    internal int? Rank(Mod mod)
    {
        if(!Known||mod.Id==VanillaIndex.Id)return null;
        if(mod.GameLocal)return ranks.TryGetValue(mod.Id[GameLocalMods.Prefix.Length..],out var local)?local:null;
        if(mod.SteamManaged)return ranks.TryGetValue("steam:"+mod.Id,out var steam)?steam:null;
        var matches=new List<int>();
        if(ranks.TryGetValue("steam:"+mod.Id,out var s))matches.Add(s);
        if(ranks.TryGetValue(mod.Id,out var l))matches.Add(l);
        if(localKeys.TryGetValue(mod.Id,out var keys))foreach(var key in keys)if(ranks.TryGetValue(key,out var rank))matches.Add(rank);
        return matches.Count==0?null:matches.Min();
    }
    internal int EnabledCount=>ranks.Count;
    internal int SortRank(Mod mod)=>Rank(mod)??int.MaxValue;
    internal string Display(Mod mod)=>mod.Id==VanillaIndex.Id?"—":!Known?"Unknown":Rank(mod) is int rank?rank.ToString():"Disabled";
}
