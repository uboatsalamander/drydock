// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using Path=System.IO.Path;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DryDock;

// Identities here are syntactic/inventory candidates, not resolved game symbols.
internal static class OverlapIndex
{
    internal static bool SameAuthor(Mod? a,Mod? b)
    {
        if(a==null||b==null||a.Id==VanillaIndex.Id||b.Id==VanillaIndex.Id)return false;
        bool Known(string id)=>!string.IsNullOrWhiteSpace(id)&&id!="0";
        if(Known(a.AuthorId)&&Known(b.AuthorId))return a.AuthorId==b.AuthorId;
        string Normalize(string name)=>string.Join(" ",name.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var x=Normalize(a.Author);var y=Normalize(b.Author);
        return x.Length>0&&!x.Equals("unknown",StringComparison.OrdinalIgnoreCase)&&!x.Equals("unknown author",StringComparison.OrdinalIgnoreCase)&&x.Equals(y,StringComparison.OrdinalIgnoreCase);
    }
    public static readonly string[] Categories=["Harmony","Fields","Data Sheets","Assets","Similarity"];
    // A conventional root preview filename is only a metadata hint, not proof.
    internal static bool PossibleWorkshopPreview(Finding f)=>f.Category=="Assets"&&f.AssetKind.Length==0&&f.Detail.Contains("Scope: File inventory only",StringComparison.Ordinal)&&new[]{"preview.png","preview.jpg","preview.jpeg"}.Contains(f.Location,StringComparer.OrdinalIgnoreCase);
    public static string? Key(Finding f)=>f.Category switch{
        "Conflicts" when f.OverlapKey.Length>0=>f.OverlapKey,
        "Harmony" or "Conflicts" when f.Target.Length>0=>"Harmony\u001f"+f.Target,
        "Fields" when f.Name.Length>0&&!AnalysisEngine.CommonMember(f.Name)=>"Fields\u001f"+f.Name,
        "Data Sheets" when f.Location.Length>0=>"Data Sheets\u001f"+f.Location.Replace('\\','/').ToUpperInvariant()+" / "+f.Name,
        "Assets" when f.AssetKind=="Bundle"&&f.AssetIdentity.Length>0=>"Assets\u001fBundle: "+f.AssetIdentity.ToUpperInvariant(),
        "Assets" when f.AssetKind=="ContainerPath"&&f.AssetIdentity.Length>0=>"Assets\u001fInternal path: "+f.AssetIdentity.Replace('\\','/').ToUpperInvariant(),
        "Assets" when f.AssetKind=="Object"&&f.AssetHash.Length>0=>"Assets\u001fSerialized object SHA-256: "+f.AssetHash,
        "Assets" when f.AssetKind.Length>0=>null,
        "Assets" when f.Location.Length>0&&!f.Location.Equals("manifest.json",StringComparison.OrdinalIgnoreCase)=>"Assets\u001f"+f.Location.Replace('\\','/').ToUpperInvariant(),
        _=>null};
    public static string Category(string key)=>key.Split('\u001f',2)[0];
    public static string Label(string key)=>key.Split('\u001f',2)[1];
}

internal sealed record OverlapEdge(string A,string B,int Count,string Category);
internal sealed record MapTarget(string Category,string Label,string? Key);
internal sealed record IntersectionGroup(int Mask,int Count,string[] Keys);

internal sealed class OverlapMapWindow : Window
{
    private readonly Dictionary<string,ModAnalysis> reports;
    private readonly PostAnalysisState? aiState;
    private readonly CheckBox aiMode=new(){Content="AI Post-analysis"};
    private readonly Button aiClass=new(){MinWidth=150};
    private readonly Button aiSeverity=new(){MinWidth=100};
    private string? aiClassValue,aiSeverityValue;
    private readonly CheckBox aiConnected=new(){Content="Show connected mods only"};
    private readonly TextBlock aiConfidenceLabel=new(){Text="0%",VerticalAlignment=VerticalAlignment.Center};
    private static string Friendly(string value)=>System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_',' '));
    private readonly Slider aiConfidence=new(){Minimum=0,Maximum=100,Value=0,Width=100,TickFrequency=10};
    private readonly Dictionary<OverlapEdge,PostAnalysisInteraction[]> aiEdges=new();
    private bool AiMode=>aiMode.IsChecked==true;
    private Dictionary<string,HashSet<string>> keys=new();
    private readonly Dictionary<string,List<SimilarityHit>> similarity;
    private readonly string[] initiallySelected;private readonly string[] initiallyFocused;
    private readonly Action<string,string?,string,HashSet<string>?> probe;
    private readonly int totalLocal;
    private readonly RadioButton focusedScope=new(){Content="Focused mods",ToolTip="Limit the map to analyzed mods in the focus set.",GroupName="Scope"};
    private readonly RadioButton matrixView=new(){Content="Overlap matrix",ToolTip="Show pairwise overlap counts in a grid; select a cell to inspect shared findings.",GroupName="View"};
    private readonly RadioButton sharedView=new(){Content="Shared targets",ToolTip="List target candidates across the selected mods.",GroupName="View"};
    private readonly CheckBox sharedOnly=new(){Content="Shared only",ToolTip="Hide targets that are not shared by multiple mods.",IsChecked=true};
    private readonly Slider confidence=new(){Minimum=1,Maximum=4,Value=2,Width=110,TickFrequency=1,IsSnapToTickEnabled=true};
    private readonly TextBlock confidenceLabel=new(){MinWidth=75};
    private readonly StackPanel confidencePanel=new(){Orientation=Orientation.Horizontal};
    private readonly Settings settings;
    private int ConfidenceLevel=>Math.Max(1,settings.MapConfidence);
    private readonly RadioButton intersectionsView=new(){Content="Intersections",ToolTip="Show exact groups of mods sharing target candidates.",GroupName="View"};
    private readonly Dictionary<string,CheckBox> categories=new();
    private readonly Slider minimum=new(){Minimum=1,Maximum=1,Value=1,Width=150,TickFrequency=1,IsSnapToTickEnabled=true,SmallChange=1,LargeChange=5};
    private readonly TextBlock minLabel=new(){Text="1",MinWidth=34,VerticalAlignment=VerticalAlignment.Center};
    private bool updatingControls;
    private bool fitNext=true;
    private double scale=1,offsetX,offsetY;
    private readonly Grid sharedHost=new(){Visibility=Visibility.Collapsed};
    private readonly Canvas viewport=new(){ClipToBounds=true,Background=Brush("#15212A")};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)};
    private readonly TextBlock detailTitle=new(){FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
    private readonly ListBox targets=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly Canvas canvas=new(){Background=Brush("#15212A")};
    private readonly Dictionary<string,Point> positions=new();
    private readonly Dictionary<string,FrameworkElement> nodes=new();
    private readonly List<(OverlapEdge Edge,Line Line,TextBlock? Label)> lines=[];
    private CancellationTokenSource? rebuild;
    private bool ready;
    private bool closed;
    private string? detailA,detailB;
    private string? dragged;
    private Point dragOrigin,originalPosition,panOrigin;
    private double panX,panY;
    private bool panning,moved;
    private string? positionScope;
    private readonly string layoutPath;
    private readonly Dictionary<string,Mod> authorIds;
    private readonly CheckBox excludeAuthor=new(){Content="Exclude same author",ToolTip="Hide overlap and similarity matches between mods with the same known author."};
    private bool excludeSameAuthor;
    private readonly CheckBox excludeVanilla=new(){Content="Exclude Vanilla",ToolTip="Hide UBOAT Vanilla and all its connections in the all-mods scope."};
    private sealed class SavedLayout {
        public SavedLayout(){}
        public Dictionary<string,double[]> Positions {get;set;}=new();
        public double Scale {get;set;}=1;
        public double X {get;set;}
        public double Y {get;set;}
    }
    private Dictionary<string,SavedLayout> layouts=new();
    private string NetworkScope=>focusedScope.IsChecked==true?"focused":"all";
    private void SaveLayout(){
        if(positionScope==null||!IsNetwork||positionScope!=NetworkScope||nodes.Count==0)return;
        layouts[positionScope]=new SavedLayout{Positions=positions.ToDictionary(x=>x.Key,x=>new[]{x.Value.X,x.Value.Y}),Scale=scale,X=offsetX,Y=offsetY};
        try{Store.WriteJson(layoutPath,layouts);}catch(Exception ex){status.Text="Layout save failed: "+ex.Message;}
    }
    private void LoadLayout(string key){
        positions.Clear();positionScope=key;
        if(!layouts.TryGetValue(key,out var l)&&!(key=="all"&&layouts.TryGetValue("all-no-vanilla",out l))){fitNext=true;return;}
        foreach(var p in l.Positions)if(p.Value.Length==2&&p.Value.All(double.IsFinite))positions[p.Key]=new Point(p.Value[0],p.Value[1]);
        if(double.IsFinite(l.Scale)&&l.Scale>=.02&&l.Scale<=5&&double.IsFinite(l.X)&&double.IsFinite(l.Y)){scale=l.Scale;offsetX=l.X;offsetY=l.Y;fitNext=false;ApplyTransform();}
    }
    private void FitNetwork(){
        if(!IsNetwork||nodes.Count==0)return;
        var points=nodes.Keys.Select(id=>positions[id]).ToArray();
        double left=points.Min(p=>p.X)-100,right=points.Max(p=>p.X)+100,top=points.Min(p=>p.Y)-75,bottom=points.Max(p=>p.Y)+75;
        scale=Math.Clamp(Math.Min((viewport.ActualWidth-24)/(right-left),(viewport.ActualHeight-24)/(bottom-top)),.02,1);
        offsetX=(viewport.ActualWidth-(left+right)*scale)/2;offsetY=(viewport.ActualHeight-(top+bottom)*scale)/2;fitNext=false;ApplyTransform();HighlightEdges();SaveLayout();
    }
    private bool SameAuthor(string a,string b)=>OverlapIndex.SameAuthor(authorIds.GetValueOrDefault(a),authorIds.GetValueOrDefault(b));
    private OverlapEdge? hoveredEdge,selectedEdge;
    private bool IsNetwork=>matrixView.IsChecked!=true&&intersectionsView.IsChecked!=true&&sharedView.IsChecked!=true;
    private OverlapEdge? NearestEdge(Point p){
        if(!IsNetwork)return null;
        double best=10;OverlapEdge? found=null;
        foreach(var item in lines){
            var a=canvas.TranslatePoint(new Point(item.Line.X1,item.Line.Y1),viewport);
            var b=canvas.TranslatePoint(new Point(item.Line.X2,item.Line.Y2),viewport);
            var d=b-a;var t=d.LengthSquared>0?Math.Clamp(Vector.Multiply(p-a,d)/d.LengthSquared,0,1):0;
            var distance=(p-(a+d*t)).Length;
            if(distance<=best){best=distance;found=item.Edge;}
        }return found;
    }
    private void HighlightEdges(){foreach(var item in lines){bool selected=item.Edge==selectedEdge,hover=item.Edge==hoveredEdge;item.Line.Opacity=selected||hover?1:.72;item.Line.Stroke=selected?Brush("#FFFFFF"):hover?Brush("#E6D9FF"):EdgeBrush(item.Edge.Category);item.Line.StrokeThickness=Math.Clamp(1+Math.Log2(item.Edge.Count+1),2,8)+(selected||hover?2/scale:0);}}
    private void HoverEdge(OverlapEdge? edge){if(hoveredEdge==edge)return;hoveredEdge=edge;viewport.Cursor=edge==null?Cursors.Arrow:Cursors.Hand;HighlightEdges();}

    private static SolidColorBrush Brush(string color)=>new((Color)ColorConverter.ConvertFromString(color));
    private static Brush EdgeBrush(string name)=>Brush(name switch{"conflict"=>"#DC4545","likely_conflict"=>"#E88A36","conditional_conflict"=>"#D9BC43","related_functionality"=>"#559DE0","dependency"=>"#A17BE0","compatible_overlap"=>"#42B883","benign_overlap"=>"#8C98A3","unknown"=>"#626C78","Harmony"=>"#E4A657","Fields"=>"#70BC9A","Data Sheets"=>"#70B6CB","Assets"=>"#93A9CC","Similarity"=>"#B29ADB",_=>"#83B4CE"});
    private static string Short(string text,int max=35)=>text.Length>max?text[..(max-1)]+"…":text;
    private string[] ScopeIds()=> (focusedScope.IsChecked==true?initiallyFocused:reports.Keys.ToArray()).Where(reports.ContainsKey).Where(id=>focusedScope.IsChecked==true||excludeVanilla.IsChecked!=true||id!=VanillaIndex.Id).Distinct().OrderBy(id=>reports[id].Title,StringComparer.OrdinalIgnoreCase).ToArray();

    public OverlapMapWindow(ModAnalysis[] source,Dictionary<string,List<SimilarityHit>> comparisons,string[] selected,string[] focused,int localCount,Action<string,string?,string,HashSet<string>?> callback,Settings preferences,string rootPath,Dictionary<string,Mod> authors,PostAnalysisState? postAnalysis=null)
    {
        aiState=postAnalysis;
        settings=preferences;layoutPath=Path.Combine(rootPath,"map_layout.json");authorIds=authors;excludeSameAuthor=settings.ExcludeSameAuthor;
        try{if(File.Exists(layoutPath))layouts=JsonSerializer.Deserialize<Dictionary<string,SavedLayout>>(File.ReadAllText(layoutPath),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??new();}catch(Exception){layouts=new();}
        reports=source.ToDictionary(a=>a.Id);
        similarity=comparisons.ToDictionary(x=>x.Key,x=>x.Value.ToList());initiallySelected=selected;initiallyFocused=focused;totalLocal=localCount;probe=callback;
        Title="DryDock - Overlap map";Width=1160;Height=740;MinWidth=720;MinHeight=450;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=Brush("#15212A");Foreground=Brush("#E2EAF0");FontFamily=new FontFamily("Segoe UI");FontSize=14;
        var root=new DockPanel{Margin=new Thickness(14)};Content=root;
        var toolbar=new WrapPanel{Margin=new Thickness(0,0,0,4)};DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
        StackPanel? group=null;
        void Label(string name){group=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,12,4)};group.Children.Add(new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,8,0)});toolbar.Children.Add(group);}
        void AddControl(FrameworkElement control){control.Margin=group==null?new Thickness(0,4,12,4):new Thickness(0,0,8,0);control.VerticalAlignment=VerticalAlignment.Center;if(control is System.Windows.Controls.Primitives.ButtonBase button)button.VerticalContentAlignment=VerticalAlignment.Center;if(group==null)toolbar.Children.Add(control);else group.Children.Add(control);}
        var network=new RadioButton{Content="Network",ToolTip="Display mods as nodes and overlaps as connecting edges.",GroupName="View",IsChecked=true};
        var allScope=new RadioButton{Content="All analyzed mods",ToolTip="Include every analyzed mod in the map.",GroupName="Scope",IsChecked=true};
        Label("View");AddControl(network);AddControl(matrixView);AddControl(intersectionsView);AddControl(sharedView);
        Label("Layer");AddControl(aiMode);aiMode.IsEnabled=aiState!=null;aiMode.ToolTip="Show imported AI interactions instead of static candidates (network only).";
        void FilterMenu(Button button,string[] values,Action<string?> select)
        {
            button.Content="All ▾";var menu=new ContextMenu{Background=Brush("#20313C"),Foreground=Brush("#E2EAF0")};
            foreach(var value in new string?[]{null}.Concat(values))
            {
                var item=new MenuItem{Header=value==null?"All":Friendly(value),Foreground=Brush("#E2EAF0")};
                item.Click+=(_,_)=>{select(value);button.Content=(value==null?"All":Friendly(value))+" ▾";Refresh();};menu.Items.Add(item);
            }
            button.ContextMenu=menu;button.Click+=(_,_)=>{menu.PlacementTarget=button;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
        }
        Label("Classification");AddControl(aiClass);FilterMenu(aiClass,PostAnalysisContract.Classifications,v=>aiClassValue=v);
        Label("Severity");AddControl(aiSeverity);FilterMenu(aiSeverity,PostAnalysisContract.Severities,v=>aiSeverityValue=v);
        Label("Min. AI confidence");AddControl(aiConfidence);AddControl(aiConfidenceLabel);group=null;AddControl(aiConnected);
        aiMode.Click+=(_,_)=>{if(AiMode)network.IsChecked=true;matrixView.IsEnabled=intersectionsView.IsEnabled=sharedView.IsEnabled=!AiMode;Refresh();};
        aiConfidence.ValueChanged+=(_,_)=>{aiConfidenceLabel.Text=$"{aiConfidence.Value:0}%";Refresh();};aiConnected.Click+=(_,_)=>Refresh();
        Label("Scope");AddControl(allScope);AddControl(focusedScope);excludeVanilla.IsChecked=settings.MapExcludeVanilla;AddControl(excludeVanilla);excludeVanilla.Click+=(_,_)=>{settings.MapExcludeVanilla=excludeVanilla.IsChecked==true;Refresh();};group=null;
        var reset=new Button{Content="Reset layout",ToolTip="Discard saved node positions for this network scope and refit the map."};AddControl(reset);reset.Click+=(_,_)=>{if(!IsNetwork)return;layouts.Remove(NetworkScope);try{Store.WriteJson(layoutPath,layouts);}catch(Exception ex){status.Text="Layout save failed: "+ex.Message;}positions.Clear();positionScope=null;fitNext=true;Refresh();};
        var fit=new Button{Content="Fit to view",ToolTip="Adjust zoom and pan to fit the current visualization."};AddControl(fit);fit.Click+=(_,_)=>{if(IsNetwork)FitNetwork();else{fitNext=true;FitIfNeeded();}};
        Label("Category");foreach(var c in OverlapIndex.Categories){var check=new CheckBox{Content=c,ToolTip="Show or hide overlap findings in the "+c+" category.",IsChecked=settings.MapCategories.Contains(c),Foreground=EdgeBrush(c)};categories[c]=check;AddControl(check);check.Click+=(_,_)=>{settings.MapCategories=categories.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToArray();Refresh();};}
        Label("Min. overlap");minimum.ToolTip="Minimum shared targets per category (or block pairs for Similarity)";AddControl(minimum);AddControl(minLabel);group=null;
        confidence.ToolTip="Set the minimum confidence for code similarity matches.";confidence.Value=Math.Clamp(settings.MapConfidence,1,4);confidenceLabel.Text=SimilarityConfidence.Label((int)confidence.Value);confidencePanel.Children.Add(new TextBlock{Text="Min. confidence  ",VerticalAlignment=VerticalAlignment.Center});confidencePanel.Children.Add(confidence);confidencePanel.Children.Add(confidenceLabel);AddControl(confidencePanel);excludeAuthor.IsChecked=excludeSameAuthor;AddControl(excludeAuthor);excludeAuthor.Click+=(_,_)=>{excludeSameAuthor=excludeAuthor.IsChecked==true;settings.ExcludeSameAuthor=excludeSameAuthor;Refresh();};
        sharedOnly.IsChecked=settings.MapSharedOnly;AddControl(sharedOnly);sharedOnly.Click+=(_,_)=>{settings.MapSharedOnly=sharedOnly.IsChecked==true;Refresh();};
        confidence.ValueChanged+=(_,_)=>{settings.MapConfidence=(int)confidence.Value;confidenceLabel.Text=SimilarityConfidence.Label((int)confidence.Value);Refresh();};
        if(settings.MapFocused){focusedScope.IsChecked=true;}
        DockPanel.SetDock(status,Dock.Top);root.Children.Add(status);
        var layout=new Grid();layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=280});layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(300),MinWidth=200});root.Children.Add(layout);
        canvas.HorizontalAlignment=HorizontalAlignment.Left;canvas.VerticalAlignment=VerticalAlignment.Top;viewport.Children.Add(canvas);layout.Children.Add(viewport);layout.Children.Add(sharedHost);var splitter=new GridSplitter{Width=6,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Brush("#344956")};Grid.SetColumn(splitter,1);layout.Children.Add(splitter);
        var side=new DockPanel{Margin=new Thickness(10,0,0,0)};Grid.SetColumn(side,2);layout.Children.Add(side);DockPanel.SetDock(detailTitle,Dock.Top);side.Children.Add(detailTitle);var hint=new TextBlock{Text="Select a node or connection. Double-click a result to inspect it in Analysis.",TextWrapping=TextWrapping.Wrap,Foreground=Brush("#A9BDCA"),Margin=new Thickness(0,0,0,10)};DockPanel.SetDock(hint,Dock.Top);side.Children.Add(hint);
        var inspect=new Button{Content="Open selected result in Analysis",ToolTip="Navigate to the selected overlap finding in Analysis.",Margin=new Thickness(0,8,0,0)};inspect.Click+=(_,_)=>InspectTarget();DockPanel.SetDock(inspect,Dock.Bottom);side.Children.Add(inspect);var textFactory=new FrameworkElementFactory(typeof(TextBlock));textFactory.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Label"));textFactory.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);textFactory.SetValue(TextBlock.MarginProperty,new Thickness(4));targets.ItemTemplate=new DataTemplate{VisualTree=textFactory};ScrollViewer.SetHorizontalScrollBarVisibility(targets,ScrollBarVisibility.Disabled);ScrollViewer.SetVerticalScrollBarVisibility(targets,ScrollBarVisibility.Auto);targets.Background=Brush("#15212A");targets.BorderBrush=Brush("#405563");targets.MouseDoubleClick+=(_,_)=>InspectTarget();side.Children.Add(targets);
        void ViewChanged(){if(!ready)return;positionScope=null;fitNext=true;Refresh();}
        network.Checked+=(_,_)=>ViewChanged();matrixView.Checked+=(_,_)=>ViewChanged();intersectionsView.Checked+=(_,_)=>ViewChanged();sharedView.Checked+=(_,_)=>ViewChanged();
        allScope.Checked+=(_,_)=>{settings.MapFocused=false;fitNext=true;Refresh();};
        focusedScope.Checked+=(_,_)=>{settings.MapFocused=true;fitNext=true;Refresh();};
        minimum.ValueChanged+=(_,_)=>{minLabel.Text=((int)minimum.Value).ToString();if(!updatingControls){settings.MapMinimum=(int)minimum.Value;Refresh();}};
        viewport.MouseLeftButtonDown+=(_,e)=>{if(e.Handled||sharedView.IsChecked==true)return;var edge=NearestEdge(e.GetPosition(viewport));if(edge!=null){SelectEdge(edge);e.Handled=true;return;}panning=true;panOrigin=e.GetPosition(viewport);panX=offsetX;panY=offsetY;viewport.CaptureMouse();e.Handled=true;};
        viewport.MouseMove+=(_,e)=>{if(panning){var p=e.GetPosition(viewport);offsetX=panX+p.X-panOrigin.X;offsetY=panY+p.Y-panOrigin.Y;ApplyTransform();}else if(dragged!=null){var p=e.GetPosition(canvas);var d=p-dragOrigin;if(d.Length>3)moved=true;if(moved){positions[dragged]=new Point(Math.Clamp(originalPosition.X+d.X,87,canvas.Width-87),Math.Clamp(originalPosition.Y+d.Y,60,canvas.Height-60));PlaceNode(dragged);UpdateLines();}}else HoverEdge(IsNetwork&&nodes.Values.Any(n=>n.IsMouseOver)?null:NearestEdge(e.GetPosition(viewport)));};
        viewport.MouseLeave+=(_,_)=>HoverEdge(null);
        viewport.MouseLeftButtonUp+=(_,_)=>{if(panning){panning=false;viewport.ReleaseMouseCapture();SaveLayout();}};
        viewport.LostMouseCapture+=(_,_)=>{if(panning){panning=false;SaveLayout();}};
        viewport.PreviewMouseWheel+=(_,e)=>{if(sharedView.IsChecked==true)return;var p=e.GetPosition(viewport);var next=Math.Clamp(scale*Math.Pow(1.15,e.Delta/120d),.02,5);var ratio=next/scale;offsetX=p.X-(p.X-offsetX)*ratio;offsetY=p.Y-(p.Y-offsetY)*ratio;scale=next;ApplyTransform();HighlightEdges();SaveLayout();e.Handled=true;};
        Closed+=(_,_)=>{SaveLayout();closed=true;rebuild?.Cancel();};Loaded+=async (_,_)=>{
            if(ready||closed)return;status.Text="Indexing analyzed targets…";
            try{var index=await Task.Run(()=>source.ToDictionary(a=>a.Id,a=>a.Findings.Select(OverlapIndex.Key).OfType<string>().ToHashSet(StringComparer.Ordinal)));if(closed)return;keys=index;ready=true;Refresh();}
            catch(Exception ex){if(!closed)status.Text="Map index could not be built: "+ex.Message;}
        };
    }

    private void ApplyTransform()=>canvas.RenderTransform=new MatrixTransform(scale,0,0,scale,offsetX,offsetY);
    private void FitIfNeeded(){if(sharedView.IsChecked==true||!fitNext)return;if(IsNetwork&&nodes.Count>0){FitNetwork();return;}fitNext=false;scale=Math.Clamp(Math.Min((viewport.ActualWidth-24)/canvas.Width,(viewport.ActualHeight-24)/canvas.Height),.12,1);offsetX=(viewport.ActualWidth-canvas.Width*scale)/2;offsetY=(viewport.ActualHeight-canvas.Height*scale)/2;ApplyTransform();}
    private void SetMinimumRange(int max){updatingControls=true;minimum.Maximum=Math.Max(1,max);minimum.Value=Math.Clamp(settings.MapMinimum,1,minimum.Maximum);minLabel.Text=((int)minimum.Value).ToString();updatingControls=false;}
    private string? filterCacheKey;
    private List<OverlapEdge>? cachedEdges;
    private List<IntersectionGroup>? cachedGroups;
    private async void Refresh()
    {
        if(!ready||closed)return;sharedHost.Children.Clear();sharedHost.Visibility=sharedView.IsChecked==true?Visibility.Visible:Visibility.Collapsed;viewport.Visibility=sharedView.IsChecked==true?Visibility.Collapsed:Visibility.Visible;rebuild?.Cancel();var cts=new CancellationTokenSource();rebuild=cts;var ct=cts.Token;
        try{
            excludeVanilla.Visibility=focusedScope.IsChecked==true?Visibility.Collapsed:Visibility.Visible;var ids=ScopeIds();var networkIds=IsNetwork&&focusedScope.IsChecked!=true?reports.Keys.OrderBy(id=>reports[id].Title,StringComparer.OrdinalIgnoreCase).ToArray():ids;bool intersections=intersectionsView.IsChecked==true||sharedView.IsChecked==true; bool matrix=matrixView.IsChecked==true; categories["Similarity"].IsEnabled=!intersections; confidencePanel.Visibility=!intersections&&categories["Similarity"].IsChecked==true?Visibility.Visible:Visibility.Collapsed;sharedOnly.Visibility=intersectionsView.IsChecked==true?Visibility.Visible:Visibility.Collapsed;excludeAuthor.Visibility=Visibility.Visible;
            var cats=categories.Where(x=>x.Value.IsChecked==true&&(!intersections||x.Key!="Similarity")).Select(x=>x.Key).ToHashSet(StringComparer.Ordinal);
            string cat=string.Join(", ",cats);string cacheKey=(intersections?"I":"N")+"|"+string.Join(",",networkIds)+"|"+cat+"|"+ConfidenceLevel+"|"+excludeSameAuthor;
            if(dragged!=null&&nodes.TryGetValue(dragged,out var draggingNode))draggingNode.ReleaseMouseCapture();dragged=null;detailA=detailB=null;targets.ItemsSource=null;detailTitle.Text="No selection";canvas.Children.Clear();nodes.Clear();lines.Clear();hoveredEdge=selectedEdge=null;
            aiClass.IsEnabled=aiSeverity.IsEnabled=aiConfidence.IsEnabled=aiConnected.IsEnabled=AiMode;
            foreach(var check in categories.Values)check.IsEnabled=!AiMode;categories["Similarity"].IsEnabled=!AiMode&&!intersections;minimum.IsEnabled=!AiMode;confidencePanel.Visibility=AiMode?Visibility.Collapsed:confidencePanel.Visibility;
            if(AiMode){var shown=ids.Where(id=>id!=VanillaIndex.Id).ToHashSet();var edges=BuildAiEdges(shown);if(aiConnected.IsChecked==true)shown.IntersectWith(edges.Take(400).SelectMany(e=>new[]{e.A,e.B}));DrawNetwork(networkIds,edges,"AI",shown);FitIfNeeded();return;}
            if(cats.Count==0){SetMinimumRange(1);status.Text="Select at least one category. Similarity is available in Network and Overlap matrix.";return;}
            if(matrix&&ids.Length>40){status.Text="Overlap matrix supports up to 40 mods. Use Focused mods.";return;}
            if(intersections&&(ids.Length<2||ids.Length>20)){SetMinimumRange(1);status.Text="Intersections requires 2–20 analyzed mods. Focus them in Analysis before opening this map.";return;}
            status.Text="Building map…";
            if(intersections){var groups=filterCacheKey==cacheKey&&cachedGroups!=null?cachedGroups:await Task.Run(()=>BuildIntersections(ids,cats,excludeSameAuthor,ct),ct);if(ct.IsCancellationRequested||closed)return;filterCacheKey=cacheKey;cachedGroups=groups;cachedEdges=null;SetMinimumRange(groups.Select(g=>g.Count).DefaultIfEmpty(1).Max());if(sharedView.IsChecked==true)DrawShared(ids,groups,(int)minimum.Value);else DrawIntersections(ids,groups,cat,(int)minimum.Value);}
            else {var edges=filterCacheKey==cacheKey&&cachedEdges!=null?cachedEdges:await Task.Run(()=>BuildEdges(networkIds,cats,1,excludeSameAuthor,ct),ct);if(ct.IsCancellationRequested||closed)return;filterCacheKey=cacheKey;cachedEdges=edges;cachedGroups=null;SetMinimumRange(edges.Select(g=>g.Count).DefaultIfEmpty(1).Max());if(matrix)DrawMatrix(ids,edges.Where(x=>x.Count>=minimum.Value).ToList(),cat);else {var shown=ids.ToHashSet();DrawNetwork(networkIds,edges.Where(x=>x.Count>=minimum.Value&&shown.Contains(x.A)&&shown.Contains(x.B)).ToList(),cat,shown);}}
            FitIfNeeded();
        }catch(OperationCanceledException){}catch(Exception ex){if(!closed&&!ct.IsCancellationRequested)status.Text="Map could not be built: "+ex.Message;}
        finally{if(ReferenceEquals(rebuild,cts))rebuild=null;cts.Dispose();}
    }
    private static string ScopeNote(string cat)=>cat switch{
        "Harmony"=>"Harmony targets are syntax candidates. Overloads are not resolved.",
        "Fields"=>"Matching member expressions can include reads and local members.",
        "Data Sheets"=>"Matching workbook paths, sheet names and cell addresses. Vanilla comparison is pending.",
        "Assets"=>"Matching relative paths, bundle names, internal asset paths or serialized object hashes. Asset replacement is not established.",
        "Similarity"=>"Matching source block pairs (selected confidence or higher). No evidence of copying direction.",
        _=>"Mixed candidate types. Field expressions, cell addresses and file paths are not resolved game targets."};
    private static bool Includes(string key,HashSet<string> cats)=>cats.Contains(OverlapIndex.Category(key));
    private List<OverlapEdge> BuildEdges(string[] ids,HashSet<string> cats,int min,bool exclude,CancellationToken ct)
    {
        var index=new Dictionary<string,List<int>>(StringComparer.Ordinal);var counts=new Dictionary<(int A,int B,string Cat),int>();
        for(int i=0;i<ids.Length;i++)foreach(var key in keys[ids[i]]){ct.ThrowIfCancellationRequested();if(!Includes(key,cats))continue;if(!index.TryGetValue(key,out var list))index[key]=list=[];list.Add(i);}
        foreach(var pair in index){ct.ThrowIfCancellationRequested();var list=pair.Value;var kind=OverlapIndex.Category(pair.Key);for(int i=0;i<list.Count;i++)for(int j=i+1;j<list.Count;j++){if(exclude&&SameAuthor(ids[list[i]],ids[list[j]]))continue;var k=(list[i],list[j],kind);counts[k]=counts.GetValueOrDefault(k)+1;}}
        if(cats.Contains("Similarity"))for(int i=0;i<ids.Length;i++){
            ct.ThrowIfCancellationRequested();if(!similarity.TryGetValue(ids[i],out var hits))continue;
            var lookup=hits.Where(h=>h.Confidence>=ConfidenceLevel).GroupBy(h=>h.OtherId).ToDictionary(g=>g.Key,g=>g.Select(h=>(h.Location,h.Block,h.OtherLocation,h.OtherBlock)).Distinct().Count());
            for(int j=i+1;j<ids.Length;j++)if((!exclude||!SameAuthor(ids[i],ids[j]))&&lookup.TryGetValue(ids[j],out int count))counts[(i,j,"Similarity")]=count;
        }
        return counts.Where(x=>x.Value>=min).Select(x=>new OverlapEdge(ids[x.Key.A],ids[x.Key.B],x.Value,x.Key.Cat)).OrderByDescending(x=>x.Count).ThenBy(x=>x.A).ThenBy(x=>x.B).ThenBy(x=>x.Category).ToList();
    }
    private List<IntersectionGroup> BuildIntersections(string[] ids,HashSet<string> cats,bool exclude,CancellationToken ct)
    {
        var masks=new Dictionary<string,int>(StringComparer.Ordinal);for(int i=0;i<ids.Length;i++)foreach(var key in keys[ids[i]]){ct.ThrowIfCancellationRequested();if(Includes(key,cats))masks[key]=masks.GetValueOrDefault(key)|(1<<i);}
        return masks.Where(x=>!exclude||System.Numerics.BitOperations.PopCount((uint)x.Value)==1||Enumerable.Range(0,ids.Length).Any(i=>(x.Value&(1<<i))!=0&&Enumerable.Range(i+1,ids.Length-i-1).Any(j=>(x.Value&(1<<j))!=0&&!SameAuthor(ids[i],ids[j])))).GroupBy(x=>x.Value).Select(g=>new IntersectionGroup(g.Key,g.Count(),g.Select(x=>x.Key).OrderBy(x=>x,StringComparer.Ordinal).ToArray())).OrderByDescending(g=>g.Count).ThenBy(g=>g.Mask).ToList();
    }
    private List<OverlapEdge> BuildAiEdges(HashSet<string> shown)
    {
        aiEdges.Clear();var groups=new Dictionary<(string A,string B,string C),List<PostAnalysisInteraction>>();
        if(aiState==null)return [];
        foreach(var i in aiState.CurrentInteractions){if(i.Confidence*100<aiConfidence.Value||(aiClassValue!=null&&aiClassValue!=i.Classification)||(aiSeverityValue!=null&&aiSeverityValue!=i.Severity))continue;
            var ids=i.ModIds.Where(shown.Contains).OrderBy(x=>x,StringComparer.Ordinal).ToArray();for(int a=0;a<ids.Length;a++)for(int b=a+1;b<ids.Length;b++){if(excludeSameAuthor&&SameAuthor(ids[a],ids[b]))continue;var key=(ids[a],ids[b],i.Classification);if(!groups.TryGetValue(key,out var list))groups[key]=list=[];list.Add(i);}}
        foreach(var g in groups){var edge=new OverlapEdge(g.Key.A,g.Key.B,g.Value.Count,g.Key.C);aiEdges[edge]=g.Value.ToArray();}
        return aiEdges.Keys.OrderBy(e=>Array.IndexOf(PostAnalysisContract.Classifications,e.Category)).ThenByDescending(e=>e.Count).ToList();
    }
    private void DrawNetwork(string[] ids,List<OverlapEdge> edges,string cat,HashSet<string> shown)
    {
        // Bounded visible edge count; all analyzed nodes remain available.
        var visible=edges.Take(400).ToArray();var scopeKey=NetworkScope;
        if(positionScope!=scopeKey)LoadLayout(scopeKey);
        int columns=Math.Max(1,(int)Math.Ceiling(Math.Sqrt(ids.Length*1.6)));int rows=(ids.Length+columns-1)/columns;
        canvas.Width=Math.Max(740,columns*190+100);canvas.Height=Math.Max(500,rows*125+100);
        if(ids.Length<=12){canvas.Width=Math.Max(canvas.Width,820);canvas.Height=Math.Max(canvas.Height,600);}
        double initialWidth=canvas.Width,initialHeight=canvas.Height;canvas.Width*=2;canvas.Height*=2;
        if(positions.Count>0){canvas.Width=Math.Max(canvas.Width,positions.Values.Max(p=>p.X)+100);canvas.Height=Math.Max(canvas.Height,positions.Values.Max(p=>p.Y)+100);}
        for(int i=0;i<ids.Length;i++)if(!positions.ContainsKey(ids[i])){
            double angle=2*Math.PI*i/Math.Max(1,ids.Length)-Math.PI/2;
            positions[ids[i]]=ids.Length==1?new Point(canvas.Width/2,canvas.Height/2):ids.Length<=12?new Point(canvas.Width/2+Math.Cos(angle)*(initialWidth/2-110),canvas.Height/2+Math.Sin(angle)*(initialHeight/2-75)):new Point(initialWidth/2+95+(i%columns)*190,initialHeight/2+65+(i/columns)*125);
            var proposed=positions[ids[i]];
            if(positions.Any(x=>x.Key!=ids[i]&&Math.Abs(x.Value.X-proposed.X)<174&&Math.Abs(x.Value.Y-proposed.Y)<100)){
                bool placed=false;for(double y=65;y<=canvas.Height-60&&!placed;y+=125)for(double x=95;x<=canvas.Width-87;x+=190){if(positions.Any(p=>p.Key!=ids[i]&&Math.Abs(p.Value.X-x)<174&&Math.Abs(p.Value.Y-y)<100))continue;positions[ids[i]]=new Point(x,y);placed=true;break;}
                if(!placed){positions[ids[i]]=new Point(95,canvas.Height+65);canvas.Height+=125;}
            }
        }
        foreach(var id in ids){var p=positions[id];positions[id]=new Point(Math.Clamp(p.X,87,canvas.Width-87),Math.Clamp(p.Y,60,canvas.Height-60));}
        foreach(var edge in visible){var line=new Line{Stroke=EdgeBrush(edge.Category),StrokeThickness=Math.Clamp(1+Math.Log2(edge.Count+1),2,8),Opacity=.72,Cursor=Cursors.Hand,ToolTip=$"{reports[edge.A].Title} / {reports[edge.B].Title}\n{edge.Category}: {edge.Count} shared candidates or block pairs"};if(edge.Category=="Similarity")line.StrokeDashArray=new DoubleCollection{4,3};line.IsHitTestVisible=false;canvas.Children.Add(line);
            TextBlock? label=null;if(visible.Length<=40){label=new TextBlock{Text=edge.Count.ToString(),Background=Brush("#15212A"),Foreground=EdgeBrush(edge.Category),IsHitTestVisible=false,FontSize=12};canvas.Children.Add(label);}lines.Add((edge,line,label));}
        foreach(var id in ids.Where(shown.Contains)){var count=keys[id].Count;var radius=Math.Clamp(16+Math.Log2(count+1)*2,18,39);var node=new StackPanel{Width=174,Cursor=Cursors.Hand,Background=null,ToolTip=$"{reports[id].Title}\nTarget candidates: {count}\nResults: {reports[id].Findings.Count}"};node.Children.Add(new Ellipse{Width=radius*2,Height=radius*2,Fill=Brush("#34576A"),Stroke=Brush("#83B4CE"),StrokeThickness=1.5,HorizontalAlignment=HorizontalAlignment.Center});node.Children.Add(new TextBlock{HorizontalAlignment=HorizontalAlignment.Center,MaxWidth=174,Text=Short(reports[id].Title),Foreground=Brush("#E2EAF0"),Background=Brush("#15212A"),TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12});
            node.MouseLeftButtonDown+=(_,e)=>{dragged=id;dragOrigin=e.GetPosition(canvas);originalPosition=positions[id];moved=false;node.CaptureMouse();e.Handled=true;};
            node.MouseLeftButtonUp+=(_,e)=>{if(dragged==id){dragged=null;node.ReleaseMouseCapture();if(!moved)SelectNode(id);else SaveLayout();}e.Handled=true;};node.LostMouseCapture+=(_,_)=>{if(dragged==id){dragged=null;SaveLayout();}};
            canvas.Children.Add(node);nodes[id]=node;node.Tag=radius;PlaceNode(id);}
        UpdateLines();if(!fitNext)SaveLayout();if(AiMode){status.Text=$"AI Post-analysis: {visible.Length}/{edges.Count} connections; {aiState?.StaleInteractionIds.Count??0} stale interactions hidden. "+(aiState?.Stale==true?"Corpus changed; coverage is historical. ":"")+"Unprocessed candidates are not shown; no runtime verification.";return;}status.Text=$"Analyzed: {reports.Count}/{totalLocal} local mods. Showing {shown.Count} mods and {visible.Length}/{edges.Count} connections. Candidate overlaps only. Drag nodes or empty space. Mouse wheel zooms at cursor. "+ScopeNote(cat)+(similarity.Count==0&&categories["Similarity"].IsChecked==true?" Run a code comparison for similarity links.":"");
    }
    private void PlaceNode(string id){var p=positions[id];var node=nodes[id];Canvas.SetLeft(node,p.X-node.Width/2);Canvas.SetTop(node,p.Y-(double)node.Tag);}
    private void UpdateLines(){foreach(var item in lines){var a=positions[item.Edge.A];var b=positions[item.Edge.B];if(AiMode||categories.Values.Count(c=>c.IsChecked==true)>1){var d=b-a;if(d.Length>1){var offset=AiMode?(Array.IndexOf(PostAnalysisContract.Classifications,item.Edge.Category)-3)*8:(Array.IndexOf(OverlapIndex.Categories,item.Edge.Category)-2)*8;var shift=new Vector(-d.Y/d.Length*offset,d.X/d.Length*offset);a+=shift;b+=shift;}}item.Line.X1=a.X;item.Line.Y1=a.Y;item.Line.X2=b.X;item.Line.Y2=b.Y;if(item.Label!=null){Canvas.SetLeft(item.Label,(a.X+b.X)/2);Canvas.SetTop(item.Label,(a.Y+b.Y)/2);}}}
    private void SelectNode(string id){if(AiMode){selectedEdge=null;HighlightEdges();detailA=id;detailB=null;detailTitle.Text=reports[id].Title+" — AI interactions";targets.ItemsSource=aiEdges.Where(p=>p.Key.A==id||p.Key.B==id).SelectMany(p=>p.Value).DistinctBy(i=>i.InteractionId).Select(i=>new MapTarget("Post-analysis",i.Classification+": "+i.Title,i.InteractionId)).ToArray();probe(id,null,"Post-analysis",null);return;}selectedEdge=null;HighlightEdges();detailA=id;detailB=null;detailTitle.Text=reports[id].Title+"\nTarget candidates: "+keys[id].Count;targets.ItemsSource=keys[id].Where(k=>categories[OverlapIndex.Category(k)].IsChecked==true).OrderBy(x=>x).Select(k=>new MapTarget(OverlapIndex.Category(k),OverlapIndex.Category(k)+": "+OverlapIndex.Label(k),k)).ToArray();probe(id,null,"Summary",null);}
    private void SelectEdge(OverlapEdge edge){if(AiMode&&aiEdges.TryGetValue(edge,out var interactions)){selectedEdge=edge;HighlightEdges();detailA=edge.A;detailB=edge.B;detailTitle.Text=reports[edge.A].Title+" / "+reports[edge.B].Title+"\n"+edge.Category;targets.ItemsSource=interactions.Select(i=>new MapTarget("Post-analysis",$"{i.Title} | {Friendly(i.Severity)} | {i.Confidence:P0}\n\n{i.Summary}\n\nExplanation: {i.Explanation}\n\nConditions: {string.Join("; ",i.Conditions)}\n\nRecommendation: {i.Recommendation}",i.InteractionId)).ToArray();probe(edge.A,edge.B,"Post-analysis",interactions.Select(i=>i.InteractionId).ToHashSet());return;}selectedEdge=edge;HighlightEdges();detailA=edge.A;detailB=edge.B;detailTitle.Text=reports[edge.A].Title+" / "+reports[edge.B].Title+"\n"+edge.Category+": "+edge.Count;
        var data=edge.Category=="Similarity"?similarity.GetValueOrDefault(edge.A,new List<SimilarityHit>()).Where(h=>h.OtherId==edge.B&&h.Confidence>=ConfidenceLevel).Select(h=>new MapTarget("Similarity",h.Block+" ↔ "+h.OtherBlock,null)).Distinct().ToArray():keys[edge.A].Intersect(keys[edge.B]).Where(k=>OverlapIndex.Category(k)==edge.Category).OrderBy(k=>k).Select(k=>new MapTarget(edge.Category,OverlapIndex.Label(k),k)).ToArray();
        targets.ItemsSource=data;if(data.Length>0)targets.SelectedIndex=0;probe(edge.A,edge.B,edge.Category,data.Select(t=>t.Key).OfType<string>().ToHashSet());}
    private void InspectTarget(){if(detailA!=null&&targets.SelectedItem is MapTarget target)probe(detailA,detailB,target.Category,target.Key!=null?new HashSet<string>{target.Key}:null);}
    private void DrawIntersections(string[] ids,List<IntersectionGroup> groups,string cat,int min)
    {
        
        // Exact set membership matrix with proportional bars (UpSet-style).
        var shown=groups.Where(g=>g.Count>=min&&(!settings.MapSharedOnly||System.Numerics.BitOperations.PopCount((uint)g.Mask)>1)).ToArray();double left=ids.Length*100+20;canvas.Width=left+420;canvas.Height=Math.Max(400,110+shown.Length*36);var max=Math.Max(1,shown.Select(g=>g.Count).DefaultIfEmpty(1).Max());
        void At(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);canvas.Children.Add(el);}
        for(int i=0;i<ids.Length;i++)At(new TextBlock{Text=Short(reports[ids[i]].Title,28),Width=95,TextWrapping=TextWrapping.Wrap,ToolTip=reports[ids[i]].Title},10+i*100,5);
        for(int j=0;j<shown.Length;j++){var g=shown[j];var row=new Canvas{Width=canvas.Width-12,Height=32,Background=Brush("#20313C"),Cursor=Cursors.Hand};At(row,6,100+j*36);
            void In(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);row.Children.Add(el);}
            var members=Enumerable.Range(0,ids.Length).Where(i=>(g.Mask&(1<<i))!=0).ToArray();In(new Line{X1=0,X2=(members.Last()-members.First())*100,Y1=0,Y2=0,Stroke=Brush("#83B4CE"),StrokeThickness=2},50+members.First()*100,16);
            for(int i=0;i<ids.Length;i++)In(new Ellipse{Width=14,Height=14,Fill=Brush(members.Contains(i)?"#83B4CE":"#344956")},43+i*100,9);
            In(new Rectangle{Width=300d*g.Count/max,Height=16,Fill=Brush("#508DAC")},left,8);In(new TextBlock{Text=g.Count.ToString()},left+310,6);row.MouseLeftButtonDown+=(_,e)=>{e.Handled=true;SelectIntersection(ids,g);};}
        status.Text=$"Exact intersections: {shown.Length}/{groups.Count}. "+ScopeNote(cat);
    }
    private void DrawMatrix(string[] ids,List<OverlapEdge> edges,string cat){
        double left=230,cell=105;canvas.Width=left+ids.Length*cell;canvas.Height=110+ids.Length*cell;
        void At(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);canvas.Children.Add(el);}
        var lookup=edges.ToLookup(e=>(e.A,e.B));
        for(int i=0;i<ids.Length;i++){var id=ids[i];At(new TextBlock{Text=Short(reports[id].Title,35),Width=100,TextWrapping=TextWrapping.Wrap,ToolTip=reports[id].Title},left+i*cell,5);At(new TextBlock{Text=reports[id].Title,Width=220,TextWrapping=TextWrapping.Wrap},5,105+i*cell);
            for(int j=0;j<i;j++){var other=ids[j];var pair=lookup[(id,other)].Concat(lookup[(other,id)]).ToArray();int count=pair.Sum(e=>e.Count);var button=new Button{Content=count.ToString(),Width=100,Height=95,Background=Brush(count==0?"#20313C":"#365D73"),ToolTip=string.Join("\n",pair.Select(e=>e.Category+": "+e.Count))};At(button,left+j*cell,100+i*cell);button.Click+=(_,_)=>{if(pair.Length==0)return;detailA=id;detailB=other;detailTitle.Text=reports[id].Title+" / "+reports[other].Title+"\nShared: "+count;targets.ItemsSource=pair.SelectMany(e=>e.Category=="Similarity"?similarity.GetValueOrDefault(id,new List<SimilarityHit>()).Where(h=>h.OtherId==other&&h.Confidence>=ConfidenceLevel).Select(h=>new MapTarget("Similarity",h.Block+" ↔ "+h.OtherBlock,null)):keys[id].Intersect(keys[other]).Where(k=>OverlapIndex.Category(k)==e.Category).Select(k=>new MapTarget(e.Category,e.Category+": "+OverlapIndex.Label(k),k))).ToArray();};}}
        status.Text="Pairwise overlap matrix. Lower triangle: shared candidates or matching block pairs; each pair appears once. "+ScopeNote(cat);
    }
    private void DrawShared(string[] ids,List<IntersectionGroup> groups,int min){
        var data=groups.Where(g=>g.Count>=min&&System.Numerics.BitOperations.PopCount((uint)g.Mask)>1).SelectMany(g=>g.Keys.Select(k=>(Group:g,Key:k))).OrderByDescending(x=>System.Numerics.BitOperations.PopCount((uint)x.Group.Mask)).ThenBy(x=>x.Key).ToArray();
        var panel=new DockPanel{Margin=new Thickness(8),LastChildFill=true};sharedHost.Children.Add(panel);var search=new TextBox{ToolTip="Filter the shared target list by text.",Margin=new Thickness(5)};DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);var list=new ListBox{Background=Brush("#15212A"),FontSize=14};ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);var itemStyle=new Style(typeof(ListBoxItem));itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));itemStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,6,8,6)));list.ItemContainerStyle=itemStyle;var template=new DataTemplate();var labelFactory=new FrameworkElementFactory(typeof(TextBlock));labelFactory.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Label"));labelFactory.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);template.VisualTree=labelFactory;list.ItemTemplate=template;panel.Children.Add(list);
        var header=new TextBlock{Text="Target / participating mods (ordered by number of mods)",Margin=new Thickness(5)};DockPanel.SetDock(header,Dock.Top);panel.Children.Remove(list);panel.Children.Add(header);panel.Children.Add(list);
        void Filter(){list.ItemsSource=data.Where(x=>x.Key.Contains(search.Text,StringComparison.OrdinalIgnoreCase)||ids.Where((_,i)=>(x.Group.Mask&(1<<i))!=0).Any(id=>reports[id].Title.Contains(search.Text,StringComparison.OrdinalIgnoreCase))).Select(x=>new MapTarget(OverlapIndex.Category(x.Key),OverlapIndex.Label(x.Key)+"  |  "+string.Join(" / ",ids.Where((_,i)=>(x.Group.Mask&(1<<i))!=0).Select(id=>reports[id].Title)),x.Key)).ToArray();}search.TextChanged+=(_,_)=>Filter();Filter();list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is not MapTarget t)return;var entry=data.First(x=>x.Key==t.Key);SelectIntersection(ids,entry.Group);targets.SelectedItem=targets.Items.Cast<MapTarget>().FirstOrDefault(x=>x.Key==t.Key);};list.MouseDoubleClick+=(_,_)=>InspectTarget();status.Text=$"Shared targets: {data.Length}. Search by target or mod name.";
    }
    private void SelectIntersection(string[] ids,IntersectionGroup group)
    {
        var members=ids.Where((_,i)=>(group.Mask&(1<<i))!=0).ToArray();if(members.Length==0)return;
        detailB=null;detailA=members[0];detailTitle.Text="Exact membership: "+string.Join(" / ",members.Select(id=>reports[id].Title))+"\nTargets: "+group.Count;
        targets.ItemsSource=group.Keys.Select(k=>new MapTarget(OverlapIndex.Category(k),OverlapIndex.Category(k)+": "+OverlapIndex.Label(k),k)).ToArray();
        if(group.Keys.Length>0){targets.SelectedIndex=0;var kind=OverlapIndex.Category(group.Keys[0]);probe(detailA,null,kind,group.Keys.Where(k=>OverlapIndex.Category(k)==kind).ToHashSet());}
    }
    private void DrawVenn(string[] ids,List<IntersectionGroup> groups,string cat,int min)
    {
        canvas.Width=780;canvas.Height=640;var colors=new[]{"#70B6CB","#E4A657","#70BC9A"};
        Point[] centers=ids.Length==2 ? [new(285,280),new(495,280)] : [new(285,235),new(495,235),new(390,415)];
        void At(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);canvas.Children.Add(el);}
        for(int i=0;i<ids.Length;i++){
            var fill=Brush(colors[i]);fill.Opacity=.20;var center=centers[i];
            At(new Ellipse{Width=350,Height=350,Fill=fill,Stroke=Brush(colors[i]),StrokeThickness=2,IsHitTestVisible=false},center.X-175,center.Y-175);
            string id=ids[i];var label=new Button{Content=Short(reports[id].Title,45),ToolTip="Inspect this mod and its target candidates.",Foreground=Brush(colors[i]),MaxWidth=235};label.Click+=(_,_)=>SelectNode(id);At(label,center.X-100,i==2?602:18);
        }
        var points=ids.Length==2?new Dictionary<int,Point>{{1,new(220,280)},{2,new(560,280)},{3,new(390,280)}}:new Dictionary<int,Point>{{1,new(205,195)},{2,new(575,195)},{4,new(390,500)},{3,new(390,175)},{5,new(285,365)},{6,new(495,365)},{7,new(390,302)}};
        foreach(var pair in points){var group=groups.FirstOrDefault(g=>g.Mask==pair.Key)??new IntersectionGroup(pair.Key,0,[]);if(group.Count<min)continue;var b=new Button{Content=group.Count.ToString(),MinWidth=56,FontSize=21,ToolTip="Inspect exact intersection"};b.Click+=(_,_)=>SelectIntersection(ids,group);At(b,pair.Value.X-28,pair.Value.Y-18);}
        status.Text=$"Exact intersections for {ids.Length} mods. Numbers count distinct target candidates. Circle areas are illustrative, not proportional. Similarity is pairwise and excluded. "+ScopeNote(cat);
    }

}
