// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Windows;
namespace DryDock;
public partial class MainWindow
{
    private void LoadVanilla(){if(store==null||active!=null)return;GamePathBox.Text=store.Settings.GamePath;try{VanillaStatus.Text=VanillaIndex.Valid(GamePathBox.Text)?VanillaIndex.Status(store.Root,GamePathBox.Text):"Game installation not configured or not found.";}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private async Task SaveGamePath(string path){if(store==null)return;if(!string.Equals(store.Settings.GamePath,path,StringComparison.OrdinalIgnoreCase)){InvalidateMemoryCache();overlapWindow?.Close();verifiedAnalysis.Remove(VanillaIndex.Id);similarityByMod.Clear();comparisonFocusId=null;ClearProbe();}store.Settings.GamePath=path;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);LoadVanilla();ResetRepositoryAnalysis();Reload();await RestoreCurrentRepository();}
    private async void DetectGame(object sender,RoutedEventArgs e){if(active!=null||store==null)return;try{var p=VanillaIndex.Detect(GamePathBox.Text);if(p==null)VanillaStatus.Text="UBOAT not found. Browse to its installation folder.";else await SaveGamePath(p);}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private void BrowseGame(object sender,RoutedEventArgs e){if(active!=null)return;var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Select UBOAT installation"};if(dialog.ShowDialog(this)==true){GamePathBox.Text=dialog.FolderName;SaveGame(sender,e);}}
    private async void SaveGame(object sender,RoutedEventArgs e){if(active!=null)return;try{var p=GamePathBox.Text.Trim();if(p.Length>0&&!VanillaIndex.Valid(p)){VanillaStatus.Text="Invalid UBOAT installation.";return;}await SaveGamePath(p.Length==0?"":Path.GetFullPath(p));}catch(Exception ex){VanillaStatus.Text=ex.Message;}}

    private bool SteamMode=>store?.Settings.UseSteamWorkshop==true;
    private void LoadSteam()
    {
        if(store==null||active!=null)return;
        SteamPathBox.Text=store.Settings.SteamPath;
        try
        {
            var roots=SteamRepository.WorkshopRoots(store.Settings.SteamPath,store.Settings.GamePath);
            SteamStatus.Text=!SteamRepository.Valid(store.Settings.SteamPath)?"Steam installation not configured or not found.":roots.Length==0?"Steam detected. No UBOAT Workshop content directory found.":"UBOAT Workshop directories:\n"+string.Join("\n",roots);
        }catch(Exception ex){SteamStatus.Text=ex.Message;}
    }
    private void ResetRepositoryAnalysis()
    {
        overlapWindow?.Close();verifiedAnalysis.Clear();similarityByMod.Clear();cachedComparisonIds.Clear();comparisonFocusId=null;ClearProbe();
    }
    private async Task SaveSteamPath(string path)
    {
        if(store==null)return;
        var old=store.Settings.SteamPath;
        store.Settings.SteamPath=path;
        try{Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);}
        catch{store.Settings.SteamPath=old;throw;}
        InvalidateMemoryCache();if(SteamMode){ResetRepositoryAnalysis();Reload();await RestoreCurrentRepository(true);}else LoadSteam();
    }
    private async void DetectSteam(object sender,RoutedEventArgs e)
    {
        if(active!=null||store==null)return;
        try{var path=SteamRepository.Detect(SteamPathBox.Text);if(path==null)SteamStatus.Text="Steam not found. Browse to the Steam installation folder.";else await SaveSteamPath(path);}
        catch(Exception ex){SteamStatus.Text=ex.Message;}
    }
    private void BrowseSteam(object sender,RoutedEventArgs e)
    {
        if(active!=null)return;
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Select Steam installation"};
        if(dialog.ShowDialog(this)==true){SteamPathBox.Text=dialog.FolderName;SaveSteam(sender,e);}
    }
    private async void SaveSteam(object sender,RoutedEventArgs e)
    {
        if(active!=null||store==null)return;
        try{var path=SteamPathBox.Text.Trim();if(path.Length>0&&!SteamRepository.Valid(path)){SteamStatus.Text="Invalid Steam installation. Select the folder containing steam.exe.";return;}await SaveSteamPath(path.Length==0?"":Path.GetFullPath(path));}
        catch(Exception ex){SteamStatus.Text=ex.Message;}
    }
    private async void ChangeRepositorySource(object sender,RoutedEventArgs e)
    {
        if(store==null)return;
        var old=SteamMode;
        if(active!=null){SteamSource.IsChecked=old;DryDockSource.IsChecked=!old;return;}
        try
        {
            var next=SteamSource.IsChecked==true;
            if(old==next)return;
            if(next&&!SteamRepository.Valid(store.Settings.SteamPath))
            {
                var detected=SteamRepository.Detect(store.Settings.SteamPath);
                if(detected==null){Status.Text="Configure the Steam installation in Settings first.";SteamSource.IsChecked=false;DryDockSource.IsChecked=true;return;}
                store.Settings.SteamPath=detected;
            }
            store.Settings.UseSteamWorkshop=next;
            Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);
            ResetRepositoryAnalysis();Reload();await RestoreCurrentRepository();
            Status.Text=next?"Steam Workshop selected (read-only).":"DryDock repository selected.";
        }
        catch(Exception ex)
        {
            store.Settings.UseSteamWorkshop=old;
            SteamSource.IsChecked=old;DryDockSource.IsChecked=!old;
            store.Log("[Repository source] "+ex);Status.Text="Could not switch repository: "+ex.Message;
        }
    }
    private void RenderRepositorySource()
    {
        if(store==null)return;
        RepositorySourcePanel.Visibility=page=="Repository"?Visibility.Visible:Visibility.Collapsed;
        SteamSource.IsChecked=SteamMode;DryDockSource.IsChecked=!SteamMode;
        RepositorySourceButtons.IsEnabled=active==null;
        DownloadButton.IsEnabled=AllButton.IsEnabled=active==null&&(page!="Repository"||!SteamMode);
        RepositoryRefreshButton.ToolTip=SteamMode?"Rescan Steam Workshop folders and reload the configured mod order. Steam manages downloads and updates.":"Reconcile DryDock snapshots and reload the configured mod order.";
        PreviousColumn.Visibility=page=="Repository"&&!SteamMode?Visibility.Visible:Visibility.Collapsed;
        Summary.Visibility=page=="Repository"?Visibility.Collapsed:Visibility.Visible;
        IncludeLocalMods.IsChecked=store.Settings.IncludeLocalMods;
        DownloadButton.Visibility=AllButton.Visibility=page=="Repository"&&SteamMode?Visibility.Collapsed:Visibility.Visible;
        DownloadButton.Content=page=="Repository"?"Update selected":"Download / update selected";
        DownloadButton.ToolTip=page=="Repository"?"Update selected local snapshots using the last scanned Workshop metadata. Ignored and current mods are skipped.":"Download or update selected Workshop mods. Ignored and current mods are skipped.";
        AllButton.ToolTip=page=="Repository"?"Update all local snapshots, regardless of selection or search filters, using the last scanned Workshop metadata.":"Download or update all eligible Workshop mods.";
    }

    private void LoadGameData(){if(store==null||active!=null)return;GameDataPathBox.Text=gameModOrder.Root;GameDataStatus.Text=gameModOrder.Known?"Game data folder configured. Mod list available.":gameModOrder.Status;}
    private void DetectGameData(object sender,RoutedEventArgs e){if(active!=null||store==null)return;try{var path=GameModOrder.Detect();if(!Directory.Exists(path)){GameDataStatus.Text="UBOAT user data folder not found.";return;}GameDataPathBox.Text=path;SaveGameData(sender,e);}catch(Exception ex){GameDataStatus.Text=ex.Message;}}
    private void BrowseGameData(object sender,RoutedEventArgs e){if(active!=null)return;var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Select UBOAT user data folder"};if(dialog.ShowDialog(this)==true){GameDataPathBox.Text=dialog.FolderName;SaveGameData(sender,e);}}
    private async void SaveGameData(object sender,RoutedEventArgs e)
    {
        if(active!=null||store==null)return;
        try
        {
            var path=GameDataPathBox.Text.Trim();
            if(path.Length==0||!Directory.Exists(path)){GameDataStatus.Text="Folder not found.";return;}
            var old=store.Settings.GameDataPath;store.Settings.GameDataPath=Path.GetFullPath(path);
            try{Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);}catch{store.Settings.GameDataPath=old;throw;}
            InvalidateMemoryCache();ResetRepositoryAnalysis();Reload();LoadGameData();await RestoreCurrentRepository(true);
        }catch(Exception ex){GameDataStatus.Text=ex.Message;}
    }

    private async void ToggleLocalMods(object sender,RoutedEventArgs e)
    {
        if(store==null)return;
        var old=store.Settings.IncludeLocalMods;
        if(active!=null){IncludeLocalMods.IsChecked=old;return;}
        try
        {
            store.Settings.IncludeLocalMods=IncludeLocalMods.IsChecked==true;
            Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);
            ResetRepositoryAnalysis();Reload();await RestoreCurrentRepository();
        }catch(Exception ex){store.Settings.IncludeLocalMods=old;IncludeLocalMods.IsChecked=old;store.Log("[Local mods] "+ex);Status.Text=ex.Message;}
    }
}
