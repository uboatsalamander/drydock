// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace DryDock;
internal static class GameLocalMods
{
    internal const string Prefix="local:";
    internal static bool ValidId(string id)=>id.StartsWith(Prefix,StringComparison.Ordinal)&&id.Length>Prefix.Length&&id[Prefix.Length..].IndexOfAny(Path.GetInvalidFileNameChars())<0&&id[Prefix.Length..] is not ("." or "..");
    internal static string? LocalDirectory(Mod mod)
    {
        if(!mod.GameLocal||!ValidId(mod.Id)||!Path.IsPathFullyQualified(mod.Folder))return null;
        var path=Path.GetFullPath(mod.Folder);
        return string.Equals(Path.GetFileName(path),mod.Id[Prefix.Length..],StringComparison.OrdinalIgnoreCase)&&SteamRepository.SafeDirectory(path)?path:null;
    }
    internal static List<Mod> Read(Store store)
    {
        var result=new List<Mod>();
        try
        {
            var root=Path.Combine(GameModOrder.Resolve(store.Settings),"Mods");
            if(!SteamRepository.SafeDirectory(root))return result;
            foreach(var path in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if(!SteamRepository.SafeDirectory(path))continue;
                    var manifest=Path.Combine(path,"manifest.json");
                    if(!File.Exists(manifest)||(File.GetAttributes(manifest)&FileAttributes.ReparsePoint)!=0||new FileInfo(manifest).Length>2_000_000)continue;
                    using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
                    string key=Path.GetFileName(path),title=key,author="";
                    foreach(var prop in doc.RootElement.EnumerateObject())
                    {
                        if((prop.Name.Equals("name",StringComparison.OrdinalIgnoreCase)||prop.Name.Equals("title",StringComparison.OrdinalIgnoreCase))&&prop.Value.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(prop.Value.GetString()))title=prop.Value.GetString()!;
                        if(prop.Name.Equals("author",StringComparison.OrdinalIgnoreCase))author=prop.Value.ToString();
                    }
                    result.Add(new Mod(Prefix+key,title,0,0,"Local mod (read-only)",path,0,author,"",false,true));
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){store.Log("[Local mods] "+ex.Message);}
            }
        }catch(Exception ex){store.Log("[Local mods] "+ex.Message);}
        return result;
    }
}
