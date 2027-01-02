// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DryDock;
public partial class MainWindow
{
    private SavedPostAnalysis? postAnalysisSaved;
    private string? postAnalysisScope;
    private Store? postAnalysisStore;
    private PostAnalysisMod[] PostAnalysisMods()
        =>AnalysisLocalMods().Where(m=>verifiedAnalysis.ContainsKey(m.Id)).Select(m=>{
            var a=verifiedAnalysis[m.Id];return new PostAnalysisMod(m.Id,m.Title,m.Author,m.AuthorId,a.Fingerprint,a.Partial,cachedComparisonIds.Contains(m.Id),m.Id==VanillaIndex.Id,gameModOrder.Rank(m));
        }).OrderBy(m=>m.ModId,StringComparer.Ordinal).ToArray();
    private PostAnalysisState? GetPostAnalysisState()
    {
        if(store==null)return null;
        var scope=AnalysisStorage.Scope(store);
        if(postAnalysisStore!=store||postAnalysisScope!=scope)
        {
            postAnalysisSaved=null;postAnalysisStore=store;postAnalysisScope=scope;
            try{postAnalysisSaved=PostAnalysisStorage.Load(store);}catch(Exception ex){store.Log("[Post-analysis] "+ex.Message);}
        }
        return postAnalysisSaved==null?null:PostAnalysisStorage.Evaluate(postAnalysisSaved,PostAnalysisMods(),comparisonFocusId,gameModOrder.Known,focusedIds,gameModOrder.EnabledCount);
    }
    private IEnumerable<Finding> PostAnalysisRows(Mod? mod,PostAnalysisState? state)
    {
        if(mod==null||state==null)return Enumerable.Empty<Finding>();
        return state.Saved.Report.Interactions.Where(i=>i.ModIds.Contains(mod.Id)).Select(i=>new Finding("Post-analysis",i.Title,
            (state.StaleInteractionIds.Contains(i.InteractionId)?"STALE — historical result\n":"")+
            $"{i.Classification} | Severity: {i.Severity} | Confidence: {i.Confidence:P0}\n{i.Summary}\n\n{i.Explanation}\n\nParticipants: {string.Join(", ",i.ModIds.Select(id=>verifiedAnalysis.GetValueOrDefault(id)?.Title??id))}\nConditions: {string.Join("; ",i.Conditions)}\nRecommendation: {i.Recommendation}\nEvidence:\n{string.Join("\n",i.Evidence.Select(e=>e.FindingId+": "+e.Reason))}\nRuntime verified: No","",i.InteractionId));
    }
    private void OpenPostAnalysis(object sender,RoutedEventArgs e)
    {
        if(store==null||active!=null)return;
        var repository=store;var folder=Path.Combine(repository.Root,"exports");Directory.CreateDirectory(folder);
        var window=new Window{Title="DryDock - AI Post-analysis",Owner=this,Width=740,Height=700,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(16)};window.Content=panel;
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};panel.Children.Add(status);
        var vanilla=new CheckBox{Content="Include relevant decompiled vanilla source (only if permitted)",IsChecked=false,Margin=new Thickness(0,0,0,10)};panel.Children.Add(vanilla);
        var scopePanel=new WrapPanel{Margin=new Thickness(0,0,0,8)};panel.Children.Add(scopePanel);
        var allScope=new RadioButton{Content="All analyzed mods",IsChecked=true,GroupName="ExportScope",Margin=new Thickness(0,0,12,0)};var activeScope=new RadioButton{Content="Active load order",GroupName="ExportScope",IsEnabled=gameModOrder.Known,Margin=new Thickness(0,0,12,0)};var focusScope=new RadioButton{Content="Focused mods",GroupName="ExportScope"};scopePanel.Children.Add(allScope);scopePanel.Children.Add(activeScope);scopePanel.Children.Add(focusScope);
        var scopeInfo=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};panel.Children.Add(scopeInfo);
        string SelectedScope()=>activeScope.IsChecked==true?"active":focusScope.IsChecked==true?"focused":"all";
        PostAnalysisMod[] SelectedSnapshots()=>PostAnalysisContract.SelectScope(PostAnalysisMods(),SelectedScope(),focusedIds);
        int RequestedCount()=>SelectedScope()=="active"?gameModOrder.EnabledCount:SelectedScope()=="focused"?FocusedMods().Count(m=>m.Id!=VanillaIndex.Id):AnalysisLocalMods().Count(m=>m.Id!=VanillaIndex.Id);
        var buttons=new WrapPanel();panel.Children.Add(buttons);
        Button Add(string title){var b=new Button{Content=title,Margin=new Thickness(0,0,8,8)};buttons.Children.Add(b);return b;}
        var export=Add("Export for AI");var import=Add("Import AI report");var open=Add("Open exports folder");
        var progressText=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)};panel.Children.Add(progressText);
        var bar=new ProgressBar{Height=12,Visibility=Visibility.Collapsed};panel.Children.Add(bar);
        var cancel=new Button{Content="Cancel",IsEnabled=false,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,4,0,8)};panel.Children.Add(cancel);
        CancellationTokenSource? operation=null;var elapsed=new System.Diagnostics.Stopwatch();
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};string phase="";
        void UpdateProgress()=>progressText.Text=$"{phase} | Elapsed: {elapsed.Elapsed:hh\\:mm\\:ss}";
        timer.Tick+=(_,_)=>UpdateProgress();
        cancel.Click+=(_,_)=>{operation?.Cancel();cancel.IsEnabled=false;};
        CancellationToken Begin(){operation=new CancellationTokenSource();buttons.IsEnabled=false;scopePanel.IsEnabled=false;cancel.IsEnabled=true;bar.Visibility=Visibility.Visible;bar.IsIndeterminate=true;phase="Preparing";elapsed.Restart();timer.Start();UpdateProgress();return operation.Token;}
        void End(){timer.Stop();elapsed.Stop();operation?.Dispose();operation=null;buttons.IsEnabled=true;scopePanel.IsEnabled=true;cancel.IsEnabled=false;bar.IsIndeterminate=false;bar.Visibility=Visibility.Collapsed;}
        var progress=new Progress<string>(message=>{if(operation!=null){phase=message;UpdateProgress();}});
        var detail=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=220};panel.Children.Add(detail);
        void RefreshScope(){var selected=SelectedSnapshots();scopeInfo.Text=$"Export: {selected.Count(m=>!m.IsVanilla)} analyzed non-vanilla mods; requested: {RequestedCount()}. Unanalyzed or unavailable mods are omitted.";export.IsEnabled=selected.Count(m=>!m.IsVanilla)>=2;}
        allScope.Checked+=(_,_)=>RefreshScope();activeScope.Checked+=(_,_)=>RefreshScope();focusScope.Checked+=(_,_)=>RefreshScope();
        void Refresh()
        {
            var state=GetPostAnalysisState();
            status.Text=$"Analyzed mods: {verifiedAnalysis.Count}    Compared mods: {cachedComparisonIds.Count}\nScope: {AnalysisStorage.Scope(repository)}\n"+(state==null?"No imported report.":$"Imported: {state.Saved.ImportedUtc} | Export scope: {state.Saved.Manifest.ExportScope}\nInteractions: {state.Saved.Report.Interactions.Length}; stale: {state.StaleInteractionIds.Count}"+(state.Stale?" (corpus changed)":""));
            detail.Text=state==null?PostAnalysisInstructions.External:state.Saved.Report.Summary+"\n\nRecommendations:\n"+string.Join("\n",state.Saved.Report.Recommendations);
            RefreshScope();import.IsEnabled=verifiedAnalysis.Count>0;
        }
        open.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});}catch(Exception ex){MessageBox.Show(window,ex.Message);}};
        export.Click+=async (_,_)=>{
            if(active!=null)return;var include=vanilla.IsChecked==true;var mods=AnalysisLocalMods().ToDictionary(m=>m.Id);var snapshots=SelectedSnapshots();if(snapshots.Count(m=>!m.IsVanilla)<2)return;var selectedIds=snapshots.Select(m=>m.ModId).ToHashSet(StringComparer.Ordinal);var reports=verifiedAnalysis.Values.Where(a=>selectedIds.Contains(a.Id)).ToArray();
            var manifest=new PostAnalysisManifest(PostAnalysisContract.SchemaVersion,AnalysisEngine.Revision,Guid.NewGuid().ToString("N"),DateTime.UtcNow.ToString("O"),PostAnalysisContract.CorpusId(snapshots,comparisonFocusId,SelectedScope()),AnalysisStorage.Scope(repository),comparisonFocusId,gameModOrder.Known,snapshots,SelectedScope(),RequestedCount(),gameModOrder.Known?gameModOrder.EnabledCount:null);
            var hits=similarityByMod.ToDictionary(p=>p.Key,p=>p.Value.ToList());var ct=Begin();
            try{var result=await Task.Run(()=>PostAnalysisExport.Write(repository,manifest,reports,hits,mods,include,ct,progress));detail.Text=$"Export created:\n{result.Path}\n\nArchive: {result.ArchiveBytes:N0} bytes ({result.ArchiveBytes/1048576.0:N1} MiB)\nUncompressed: {result.UncompressedBytes:N0} bytes\nFindings: {result.Findings:N0}\nOverlaps: {result.Overlaps:N0}\nSimilarities: {result.Similarities:N0}\nSource snippets: {result.Snippets:N0}\nElapsed: {result.Elapsed:g}\n\n"+PostAnalysisInstructions.External;progressText.Text="Export completed.";}
            catch(OperationCanceledException){progressText.Text="Operation cancelled.";}
            catch(Exception ex){repository.Log("[Post-analysis export] "+ex);MessageBox.Show(window,ex.Message);}
            finally{End();}
        };
        import.Click+=async (_,_)=>{
            var picker=new OpenFileDialog{Title="Select AI report",Filter="ZIP archives (*.zip)|*.zip",InitialDirectory=folder};if(picker.ShowDialog(window)!=true)return;var reportPath=picker.FileName;
            var current=verifiedAnalysis.ToDictionary(p=>p.Key,p=>p.Value);var ct=Begin();
            try{
                var exportPath=await Task.Run(()=>PostAnalysisImport.FindExport(reportPath,folder,ct,progress));
                ct.ThrowIfCancellationRequested();
                if(exportPath==null)
                {
                    picker=new OpenFileDialog{Title="Original export not found - select DryDock export",Filter="ZIP archives (*.zip)|*.zip",InitialDirectory=folder};
                    if(picker.ShowDialog(window)!=true){progressText.Text="Import cancelled: original export required.";return;}
                    exportPath=picker.FileName;
                }
                var matchedPath=exportPath;
                var saved=await Task.Run(()=>{var result=PostAnalysisImport.ReadReport(reportPath,matchedPath,current,ct,progress);ct.ThrowIfCancellationRequested();((IProgress<string>)progress).Report("Saving validated report (finalizing)");PostAnalysisStorage.Save(repository,result.Manifest,result.Report);return PostAnalysisStorage.Load(repository);});postAnalysisSaved=saved;postAnalysisScope=AnalysisStorage.Scope(repository);postAnalysisStore=repository;overlapWindow?.Close();Refresh();ShowAnalysis();}
            catch(OperationCanceledException){progressText.Text="Operation cancelled.";}
            catch(Exception ex){repository.Log("[Post-analysis import] "+ex);MessageBox.Show(window,ex.Message);}
            finally{End();}
        };
        window.Closing+=(_,args)=>{if(!buttons.IsEnabled)args.Cancel=true;};
        Refresh();NativeTheme.Apply(window);window.ShowDialog();
    }
}
