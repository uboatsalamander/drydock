// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DryDock;
internal static class SteamRepository
{
    internal const string AppId="494840";
    internal static bool Valid(string path)=>!string.IsNullOrWhiteSpace(path)&&File.Exists(Path.Combine(path,"steam.exe"))&&Directory.Exists(Path.Combine(path,"steamapps"));
    internal static string? Detect(string configured)
    {
        if(Valid(configured))return Path.GetFullPath(configured);
        var candidates=new List<string>();
        foreach(var key in new[]{@"HKEY_CURRENT_USER\Software\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam"})
            foreach(var name in new[]{"SteamPath","InstallPath"})
                try{if(Registry.GetValue(key,name,null) is string s)candidates.Add(s);}catch(System.Security.SecurityException){}catch(UnauthorizedAccessException){}
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Steam"));
        return candidates.FirstOrDefault(Valid) is {} root?Path.GetFullPath(root):null;
    }
    internal static string[] Libraries(string steam)
    {
        if(!Valid(steam))return [];
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Path.GetFullPath(steam)};
        var config=Path.Combine(steam,"steamapps","libraryfolders.vdf");
        if(File.Exists(config))
        {
            foreach(Match m in Regex.Matches(File.ReadAllText(config),@"""path""\s*""([^""]+)""",RegexOptions.IgnoreCase))
            {
                var path=m.Groups[1].Value.Replace(@"\\",@"\");
                if(Path.IsPathFullyQualified(path)&&Directory.Exists(Path.Combine(path,"steamapps")))roots.Add(Path.GetFullPath(path));
            }
        }
        return roots.ToArray();
    }
    internal static string[] WorkshopRoots(string steam,string game)
    {
        // Prefer the library containing the configured UBOAT installation; inspect other libraries too.
        return Libraries(steam).OrderByDescending(lib=>!string.IsNullOrWhiteSpace(game)&&Path.GetFullPath(game).StartsWith(Path.TrimEndingDirectorySeparator(Path.Combine(lib,"steamapps","common"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(lib=>File.Exists(Path.Combine(lib,"steamapps","appmanifest_"+AppId+".acf")))
            .Select(lib=>Path.Combine(lib,"steamapps","workshop","content",AppId))
            .Where(Directory.Exists).ToArray();
    }
    internal static bool SafeDirectory(string path)
    {
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
            if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    internal static string? LocalDirectory(Mod mod)
    {
        if(!mod.SteamManaged||!Path.IsPathFullyQualified(mod.Folder)||!ulong.TryParse(mod.Id,out var id)||id==0)return null;
        var path=Path.GetFullPath(mod.Folder);var parent=Directory.GetParent(path);
        if(Path.GetFileName(path)!=mod.Id||parent?.Name!=AppId||parent.Parent?.Name!="content"||parent.Parent.Parent?.Name!="workshop"||parent.Parent.Parent.Parent?.Name!="steamapps")return null;
        return SafeDirectory(path)?path:null;
    }
    internal static List<Mod> Read(Store store,List<Mod> catalog)
    {
        var result=catalog.ToDictionary(m=>m.Id,m=>m with {Folder="",InstalledUnix=0,Status="Not installed in Steam",SteamManaged=true});
        var seen=new HashSet<string>();
        foreach(var root in WorkshopRoots(store.Settings.SteamPath,store.Settings.GamePath))
        {
            if(!SafeDirectory(root))continue;
            try
            {
                foreach(var folder in Directory.EnumerateDirectories(root))
                {
                    var id=Path.GetFileName(folder);
                    if(!ulong.TryParse(id,out var n)||n==0||seen.Contains(id)||!SafeDirectory(folder))continue;
                    try
                    {
                        if(!Directory.EnumerateFileSystemEntries(folder).Any())continue;
                        result.TryGetValue(id,out var prior);
                        string title=prior?.Title??id,author=prior?.Author??"";
                        var manifest=Path.Combine(folder,"manifest.json");
                        if(File.Exists(manifest)&&(File.GetAttributes(manifest)&FileAttributes.ReparsePoint)==0&&new FileInfo(manifest).Length<=2_000_000)
                        {
                            try
                            {
                                using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
                                foreach(var field in doc.RootElement.EnumerateObject())
                                {
                                    if(prior==null&&(field.Name.Equals("name",StringComparison.OrdinalIgnoreCase)||field.Name.Equals("title",StringComparison.OrdinalIgnoreCase))&&field.Value.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(field.Value.GetString()))title=field.Value.GetString()!;
                                    if(author.Length==0&&field.Name.Equals("author",StringComparison.OrdinalIgnoreCase))author=field.Value.ToString();
                                }
                            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){store.Log("[Steam] Manifest "+id+": "+ex.Message);}
                        }
                        result[id]=new Mod(id,title,prior?.UpdatedUnix??0,prior?.Size??0,"Installed in Steam",folder,0,author,prior?.AuthorId??"",true);
                        seen.Add(id);
                    }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){store.Log("[Steam] Skipped "+id+": "+ex.Message);}
                }
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){store.Log("[Steam] "+root+": "+ex.Message);}
        }
        return result.Values.OrderBy(m=>m.Title,StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
