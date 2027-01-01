// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace DryDock;
internal static class ModDetails
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    internal static string Url(Mod mod) => "https://steamcommunity.com/sharedfiles/filedetails/?id=" + Uri.EscapeDataString(mod.Id);
    internal static void Open(string target) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
    internal static string? LocalDirectory(Mod mod, string root)
    {
        if(mod.GameLocal)return GameLocalMods.LocalDirectory(mod);
        if(mod.SteamManaged)return SteamRepository.LocalDirectory(mod);
        if (string.IsNullOrWhiteSpace(mod.Folder)) return null;
        var repository = Path.GetFullPath(Path.Combine(root,"workshop"));
        var folder = Path.GetFullPath(Path.Combine(root,mod.Folder));
        if (!string.Equals(Path.GetDirectoryName(folder),repository,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(folder).StartsWith(mod.Id+" - ",StringComparison.Ordinal) || !Directory.Exists(folder)) return null;
        var current = Path.Combine(folder,"current");
        foreach(var path in new[]{repository,folder,current}) if(!Directory.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
        return current;
    }
    private static TextBlock Text(string text, double size=14) => new() { Text=text, FontSize=size, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,6) };
    internal static FrameworkElement Tooltip(Mod mod, Store store)
    {
        var panel=new StackPanel { Width=430, Margin=new Thickness(10) };
        var title=Text(mod.Title,17); title.FontWeight=FontWeights.SemiBold; panel.Children.Add(title);
        panel.Children.Add(Text("Workshop ID: "+mod.Id));
        try
        {
            var local=LocalDirectory(mod,store.Root);
            var path=local==null?null:Path.Combine(local,"manifest.json");
            if(path==null||!File.Exists(path)){store.Log($"[Tooltip] {mod.Id}: no current manifest.");panel.Children.Add(Text("Current local manifest unavailable."));return panel;}
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>2_000_000)throw new IOException("Unsafe or oversized manifest.");
            using var json=JsonDocument.Parse(File.ReadAllText(path));
            if(json.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException("Expected manifest object.");
            var fields=json.RootElement.EnumerateObject().ToArray();
            string Display(JsonElement value)=>value.ValueKind switch {JsonValueKind.String=>value.GetString()??"",JsonValueKind.Array=>string.Join(", ",value.EnumerateArray().Select(Display)),JsonValueKind.Object=>string.Join("; ",value.EnumerateObject().Select(p=>p.Name+": "+Display(p.Value))),_=>value.ToString()};
            foreach(var field in fields.OrderBy(f=>f.Name.Equals("description",StringComparison.OrdinalIgnoreCase)?1:0))
            {
                var value=Display(field.Value); if(value.Length>1800)value=value[..1800]+"…";
                var label=System.Text.RegularExpressions.Regex.Replace(field.Name,"([a-z])([A-Z])","$1 $2").Replace('_',' ');
                label=System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(label.ToLowerInvariant());
                var line=Text(""); line.Inlines.Add(new Bold(new Run(label+": ")));line.Inlines.Add(new Run(value));panel.Children.Add(line);
            }
            store.Log($"[Tooltip] {mod.Id}: manifest rendered; fields={fields.Length}.");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException){store.Log($"[Tooltip] {mod.Id}: manifest read failed: {ex}");panel.Children.Add(Text("Manifest could not be read: "+ex.Message));}
        return new ScrollViewer{Content=panel,MaxHeight=480,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
    internal static async Task ShowAsync(Window owner, Mod mod, Store store)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        store.Log($"[Details] {mod.Id}: opening window.");
        var dialog=new Window {Owner=owner,Title=mod.Title,Width=820,Height=690,MinWidth=420,MinHeight=300,Background=Brush("#15212A"),Foreground=Brush("#E2EAF0"),FontFamily=owner.FontFamily,FontSize=14,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        NativeTheme.Apply(dialog);
        var layout=new DockPanel{Margin=new Thickness(20)};
        var header=new StackPanel(); var title=Text(mod.Title,23);title.FontWeight=FontWeights.SemiBold;header.Children.Add(title);
        var open=new Button{Content="Open workshop page",ToolTip="Open this mod on the Steam Workshop in your browser.",HorizontalAlignment=System.Windows.HorizontalAlignment.Left};open.Click+=(_,_)=>{try{Open(Url(mod));}catch(Exception ex){store.Log(ex.ToString());}};header.Children.Add(open);DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        var document=new FlowDocument{Foreground=Brush("#E2EAF0"),Background=Brush("#15212A"),FontFamily=owner.FontFamily,FontSize=14,PagePadding=new Thickness(8),ColumnWidth=10000};
        document.Blocks.Add(new Paragraph(new Run("Loading Workshop description…")));
        var viewer=new FlowDocumentScrollViewer{Document=document,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsToolBarVisible=false,Background=Brush("#15212A")};layout.Children.Add(viewer);dialog.Content=layout;
        using var cts=new CancellationTokenSource();
        EventHandler onClosed=(_,_)=>cts.Cancel();
        dialog.Closed+=onClosed;
        try { dialog.Show(); store.Log($"[Details] {mod.Id}: window shown."); } catch { dialog.Closed-=onClosed; throw; }
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,Url(mod)+"&l=english");request.Headers.UserAgent.ParseAdd("Mozilla/5.0 DryDock/0.1");
            store.Log($"[Details] {mod.Id}: HTTP request started.");
            using var response=await Http.SendAsync(request,cts.Token);store.Log($"[Details] {mod.Id}: HTTP {(int)response.StatusCode}; {watch.ElapsedMilliseconds} ms.");response.EnsureSuccessStatusCode();
            var html=await response.Content.ReadAsStringAsync(cts.Token);var parsed=await new HtmlParser().ParseDocumentAsync(html,cts.Token);
            var description=parsed.QuerySelector("#highlightContent, .workshopItemDescription");
            if(description==null)throw new InvalidDataException("Workshop description not found in response.");
            cts.Token.ThrowIfCancellationRequested();
            document.Blocks.Clear();var p=new Paragraph();document.Blocks.Add(p);foreach(var node in description.ChildNodes)Append(p.Inlines,node);
            store.Log($"[Details] {mod.Id}: Workshop description loaded; {watch.ElapsedMilliseconds} ms.");
        }
        catch(OperationCanceledException) when(cts.IsCancellationRequested){store.Log($"[Details] {mod.Id}: cancelled.");}
        catch(Exception ex){store.Log($"[Details] {mod.Id}: {ex}");if(!cts.IsCancellationRequested){document.Blocks.Clear();document.Blocks.Add(new Paragraph(new Run("Could not load Workshop description. Use Open workshop page to view it in your browser.")));}}
        finally { dialog.Closed-=onClosed; }
    }
    private static SolidColorBrush Brush(string hex)=>(SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    private static void Append(InlineCollection target, INode node)
    {
        if(node is IText text){target.Add(new Run(text.Data));return;}
        if(node is not IElement el)return;
        var tag=el.LocalName; if(tag is "script" or "style" or "iframe" or "object" or "embed")return;
        if(tag=="br"){target.Add(new LineBreak());return;}
        if(tag=="img"){target.Add(new Run("[Image: "+(el.GetAttribute("alt")??"view on Workshop")+"]"));return;}
        var heading=tag is "h1" or "h2" or "h3" or "h4" || el.ClassList.Any(c=>c is "bb_h1" or "bb_h2" or "bb_h3");
        var block=heading||tag is "p" or "div" or "li" or "ul" or "ol" or "blockquote" or "pre" or "tr";
        if(block)target.Add(new LineBreak());
        if(tag=="li")target.Add(new Run("• "));
        Span span=new();
        if(tag=="a"&&Uri.TryCreate(el.GetAttribute("href"),UriKind.Absolute,out var uri)&&uri.Scheme is "https" or "http")
        {var link=new Hyperlink{Foreground=Brush("#83B4CE")};link.Click+=(_,_)=>{try{Open(uri.AbsoluteUri);}catch{}};span=link;}
        if(heading){span.FontSize=19;span.FontWeight=FontWeights.SemiBold;}
        if(tag is "b" or "strong" || el.ClassList.Contains("bb_bold"))span.FontWeight=FontWeights.Bold;
        if(tag is "i" or "em")span.FontStyle=FontStyles.Italic;
        if(tag=="u")span.TextDecorations=TextDecorations.Underline;
        if(tag is "s" or "strike" or "del")span.TextDecorations=TextDecorations.Strikethrough;
        
        if(tag=="blockquote")span.Foreground=Brush("#A9BDCA");
        foreach(var child in el.ChildNodes)Append(span.Inlines,child);
        target.Add(span);if(tag is "td" or "th")target.Add(new Run("    "));if(block)target.Add(new LineBreak());
    }
}
