// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Diagnostics;
namespace DryDock;
internal sealed class OperationDiagnostics : IDisposable
{
    private readonly StreamWriter writer;
    private readonly Stopwatch timer=Stopwatch.StartNew();
    private readonly Process process=Process.GetCurrentProcess();
    private readonly TimeSpan cpu;
    private bool completed;
    private long chars;
    private bool truncated;
    public OperationDiagnostics(Store store,string name,string context){var path=Path.Combine(store.Root,"logs",name+".log");if(File.Exists(path))File.Move(path,Path.Combine(store.Root,"logs",name+".previous.log"),true);writer=new StreamWriter(path,false,System.Text.Encoding.UTF8,65536);cpu=process.TotalProcessorTime;Write($"DryDock b030; analyzer revision {AnalysisEngine.Revision}; {context}; logical CPUs={Environment.ProcessorCount}");}
    public void Write(string text){if(chars+text.Length>64_000_000){if(!truncated){writer.WriteLine("Diagnostic text limit reached; further detail omitted.");truncated=true;}return;}chars+=text.Length;writer.WriteLine($"{DateTimeOffset.Now:O} +{timer.ElapsedMilliseconds}ms {text}");}
    public void Sample(){process.Refresh();Write($"Memory working set={process.WorkingSet64}; peak={process.PeakWorkingSet64}; managed={GC.GetTotalMemory(false)}; process threads={process.Threads.Count}");writer.Flush();}
    public void Complete(){completed=true;Sample();}
    public void Dispose(){process.Refresh();writer.WriteLine($"END completed={completed}; elapsed={timer.ElapsedMilliseconds} ms; process CPU={(process.TotalProcessorTime-cpu).TotalMilliseconds} ms; peak working set={process.PeakWorkingSet64}");writer.Dispose();process.Dispose();}
}
