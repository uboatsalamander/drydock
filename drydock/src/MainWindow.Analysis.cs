// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
namespace DryDock;
public partial class MainWindow
{
    private static string AssetOverlapDescription(Finding a,Finding b)
    {
        if(a.AssetHash.Length==0||b.AssetHash.Length==0)return "Potential overlap (not a confirmed conflict)";
        if(a.AssetHash==b.AssetHash)return a.AssetKind=="Bundle"?"Identical bundle bytes":"Identical serialized object bytes; external data and references may differ";
        return a.AssetKind=="Bundle"?"Same bundle name, different file bytes (potential conflict)":"Same internal asset path, different serialized bytes (potential conflict)";
    }
    private sealed record AnalysisRow(Mod Mod,string Status,bool Focused,GameModOrder Order){public string OrderText=>Order.Display(Mod);public int OrderRank=>Order.SortRank(Mod);public string Title=>Mod.Title+(Mod.GameLocal?" (local)":"");public string Author=>Mod.Author;}
    private HashSet<string> focusedIds=new();
    private Mod[] AnalysisLocalMods(){
        IEnumerable<Mod> mods=items.Where(m=>m.Folder.Length>0);
        if(store!=null&&VanillaIndex.Valid(store.Settings.GamePath))mods=mods.Prepend(new Mod(VanillaIndex.Id,"UBOAT Vanilla",0,0,"Game installation",store.Settings.GamePath,Author:"Deep Water Studio"));
        return mods.ToArray();
    }
    private Mod[] FocusedMods()=>AnalysisLocalMods().Where(m=>focusedIds.Contains(m.Id)).ToArray();
    private void ChangeFocus(IEnumerable<string> ids,bool value){if(store==null||active!=null)return;try{store.SetFocus(ids,value);focusedIds=store.ReadFocus();store.Log($"[Focus] {focusedIds.Count} stored analysis IDs.");overlapWindow?.Close();RenderAnalysis();}catch(Exception ex){store.Log("[Focus] "+ex);Status.Text="Focus could not be saved.";RenderAnalysis();}}
    private void ToggleFocus(object sender,RoutedEventArgs e){if(sender is CheckBox box&&box.DataContext is AnalysisRow row){if(active!=null){box.IsChecked=row.Focused;return;}ChangeFocus(new[]{row.Mod.Id},box.IsChecked==true);}}
    private void FocusSelected(object sender,RoutedEventArgs e)=>ChangeFocus(AnalysisSelectionMods().Select(m=>m.Id),true);
    private void ClearFocus(object sender,RoutedEventArgs e)=>ChangeFocus(focusedIds.ToArray(),false);
    private void FocusFilter(object sender,RoutedEventArgs e)=>RenderAnalysis();
    private async void AnalyzeFocused(object sender,RoutedEventArgs e)=>await AnalyzeMods(FocusedMods(),false,false);
    private async void CompareFocused(object sender,RoutedEventArgs e)=>await AnalyzeMods(FocusedMods(),false,true);
    private void SimilarityFilterChanged(object sender,RoutedEventArgs e){if(ConfidenceLabel==null||ConfidenceFilter==null)return; ConfidenceLabel.Text=SimilarityConfidence.Label((int)ConfidenceFilter.Value); if(store!=null)store.Settings.SimilarityMinimum=(int)ConfidenceFilter.Value; if(page=="Analysis")ShowAnalysis();}
    private void AuthorFilterChanged(object sender,RoutedEventArgs e){if(store==null)return;store.Settings.ExcludeSameAuthor=ExcludeSameAuthor.IsChecked==true;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);overlapWindow?.Close();ShowAnalysis();}
    private bool SameAuthor(string a,string b)=>OverlapIndex.SameAuthor(items.FirstOrDefault(m=>m.Id==a),items.FirstOrDefault(m=>m.Id==b));
    private readonly Dictionary<string,ModAnalysis> verifiedAnalysis=new();
    private readonly HashSet<string> cachedComparisonIds=new();
    private readonly Dictionary<string,List<SimilarityHit>> similarityByMod=new();
    private string? comparisonFocusId;
    private OverlapMapWindow? overlapWindow;
    private string? probeOtherId;
    private HashSet<string>? probeTargets;
    private string analysisTab="Summary";
    private bool renderingAnalysis;
    private static string SnapshotVersion(Mod mod,string root,string snapshot)
    {
        try{var current=ModDetails.LocalDirectory(mod,root);if(current==null)return "—";if((mod.SteamManaged||mod.GameLocal)&&snapshot!="current")return "—";var path=(mod.SteamManaged||mod.GameLocal)?current:Path.Combine(Path.GetDirectoryName(current)!,snapshot);if(!Directory.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return "—";var manifest=Path.Combine(path,"manifest.json");if(!File.Exists(manifest)||(File.GetAttributes(manifest)&FileAttributes.ReparsePoint)!=0||new FileInfo(manifest).Length>2_000_000)return "Unknown";using var doc=JsonDocument.Parse(File.ReadAllText(manifest));return doc.RootElement.EnumerateObject().FirstOrDefault(p=>p.Name.Equals("version",StringComparison.OrdinalIgnoreCase)).Value.ToString() is {Length:>0} version?version:"Unknown";}catch{return "Unknown";}
    }
    private void RenderAnalysis()
    {
        if(store==null||AnalysisMods==null||renderingAnalysis)return;
        renderingAnalysis=true;
        try{
            if(!AnalysisTabs.Children.OfType<Button>().Any())foreach(var tab in new[]{"Summary","Harmony","Parameters","Fields","Data Sheets","Assets","Dependencies","Source","Conflicts","Similarity","Post-analysis"}){var button=new Button{Content=tab,ToolTip=tab switch {"Summary"=>"Show analysis coverage and status.","Harmony"=>"Inspect detected Harmony patch targets.","Parameters"=>"Inspect detected parameter modifications.","Fields"=>"Inspect field access and modification candidates.","Data Sheets"=>"Inspect detected spreadsheet data and changes.","Assets"=>"Inspect asset inventory and references.","Dependencies"=>"Inspect detected dependencies.","Source"=>"Inspect available source and decompiled code findings.","Conflicts"=>"Inspect candidate overlaps between mods.","Similarity"=>"Inspect matching code blocks and confidence levels.",_=>tab},Padding=new Thickness(9,2,9,2)};button.Click+=(_,_)=>{analysisTab=tab;ClearProbe();ShowAnalysis();};AnalysisTabs.Children.Insert(AnalysisTabs.Children.IndexOf(ExcludeSameAuthor),button);}
            var selected=AnalysisMods.SelectedItems.Cast<AnalysisRow>().Select(x=>x.Mod.Id).ToHashSet();var query=AnalysisSearch.Text.Trim();var local=AnalysisLocalMods();
            // Never retain verified results after a snapshot has changed via repository operations.
            foreach(var key in verifiedAnalysis.Keys.Where(id=>!local.Any(m=>m.Id==id)).ToArray())verifiedAnalysis.Remove(key);
            if(cachedComparisonIds.Any(id=>!verifiedAnalysis.ContainsKey(id))){similarityByMod.Clear();cachedComparisonIds.Clear();comparisonFocusId=null;}
            var sorting=AnalysisMods.Items.SortDescriptions.ToArray();
            AnalysisMods.ItemsSource=local.Where(m=>m.Matches(query)&&(ShowAllMods.IsChecked==true||focusedIds.Contains(m.Id))).Select(m=>new AnalysisRow(m,verifiedAnalysis.TryGetValue(m.Id,out var a)?a.Partial&&m.Id!=VanillaIndex.Id?(cachedComparisonIds.Contains(m.Id)?"Partial / compared":"Partial"):(cachedComparisonIds.Contains(m.Id)?"Compared":"Analyzed"):"Pending",focusedIds.Contains(m.Id),gameModOrder)).ToArray();
            foreach(var sort in sorting)AnalysisMods.Items.SortDescriptions.Add(sort);
            foreach(var col in AnalysisMods.Columns){var sort=sorting.Where(x=>x.PropertyName==col.SortMemberPath).ToArray();col.SortDirection=sort.Length>0?sort[0].Direction:null;}
            FocusCount.Text=$"Focused: {FocusedMods().Length}";
            foreach(AnalysisRow r in AnalysisMods.Items)if(selected.Contains(r.Mod.Id))AnalysisMods.SelectedItems.Add(r);
            if(AnalysisMods.SelectedItems.Count==0&&AnalysisMods.Items.Count>0)AnalysisMods.SelectedIndex=0;
        }finally{renderingAnalysis=false;}
        ShowAnalysis();
    }
    private void FilterAnalysis(object sender,TextChangedEventArgs e){if(page=="Analysis")RenderAnalysis();}
    private void AnalysisSelection(object sender,SelectionChangedEventArgs e){if(!renderingAnalysis&&page=="Analysis"){ClearProbe();ShowAnalysis();}}
    private void UpdateAnalysisButtons(){if(AnalysisMods==null||AnalyzeAllButton==null||CompareAllButton==null||AnalyzeFocusedButton==null||CompareFocusedButton==null||OverlapMapButton==null)return;var local=AnalysisLocalMods();AnalyzeAllButton.IsEnabled=active==null&&local.Length>0;CompareAllButton.IsEnabled=active==null&&local.Length>=2;OverlapMapButton.IsEnabled=active==null&&verifiedAnalysis.Count>0;if(PostAnalysisButton!=null)PostAnalysisButton.IsEnabled=active==null&&store!=null;AnalyzeFocusedButton.IsEnabled=active==null&&FocusedMods().Length>0;CompareFocusedButton.IsEnabled=active==null&&FocusedMods().Length>=2;}
    private void ClearProbe(){probeOtherId=null;probeTargets=null;}
    private void FilterFindings(object sender,TextChangedEventArgs e){if(page=="Analysis"){ClearProbe();ShowAnalysis();}}
    private void FindingSelection(object sender,SelectionChangedEventArgs e)
    {
        if(FindingDetail==null)return;
        if(FindingsGrid.SelectedItem is not Finding f){FindingDetail.Text="";CompareSourceButton.Visibility=Visibility.Collapsed;return;}
        CompareSourceButton.Visibility=f.Category is "Similarity" or "Conflicts"?Visibility.Visible:Visibility.Collapsed;
        var text=$"{f.Name}\n\n{f.Detail}";
        if(f.Location.Length>0)text+="\nSource: "+f.Location;
        if(AnalysisMods.SelectedItem is AnalysisRow row)text+="\nSelected mod: "+row.Title+SourcePreview(row.Mod,f.Location,f.EndLine);
        if(f.OtherId.Length>0&&AnalysisLocalMods().FirstOrDefault(m=>m.Id==f.OtherId) is {} other)text+="\n\nOther mod: "+other.Title+"\nSource: "+f.OtherLocation+SourcePreview(other,f.OtherLocation,f.OtherEndLine);
        FindingDetail.Text=text;
    }
    private static int DiagnosticEnd(string location,int count)=>int.TryParse(location.Split(':').Last(),out int line)?line+count-1:0;
    private string SourcePreview(Mod mod,string location,int endLine=0)
    {
        try{
            var match=System.Text.RegularExpressions.Regex.Match(location,@"^(.+\.cs):(\d+)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if(!match.Success||!int.TryParse(match.Groups[2].Value,out int line)||line<1)return "";
            var root=mod.Id==VanillaIndex.Id?Path.Combine(store!.Root,"vanilla-cache"):ModDetails.LocalDirectory(mod,store!.Root);if(root==null)return "";
            var path=Path.GetFullPath(Path.Combine(root,match.Groups[1].Value));
            if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(path)||new FileInfo(path).Length>8_000_000)return "";
            for(string? entry=path;entry!=null&&!string.Equals(entry,root,StringComparison.OrdinalIgnoreCase);entry=Path.GetDirectoryName(entry))if((File.GetAttributes(entry)&FileAttributes.ReparsePoint)!=0)return "";
            return "\n\n"+string.Join("\n",File.ReadLines(path).Skip(line-1).Take(endLine>=line?endLine-line+1:35).Select((v,i)=>$"{line+i,5}: {v[..Math.Min(v.Length,500)]}"));
        }catch(Exception ex){return "\nSource preview unavailable: "+ex.Message;}
    }
    private void CompareSource(object sender,RoutedEventArgs e)
    {
        if(FindingsGrid.SelectedItem is not Finding f||f.Category is not ("Similarity" or "Conflicts")||AnalysisMods.SelectedItem is not AnalysisRow row||AnalysisLocalMods().FirstOrDefault(m=>m.Id==f.OtherId) is not {} other)return;
        string Preview(Mod m,string location,int end){var code=SourcePreview(m,location,end);if(!string.IsNullOrWhiteSpace(code))return code;var matches=verifiedAnalysis.GetValueOrDefault(m.Id)?.Findings.Where(x=>x.Location==location&&(f.OverlapKey.Length==0||OverlapIndex.Key(x)==f.OverlapKey)).Take(20).Select(x=>x.Name+"\n"+x.Detail);return matches==null?"Source unavailable":string.Join("\n",matches);}
        var a=Preview(row.Mod,f.Location,f.EndLine).TrimStart('\n').Split('\n');var b=Preview(other,f.OtherLocation,f.OtherEndLine).TrimStart('\n').Split('\n');
        string Body(string line){int n=line.IndexOf(':');return n<0?line.Trim():line[(n+1)..].Trim();}
        var aa=a.Select(Body).ToArray();var bb=b.Select(Body).ToArray();var matchedA=new HashSet<int>();var matchedB=new HashSet<int>();
        if((long)a.Length*b.Length<=2_000_000){var lcs=new int[a.Length+1,b.Length+1];for(int i=a.Length-1;i>=0;i--)for(int j=b.Length-1;j>=0;j--)lcs[i,j]=aa[i]==bb[j]?1+lcs[i+1,j+1]:Math.Max(lcs[i+1,j],lcs[i,j+1]);int x=0,y=0;while(x<a.Length&&y<b.Length){if(aa[x]==bb[y]){matchedA.Add(x++);matchedB.Add(y++);}else if(lcs[x+1,y]>=lcs[x,y+1])x++;else y++;}}
        else{var setA=aa.ToHashSet();var setB=bb.ToHashSet();for(int i=0;i<aa.Length;i++)if(setB.Contains(aa[i]))matchedA.Add(i);for(int i=0;i<bb.Length;i++)if(setA.Contains(bb[i]))matchedB.Add(i);}
        var window=new Window{Title="DryDock - Source comparison",Width=Math.Clamp(store!.Settings.CompareWidth,600,2500),Height=Math.Clamp(store.Settings.CompareHeight,400,1600),Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21,33,42)),Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(226,234,240))};
        var dock=new DockPanel{Margin=new Thickness(12)};window.Content=dock;
        var caption=new TextBlock{Text=f.Detail+"\nHighlighted lines differ; unchanged lines are matched by trimmed text. This is not a semantic diff.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(caption,Dock.Top);dock.Children.Add(caption);
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(Math.Clamp(store.Settings.CompareFraction,.15,.85),GridUnitType.Star)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-Math.Clamp(store.Settings.CompareFraction,.15,.85),GridUnitType.Star)});dock.Children.Add(grid);var splitter=new GridSplitter{Width=6,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(52,73,86))};Grid.SetColumn(splitter,1);grid.Children.Add(splitter);var panes=new List<RichTextBox>();bool syncing=false;
        void Pane(int column,string title,string[] lines,HashSet<int> matched){var panel=new DockPanel{Margin=new Thickness(4)};Grid.SetColumn(panel,column);grid.Children.Add(panel);var label=new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(label,Dock.Top);panel.Children.Add(label);var box=new RichTextBox{IsReadOnly=true,FontFamily=new System.Windows.Media.FontFamily("Consolas"),FontSize=12,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21,33,42)),Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(226,234,240))};box.Document.PageWidth=2000;for(int i=0;i<lines.Length;i++){var para=new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(lines[i])){Margin=new Thickness(0),Background=matched.Contains(i)?System.Windows.Media.Brushes.Transparent:new System.Windows.Media.SolidColorBrush(column==0?System.Windows.Media.Color.FromRgb(88,48,49):System.Windows.Media.Color.FromRgb(39,77,59))};box.Document.Blocks.Add(para);}panel.Children.Add(box);panes.Add(box);box.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,ev)=>{if(syncing||panes.Count!=2)return;syncing=true;try{var peer=panes.First(x=>x!=box);peer.ScrollToVerticalOffset(ev.VerticalOffset);peer.ScrollToHorizontalOffset(ev.HorizontalOffset);}finally{syncing=false;}}));}
        Pane(0,row.Mod.Title+"\n"+f.Location,a,matchedA);Pane(2,other.Title+"\n"+f.OtherLocation,b,matchedB);if(store.Settings.CompareLeft is double left&&store.Settings.CompareTop is double top&&left>=SystemParameters.VirtualScreenLeft&&top>=SystemParameters.VirtualScreenTop&&left+100<SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth&&top+100<SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight){window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=left;window.Top=top;} if(store.Settings.CompareMaximized)window.WindowState=WindowState.Maximized;window.Closing+=(_,_)=>{var bounds=window.WindowState==WindowState.Normal?new Rect(window.Left,window.Top,window.ActualWidth,window.ActualHeight):window.RestoreBounds;if(!bounds.IsEmpty&&bounds.Width>=600&&bounds.Height>=400){store.Settings.CompareWidth=bounds.Width;store.Settings.CompareHeight=bounds.Height;store.Settings.CompareLeft=bounds.Left;store.Settings.CompareTop=bounds.Top;}store.Settings.CompareMaximized=window.WindowState==WindowState.Maximized;store.Settings.CompareFraction=grid.ColumnDefinitions[0].ActualWidth/Math.Max(1,grid.ColumnDefinitions[0].ActualWidth+grid.ColumnDefinitions[2].ActualWidth);try{Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);}catch(Exception ex){store.Log("[Comparison layout] "+ex);}};NativeTheme.Apply(window);window.Show();
    }
    private void ShowAnalysis()
    {
        if(store==null||AnalysisCoverage==null||FindingsGrid==null||FindingAuthor==null)return;
        UpdateAnalysisButtons();
        foreach(var button in AnalysisTabs.Children.OfType<Button>())button.FontWeight=Equals(button.Content,analysisTab)?FontWeights.Bold:FontWeights.Normal;
        var mod=(AnalysisMods.SelectedItem as AnalysisRow)?.Mod; AnalysisTitle.Text=(AnalysisMods.SelectedItem as AnalysisRow)?.Title??"Select a local mod";
        var report=mod!=null?verifiedAnalysis.GetValueOrDefault(mod.Id):null;
        AnalysisCoverage.Text=report==null?"Run analysis to calculate results or validate the saved report for this snapshot.":$"Results: {report.Findings.Count}    Code blocks: {report.Code.Count}\n{(mod?.Id==VanillaIndex.Id?(report.Partial?"Game metadata and decompiled source candidates (coverage limitations; see analysis log)":"Game metadata and decompiled source candidates"):report.Partial?"Partial analysis (skipped files or syntax errors)":"Syntax and file inventory")}\nGame symbols: Not resolved";
        IEnumerable<Finding> rows=report?.Findings.Where(f=>f.Category==analysisTab)??Enumerable.Empty<Finding>();
        if(report!=null&&analysisTab=="Summary")rows=rows.Concat(report.Findings.Where(f=>f.Category!="Summary").GroupBy(f=>f.Category).Select(g=>new Finding("Summary",g.Key,$"{g.Count()} results","")));
        if(report!=null&&report.Id!=VanillaIndex.Id&&analysisTab=="Conflicts"){
            var own=report.Findings.Where(f=>f.Category!="Conflicts"&&OverlapIndex.Key(f)!=null).ToLookup(f=>OverlapIndex.Key(f));
            rows=verifiedAnalysis.Values.Where(a=>a.Id!=VanillaIndex.Id&&a.Id!=report.Id&&(!store.Settings.ExcludeSameAuthor||!SameAuthor(report.Id,a.Id))).SelectMany(a=>a.Findings.Where(f=>f.Category!="Conflicts"&&OverlapIndex.Key(f)!=null).SelectMany(f=>own[OverlapIndex.Key(f)].Select(r=>new Finding("Conflicts",a.Title,$"Target: {OverlapIndex.Label(OverlapIndex.Key(f)!)}\nCategory: {f.Category}\n{AssetOverlapDescription(r,f)}\n\nSelected: {r.Name}\n{r.Detail}\n\nOther: {f.Name}\n{f.Detail}",r.Location,f.Target,a.Id,f.Location,r.EndLine,f.EndLine){OverlapKey=OverlapIndex.Key(f)!})));
        }
        SimilarityFilters.Visibility=analysisTab=="Similarity"?Visibility.Visible:Visibility.Collapsed;
        if(analysisTab=="Similarity")rows=mod!=null&&similarityByMod.TryGetValue(mod.Id,out var hits)?hits.Where(h=>h.Confidence>=Math.Max(1,(int)ConfidenceFilter.Value)&&(!store.Settings.ExcludeSameAuthor||!SameAuthor(mod.Id,h.OtherId))).Select(h=>new Finding("Similarity",h.OtherMod,$"{h.Kind}\nConfidence: {SimilarityConfidence.Label(h.Confidence)}\n{h.Score}\nSelected block: {h.Block}\nOther block: {h.OtherBlock}",h.Location,"",h.OtherId,h.OtherLocation,h.EndLine,h.OtherEndLine)):Enumerable.Empty<Finding>();
        if(analysisTab=="Similarity"){
            AnalysisCoverage.Text=mod!=null&&similarityByMod.TryGetValue(mod.Id,out var matches)?$"Findings: {rows.Count()} of {matches.Count}\nSimilarity does not establish copying or direction.":"Use Compare focused or Compare all.";
            if(mod!=null&&similarityByMod.ContainsKey(mod.Id))AnalysisCoverage.Text+="\nCompared with: "+(comparisonFocusId==null||comparisonFocusId==mod.Id?$"{similarityByMod.Count-1} other analyzed mods":verifiedAnalysis.GetValueOrDefault(comparisonFocusId)?.Title??"Selected mod");
        }
        if(analysisTab=="Conflicts"){if(mod?.Id==VanillaIndex.Id){rows=Enumerable.Empty<Finding>();AnalysisCoverage.Text="Vanilla is a reference baseline and is excluded from mod conflicts.";}else{rows=rows.ToList();AnalysisCoverage.Text=$"Findings: {rows.Count()}\nAnalyzed mods: {verifiedAnalysis.Values.Count(a=>a.Id!=VanillaIndex.Id)}\nPotential candidate overlaps between mods only. Game symbols are not resolved.";}}
        if(analysisTab=="Post-analysis"){var state=GetPostAnalysisState();rows=PostAnalysisRows(mod,state);AnalysisCoverage.Text=state==null?"Import an AI report using Post-analysis.":$"AI interactions: {state.Saved.Report.Interactions.Length}; stale: {state.StaleInteractionIds.Count}"+(state.Stale?"\nCorpus changed; coverage is historical.":"\nStatic evidence only; not runtime verified.");}
        if(probeOtherId!=null)rows=rows.Where(f=>f.OtherId==probeOtherId);
        if(probeTargets!=null)rows=rows.Where(f=>analysisTab=="Post-analysis"?probeTargets.Contains(f.Target):OverlapIndex.Key(f) is string key&&probeTargets.Contains(key));
        if(probeOtherId!=null||probeTargets!=null)AnalysisCoverage.Text+="\nFiltered by Overlap map. Select a tab or edit the search to clear.";
        FindingSearch.ToolTip=analysisTab is "Conflicts" or "Similarity"?"Filter findings":"Filter results";
        FindingAuthor.Visibility=analysisTab is "Conflicts" or "Similarity"?Visibility.Visible:Visibility.Collapsed; var authors=AnalysisLocalMods().ToDictionary(m=>m.Id,m=>m.Author); if(analysisTab is "Conflicts" or "Similarity")rows=rows.Select(f=>f with {Author=authors.GetValueOrDefault(f.OtherId,"")}); var query=FindingSearch?.Text.Trim()??"";FindingsGrid.ItemsSource=rows.Where(f=>f.Author.Contains(query,StringComparison.OrdinalIgnoreCase)||f.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||f.Detail.Contains(query,StringComparison.OrdinalIgnoreCase)||f.Location.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private void OpenOverlapMap(object sender,RoutedEventArgs e)
    {
        if(active!=null||verifiedAnalysis.Count==0)return;
        if(overlapWindow!=null){overlapWindow.Activate();return;}
        var selected=AnalysisSelectionMods().Select(m=>m.Id).ToArray();
        overlapWindow=new OverlapMapWindow(verifiedAnalysis.Values.ToArray(),similarityByMod,selected,FocusedMods().Select(m=>m.Id).ToArray(),AnalysisLocalMods().Length,ProbeOverlap,store!.Settings,store.Root,AnalysisLocalMods().ToDictionary(m=>m.Id,m=>m),GetPostAnalysisState()){Owner=this};
        overlapWindow.Closed+=(_,_)=>{overlapWindow=null;try{if(store!=null){ExcludeSameAuthor.IsChecked=store.Settings.ExcludeSameAuthor;Store.WriteJson(Path.Combine(store.Root,"settings.json"),store.Settings);if(page=="Analysis")ShowAnalysis();}}catch(Exception ex){store?.Log("[Map settings] "+ex.Message);}};
        NativeTheme.Apply(overlapWindow);overlapWindow.Show();
    }
    private void ProbeOverlap(string id,string? other,string category,HashSet<string>? targets)
    {
        if(active!=null||!verifiedAnalysis.ContainsKey(id))return;
        if(category=="Similarity"&&store!=null){ExcludeSameAuthor.IsChecked=store.Settings.ExcludeSameAuthor;ConfidenceFilter.Value=Math.Clamp(store.Settings.MapConfidence,1,4);}
        Navigation.SelectedIndex=3;ShowAllMods.IsChecked=true;AnalysisSearch.Text="";RenderAnalysis();FindingSearch.Text="";
        var row=AnalysisMods.Items.Cast<AnalysisRow>().FirstOrDefault(r=>r.Mod.Id==id);if(row==null)return;
        renderingAnalysis=true;try{AnalysisMods.SelectedItems.Clear();AnalysisMods.SelectedItem=row;AnalysisMods.ScrollIntoView(row);}finally{renderingAnalysis=false;}
        analysisTab=category=="Harmony"&&other!=null?"Conflicts":category;
        probeOtherId=analysisTab is "Conflicts" or "Similarity"?other:null;
        probeTargets=analysisTab is "Post-analysis" or "Harmony" or "Conflicts" or "Fields" or "Data Sheets" or "Assets"?targets:null;
        ShowAnalysis();if(FindingsGrid.Items.Count>0){FindingsGrid.SelectedIndex=0;FindingsGrid.ScrollIntoView(FindingsGrid.SelectedItem);}Activate();
    }
    private Mod[] AnalysisSelectionMods()=>AnalysisMods.SelectedItems.Cast<AnalysisRow>().Select(x=>x.Mod).ToArray();
    private readonly Dictionary<string,Dictionary<string,ModAnalysis>> repositoryReports=new();
    private readonly Dictionary<string,SavedComparison> repositoryComparisons=new();
    private ModAnalysis? sharedVanilla;
    private void InvalidateMemoryCache()
    {
        repositoryReports.Clear();repositoryComparisons.Clear();sharedVanilla=null;
    }
    private void RememberReports()
    {
        if(store==null)return;
        var scope=AnalysisStorage.Scope(store);
        var reports=verifiedAnalysis.ToDictionary(x=>x.Key,x=>x.Value);
        if(reports.Remove(VanillaIndex.Id,out var vanilla))sharedVanilla=vanilla;
        repositoryReports[scope]=reports;
    }
    private async Task RestoreRepositoryCache(CancellationToken ct,bool full=false)
    {
        if(store==null)return;
        var repository=store;var local=AnalysisLocalMods();var scope=AnalysisStorage.Scope(repository);
        var memory=repositoryReports.TryGetValue(scope,out var previous)?new Dictionary<string,ModAnalysis>(previous):new Dictionary<string,ModAnalysis>();
        foreach(var entry in repositoryReports.Values)foreach(var pair in entry)memory.TryAdd(pair.Key,pair.Value);
        if(sharedVanilla!=null)memory[VanillaIndex.Id]=sharedVanilla;
        repositoryComparisons.TryGetValue(scope,out var priorComparison);
        var progress=new Progress<string>(message=>{if(active!=null)Status.Text=message;});
        var restored=await Task.Run(()=>{
            var engine=new AnalysisEngine(repository);var reports=new Dictionary<string,ModAnalysis>();int i=0;
            foreach(var mod in local)
            {
                ct.ThrowIfCancellationRequested();((IProgress<string>)progress).Report($"Validating saved analysis {++i}/{local.Length}: {mod.Title}");
                try{if(engine.RestoreCached(mod,ct,full,memory) is {} report)reports[mod.Id]=report;}
                catch(Exception ex) when(ex is not OperationCanceledException){repository.Log("[Cache] "+mod.Id+": "+ex.Message);}
            }
            ct.ThrowIfCancellationRequested();var comparison=AnalysisStorage.ValidComparison(priorComparison,reports)?priorComparison:AnalysisStorage.RestoreComparison(repository,reports);
            return (Reports:reports,Comparison:comparison);
        },ct);
        ct.ThrowIfCancellationRequested();
        verifiedAnalysis.Clear();foreach(var pair in restored.Reports)verifiedAnalysis[pair.Key]=pair.Value;
        similarityByMod.Clear();cachedComparisonIds.Clear();comparisonFocusId=null;
        if(restored.Comparison is {} saved)
        {
            foreach(var pair in saved.Hits)similarityByMod[pair.Key]=pair.Value;
            cachedComparisonIds.UnionWith(saved.Fingerprints.Keys);comparisonFocusId=saved.SelectedId;
        }
        if(!verifiedAnalysis.ContainsKey(VanillaIndex.Id))sharedVanilla=null;
        RememberReports();
        if(restored.Comparison!=null)repositoryComparisons[scope]=restored.Comparison;else repositoryComparisons.Remove(scope);
        // Drop stale reports across scopes when their physical source is shared.
        foreach(var entry in repositoryReports)
        {
            if(entry.Key==scope)continue;
            foreach(var mod in local.Where(m=>m.GameLocal||(entry.Key.StartsWith("steam",StringComparison.Ordinal)==repository.Settings.UseSteamWorkshop)))
                if(entry.Value.TryGetValue(mod.Id,out var old)&&(!verifiedAnalysis.TryGetValue(mod.Id,out var current)||current.Fingerprint!=old.Fingerprint))entry.Value.Remove(mod.Id);
        }
        foreach(var entry in repositoryComparisons.ToArray())
        {
            if(entry.Key==scope)continue;
            if(entry.Value.Fingerprints.Any(pair=>pair.Key==VanillaIndex.Id?(sharedVanilla==null||sharedVanilla.Fingerprint!=pair.Value):!repositoryReports.TryGetValue(entry.Key,out var savedReports)||!savedReports.TryGetValue(pair.Key,out var report)||report.Fingerprint!=pair.Value))repositoryComparisons.Remove(entry.Key);
        }
        repository.Log($"[Cache] Restored {verifiedAnalysis.Count}/{local.Length} analyses; compared mods={cachedComparisonIds.Count}");
    }
    private async Task RestoreCurrentRepository(bool full=false)
    {
        if(store==null||active!=null)return;
        await Run(async ct=>{
            await RestoreRepositoryCache(ct,full);
            activity=$"Restored {verifiedAnalysis.Count} saved analyses; {cachedComparisonIds.Count} compared mods.";
        },analysisOperation:true);
    }
    private async void AnalyzeAll(object sender,RoutedEventArgs e)=>await AnalyzeMods(AnalysisLocalMods(),false,false);
    private async void CompareAllCode(object sender,RoutedEventArgs e)=>await AnalyzeMods(AnalysisLocalMods(),false,true);
    private async Task AnalyzeMods(Mod[] mods,bool force,bool compare,string? selectedId=null)
    {
        if(store==null||mods.Length==0||active!=null)return;overlapWindow?.Close();ClearProbe();var repository=store;similarityByMod.Clear();cachedComparisonIds.Clear();comparisonFocusId=null;foreach(var mod in mods)verifiedAnalysis.Remove(mod.Id);IProgress<string> progress=new Progress<string>(s=>{if(active!=null)Status.Text=s;});
        await Run(async ct=>{
            using var log=new OperationDiagnostics(repository,"analysis",$"mods={mods.Length}; force={force}; comparison preparation={compare}");
            var reports=await Task.Run(()=>{var engine=new AnalysisEngine(repository){Diagnostic=log.Write};var list=new List<ModAnalysis>();int i=0;foreach(var mod in mods){ct.ThrowIfCancellationRequested();progress.Report($"Analyzing {++i}/{mods.Length}: {mod.Title}");try{var watch=System.Diagnostics.Stopwatch.StartNew();var report=mod.Id==VanillaIndex.Id?engine.AnalyzeVanilla(mod,force,progress,ct):engine.Analyze(mod,force,ct);list.Add(report);log.Write($"Mod {mod.Id} {mod.Title}; author={mod.Author}; elapsed={watch.ElapsedMilliseconds} ms; partial={report.Partial}; blocks={report.Code.Count}; tokens={report.Code.Sum(x=>(long)x.TokenCount)}; "+string.Join(", ",report.Findings.GroupBy(f=>f.Category).Select(g=>$"{g.Key}={g.Count()}")));foreach(var group in report.Findings.Where(f=>f.Category is "Harmony" or "Fields" or "Parameters" or "Data Sheets").GroupBy(f=>f.Category))foreach(var f in group.DistinctBy(f=>f.Location).Take(10)){log.Write($"Sample {group.Key}: {f.Name} {f.Location} {f.Detail}"+SourcePreview(mod,f.Location,f.EndLine>0?f.EndLine:DiagnosticEnd(f.Location,group.Key=="Harmony"?8:1)));}log.Sample();}catch(Exception ex) when(ex is not OperationCanceledException){repository.Log($"[Analysis] {mod.Id}: {ex}");log.Write(ex.ToString());}}return list;},ct);
            log.Write($"Analysis complete: {reports.Count}/{mods.Length}");log.Complete();foreach(var mod in mods)verifiedAnalysis.Remove(mod.Id);foreach(var report in reports)verifiedAnalysis[report.Id]=report;
            RememberReports();
            similarityByMod.Clear();cachedComparisonIds.Clear();comparisonFocusId=null;
            if(compare){
                using var comparisonLog=new OperationDiagnostics(repository,"comparison",$"mods={reports.Count}; selected={selectedId??"all"}; blocks={reports.Sum(r=>r.Code.Count)}");
                var comparisons=await Task.Run(()=>{var result=AnalysisEngine.ComparePairs(reports,selectedId,progress,ct,comparisonLog.Write);var lookup=mods.ToDictionary(m=>m.Id);var loggedBlocks=new HashSet<(string,string,int)>();string LogBlock(string id,string location,int end)=>loggedBlocks.Add((id,location,end))?SourcePreview(lookup[id],location,end):"\n[Source already logged for this mod and range]";long same=0,unknown=0;comparisonLog.Write($"Exclude same author UI={repository.Settings.ExcludeSameAuthor}; unknown author IDs={mods.Count(m=>string.IsNullOrWhiteSpace(m.AuthorId)||m.AuthorId=="0")}");foreach(var pair in result)foreach(var hit in pair.Value.Where(h=>string.CompareOrdinal(pair.Key,h.OtherId)<0)){ct.ThrowIfCancellationRequested();var a=lookup[pair.Key];var b=lookup[hit.OtherId];bool known=!string.IsNullOrWhiteSpace(a.AuthorId)&&a.AuthorId!="0"&&!string.IsNullOrWhiteSpace(b.AuthorId)&&b.AuthorId!="0";if(!known)unknown++;else if(a.AuthorId==b.AuthorId)same++;comparisonLog.Write($"Authors: {a.Author} ({a.AuthorId}) / {b.Author} ({b.AuthorId}); same={known&&a.AuthorId==b.AuthorId}");comparisonLog.Write($"Finding {lookup[pair.Key].Title} ({pair.Key}) / {hit.OtherMod} ({hit.OtherId})\n{hit.Kind}; confidence={SimilarityConfidence.Label(hit.Confidence)}\n{hit.Score}\n{hit.Block} {hit.Location}"+LogBlock(pair.Key,hit.Location,hit.EndLine)+$"\n{hit.OtherBlock} {hit.OtherLocation}"+LogBlock(hit.OtherId,hit.OtherLocation,hit.OtherEndLine));}comparisonLog.Write($"Same-author findings={same}; unknown-author findings={unknown}; unique source blocks={loggedBlocks.Count}");comparisonLog.Write("Confidence counts: "+string.Join(", ",result.Values.SelectMany(x=>x).GroupBy(x=>x.Confidence).Select(g=>$"{SimilarityConfidence.Label(g.Key)}={g.LongCount()/2}")));comparisonLog.Complete();return result;},ct);
                ct.ThrowIfCancellationRequested();await Task.Run(()=>AnalysisStorage.SaveComparison(repository,reports,selectedId,comparisons),ct);
                repositoryComparisons[AnalysisStorage.Scope(repository)]=new SavedComparison(reports.ToDictionary(r=>r.Id,r=>r.Fingerprint),selectedId,comparisons);
                foreach(var pair in comparisons)similarityByMod[pair.Key]=pair.Value;cachedComparisonIds.UnionWith(comparisons.Keys);comparisonFocusId=selectedId;
                analysisTab="Similarity";
                long count=similarityByMod.Values.Sum(x=>(long)x.Count)/2;
                activity=$"Code comparison completed: {count} matched block pairs. {reports.Count}/{mods.Length} mods analyzed.";
                repository.Log("[Similarity] "+activity);repository.Log("[Similarity] Confidence: "+string.Join(", ",similarityByMod.Values.SelectMany(x=>x).GroupBy(x=>x.Confidence).OrderByDescending(x=>x.Key).Select(x=>$"{SimilarityConfidence.Label(x.Key)}={x.LongCount()/2}")));
            }else{
                var saved=await Task.Run(()=>AnalysisStorage.RestoreComparison(repository,verifiedAnalysis),ct);
                if(saved!=null){repositoryComparisons[AnalysisStorage.Scope(repository)]=saved;foreach(var pair in saved.Hits)similarityByMod[pair.Key]=pair.Value;cachedComparisonIds.UnionWith(saved.Fingerprints.Keys);comparisonFocusId=saved.SelectedId;}
                activity=$"Analysis completed: {reports.Count}/{mods.Length} mods analyzed ({reports.Count(x=>x.Partial&&x.Id!=VanillaIndex.Id)} partial).";}
        }, analysisOperation:true);
    }
}
