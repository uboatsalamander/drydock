using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
namespace DryDock;
internal static class NativeTheme
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    public static void Apply(Window window) => window.SourceInitialized+=(_,_)=>{try{int enabled=1;DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,20,ref enabled,4);}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}};
}
