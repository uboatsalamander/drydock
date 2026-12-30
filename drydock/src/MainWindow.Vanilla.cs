using System.IO;
using System.Windows;
namespace DryDock;
public partial class MainWindow
{
    private void LoadVanilla(){if(store==null||active!=null)return;GamePathBox.Text=store.Settings.GamePath;try{VanillaStatus.Text=VanillaIndex.Status(store.Root,GamePathBox.Text);}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private void SaveGamePath(string path){if(store==null)return;store.Settings.GamePath=path;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);LoadVanilla();}
    private void DetectGame(object sender,RoutedEventArgs e){if(active!=null||store==null)return;try{var p=VanillaIndex.Detect(GamePathBox.Text);if(p==null)VanillaStatus.Text="UBOAT not found. Browse to its installation folder.";else SaveGamePath(p);}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private void BrowseGame(object sender,RoutedEventArgs e){if(active!=null)return;var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Select UBOAT installation"};if(dialog.ShowDialog(this)==true){GamePathBox.Text=dialog.FolderName;SaveGame(sender,e);}}
    private void SaveGame(object sender,RoutedEventArgs e){if(active!=null)return;try{var p=GamePathBox.Text.Trim();if(p.Length>0&&!VanillaIndex.Valid(p)){VanillaStatus.Text="Invalid UBOAT installation.";return;}SaveGamePath(p.Length==0?"":Path.GetFullPath(p));}catch(Exception ex){VanillaStatus.Text=ex.Message;}}
    private async void AnalyzeVanilla(object sender,RoutedEventArgs e){if(store==null||active!=null)return;var repository=store;var path=GamePathBox.Text.Trim();if(!VanillaIndex.Valid(path)){VanillaStatus.Text="Select a valid UBOAT installation first.";return;}SaveGamePath(Path.GetFullPath(path));IProgress<string> progress=new Progress<string>(s=>{if(active!=null)Status.Text=s;});await Run(async ct=>{activity=await Task.Run(()=>VanillaIndex.Build(repository,path,progress,ct),ct);},true);LoadVanilla();}
    private async void SearchVanilla(object sender,RoutedEventArgs e){if(store==null||active!=null)return;var root=store.Root;var term=VanillaQuery.Text.Trim();if(term.Length==0){VanillaResults.Text="Enter a symbol name.";return;}try{VanillaResults.Text=await Task.Run(()=>VanillaIndex.Search(root,term));}catch(Exception ex){VanillaResults.Text=ex.Message;}}
}
