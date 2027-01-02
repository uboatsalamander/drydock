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
        return postAnalysisSaved==null?null:PostAnalysisStorage.Evaluate(postAnalysisSaved,PostAnalysisMods(),comparisonFocusId,gameModOrder.Known);
    }
    private IEnumerable<Finding> PostAnalysisRows(Mod? mod,PostAnalysisState? state)
    {
        if(mod==null||state==null)return Enumerable.Empty<Finding>();
        return state.Saved.Report.Interactions.Where(i=>i.ModIds.Contains(mod.Id)).Select(i=>new Finding("Post-analysis",i.Title,
            (state.StaleInteractionIds.Contains(i.InteractionId)?"STALE — historical result\n":"")+
            $"{i.Classification} | Severity: {i.Severity} | Confidence: {i.Confidence:P0}\n{i.Summary}\n\n{i.Explanation}\n\nParticipants: {string.Join(", ",i.ModIds.Select(id=>verifiedAnalysis.GetValueOrDefault(id)?.Title??id))}\nConditions: {string.Join("; ",i.Conditions)}\nRecommendation: {i.Recommendation}\nEvidence:\n{string.Join("\n",i.Evidence.Select(e=>e.FindingId+": "+e.Reason))}\nRuntime verified: No","",i.InteractionId));
    }
    private async void OpenPostAnalysis(object sender,RoutedEventArgs e)
    {
        if(store==null||active!=null)return;
        var repository=store;var folder=Path.Combine(repository.Root,"exports");Directory.CreateDirectory(folder);
        var window=new Window{Title="DryDock - AI Post-analysis",Owner=this,Width=740,Height=510,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(16)};window.Content=panel;
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};panel.Children.Add(status);
        var vanilla=new CheckBox{Content="Include relevant decompiled vanilla source (only if permitted)",IsChecked=false,Margin=new Thickness(0,0,0,10)};panel.Children.Add(vanilla);
        var buttons=new WrapPanel();panel.Children.Add(buttons);
        Button Add(string title){var b=new Button{Content=title,Margin=new Thickness(0,0,8,8)};buttons.Children.Add(b);return b;}
        var export=Add("Export for AI");var import=Add("Import AI report");var open=Add("Open exports folder");
        var detail=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=220};panel.Children.Add(detail);
        void Refresh()
        {
            var state=GetPostAnalysisState();
            status.Text=$"Analyzed mods: {verifiedAnalysis.Count}    Compared mods: {cachedComparisonIds.Count}\nScope: {AnalysisStorage.Scope(repository)}\n"+(state==null?"No imported report.":$"Imported: {state.Saved.ImportedUtc}\nInteractions: {state.Saved.Report.Interactions.Length}; stale: {state.StaleInteractionIds.Count}"+(state.Stale?" (corpus changed)":""));
            detail.Text=state==null?PostAnalysisInstructions.External:state.Saved.Report.Summary+"\n\nRecommendations:\n"+string.Join("\n",state.Saved.Report.Recommendations);
            export.IsEnabled=verifiedAnalysis.Count>0;import.IsEnabled=verifiedAnalysis.Count>0;
        }
        open.Click+=(_,_)=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});}catch(Exception ex){MessageBox.Show(window,ex.Message);}};
        export.Click+=async (_,_)=>{
            if(active!=null)return;var include=vanilla.IsChecked==true;var mods=AnalysisLocalMods().ToDictionary(m=>m.Id);var reports=verifiedAnalysis.Values.ToArray();var snapshots=PostAnalysisMods();
            var manifest=new PostAnalysisManifest(PostAnalysisContract.SchemaVersion,AnalysisEngine.Revision,Guid.NewGuid().ToString("N"),DateTime.UtcNow.ToString("O"),PostAnalysisContract.CorpusId(snapshots,comparisonFocusId),AnalysisStorage.Scope(repository),comparisonFocusId,gameModOrder.Known,snapshots);
            var hits=similarityByMod.ToDictionary(p=>p.Key,p=>p.Value.ToList());buttons.IsEnabled=false;
            try{var path=await Task.Run(()=>PostAnalysisExport.Write(repository,manifest,reports,hits,mods,include,CancellationToken.None));detail.Text="Export created:\n"+path+"\n\n"+PostAnalysisInstructions.External;}
            catch(Exception ex){repository.Log("[Post-analysis export] "+ex);MessageBox.Show(window,ex.Message);}
            finally{buttons.IsEnabled=true;}
        };
        import.Click+=async (_,_)=>{
            var picker=new OpenFileDialog{Title="Select AI report",Filter="ZIP archives (*.zip)|*.zip",InitialDirectory=folder};if(picker.ShowDialog(window)!=true)return;var reportPath=picker.FileName;
            picker=new OpenFileDialog{Title="Select original DryDock export",Filter="ZIP archives (*.zip)|*.zip",InitialDirectory=folder};if(picker.ShowDialog(window)!=true)return;var exportPath=picker.FileName;
            var current=verifiedAnalysis.ToDictionary(p=>p.Key,p=>p.Value);buttons.IsEnabled=false;
            try{var saved=await Task.Run(()=>{var result=PostAnalysisImport.ReadReport(reportPath,exportPath,current,CancellationToken.None);PostAnalysisStorage.Save(repository,result.Manifest,result.Report);return PostAnalysisStorage.Load(repository);});postAnalysisSaved=saved;postAnalysisScope=AnalysisStorage.Scope(repository);postAnalysisStore=repository;overlapWindow?.Close();Refresh();ShowAnalysis();}
            catch(Exception ex){repository.Log("[Post-analysis import] "+ex);MessageBox.Show(window,ex.Message);}
            finally{buttons.IsEnabled=true;}
        };
        window.Closing+=(_,args)=>{if(!buttons.IsEnabled)args.Cancel=true;};
        Refresh();NativeTheme.Apply(window);window.ShowDialog();
    }
}
