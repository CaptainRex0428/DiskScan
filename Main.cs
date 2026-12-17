using System;
using System.Reflection;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Windows.Interop;
[assembly:AssemblyTitle("DiskScan")]
[assembly:AssemblyDescription("本地文件搜索、磁盘空间分析与游戏资产预览")]
[assembly:AssemblyProduct("DiskScan")]
[assembly:AssemblyVersion("1.4.0.0")]

namespace DiskScan {
    internal class Program {
        [STAThread]
        public static void Main(string[] args) {
            try {
                var app=new Application();
                var main=new Main();
                main.Window.ContentRendered+=(s,e)=>main.StartOnce();
                app.Run(main.Window);
            }catch(Exception ex) {
                MessageBox.Show(ex.Message+"\n"+ex.InnerException?.Message,"DiskScan · 运行出错",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }
    }
    internal sealed class Volume {
        public string Root;
        public Index Data,Building;
        public long Capacity,Free;
        public string Error="";
        public bool Custom;
        public Index Active=>Building??Data;
        public void Refresh() {
            if(Custom)return;
            try{
                var d=new DriveInfo(Root);
                Capacity=d.TotalSize;Free=d.TotalFreeSpace;
            }catch{Capacity=Free=0;}
        }
    }
    internal sealed partial class Main {
        public readonly Window Window;
        readonly List<Volume> volumes=new List<Volume>();
        Volume selected,custom;
        int level;
        Index inVolume;
        bool disk=true,all=false,desc=true,busy,loading,exporting,closing,started,refreshing;
        Mode mode=Mode.Both;
        Sort sort=Sort.Size;
        int type=-1,threshold=0;
        readonly long[] limits={0,1048576,10485760,104857600,524288000,1073741824,5368709120,10737418240,53687091200};
        CancellationTokenSource operation=new CancellationTokenSource(), query=new CancellationTokenSource(), output=new CancellationTokenSource();
        readonly DispatcherTimer ticker=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(420)};
        readonly DispatcherTimer typing=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        readonly Stopwatch elapsed=new Stopwatch();
        readonly Charts chart;
        readonly TextBox input;
        readonly DataGrid table;
        int tick,offset;
        Page page;
        Stats stats;
        string note="";
        bool settings,chartShown=true;
        readonly GridLength height;
        T Get<T>(string name) where T:class=>(T)Window.FindName(name);
        Button Btn(string n)=>Get<Button>(n);
        TextBlock Txt(string n)=>Get<TextBlock>(n);
        void Bind(string n,Action a)=>Btn(n).Click+=(s,e)=>a();
        static Visibility Show(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;
        public Main() {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window=(Window)XamlReader.Load(stream);
            Rect work=SystemParameters.WorkArea;
            Window.Width=Math.Min(Window.Width,work.Width-16);Window.Height=Math.Min(Window.Height,work.Height-16);
            if(work.Width<1040 || work.Height<705)Window.WindowState=WindowState.Maximized;
            input=Get<TextBox>("Input");table=Get<DataGrid>("List");
            height=Get<RowDefinition>("ChartRow").Height;
            chart=new Charts(Window,Open,ChooseType);
            InitStudio();
            Bind("Both",()=>Choose(Mode.Both));Bind("Files",()=>Choose(Mode.Files));Bind("Folders",()=>Choose(Mode.Folders));
            Bind("Logical",()=>Metric(false));Bind("Allocated",()=>Metric(true));
            Bind("Reset",()=>{Reset();Refresh(false);});
            Bind("Type",TypeMenu);Bind("Limit",SizeMenu);
            Bind("Prev",()=>Turn(true));Bind("Next",()=>Turn(false));
            Bind("ToggleChart",ToggleChart);
            Bind("Scan",()=>{if(busy)operation.Cancel();else Scan();});
            Bind("Back",Up);Bind("Pick",Pick);Bind("Export",Export);Bind("Info",Details);
            Bind("Delete",RemoveSelected);Bind("Bin",OpenBin);
            table.SelectionChanged+=(s,e)=>DeleteButton();
            Bind("Clear",()=>{input.Clear();input.Focus();});
            input.GotKeyboardFocus+=(s,e)=>Get<Border>("SearchFrame").BorderBrush=Ui.Blue;
            input.LostKeyboardFocus+=(s,e)=>Get<Border>("SearchFrame").BorderBrush=Ui.Brush("#D6DFEC");
            input.TextChanged+=(s,e)=>{
                Txt("Hint").Visibility=Show(input.Text.Length==0);Btn("Clear").Visibility=Show(input.Text.Length>0);
                Get<Border>("KeyTip").Visibility=Show(input.Text.Length==0);
                if(!settings){query.Cancel();typing.Stop();typing.Start();DeleteButton();}
            };
            typing.Tick+=(s,e)=>{typing.Stop();Refresh(false);};
            Get<CheckBox>("Deep").Click+=(s,e)=>{all=Get<CheckBox>("Deep").IsChecked==true;Refresh(false);};
            Window.PreviewKeyDown+=KeyPress;
            Window.Closing+=(s,e)=>{if(removing){e.Cancel=true;return;}closing=true;operation.Cancel();query.Cancel();output.Cancel();ticker.Stop();typing.Stop();};
            table.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(OnGridClick),true);
            table.MouseDoubleClick+=(s,e)=>{
                if(Parent<ButtonBase>(e.OriginalSource as DependencyObject)!=null)return;
                var r=Parent<DataGridRow>(e.OriginalSource as DependencyObject);
                if(r?.Item is Row row && e.ChangedButton==MouseButton.Left) {e.Handled=true;Open(row.Hit);}
            };
            table.PreviewMouseRightButtonDown+=(s,e)=>{
                if(Parent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is Row row) {
                    e.Handled=true;table.SelectedItem=row;
                    var menu=new ContextMenu();
                    if(!assetView&&row.Hit.E.Asset>0)AddMenu(menu,"预览游戏资产    空格",()=>InspectRow(row));
                    if(assetView)AddMenu(menu,"重新读取预览    Ctrl+R",ReloadPreview);
                    if(row.Hit.E.Folder)AddMenu(menu,"进入文件夹",()=>Open(row.Hit));
                    AddMenu(menu,"在资源管理器中定位",()=>Reveal(row.Hit));
                    AddMenu(menu,"复制完整路径    Ctrl+C",()=>Copy(row.Hit.Full));
                    AddMenu(menu,"复制名称",()=>Copy(row.Name));
                    menu.Items.Add(new Separator());
                    var remove=new MenuItem{Header="移入回收站",InputGestureText="Delete",Foreground=Ui.Brush("#B83142"),
                        IsEnabled=CanDelete(row),Padding=new Thickness(8,5,14,5)};
                    remove.Click+=(a,b)=>{if(table.SelectedItem==row)RemoveSelected();};
                    menu.Items.Add(remove);
                    menu.IsOpen=true;
                }
            };
            ticker.Tick+=(s,e)=>{Status();if(++tick%6==0&&!refreshing&&!typing.IsEnabled)Refresh(true);};
            foreach(var d in DriveInfo.GetDrives()) {
                try {if(d.DriveType==DriveType.Fixed && d.IsReady){var v=new Volume{Root=d.Name};v.Refresh();volumes.Add(v);}}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            Sidebar();Buttons();
        }
        static T Parent<T>(DependencyObject source) where T:DependencyObject {
            while(source!=null) {
                if(source is T t)return t;
                source=source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            }
            return null;
        }
        void OnGridClick(object sender,RoutedEventArgs e) {
            if(e.OriginalSource is Button b && b.DataContext is Row row) {Reveal(row.Hit);return;}
            if(e.OriginalSource is DataGridColumnHeader head) {
                int c=head.DisplayIndex;
                if(c!=0 && c!=3 && c!=4 && c!=2)return;
                Sort choice=c==0?Sort.Name:c==4?Sort.Date:Sort.Size;
                desc=sort==choice?!desc:choice!=Sort.Name;
                sort=choice;Refresh(false);
            }
        }
        void KeyPress(object sender,KeyEventArgs e) {
            if(removing){e.Handled=true;return;}
            if(player!=null&&!input.IsKeyboardFocusWithin&&Keyboard.Modifiers==ModifierKeys.None &&
                player.KeyDown(e.Key,e.IsRepeat)){e.Handled=true;return;}
            bool ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
            if(e.Key==Key.R&&ctrl&&assetView&&table.SelectedItem is Row) {
                if(!e.IsRepeat)ReloadPreview();
            }
            else if(e.Key==Key.F&&ctrl){input.Focus();input.SelectAll();}
            else if(e.Key==Key.Escape && expanded){Expand(false);}
            else if(e.Key==Key.Space && table.IsKeyboardFocusWithin && !e.IsRepeat && table.SelectedItem is Row inspect) {
                if(assetView)Expand(!expanded);else if(inspect.Hit.E.Asset>0)InspectRow(inspect);
            }
            else if(e.Key==Key.F5&&!busy)Scan();
            else if(e.Key==Key.Escape){if(input.Text.Length>0)input.Clear();else {Reset();Refresh(false);}}
            else if(e.Key==Key.System&&(e.SystemKey==Key.Up||e.SystemKey==Key.Left))Up();
            else if(e.Key==Key.Back && !input.IsKeyboardFocusWithin)Up();
            else if(e.Key==Key.Enter && input.IsKeyboardFocusWithin){typing.Stop();Refresh(false);}
            else if(table.IsKeyboardFocusWithin && table.SelectedItem is Row r) {
                if(e.Key==Key.C&&ctrl)Copy(r.Hit.Full);
                else if(e.Key==Key.Enter)Open(r.Hit);
                else if(e.Key==Key.Delete){if(!e.IsRepeat && Keyboard.Modifiers==ModifierKeys.None)RemoveSelected();}
                else return;
            }else return;
            e.Handled=true;
        }
        void Copy(string text) {
            try{Clipboard.SetDataObject(text,true);note="已复制到剪贴板";Status();}
            catch{Warn("剪贴板正忙，请稍后重试。");}
        }
        void Warn(string s)=>MessageBox.Show(Window,s,"DiskScan",MessageBoxButton.OK,MessageBoxImage.Information);
        void Reveal(Hit h) {
            string path=h.Full;
            try {
                if(!File.Exists(path)&&!Directory.Exists(path)) {Warn("该位置已移动、无法访问或路径过长。可右键复制路径，或按 F5 更新索引。");return;}
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+path+"\""){UseShellExecute=false});
            }catch(Exception ex){Warn("无法打开资源管理器。\n"+ex.Message);}
        }
        void ToggleChart() {
            chartShown=!chartShown;
            var row=Get<RowDefinition>("ChartRow");
            row.MinHeight=chartShown?202:0;row.Height=chartShown?height:new GridLength(0);
            Get<Grid>("ChartArea").Visibility=Show(chartShown);
            Txt("ChartArrow").Text=chartShown?"\uE70E":"\uE70D";
        }
        void Reset() {
            settings=true;input.Clear();typing.Stop();settings=false;
            mode=Mode.Both;all=false;type=-1;threshold=0;sort=Sort.Size;desc=true;
        }
        void Choose(Mode choice) {
            mode=choice;
            if(mode==Mode.Folders)type=-1;
            if(mode==Mode.Files)all=true;
            Refresh(false);
        }
        void ChooseType(int k) {
            type=k;
            if(k>=0)mode=Mode.Files;
            Refresh(false);
        }
        void Metric(bool space) {
            if(disk==space)return;
            disk=space;Refresh(true);
        }
        static void AddMenu(ContextMenu m,string title,Action fn,bool check=false) {
            var item=new MenuItem{Header=title,IsChecked=check,Padding=new Thickness(8,5,14,5)};
            item.Click+=(s,e)=>fn();m.Items.Add(item);
        }
        ContextMenu Drop(string n)=>new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=Btn(n),MinWidth=142};
        void TypeMenu() {
            var m=Drop("Type");AddMenu(m,"全部类型",()=>ChooseType(-1),type<0);
            for(int j=0;j<Kinds.Names.Length;j++){int k=j;AddMenu(m,Kinds.Names[k],()=>ChooseType(k),type==k);}
            m.IsOpen=true;
        }
        string LimitLabel(int k)=>k==0?"全部大小":"≥ "+Ui.F(limits[k]);
        void SizeMenu() {
            var m=Drop("Limit");
            for(int j=0;j<limits.Length;j++){int k=j;AddMenu(m,LimitLabel(k),()=>{threshold=k;Refresh(false);},k==threshold);}
            m.IsOpen=true;
        }
        void Buttons() {
            DeleteButton();
            Ui.Active(Btn("Allocated"),disk);Ui.Active(Btn("Logical"),!disk);
            Ui.Active(Btn("Both"),mode==Mode.Both);Ui.Active(Btn("Folders"),mode==Mode.Folders);Ui.Active(Btn("Files"),mode==Mode.Files);
            Txt("TypeText").Text=type>=0?Kinds.Names[type]:"全部类型";
            Txt("LimitText").Text=LimitLabel(threshold);
            Btn("Type").Foreground=type>=0?Ui.Blue:Ui.Grey;Btn("Limit").Foreground=threshold>0?Ui.Blue:Ui.Grey;
            bool forced=type>=0||threshold>0||input.Text.Trim().Length>0;
            var deep=Get<CheckBox>("Deep");
            deep.IsEnabled=!forced;deep.IsChecked=all||forced;
            Btn("Reset").Visibility=Show(forced||all||mode!=Mode.Both);
            Btn("Back").Visibility=Show(level!=0||selected!=null);
            Txt("ScanLabel").Text=loading?"读取索引":busy?"停止扫描":selected==null?"扫描全部":selected.Custom?"重新扫描":"扫描 "+selected.Root[0]+" 盘";
            Txt("ScanIcon").Text=busy&&!loading?"\uE71A":"\uE72C";
            Btn("Scan").IsEnabled=!loading&&!exporting;
            Btn("Pick").IsEnabled=!busy&&!exporting;
            Btn("Scan").Background=busy&&!loading?Ui.Brush("#C73745"):Ui.Blue;
            string arrow=desc?"  ↓":"  ↑";
            table.Columns[0].Header="名称"+(sort==Sort.Name?arrow:"");
            table.Columns[3].Header=(disk?"占用空间":"文件大小")+(sort==Sort.Size?arrow:"");
            table.Columns[4].Header="修改时间"+(sort==Sort.Date?arrow:"");
            foreach(int i in new[]{0,2,3,4}){
                bool active=i==0?sort==Sort.Name:i==3?sort==Sort.Size:i==4&&sort==Sort.Date;
                var style=new Style(typeof(DataGridColumnHeader),(Style)Window.FindResource("col"));
                style.Setters.Add(new Setter(Control.ForegroundProperty,active?Ui.Blue:Ui.Grey));
                style.Setters.Add(new Setter(FrameworkElement.CursorProperty,Cursors.Hand));
                if(i==3)style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Right));
                table.Columns[i].HeaderStyle=style;
            }
            Btn("Export").IsEnabled=!exporting&&!busy&&!refreshing&&page?.Total>0;
            Btn("Next").IsEnabled=!refreshing&&page!=null&&offset+page.Rows.Count<page.Total;
            Btn("Prev").IsEnabled=!refreshing&&offset>0;
        }
        void Sidebar() {
            Panel drives=Get<Panel>("Drives");drives.Children.Clear();
            Action<Volume> add=v=>{
                bool active=selected==v;
                Brush ink=active?Ui.Blue:Ui.Ink;
                var b=new Button {Padding=new Thickness(10,10,10,10),Margin=new Thickness(0,1,0,3),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Background=active?Ui.Brush("#E1EBFF"):Brushes.Transparent,ToolTip=v==null?"全部本地固定磁盘":v.Root};
                var panel=new StackPanel();
                var dw=new DockPanel();
                var glyph=Ui.Glyph(v==null?"\uE7F8":v.Custom?"\uED25":"\uEDA2",16,ink);
                glyph.Margin=new Thickness(0,0,10,0);dw.Children.Add(glyph);
                string name=v==null?"全部磁盘":v.Custom?Path.GetFileName(v.Root.TrimEnd('\\')):"本地磁盘 ("+v.Root[0]+":)";
                if(v==null) {
                    var n=Ui.T(volumes.Count.ToString(),12,Ui.Blue,true);DockPanel.SetDock(n,Dock.Right);dw.Children.Add(n);
                }
                if(v!=null && !v.Custom && v.Capacity>0) {
                    var n=Ui.T(Ui.P(1-(double)v.Free/v.Capacity),11,v.Free*10<v.Capacity?Ui.Brush("#BA501E"):Ui.Grey);
                    DockPanel.SetDock(n,Dock.Right);dw.Children.Add(n);
                }
                dw.Children.Add(Ui.T(name,13,ink,true));panel.Children.Add(dw);
                if(v!=null&&!v.Custom&&v.Capacity>0) {
                    double fill=1-(double)v.Free/v.Capacity;
                    var g=new Grid {Height=5,Margin=new Thickness(0,11,0,6)};
                    g.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=Ui.Brush("#DDE4EF")});
                    g.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=fill>.90?Ui.Brush("#EF8947"):Ui.Brush("#4F82EB"),RenderTransform=new ScaleTransform(fill,1)});
                    panel.Children.Add(g);
                    panel.Children.Add(Ui.T(Ui.F(v.Free)+" 可用 / "+Ui.F(v.Capacity),11.5,Ui.Grey));
                }
                if(v!=null && !string.IsNullOrEmpty(v.Error))b.ToolTip=v.Error;
                b.Content=panel;b.Click+=(s,e)=>Navigate(v,0);
                drives.Children.Add(b);
            };
            add(null);
            var d=Ui.T("本地磁盘",12,Ui.Grey);d.Margin=new Thickness(10,21,0,7);drives.Children.Add(d);
            foreach(var v in volumes)add(v);
            if(custom!=null) {
                var t=Ui.T("单独扫描",12,Ui.Grey);t.Margin=new Thickness(10,15,0,6);drives.Children.Add(t);
                add(custom);
            }
        }
        void Navigate(Volume v,int id) {
            selected=v;level=id;inVolume=id==0?null:v.Active;
            note="";Reset();Sidebar();Refresh(true);
        }
        void Open(Hit h) {
            if(assetView&&!h.E.Folder){Expand(!expanded);return;}
            if(!h.E.Folder){Reveal(h);return;}
            var v=volumes.FirstOrDefault(x=>x.Active==h.V)??(custom?.Active==h.V?custom:null);
            if(v==null){Refresh(true);return;}
            Navigate(v,h.Id);
        }
        void Up() {
            if(level!=0&&inVolume!=null)Navigate(selected,Math.Max(0,inVolume.Item(level).Parent));
            else if(selected!=null)Navigate(null,0);
        }
        IEnumerable<Volume> Volumes()=>selected==null?(IEnumerable<Volume>)volumes:new[]{selected};
        Scope[] Parts() {
            if(level!=0 && inVolume!=selected?.Active){level=0;inVolume=null;}
            return Volumes().Where(v=>v.Active!=null).Select(v=>new Scope(v.Active,level)).ToArray();
        }
        Search MakeSearch(Scope[] parts)=>new Search{Parts=parts,Mode=assetView?Mode.Files:mode,AllLevels=assetView||all,Disk=disk,Desc=desc,Sort=sort,Kind=assetView?-1:type,Min=assetView?0:limits[threshold],Text=input.Text,Asset=assetView?family:-1,Extension=assetView?format:""};
        void Turn(bool back) {
            if(page==null||page.Rows.Count==0||refreshing)return;
            Refresh(false,back?page.Rows.First():page.Rows.Last(),back);
        }

        async void Refresh(bool recalc,Hit? anchor=null,bool back=false) {
            typing.Stop();
            query.Cancel();query=new CancellationTokenSource();
            CancellationToken ct=query.Token;
            refreshing=true;
            var parts=Parts();
            var q=MakeSearch(parts);
            string path=level>0?inVolume.PathOf(level):selected?.Root;
            Txt("Title").Text=level>0?inVolume.Item(level).Name:selected==null?"全部磁盘":selected.Custom?Path.GetFileName(path.TrimEnd('\\')):"本地磁盘 ("+path[0]+":)";
            Txt("Title").ToolTip=path??"全部本地固定磁盘";
            q.Anchor=anchor;q.Back=back;
            int nextOffset=anchor.HasValue?Math.Max(0,offset+(back?-Search.Limit:Search.Limit)):0;
            if(recalc)stats=null;
            Buttons();Status();
            Txt("Found").Text="正在检索…";
            try {
                Stats s=stats;
                if(s==null) {
                    s=await Task.Run(()=>Stats.Make(parts,q.Disk,ct),ct);
                    if(ct.IsCancellationRequested)return;
                    stats=s;
                    Txt("Counts").Text=parts.Length==0?"":s.Files.ToString("N0")+" 个文件   ·   "+s.Folders.ToString("N0")+" 个文件夹   ·   "+Ui.F(s.Total);
                    Txt("Counts").ToolTip=path??"统计当前范围下的全部文件与文件夹";
                    if(!assetView)chart.UpdateRing(s);
                }
                var result=await Task.Run(()=>q.Run(ct),ct);
                if(ct.IsCancellationRequested)return;
                page=result;offset=nextOffset;
                var distribution=q.Filtered?page.Map:s;
                bool topTen=!assetView&&chart.UpdateMap(distribution,selected==null);
                Txt("Distribution").Text=q.Filtered?"匹配项合计":"空间分布";
                Txt("Total").Text=parts.Length==0?"":Ui.F(distribution.Total);
                Txt("MapTip").Text=parts.Length==0||distribution.Total==0?"":topTen?"仅绘制前 10 项":q.Filtered&&q.Mode!=Mode.Files&&q.Recurse?"已合并子项":"点击色块查看";
                Txt("MapTip").ToolTip="面积按大小分配，命中文件夹后，其内部项目不再重复计入。";
                Txt("MapEmpty").Text=parts.Length==0?busy?"正在准备索引…":"点击右上角扫描，或选择文件夹":distribution.Total==0?"没有可显示的占用":"";
                table.ItemsSource=page.Rows.Select(h=>new Row(h,s.Total,assetView)).ToArray();
                if(page.Rows.Count>0)table.ScrollIntoView(table.Items[0]);
                if(assetView)ResultsReady();
                Get<StackPanel>("Empty").Visibility=Show(page.Rows.Count==0);
                Txt("EmptyTitle").Text=parts.Length==0?busy?"正在准备数据":"尚未建立索引":page.Total==0?"没有匹配的项目":"当前页无结果";
                Txt("EmptyHint").Text=parts.Length==0?busy?"正在读取本地文件信息":"选择左侧范围并点击扫描":assetView?"切换类型或清空关键词":level!=0&&(inVolume.Item(level).Flags&4)!=0?"此目录无法完整读取":"可切换到混合模式、包含子目录或放宽筛选条件";
                Txt("Found").Text=(page.Total>Search.Limit?(offset+1).ToString("N0")+"–"+(offset+page.Rows.Count).ToString("N0")+"  /  ":"共 ")+page.Total.ToString("N0")+" 项";
            } catch(OperationCanceledException){}catch(Exception ex){note="查询失败 · "+ex.Message;}
            finally{if(!ct.IsCancellationRequested){refreshing=false;Buttons();Status();}}
        }
        void Status() {
            if(closing)return;
            var shown=Volumes().ToList();
            var info=Txt("Status");
            string message="";
            Get<System.Windows.Shapes.Ellipse>("Dot").Fill=busy||exporting?Ui.Blue:Ui.Teal;
            if(removing)message="正在移入回收站并更新索引…";
            else if(exporting)message="正在导出全部匹配项…";
            else if(loading)message="正在载入本地索引…";
            else if(busy) {
                var targets=volumes.Concat(custom==null?new Volume[0]:new[]{custom}).Where(v=>v.Building!=null).ToList();
                var n=targets.Sum(v=>(long)v.Building.Files);
                string current=targets.Select(v=>v.Building.Current).FirstOrDefault(p=>!string.IsNullOrEmpty(p));
                message=(operation.IsCancellationRequested?"正在停止…":current==null?"正在完成索引…":"正在扫描")+
                   "   "+n.ToString("N0")+" 个文件  ·  "+elapsed.Elapsed.ToString(@"mm\:ss")+"    "+current;
            } else if(note!="")message=note;
            else {
                var ready=shown.Where(v=>v.Data!=null).Select(v=>v.Data).ToList();
                var err=shown.FirstOrDefault(v=>!string.IsNullOrEmpty(v.Error));
                if(err!=null)message=err.Error;
                else if(ready.Count>0){
                    message="索引时间 "+ready.Min(v=>v.Stamp).ToString("MM-dd HH:mm")+
                       (ready.Count<shown.Count?"  ·  已索引 "+ready.Count+"/"+shown.Count+" 个盘":"")+
                       "  ·  读取受限 "+ready.Sum(v=>v.Errors).ToString("N0")+" 处";
                    if(level>0)message+="     "+inVolume.PathOf(level);
                    else message+="  ·  F5 更新";
                }else message="等待扫描  ·  只读取文件名和属性";
            }
            info.Text=message;info.ToolTip=message;
        }
        public async void StartOnce() {
            if(started)return;started=true;
            loading=busy=true;
            Buttons();Status();Refresh(true);
            var token=operation.Token;
            await Task.WhenAll(volumes.Select(async v=>{
                try{v.Data=await Task.Run(()=>Cache.Load(v.Root,token));}
                catch(OperationCanceledException){}
                catch{v.Error=v.Root+" 的索引无法读取，请重新扫描。";}
            }));
            if(closing)return;
            loading=busy=false;Sidebar();Refresh(true);
        }
        async void Scan() {
            if(busy||exporting)return;
            previews.Clear();
            var targets=Volumes().ToList();if(targets.Count==0)return;
            note="";busy=true;operation=new CancellationTokenSource();
            var ct=operation.Token;
            foreach(var v in targets){v.Error="";v.Building=new Index(v.Root);}
            level=0;inVolume=null;tick=0;elapsed.Restart();ticker.Start();Refresh(true);
            await Task.WhenAll(targets.Select(async v=>{
                try {
                    var idx=v.Building;
                    await Task.Run(()=>new Scanner(idx,ct).Run(),ct);
                    v.Data=idx;
                    if(!v.Custom && !closing) {
                        try {await Task.Run(()=>Cache.Save(idx,ct),ct);}
                        catch(OperationCanceledException){}
                        catch(Exception ex){v.Error=v.Root+" 索引仅在本次可用，无法保存 · "+ex.Message;}
                    }
                }catch(OperationCanceledException){}
                catch(Exception ex) {v.Error=v.Root+" 扫描未完成 · "+ex.Message;}
            }));
            ticker.Stop();elapsed.Stop();
            foreach(var v in targets){v.Building=null;v.Refresh();}
            busy=false;
            if(closing)return;
            if(ct.IsCancellationRequested)note="已停止，未完成的磁盘保留上次索引";
            Sidebar();Refresh(true);
        }
        void Pick() {
            try {
                string path=FolderPicker.Choose(Window);
                if(string.IsNullOrEmpty(path))return;
                string root=path.TrimEnd('\\')+"\\";
                var drive=volumes.FirstOrDefault(v=>v.Root.Equals(root,StringComparison.OrdinalIgnoreCase));
                if(drive!=null){Navigate(drive,0);Scan();return;}
                if(root.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(root)).DriveType==DriveType.Network) {Warn("请选择本机磁盘或移动存储设备上的文件夹。");return;}
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0){Warn("这是一个重解析点。请选择它实际指向的文件夹。");return;}
                custom=new Volume{Root=root,Custom=true};
                Navigate(custom,0);Scan();
            }catch(Exception ex){Warn("未能选择文件夹。\n"+ex.Message);}
        }
        async void Export() {
            if(busy||exporting||page==null)return;
            var dialog=new Microsoft.Win32.SaveFileDialog{Title="导出当前列表的全部匹配项",Filter="CSV 文件 (*.csv)|*.csv",FileName="DiskScan-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".csv",DefaultExt=".csv",AddExtension=true,OverwritePrompt=true};
            if(dialog.ShowDialog(Window)!=true)return;
            string dest=dialog.FileName;
            if(!dest.EndsWith(".csv",StringComparison.OrdinalIgnoreCase)){Warn("请选择 .csv 扩展名。");return;}
            var q=MakeSearch(Parts());
            exporting=true;output=new CancellationTokenSource();Buttons();Status();
            try {
                int count=await Task.Run(()=>q.Export(dest,output.Token));
                note="已导出 "+count.ToString("N0")+" 项   ·   "+dest;
            }catch(OperationCanceledException){}catch(Exception ex){if(!closing)Warn("导出失败。\n"+ex.Message);}
            finally{exporting=false;if(!closing){Buttons();Status();}}
        }
        void Details() {
            var info=new StringBuilder();
            info.AppendLine("DiskScan   ·   本地索引  1.4\n");
            info.AppendLine("Ctrl+R 刷新当前预览，F5 重新扫描。");
            info.AppendLine("「资产预览」中用上下键切换文件。空格播放或暂停媒体，其他预览用空格放大。");
            foreach(var v in Volumes()) {
                var idx=v.Active;
                info.AppendLine(v.Root+"     "+(idx==null?"尚未扫描":!idx.Done?"扫描中":idx.Stamp.ToString("yyyy-MM-dd HH:mm:ss")));
                if(idx!=null) {
                    long used=v.Capacity-v.Free;
                    info.AppendLine($"已统计 {Ui.F(idx.Item(0).Disk)}    文件大小 {Ui.F(idx.Item(0).Bytes)}"+
                      (!v.Custom?$"    系统已用 {Ui.F(used)}":""));
                    info.AppendLine($"读取受限 {idx.Errors:N0} 处    重解析点 {idx.Links:N0}    硬链接去重 {idx.Repeats:N0}    估算 {idx.Estimates:N0} 项");
                }
                if(!string.IsNullOrEmpty(v.Error))info.AppendLine(v.Error);
                info.AppendLine();
            }
            info.AppendLine("矩形图按筛选结果分块，匹配到的文件夹与其内容只统计一次。");
            info.AppendLine("右图显示当前范围的全部文件类型，列表占比以当前范围的总量为准。");
            info.AppendLine("占用空间按分配字节数统计，硬链接只计入首次遇到的路径。");
            info.AppendLine("文件大小按路径累计文件长度。1 KB = 1024 字节。");
            info.AppendLine("权限、重解析点、系统元数据和扫描后的变化都可能造成统计差额。");
            info.AppendLine("Ctrl+F 搜索，空格分词，支持 * 和 ?。路径筛选可用反斜杠。");
            info.AppendLine("双击进入文件夹或定位文件，右键复制路径，Alt+↑ 返回。");
            info.AppendLine("选中项目按 Delete，确认后移入回收站。还原后按 F5 更新。");
            info.AppendLine("索引为扫描快照，按 F5 更新。单独扫描的文件夹不写入缓存。");
            info.AppendLine("整盘索引仅存本机，关闭软件后可删除以下目录中的 .pji 文件。");
            info.Append(Cache.Base);
            Warn(info.ToString());
        }
    }

    internal static class FolderPicker {
        [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]class OpenDialog{}
        [ComImport,Guid("D57C7288-D4AD-4768-BE02-9D969532D960"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDialog {
            [PreserveSig]int Show(IntPtr owner);
            void SetFileTypes(uint n,IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr e,out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint flags);
            void GetOptions(out uint flags);
            void SetDefaultFolder(IntPtr item);
            void SetFolder(IntPtr item);
            void GetFolder(out IntPtr item);
            void GetCurrentSelection(out IntPtr item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string name);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string name);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string name);
            void GetResult([MarshalAs(UnmanagedType.Interface)]out IShellItem item);
        }
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem {
            void BindToHandler(IntPtr ctx,ref Guid bhid,ref Guid iid,out IntPtr result);
            void GetParent(out IntPtr parent);
            void GetDisplayName(uint sigdn,out IntPtr name);
        }
        public static string Choose(Window w) {
            var d=(IDialog)new OpenDialog();
            try{
                d.GetOptions(out uint options);d.SetOptions(options|0x20|0x40|0x800|0x2000000);
                d.SetTitle("选择要扫描的本地文件夹");d.SetOkButtonLabel("扫描此文件夹");
                int result=d.Show(new WindowInteropHelper(w).Handle);
                if(result==unchecked((int)0x800704C7))return null;
                Marshal.ThrowExceptionForHR(result);
                d.GetResult(out IShellItem item);
                try{item.GetDisplayName(0x80058000,out IntPtr name);try{return Marshal.PtrToStringUni(name);}finally{Marshal.FreeCoTaskMem(name);}}
                finally{Marshal.ReleaseComObject(item);}
            }finally{Marshal.ReleaseComObject(d);}
        }
    }
}
