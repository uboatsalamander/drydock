using System.Windows;
namespace DryDock;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_,args)=>Diagnostic("UI unhandled",args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_,args)=>Diagnostic($"Process unhandled; terminating={args.IsTerminating}",args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_,args)=>Diagnostic("Unobserved task",args.Exception);
        Diagnostic("Startup","v0.1 b031");
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        Diagnostic("Exit",$"code={e.ApplicationExitCode}");
        base.OnExit(e);
    }
    private static void Diagnostic(string source,object? detail)
    {
        try { Store.WriteLog(Store.ResolveRoot(),$"[App] {source}: {detail}"); }
        catch { /* Do not trigger a secondary exception while logging a fatal error. */ }
    }
}
