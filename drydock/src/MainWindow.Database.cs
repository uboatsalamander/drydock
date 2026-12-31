// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.Windows;
using System.IO;
namespace DryDock;
public partial class MainWindow
{
    private async void LoadDatabaseStats()
    {
        if(store==null)return;var repository=store;
        try{var stats=await Task.Run(()=>AnalysisStorage.Stats(repository));if(page=="Settings")DatabaseStatsText.Text=stats+"\n\nApplication settings\n"+File.ReadAllText(Path.Combine(repository.Root,"settings.json"));}
        catch(Exception ex){if(page=="Settings")DatabaseStatsText.Text="Database statistics unavailable: "+ex.Message;repository.Log("[Database] "+ex.Message);}
    }
    private void RefreshDatabaseStats(object sender,RoutedEventArgs e)=>LoadDatabaseStats();
    private async void OptimizeDatabase(object sender,RoutedEventArgs e)
    {
        if(store==null||active!=null)return;var repository=store;IProgress<string> progress=new Progress<string>(message=>{if(active!=null)Status.Text=message;});
        await Run(async ct=>{var failed=await Task.Run(()=>AnalysisStorage.Optimize(repository,progress,ct),ct);activity=failed==0?"Database optimization completed.":$"Database optimization completed. {failed} reports could not be compressed.";});
    }
}
