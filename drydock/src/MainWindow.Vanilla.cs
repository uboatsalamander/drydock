// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Windows;
namespace DryDock;
public partial class MainWindow
{
    private void LoadVanilla(){if(store==null||active!=null)return;GamePathBox.Text=store.Settings.GamePath;try{VanillaStatus.Text=VanillaIndex.Valid(GamePathBox.Text)?VanillaIndex.Status(store.Root,GamePathBox.Text):"Game installation not configured or not found.";}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private void SaveGamePath(string path){if(store==null)return;if(!string.Equals(store.Settings.GamePath,path,StringComparison.OrdinalIgnoreCase)){overlapWindow?.Close();verifiedAnalysis.Remove(VanillaIndex.Id);similarityByMod.Clear();comparisonFocusId=null;ClearProbe();}store.Settings.GamePath=path;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);LoadVanilla();RenderAnalysis();}
    private void DetectGame(object sender,RoutedEventArgs e){if(active!=null||store==null)return;try{var p=VanillaIndex.Detect(GamePathBox.Text);if(p==null)VanillaStatus.Text="UBOAT not found. Browse to its installation folder.";else SaveGamePath(p);}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private void BrowseGame(object sender,RoutedEventArgs e){if(active!=null)return;var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Select UBOAT installation"};if(dialog.ShowDialog(this)==true){GamePathBox.Text=dialog.FolderName;SaveGame(sender,e);}}
    private void SaveGame(object sender,RoutedEventArgs e){if(active!=null)return;try{var p=GamePathBox.Text.Trim();if(p.Length>0&&!VanillaIndex.Valid(p)){VanillaStatus.Text="Invalid UBOAT installation.";return;}SaveGamePath(p.Length==0?"":Path.GetFullPath(p));}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
}
