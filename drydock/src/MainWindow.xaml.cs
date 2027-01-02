// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Globalization;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
namespace DryDock;
public partial class MainWindow : Window
{
    private Store? store;
    private Downloader? downloader;
    private CancellationTokenSource? active;
    private List<Mod> items=[];
    private Dictionary<string,string> ignored=new();
    private string page="Overview";
    private bool renderingMods;
    private GameModOrder gameModOrder=new();
    private string activity="No recent operations in this session.";
    public MainWindow()
    {
        InitializeComponent();
        try { store=new Store(Store.ResolveRoot()); downloader=new Downloader(store); Title=$"DryDock - {store.Root} - v0.1 b039"; NativeTheme.Apply(this); RestoreLayout(); ConfidenceFilter.Value=Math.Clamp(store.Settings.SimilarityMinimum,1,4); ExcludeSameAuthor.IsChecked=store.Settings.ExcludeSameAuthor; LoadIgnored(); if(string.IsNullOrWhiteSpace(store.Settings.GameDataPath)){var data=GameModOrder.Detect();if(Directory.Exists(data)){store.Settings.GameDataPath=data;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);}} if(!SteamMode)store.ReconcileRepository(CancellationToken.None); Reload(); Navigation.SelectedIndex=0; Loaded+=async (_,_)=>await RestoreCurrentRepository(); }
        catch(Exception ex){ShowDialog(ex.Message,false); Close();}
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();Status.Text="Cancelling; close again after operation ends.";}else { SaveLayout(); downloader?.Dispose(); }};
    }
    private Dictionary<string,ColumnLayout> columnLayouts=new();
    private string? browseColumnScope,analysisColumnScope;
    private void CaptureGridColumns(DataGrid grid,string? scope)
    {
        if(scope==null)return;
        foreach(var column in grid.Columns)
            columnLayouts[scope+column.SortMemberPath]=new ColumnLayout(column.Width.Value,column.Width.UnitType.ToString());
    }
    private void RestoreGridColumns(DataGrid grid,string scope,string legacy)
    {
        foreach(var column in grid.Columns)
        {
            var key=scope+column.SortMemberPath;
            if(!columnLayouts.TryGetValue(key,out var saved)&&!columnLayouts.TryGetValue(legacy+column.SortMemberPath,out saved))continue;
            if(double.IsFinite(saved.Value)&&saved.Value>=0&&saved.Value<=10000&&Enum.TryParse<DataGridLengthUnitType>(saved.Unit,out var unit)&&Enum.IsDefined(unit))
                column.Width=new DataGridLength(saved.Value,unit);
        }
    }
    private void CaptureColumnLayouts()
    {
        CaptureGridColumns(Mods,browseColumnScope);
        CaptureGridColumns(AnalysisMods,analysisColumnScope==null?null:analysisColumnScope+"Mods.");
        CaptureGridColumns(FindingsGrid,analysisColumnScope==null?null:analysisColumnScope+"Results.");
    }
    private void SwitchColumnLayouts()
    {
        var source=SteamMode?"Steam.":"DryDock.";
        var browse=page=="Workshop"?"Workshop.":page=="Repository"?"Repository."+source:null;
        if(browse!=null&&browse!=browseColumnScope)
        {
            CaptureGridColumns(Mods,browseColumnScope);
            RestoreGridColumns(Mods,browse,"");browseColumnScope=browse;
        }
        var analysis="Analysis."+source;
        if(analysis!=analysisColumnScope)
        {
            CaptureGridColumns(AnalysisMods,analysisColumnScope==null?null:analysisColumnScope+"Mods.");
            CaptureGridColumns(FindingsGrid,analysisColumnScope==null?null:analysisColumnScope+"Results.");
            RestoreGridColumns(AnalysisMods,analysis+"Mods.","AnalysisMods.");
            RestoreGridColumns(FindingsGrid,analysis+"Results.","AnalysisResults.");
            analysisColumnScope=analysis;
        }
    }
    private void RestoreLayout()
    {
        var layout=store?.Settings.Layout; if(layout==null){foreach(var (grid,prefix) in new[]{(Mods,""),(AnalysisMods,"AnalysisMods."),(FindingsGrid,"AnalysisResults.")})CaptureGridColumns(grid,prefix);return;}
        if(double.IsFinite(layout.Width)&&layout.Width>=MinWidth)Width=Math.Min(layout.Width,Math.Max(MinWidth,SystemParameters.VirtualScreenWidth));
        if(double.IsFinite(layout.Height)&&layout.Height>=MinHeight)Height=Math.Min(layout.Height,Math.Max(MinHeight,SystemParameters.VirtualScreenHeight));
        columnLayouts=new Dictionary<string,ColumnLayout>(layout.Columns??new());
        foreach(var (grid,prefix) in new[]{(Mods,""),(AnalysisMods,"AnalysisMods."),(FindingsGrid,"AnalysisResults.")})foreach(var column in grid.Columns)if(!columnLayouts.ContainsKey(prefix+column.SortMemberPath))columnLayouts[prefix+column.SortMemberPath]=new ColumnLayout(column.Width.Value,column.Width.UnitType.ToString());
        SwitchColumnLayouts();
        if(double.IsFinite(layout.AnalysisListWidth))AnalysisListColumn.Width=new GridLength(Math.Clamp(layout.AnalysisListWidth,130,Math.Max(130,Width-520)));
        if(double.IsFinite(layout.AnalysisDetailFraction)){var fraction=Math.Clamp(layout.AnalysisDetailFraction,.10,.85);AnalysisDetailRow.Height=new GridLength(fraction,GridUnitType.Star);AnalysisResultsRow.Height=new GridLength(1-fraction,GridUnitType.Star);}
        if(layout.Maximized)WindowState=WindowState.Maximized;
    }
    private void SaveLayout()
    {
        if(store==null)return;
        try
        {
            var bounds=RestoreBounds;
            var layout=new WindowLayout{Width=bounds.Width,Height=bounds.Height,Maximized=WindowState==WindowState.Maximized};
            layout.AnalysisListWidth=AnalysisListColumn.Width.Value;
            var total=AnalysisDetailRow.Height.Value+AnalysisResultsRow.Height.Value;
            if(total>0)layout.AnalysisDetailFraction=AnalysisDetailRow.Height.Value/total;
            CaptureColumnLayouts();layout.Columns=new Dictionary<string,ColumnLayout>(columnLayouts);
            store.Settings.Layout=layout;
            Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);
        }
        catch(Exception ex){store.Log("Could not save window layout: "+ex);}
    }
    private void Reload(){if(store==null)return;items=store.ReadActive();gameModOrder=GameModOrder.Read(store);focusedIds=store.ReadFocus();Render();}
    private void Navigate(object sender,SelectionChangedEventArgs e){if(store==null)return;page=(Navigation.SelectedItem as ListBoxItem)?.Content?.ToString()??"Overview";Render();}
    private void Filter(object sender,TextChangedEventArgs e){if(store!=null)Render();}
    private void Render()
    {
        if(store==null)return;
        SwitchColumnLayouts();
        WorkshopStatus.Visibility=page is "Workshop" or "Repository"?Visibility.Visible:Visibility.Collapsed;
        UpdatePanel.Visibility=page=="Update"?Visibility.Visible:Visibility.Collapsed;AboutPanel.Visibility=page=="About"?Visibility.Visible:Visibility.Collapsed;Heading.Text=page; bool browse=page is "Workshop" or "Repository"; bool overview=page=="Overview";
        Actions.Visibility=browse?Visibility.Visible:Visibility.Collapsed; Mods.Visibility=browse?Visibility.Visible:Visibility.Collapsed; Dashboard.Visibility=overview?Visibility.Visible:Visibility.Collapsed; Detail.Visibility=browse||overview?Visibility.Collapsed:Visibility.Visible;
        ScanButton.Visibility=page=="Workshop"?Visibility.Visible:Visibility.Collapsed; CurrentColumn.Visibility=PreviousColumn.Visibility=page=="Repository"?Visibility.Visible:Visibility.Collapsed; AnalysisPanel.Visibility=page=="Analysis"?Visibility.Visible:Visibility.Collapsed; if(page=="Analysis"||page=="Settings")Detail.Visibility=Visibility.Collapsed; DatabasePanel.Visibility=page=="Settings"?Visibility.Visible:Visibility.Collapsed;
        RenderRepositorySource();RepositoryOrderColumn.Visibility=page=="Repository"?Visibility.Visible:Visibility.Collapsed;
        WorkshopIgnoreColumn.Visibility=ShowIgnoredCheckBox.Visibility=page=="Workshop"?Visibility.Visible:Visibility.Collapsed;
        AllButton.Content=page=="Repository"?"Update all":"Download / update all";
        if(overview)RenderOverview();
        else if(browse){Summary.Text=page=="Workshop"?"Discover online Workshop items and download selected mods.":SteamMode?"Steam-managed Workshop files (read-only).":"Local snapshots and available updates. Original files remain unchanged."; var query=Search.Text.Trim();
            var dateText=UpdatedSince.Text.Trim(); var sizeText=MaxSize.Text.Trim();
            bool dateOk=DateTime.TryParseExact(dateText,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date);
            bool sizeOk=(double.TryParse(sizeText,NumberStyles.Float,CultureInfo.CurrentCulture,out var maximum)||double.TryParse(sizeText,NumberStyles.Float,CultureInfo.InvariantCulture,out maximum))&&double.IsFinite(maximum)&&maximum>=0;
            FilterError.Text=dateText.Length>0&&!dateOk?"Use YYYY-MM-DD":sizeText.Length>0&&!sizeOk?"Invalid size":"";
            var since=dateOk?new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Utc)).ToUnixTimeSeconds():0;
            var sorting=Mods.Items.SortDescriptions.ToArray(); var selected=Mods.SelectedItems.Cast<ModRow>().Select(x=>x.Id).ToHashSet();
            renderingMods=true;
            try{Mods.ItemsSource=(page=="Workshop"?store.Read():items).Where(m=>(page!="Repository"||m.Folder.Length>0)&&(page!="Workshop"||!m.GameLocal)&&(page!="Workshop"||ShowIgnoredCheckBox.IsChecked==true||!ignored.ContainsKey(m.Id))&&(m.Matches(query))&&(!dateOk||m.UpdatedUnix>=since)&&(!sizeOk||m.Size>0&&m.Size/1048576d<=maximum)).Select(m=>new ModRow(m,store.Root,ignored.ContainsKey(m.Id),gameModOrder)).ToList();
            foreach(var sort in sorting)Mods.Items.SortDescriptions.Add(sort);
            foreach(var column in Mods.Columns){var match=sorting.Where(x=>x.PropertyName==column.SortMemberPath).ToArray();column.SortDirection=match.Length>0?match[0].Direction:null;}
            foreach(ModRow row in Mods.Items)if(selected.Contains(row.Id))Mods.SelectedItems.Add(row);}
            finally{renderingMods=false;}
            UpdateWorkshopStatus();}
        else if(page=="Analysis"){Summary.Text="Inspect local mods and compare source code. Static analysis only."; RenderAnalysis();}
        else if(page=="Update"||page=="About"){Summary.Text="";Detail.Visibility=Visibility.Collapsed;UpdateVersion.Text="Installed version: "+AppVersion;AboutVersion.Text=AppVersion+" · Development version";}
        else if(page=="Settings"){Summary.Text="Game index and database maintenance";if(active==null){LoadDatabaseStats();LoadVanilla();LoadSteam();LoadGameData();}}
        else {Summary.Text=page is "Logs" or "Settings"?"Local application data":"Planned feature — not implemented in build b039."; Detail.Text=page switch {"Logs"=>ReadLog(),"Settings"=>File.ReadAllText(Path.Combine(store.Root,"settings.json")),"Analysis"=>"Static C# / DLL / Harmony / Data Sheets / asset analysis.","Inspector"=>"Game structures and reverse mod modification index.","Modify"=>"Persistent patch, parameter and resource overrides.","Compatibility"=>"Cross-mod conflict analysis and resolution.","Profiles"=>"Mod collections and version selection.","Deploy"=>"Validated local deployment and rollback.","Runtime"=>"Future in-game diagnostic integration.",_=>""};}
    }
    private void RenderOverview()
    {
        if(store==null)return;
        var local=items.Where(m=>m.Folder.Length>0).ToArray();
        var repository=local.Where(m=>!m.GameLocal).ToArray();
        var reports=local.Where(m=>verifiedAnalysis.ContainsKey(m.Id)).Select(m=>verifiedAnalysis[m.Id]).ToArray();
        int partial=reports.Count(r=>r.Partial),updates=repository.Count(m=>m.Status=="Update available");
        Summary.Text="Repository: "+(SteamMode?"Steam Workshop":"DryDock")+(store.Settings.IncludeLocalMods?" + Local mods":"");
        DiscoveredCount.Text=repository.Length.ToString();LocalCount.Text=local.Count(m=>m.GameLocal).ToString();
        UpdateCount.Text=updates.ToString();EnabledCount.Text=gameModOrder.Known?gameModOrder.EnabledCount.ToString():"Unknown";
        OverviewCoverage.Text=$"Analyzed mods: {reports.Length} / {local.Length}    Complete: {reports.Length-partial}    Partial: {partial}    Not analyzed: {local.Length-reports.Length}";
        OverviewProgress.Value=local.Length==0?0:100d*reports.Length/local.Length;
        string Available(bool ok)=>ok?"Available":"Not found / not configured";
        OverviewStatus.Text=$"UBOAT installation: {Available(VanillaIndex.Valid(store.Settings.GamePath))}\nSteam installation: {Available(SteamRepository.Valid(store.Settings.SteamPath))}\nSteamCMD: {Available(File.Exists(Path.Combine(store.Root,"steamcmd","steamcmd.exe")))}\nGame mod list: {(gameModOrder.Known?"Available":"Unknown")}\nVanilla analysis: {(verifiedAnalysis.ContainsKey(VanillaIndex.Id)?"Complete":"Not analyzed")}";
        OverviewAttention.Text=updates==0?"No known updates in the selected repository.":$"{updates} mods have known updates (last available metadata).";
        string Size(double bytes)=>bytes>=1073741824?$"{bytes/1073741824:F2} GiB":$"{bytes/1048576:F1} MiB";
        string db="Unavailable";try{var info=new FileInfo(Path.Combine(store.Root,"database.sqlite"));if(info.Exists)db=Size(info.Length);}catch(IOException){}catch(UnauthorizedAccessException){}
        OverviewStorage.Text=$"Repository mod size (known metadata, not disk usage): {Size(repository.Sum(m=>Math.Max(0d,m.Size)))}\nAnalysis database (main file): {db}";
    }
    private void WorkshopSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!renderingMods)UpdateWorkshopStatus();
    }
    private void UpdateWorkshopStatus()
    {
        if(page is not ("Workshop" or "Repository")||WorkshopStatus==null||Mods==null)return;
        static string Describe(IEnumerable<ModRow> rows)
        {
            var list=rows.ToArray();
            double bytes=list.Sum(row=>Math.Max(0d,row.SizeBytes));
            int unknown=list.Count(row=>row.SizeBytes<=0);
            string size=bytes>=1073741824d?$"{bytes/1073741824d:F2} GiB":$"{bytes/1048576d:F1} MiB";
            return $"{list.Length} mods, {(unknown>0?"≥ ":"")}{size}"+(unknown>0?$" ({unknown} unknown)":"");
        }
        WorkshopStatus.Text="Shown: "+Describe(Mods.Items.OfType<ModRow>())+" | Selected: "+Describe(Mods.SelectedItems.OfType<ModRow>());
    }
    private string ReadLog(){var path=Path.Combine(store!.Root,"logs","drydock.log");return File.Exists(path)?string.Join(Environment.NewLine,File.ReadLines(path).TakeLast(500)):"No log entries yet.";}
    private async Task Run(Func<CancellationToken,Task> job, bool analysisOperation=false)
    {
        if(active!=null||store==null)return; if(!analysisOperation)ResetRepositoryAnalysis(); active=new(); SetBusy(true);
        try{await job(active.Token);if(!analysisOperation){Reload();await RestoreRepositoryCache(active.Token,true);}Status.Text=activity;}
        catch(OperationCanceledException){Status.Text=activity="Operation cancelled. Completed items are saved.";}
        catch(Exception ex){Status.Text=activity="Operation could not be completed. See Logs for details.";store.Log(ex.ToString());}
        finally{active.Dispose();active=null;SetBusy(false);Reload();}
    }
    private void SetBusy(bool busy){ScanButton.IsEnabled=DownloadButton.IsEnabled=AllButton.IsEnabled=RepositoryRefreshButton.IsEnabled=!busy;OptimizeDatabaseButton.IsEnabled=DatabaseStatsButton.IsEnabled=!busy; VanillaButtons.IsEnabled=GamePathBox.IsEnabled=SteamButtons.IsEnabled=SteamPathBox.IsEnabled=RepositorySourceButtons.IsEnabled=GameDataPathBox.IsEnabled=GameDataButtons.IsEnabled=!busy;DownloadButton.IsEnabled=AllButton.IsEnabled=!busy&&(page!="Repository"||!SteamMode); CancelButton.IsEnabled=busy; AnalyzeAllButton.IsEnabled=!busy;UpdateAnalysisButtons();}
    private async void Scan(object sender,RoutedEventArgs e)=>await Run(async ct=>{
        IProgress<string> progress=new Progress<string>(s=>{if(active!=null)Status.Text=s;}); var repository=store!;
        var count=await Task.Run(async ()=>{
            var old=repository.Read().ToDictionary(x=>x.Id); using var client=new WorkshopClient(repository);
            var found=await client.Scan(progress,ct);
            var rows=found.Select(m=>old.TryGetValue(m.Id,out var prior)?m with{Folder=prior.Folder,InstalledUnix=prior.InstalledUnix,Status=prior.Folder.Length==0?"Not downloaded":prior.InstalledUnix!=m.UpdatedUnix?"Update available":"Downloaded"}:m).ToList();
            progress.Report($"100% | Saving {rows.Count} mods to the database…"); repository.Log($"Saving {rows.Count} Workshop items in one transaction.");
            repository.UpsertBatch(rows,ct);
            repository.Log($"Scan saved {rows.Count} items; missing entries preserved."); return rows.Count;
        },ct);
        activity=$"Workshop scan completed: {count} mods found.";
    });
    private async void Download(object sender,RoutedEventArgs e)=>await DownloadMods(Mods.SelectedItems.Cast<ModRow>().Select(x=>x.Mod).ToArray());
    private async void DownloadAll(object sender,RoutedEventArgs e)=>await DownloadMods((page=="Workshop"?store!.Read():items).Where(m=>page!="Repository"||m.Folder.Length>0).ToArray());
    private bool IsCurrent(Mod mod) => mod.Status=="Downloaded" && mod.UpdatedUnix>0 && mod.InstalledUnix==mod.UpdatedUnix && mod.Folder.Length>0 && Directory.Exists(Path.Combine(store!.Root,mod.Folder,"current"));
    private async Task DownloadMods(Mod[] mods,bool force=false)
    {
        if(active!=null||store==null||(page=="Repository"&&SteamMode)||mods.Any(m=>m.SteamManaged))return;
        mods=mods.Where(m=>!m.GameLocal).DistinctBy(m=>m.Id).ToArray();
        int ignoredCount=mods.Count(m=>ignored.ContainsKey(m.Id));
        mods=mods.Where(m=>!ignored.ContainsKey(m.Id)).ToArray();
        int skipped=force?0:mods.Count(IsCurrent);
        if(!force)mods=mods.Where(m=>!IsCurrent(m)).ToArray();
        store.Log($"[Download] Selection: {mods.Length} queued, {skipped} up-to-date skipped, {ignoredCount} ignored; force={force}");
        if(mods.Length==0){Status.Text=skipped>0?"Selected mods are already up to date.":"No pending or selected mods.";return;}
        await Run(async ct=>{
            IProgress<string> progress=new Progress<string>(message=>{if(active!=null)Status.Text=message;});
            var result=await Task.Run(()=>downloader!.DownloadBatch(mods,progress,ct,force),ct);
            activity=$"Downloads completed: {result.Succeeded} succeeded, {result.Failed} failed."+(skipped>0?$" {skipped} up to date.":"");
        });
    }
    private bool ShowDialog(string message,bool confirm)
    {
        var dialog=new Window {Title="DryDock",Width=470,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21,33,42)),FontFamily=FontFamily,FontSize=14,ShowInTaskbar=false};
        if(IsLoaded)dialog.Owner=this;else dialog.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        NativeTheme.Apply(dialog);
        var panel=new StackPanel{Margin=new Thickness(20)};
        panel.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,18)});
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var ok=new Button{Content="OK",ToolTip="Confirm and close this dialog.",IsDefault=true,MinWidth=80};ok.Click+=(_,_)=>dialog.DialogResult=true;buttons.Children.Add(ok);
        if(confirm){var cancel=new Button{Content="Cancel",ToolTip="Close without confirming.",IsCancel=true,MinWidth=80};buttons.Children.Add(cancel);}
        panel.Children.Add(buttons);dialog.Content=panel;return dialog.ShowDialog()==true;
    }

    private static string AppVersion {get{var v=typeof(MainWindow).Assembly.GetName().Version!;return $"v{v.Major}.{v.Minor} b{v.Build:000}";}}
    private void AboutLink(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});}catch(Exception ex){Status.Text=ex.Message;}e.Handled=true;}
    private async void CheckAppUpdate(object sender,RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled=false;
        try{
            using var http=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(20)};
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DryDock");
            using var doc=System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/uboatsalamander/drydock/commits/main"));
            var sha=doc.RootElement.GetProperty("sha").GetString();
            var raw="https://raw.githubusercontent.com/uboatsalamander/drydock/"+sha+"/drydock/";
            var project=System.Xml.Linq.XDocument.Parse(await http.GetStringAsync(raw+"src/DryDock.csproj"));
            var remote=Version.Parse(project.Descendants("Version").First().Value);
            var installed=typeof(MainWindow).Assembly.GetName().Version!;
            UpdateChangelog.Text=await http.GetStringAsync(raw+"CHANGELOG.txt");
            UpdateStatus.Text=$"Latest GitHub version: v{remote.Major}.{remote.Minor} b{remote.Build:000}\\nCommit: {sha}\\n{(remote>new Version(installed.Major,installed.Minor,installed.Build)?"Update available":"No newer build number")}\\nLast checked: {DateTime.Now:g}";
            foreach(var tool in new[]{"git.exe","dotnet.exe"}){try{var psi=new System.Diagnostics.ProcessStartInfo("where.exe",tool){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};using var p=System.Diagnostics.Process.Start(psi)!;await p.StandardOutput.ReadToEndAsync();await p.WaitForExitAsync();UpdateStatus.Text+="\\n"+tool+": "+(p.ExitCode==0?"Available":"Not found");}catch{UpdateStatus.Text+="\\n"+tool+": Unknown";}}
        }catch(Exception ex){UpdateStatus.Text="Update check failed: "+ex.Message;}finally{CheckUpdateButton.IsEnabled=true;}
    }
    private void InstallAppUpdate(object sender,RoutedEventArgs e)
    {
        if(active!=null||store==null){Status.Text="Finish the current operation first.";return;}
        var root=store.Root;var script=Path.Combine(root,"drydock","update_from_git.ps1");var exe=Path.Combine(root,"DryDock.exe");
        if(!File.Exists(script)||!File.Exists(exe)){UpdateStatus.Text="Installation scripts or executable not found.";return;}
        if(MessageBox.Show(this,"DryDock will close, overwrite tracked Git changes, build and restart. Continue?","DryDock",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        string Q(string value)=>"'"+value.Replace("'","''")+"'";
        var command="$ErrorActionPreference='Stop'; try { Wait-Process -Id "+Environment.ProcessId+" -ErrorAction SilentlyContinue; & "+Q(script)+" -build -no_pause; Start-Process -FilePath "+Q(exe)+" -WorkingDirectory "+Q(root)+" } catch { Write-Host $_ -ForegroundColor Red; Read-Host 'Press Enter to close' }";
        try{var psi=new System.Diagnostics.ProcessStartInfo("powershell.exe"){UseShellExecute=true,WorkingDirectory=root,Arguments="-NoProfile -ExecutionPolicy Bypass -EncodedCommand "+Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command))};using var p=System.Diagnostics.Process.Start(psi)??throw new InvalidOperationException("Could not start PowerShell.");Close();}catch(Exception ex){UpdateStatus.Text=ex.Message;}
    }
    private void OpenWorkshop(object sender,RoutedEventArgs e)=>Navigation.SelectedIndex=1;
    private void OpenRepository(object sender,RoutedEventArgs e)=>Navigation.SelectedIndex=2;
    private sealed class ModRow(Mod mod,string root,bool ignored,GameModOrder order){public string OrderText=>order.Display(mod);public int OrderRank=>order.SortRank(mod);public bool Ignored=>ignored;public Mod Mod=>mod; public string Id=>mod.Id;public ulong NumericId=>ulong.TryParse(mod.Id,out var id)?id:0;public long SizeBytes=>mod.Size;public long UpdatedUnix=>mod.UpdatedUnix;public string Title=>mod.Title;public string Author=>mod.Author;public string Updated=>mod.Updated;public string SizeMiB=>mod.SizeMiB;public string Status=>mod.Status;public string Current=>SnapshotVersion(mod,root,"current");public string Previous=>SnapshotVersion(mod,root,"previous");}
    private void Cancel(object sender,RoutedEventArgs e)=>active?.Cancel();
    private async void Refresh(object sender,RoutedEventArgs e)=>await Run(async ct=>{
        LoadIgnored(); var count=await Task.Run(()=>SteamMode?store!.ReadActive().Count(m=>m.Folder.Length>0):store!.ReconcileRepository(ct),ct);
        activity=$"Repository refreshed: {count} local mods found.";
    });
    private string IgnorePath=>Path.Combine(store!.Root,"ignore_list.txt");
    private void LoadIgnored()
    {
        var loaded=new Dictionary<string,string>();
        if(!File.Exists(IgnorePath)){using var created=new FileStream(IgnorePath,FileMode.OpenOrCreate,FileAccess.Write); }
        if(File.Exists(IgnorePath))foreach(var line in File.ReadLines(IgnorePath))
        {
            var split=line.IndexOf(" - ",StringComparison.Ordinal); if(split<=0)continue;
            var id=line[..split].Trim(); if(ulong.TryParse(id,out var number)&&number>0)loaded[id]=line[(split+3)..];
        }
        ignored=loaded;
    }
    private void ToggleShowIgnored(object sender,RoutedEventArgs e)=>Render();
    private void ToggleIgnored(object sender,RoutedEventArgs e)
    {
        if(sender is CheckBox box && box.DataContext is ModRow row) SetIgnored(row,box.IsChecked==true);
    }
    private void SetIgnored(ModRow row,bool value)
    {
        if(store==null)return;
        try
        {
            var next=new Dictionary<string,string>(ignored);
            if(value)next[row.Id]=row.Title.Replace('\r',' ').Replace('\n',' ');else next.Remove(row.Id);
            var tmp=IgnorePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllLines(tmp,next.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>$"{x.Key} - {x.Value}"));
            File.Move(tmp,IgnorePath,true); ignored=next;
            store.Log($"[Ignore] {row.Id}: {value}");
        }
        catch(Exception ex){store.Log("[Ignore] Save failed: "+ex);Status.Text="Could not save ignore list. See Logs.";}
        Render();
    }
    private void PrepareRow(object sender, DataGridRowEventArgs e)
    {
        // Each recycled row owns its own tooltip; do not replace it during opening.
        e.Row.ToolTip=new ToolTip { Content="Mod information", FontFamily=FontFamily, FontSize=FontSize };
    }
    private void RowTooltip(object sender, ToolTipEventArgs e)
    {
        if(page!="Workshop"||store==null||sender is not DataGridRow row||row.Item is not ModRow mod||row.ToolTip is not ToolTip tip){e.Handled=true;return;}
        var watch=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            store.Log($"[Tooltip] {mod.Id}: opening.");
            tip.Content=ModDetails.Tooltip(mod.Mod,store);
            store.Log($"[Tooltip] {mod.Id}: content ready; {watch.ElapsedMilliseconds} ms.");
        }
        catch(Exception ex)
        {
            e.Handled=true;
            try{store.Log($"[Tooltip] {mod.Id}: opening failed: {ex}");}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    private async Task DeleteLocal(Mod mod)
    {
        if(active!=null||store==null||SteamMode||mod.SteamManaged||mod.GameLocal)return;
        if(!ShowDialog($"Delete current and previous local versions of {mod.Title}?\nConfiguration will be kept.",true))return;
        await Run(async ct=>{
            await Task.Run(()=>store.DeleteLocalSnapshots(mod,ct),ct);
            activity="Local data deleted: "+mod.Title;
        });
    }
    private static System.Windows.Shapes.Path MenuIcon(string geometry) => new()
    {
        Data=System.Windows.Media.Geometry.Parse(geometry), Stroke=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(155,190,210)),
        StrokeThickness=1.5, Width=15, Height=15, Stretch=System.Windows.Media.Stretch.Uniform,
        StrokeStartLineCap=System.Windows.Media.PenLineCap.Round, StrokeEndLineCap=System.Windows.Media.PenLineCap.Round
    };
    private void RowContext(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        if(page is not ("Workshop" or "Repository")||store==null||sender is not DataGridRow row||row.Item is not ModRow mod)return;
        bool repositoryPage=page=="Repository";
        store.Log($"[Menu] {page}: {mod.Id} opened.");
        var menu=new ContextMenu{Style=(Style)FindResource("RowContextMenuStyle"),Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(38,59,73)),Foreground=System.Windows.Media.Brushes.White};
        void Add(string label,string icon,Func<Task> action,bool enabled=true){var item=new MenuItem{Header=label,ToolTip=label switch {"Show detailed info"=>"Display detailed Workshop metadata for this mod.","Open workshop page"=>"Open the Steam Workshop listing in your browser.","Open local directory"=>"Open the downloaded mod directory in Explorer.","Download / update"=>"Download this mod or update its local copy.","Force download"=>"Download this mod again even if its local copy is current.","Delete local data"=>"Remove the local downloaded data for this mod.",_=>label},Icon=MenuIcon(icon),Style=(Style)FindResource("RowMenuItemStyle"),IsEnabled=enabled};item.Click+=async (_,_)=>{try{store.Log($"[Menu] {mod.Id}: {label} clicked.");await action();}catch(Exception ex){store.Log($"[Menu] {mod.Id}: {label} failed: {ex}");ShowDialog(ex.Message,false);}};menu.Items.Add(item);}
        if(!mod.Mod.GameLocal)Add("Show detailed info","M 8,1 A 7,7 0 1 1 8,15 A 7,7 0 1 1 8,1 M 8,7 L 8,12 M 8,4 L 8,4.5",async ()=>await ModDetails.ShowAsync(this,mod.Mod,store));
        if(!mod.Mod.GameLocal)Add("Open workshop page","M 7,2 L 2,2 2,14 14,14 14,9 M 9,1 L 15,1 15,7 M 15,1 L 7,9",()=>{ModDetails.Open(ModDetails.Url(mod.Mod));return Task.CompletedTask;});
        string? local=null;try{local=ModDetails.LocalDirectory(mod.Mod,store.Root);}catch(Exception ex){store.Log(ex.Message);}
        Add("Open local directory","M 1,13 L 1,3 6,3 8,5 15,5 15,13 Z",()=>{ModDetails.Open(local!);return Task.CompletedTask;},local!=null);
        Add("Download / update","M 8,1 L 8,10 M 4,6 L 8,10 12,6 M 1,11 L 1,15 15,15 15,11",async ()=>await DownloadMods(new[]{mod.Mod}),active==null&&(!repositoryPage||!SteamMode)&&!mod.Mod.GameLocal&&!ignored.ContainsKey(mod.Id));
        Add("Force download","M 8,1 L 8,10 M 4,6 L 8,10 12,6 M 1,11 L 1,15 15,15 15,11",async ()=>await DownloadMods(new[]{mod.Mod},force:true),active==null&&(!repositoryPage||!SteamMode)&&!mod.Mod.GameLocal&&!ignored.ContainsKey(mod.Id));
        if(!repositoryPage)Add(ignored.ContainsKey(mod.Id)?"Unignore":"Ignore","M 1,8 Q 8,-2 15,8 Q 8,18 1,8 M 6,8 A 2,2 0 1 0 10,8 A 2,2 0 1 0 6,8 M 2,2 L 14,14",()=>{SetIgnored(mod,!ignored.ContainsKey(mod.Id));return Task.CompletedTask;});
        if(repositoryPage)Add("Delete local data","M 2,4 L 14,4 M 5,4 L 5,2 11,2 11,4 M 4,4 L 5,15 11,15 12,4 M 7,7 L 7,12 M 9,7 L 9,12",async ()=>await DeleteLocal(mod.Mod),active==null&&!SteamMode&&!mod.Mod.GameLocal&&local!=null);
        menu.PlacementTarget=row;menu.IsOpen=true;e.Handled=true;
    }
}
