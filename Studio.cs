using System;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Input;
using System.Windows.Threading;

namespace DiskScan {
    internal sealed partial class Main {
        bool assetView,expanded,externalPreview;
        int family;
        string format="",jumpTo,previousQuery,previewPath;
        bool linkingRow;
        bool restoreChart;
        Grid stage;
        StackPanel tools;
        Player player;
        Preview activePreview;
        CancellationTokenSource previewRequest=new CancellationTokenSource();
        readonly PreviewCache previews=new PreviewCache();
        long lastSelection;
        readonly SemaphoreSlim miniSlots=new SemaphoreSlim(2);
        readonly System.Collections.Generic.Dictionary<DataGridRow,CancellationTokenSource> miniTasks=
            new System.Collections.Generic.Dictionary<DataGridRow,CancellationTokenSource>();
        bool mini;
        void CancelMini(DataGridRow line) {
            if(miniTasks.TryGetValue(line,out var pending)){pending.Cancel();miniTasks.Remove(line);}
        }
        void CancelAllMinis() {
            foreach(var task in miniTasks.Values)task.Cancel();
            miniTasks.Clear();
        }
        async void Miniature(DataGridRow line) {
            CancelMini(line);
            var row=line.Item as Row;
            if(row==null||row.Thumbnail!=null||!mini||!assetView||closing||busy||
                row.Hit.E.Asset!=2)return;
            var request=new CancellationTokenSource();
            miniTasks[line]=request;
            var token=request.Token;
            try{
                await Task.Delay(260,token);
                await miniSlots.WaitAsync(token);
                try {
                    var source=await Task.Run(()=>{
                        var image=Preview.Read(row.Hit.Full,token,true).Image;
                        if(image==null)return null;
                        token.ThrowIfCancellationRequested();
                        double s=Math.Min(1,96.0/Math.Max(image.PixelWidth,image.PixelHeight));
                        var thumb=new TransformedBitmap(image,new ScaleTransform(s,s));
                        // Detach the small bitmap from the full-size source before retaining it.
                        var converted=new FormatConvertedBitmap(thumb,PixelFormats.Bgra32,null,0);
                        int w=converted.PixelWidth,h=converted.PixelHeight;
                        var bytes=new byte[w*h*4];converted.CopyPixels(bytes,4*w,0);
                        var result=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);
                        result.Freeze();return result;
                    },token);
                    if(source!=null&&!token.IsCancellationRequested&&line.Item==row)row.ShowThumbnail(source);
                }finally{miniSlots.Release();}
            }catch(Exception){ /* Keep the format icon for missing or unsupported thumbnails. */ }
            finally{if(miniTasks.TryGetValue(line,out var pending)&&pending==request)miniTasks.Remove(line);request.Dispose();}
        }
        void SetMini(bool on) {
            mini=on;CancelAllMinis();
            Btn("Mini").Foreground=on?Ui.Blue:Ui.Grey;
            Btn("Mini").Background=on?Ui.Brush("#E7F0FF"):Brushes.White;
            table.RowHeight=assetView?(on?61:51):39;
            foreach(Row row in table.Items) {
                if(!on&&row.Thumbnail!=null)row.ShowThumbnail(null);
                if(on&&table.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow line)Miniature(line);
            }
        }
        void InitStudio() {
            stage=Get<Grid>("PreviewStage");tools=Get<StackPanel>("AssetTools");
            Ui.Active(Btn("Overview"),true);Ui.Active(Btn("BrowseAssets"),false);
            Bind("BrowseAssets",()=>Studio(true));Bind("Overview",()=>Studio(false));
            Bind("FormatMenu",Formats);Bind("ExpandPreview",()=>Expand(!expanded));
            Bind("CopyAsset",()=>{if(table.SelectedItem is Row r)Copy(r.Hit.Full);});
            Bind("LocateAsset",()=>{if(table.SelectedItem is Row r)Reveal(r.Hit);});
            table.SizeChanged+=(s,e)=>SizeList();
            foreach(int i in new[]{0,1,8,2,3,4,5,6,7}) {
                int j=i;
                var b=new Button{Content=Assets.Labels[j],Tag=j,Padding=new Thickness(11,3,11,3),
                    ToolTip=j==0?"全部支持的游戏资产格式":string.Join("  ",Assets.Extensions[j]).ToUpperInvariant()};
                b.Click+=(s,e)=>{family=j;format="";jumpTo=null;FamilyButtons();Refresh(false);};
                Get<StackPanel>("Families").Children.Add(b);
            }
            table.SelectionChanged+=(s,e)=>{if(assetView&&!linkingRow)PreviewSelected();};
            table.LoadingRow+=(s,e)=>{if(mini)Miniature(e.Row);};
            table.UnloadingRow+=(s,e)=>CancelMini(e.Row);
            Bind("Mini",()=>SetMini(!mini));Bind("Plugins",PluginSettings);
            Window.Closed+=(s,e)=>{
                CancelAllMinis();StopPreview();
                if(externalPreview)new Thread(Plugins.Close){Name="DiskScan decoder cleanup"}.Start();
            };
        }
        void FamilyButtons() {
            var panel=Get<StackPanel>("Families");
            foreach(Button b in panel.Children)Ui.Active(b,(int)b.Tag==family);
            Txt("FormatText").Text=format==""?"全部格式":format.ToUpperInvariant();
            Btn("FormatMenu").Foreground=format==""?Ui.Grey:Ui.Blue;
            if(family==1||format==".uasset"||format==".umap"||format==".blend"){
                bool blend=format==".blend";
                externalPreview=true;
                ThreadPool.QueueUserWorkItem(_=>Plugins.Warm(blend));
            }
        }
        void Formats() {
            var menu=Drop("FormatMenu");menu.MaxHeight=410;
            void ChooseFormat(string code){format=code;jumpTo=null;FamilyButtons();Refresh(false);}
            AddMenu(menu,"全部格式",()=>ChooseFormat(""),format=="");
            var formats=family==0?Assets.Extensions.SelectMany(e=>e).OrderBy(e=>e).ToArray():Assets.Extensions[family];
            foreach(string ext in formats) {string code="."+ext;AddMenu(menu,code.ToUpperInvariant(),()=>ChooseFormat(code),format==code);}
            menu.IsOpen=true;
        }
        void InspectRow(Row r) {
            if(r.Hit.E.Asset==0)return;
            jumpTo=r.Hit.Full;previousQuery=input.Text;
            settings=true;input.Text="\""+r.Name+"\"";settings=false;
            family=r.Hit.E.Asset;format="";Studio(true);
            // Start decoding from the original hit while the index query is still running.
            if(jumpTo!=null)PreviewSelected(r);
        }
        void Expand(bool value) {
            expanded=value&&assetView;
            Get<ColumnDefinition>("ListingColumn").Width=new GridLength(expanded?0:1,GridUnitType.Star);
            Get<ColumnDefinition>("PreviewColumn").Width=assetView?new GridLength(1.10,GridUnitType.Star):new GridLength(0);
            Get<Border>("Inspector").Margin=new Thickness(expanded?0:14,0,0,12);
            Txt("ExpandIcon").Text=expanded?"\uE73F":"\uE740";
        }
        void SizeList() {
            if(!assetView||table.ActualWidth<190)return;
            double w=table.ActualWidth<440?95:110;
            table.Columns[3].Width=new DataGridLength(w);
            table.Columns[0].Width=new DataGridLength(Math.Max(70,table.ActualWidth-w-SystemParameters.VerticalScrollBarWidth-2));
        }
        void Studio(bool value) {
            if(assetView==value)return;
            assetView=value;
            if(value) {
                restoreChart=chartShown;
                if(chartShown)ToggleChart();
                if(jumpTo==null) {family=0;format="";}
            }else {
                StopPreview();
                SetMini(false);
                if(restoreChart&&!chartShown)ToggleChart();
                if(previousQuery!=null) {settings=true;input.Text=previousQuery;settings=false;previousQuery=null;}
                jumpTo=null;
            }
            Expand(false);
            Ui.Active(Btn("Overview"),!value);Ui.Active(Btn("BrowseAssets"),value);
            Btn("ToggleChart").Visibility=Show(!value);
            Get<DockPanel>("AssetBar").Visibility=Get<Border>("Inspector").Visibility=Show(value);
            Get<DockPanel>("NormalBar").Visibility=Show(!value);
            Txt("Hint").Text=value?"搜索游戏资产，例如 *.fbx、T_Stone、*.uasset":"搜索文件或文件夹，支持 *.zip、多个关键词";
            foreach(int i in new[]{1,2,4,5})table.Columns[i].Visibility=Show(!value);
            if(value)SizeList();
            else {
                table.Columns[0].Width=new DataGridLength(1.4,DataGridLengthUnitType.Star);
                table.Columns[3].Width=new DataGridLength(119);
            }
            table.RowHeight=value?51:39;
            table.UnselectAll();
            if(value){FamilyButtons();PreviewSelected();}
            Refresh(true);
        }
        void ResultsReady(){
            SizeList();
            Txt("Counts").Text=page.Total.ToString("N0")+" 项资产   ·   "+Ui.F(page.Map.Total)+"   ·   包含子目录";
            if(jumpTo!=null) {
                string name=jumpTo;jumpTo=null;
                var row=table.Items.Cast<Row>().FirstOrDefault(x=>x.Hit.Full==name);
                if(row!=null) {
                    linkingRow=previewPath==name;
                    try{table.SelectedItem=row;}finally{linkingRow=false;}
                    table.ScrollIntoView(row);table.Focus();return;
                }
            }
            if(table.SelectedItem==null) {Expand(false);PreviewSelected();}
        }
        void StopPreview() {
            previewPath=null;
            previewRequest.Cancel();
            if(player!=null){player.Dispose();player=null;}
            activePreview?.Release();activePreview=null;
            stage.Children.Clear();tools.Children.Clear();stage.Background=null;
        }
        void Message(string s) {
            stage.Children.Clear();
            stage.Children.Add(new TextBlock{Text=s,TextAlignment=TextAlignment.Center,Foreground=Ui.Brush("#C9D6EA"),
                Margin=new Thickness(23),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=24});
        }
        void Hint(string s) {Txt("AssetHint").Text=s;Txt("AssetHint").ToolTip=s;}
        Button Tool(string label,Action action) {
            var b=new Button{Content=label,Padding=new Thickness(9,4,9,4),FontSize=12,MinWidth=30,
                 Margin=new Thickness(2,0,2,0),Background=Ui.Brush("#F0F3F9")};
            b.Click+=(s,e)=>action();tools.Children.Add(b);return b;
        }
        void ReloadPreview() {
            previews.Clear();
            PreviewSelected();
        }
        async void PreviewSelected(Row immediate=null) {
            StopPreview();
            var row=immediate??table.SelectedItem as Row;
            Get<DockPanel>("AssetFoot").Visibility=Show(row!=null);Btn("ExpandPreview").IsEnabled=row!=null;
            if(row==null) {
                Txt("AssetTitle").Text="资产预览";Txt("AssetInfo").Text="选中一项查看内容与文件属性";
                Message("从左侧列表选择资产\n\n贴图通道  ·  3D 网格  ·  音视频\nUnreal 解码  ·  Unity 层级  ·  着色器");
                Hint("↑ ↓ 切换文件     空格展开     Esc 收起");return;
            }
            var h=row.Hit;string path=h.Full;
            previewPath=path;
            Txt("AssetTitle").Text=row.Name;Txt("AssetTitle").ToolTip=path;
            Txt("AssetPath").Text=path;Txt("AssetPath").ToolTip=path;
            string ext=Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant();
            string lead=ext+"    "+Ui.F(h.E.Bytes)+"    ";
            Txt("AssetInfo").Text=lead+row.Date;
            bool external=h.E.Asset==1||ext=="BLEND";
            if(external)externalPreview=true;
            Hint(external?"后台插件解码中，切换文件可取消":"正在读取预览…");
            previewRequest=new CancellationTokenSource();
            var ct=previewRequest.Token;
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var loadingTick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(160)};
            loadingTick.Tick+=(s,e)=>{
                if(ct.IsCancellationRequested){loadingTick.Stop();return;}
                if(stage.Children.Count==0)
                    Message(external?(ext=="BLEND"?"Blender 正在读取场景网格…":"Unreal Engine 正在加载资产副本…"):"正在解码文件…");
                Hint("正在读取  ·  "+clock.Elapsed.TotalSeconds.ToString("0.0")+" 秒  ·  可切换文件取消");
                loadingTick.Interval=TimeSpan.FromMilliseconds(400);
            };
            loadingTick.Start();
            try {
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                bool rapid=now-lastSelection<System.Diagnostics.Stopwatch.Frequency/8;
                lastSelection=now;
                Preview result=await Task.Run(()=>previews.Read(path,external,rapid,ct),ct);
                if(ct.IsCancellationRequested){result.Release();return;}
                activePreview=result;stage.Children.Clear();
                Txt("AssetInfo").Text=lead+result.Info;Txt("AssetInfo").ToolTip=Txt("AssetInfo").Text;
                Hint(result.Hint);
                if(result.Media!=null)player=new Player(stage,Window,result,Hint);
                else if(result.Image!=null)Picture(result,ct);
                else if(result.Mesh!=null){Model(result.Mesh);if(!string.IsNullOrEmpty(result.Text))ObjectProperties(result);}

                else ReadOnlyText(result);
            }catch(OperationCanceledException){}
            catch(Exception ex) {
                if(ct.IsCancellationRequested)return;
                Message(ex is IOException||ex is InvalidDataException?ex.Message:"此文件无法预览，可能已损坏、加密或使用了暂不支持的编码。");
                Hint("可在「解码插件」中检查程序路径，或按 Ctrl+R 重试。");
            }finally{loadingTick.Stop();}
        }


        static Brush Checkerboard() {
            var tile=new DrawingGroup();
            using(var g=tile.Open()) {
                var light=Ui.Brush("#37445B");
                g.DrawRectangle(Ui.Brush("#2C374B"),null,new Rect(0,0,20,20));
                g.DrawRectangle(light,null,new Rect(0,0,10,10));g.DrawRectangle(light,null,new Rect(10,10,10,10));
            }
            return new DrawingBrush(tile){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,20,20)};
        }
        void Picture(Preview p,CancellationToken ct) {
            var img=new Image{Source=p.Image,Stretch=Stretch.Uniform,Margin=new Thickness(4),Cursor=Cursors.SizeAll};
            stage.Background=Checkerboard();stage.Children.Add(img);
            var transforms=new TransformGroup();
            var zoom=new ScaleTransform(1,1);var pan=new TranslateTransform();
            transforms.Children.Add(zoom);transforms.Children.Add(pan);
            img.RenderTransform=transforms;img.RenderTransformOrigin=new Point(.5,.5);
            Point previous=new Point();
            img.MouseLeftButtonDown+=(s,e)=>{previous=e.GetPosition(stage);img.CaptureMouse();};
            img.MouseLeftButtonUp+=(s,e)=>img.ReleaseMouseCapture();
            img.MouseMove+=(s,e)=>{
                if(!img.IsMouseCaptured)return;
                var now=e.GetPosition(stage);pan.X+=now.X-previous.X;pan.Y+=now.Y-previous.Y;previous=now;
            };
            void Zoom(double factor) {
                if(factor<=0||double.IsInfinity(factor))return;
                zoom.ScaleX=zoom.ScaleY=factor;
                if(factor==1)pan.X=pan.Y=0;
            }
            img.MouseWheel+=(s,e)=>{Zoom(zoom.ScaleX*(e.Delta>0?1.21:.82645));e.Handled=true;};
            if(string.IsNullOrEmpty(p.Hint))Hint("滚轮缩放  ·  拖动平移  ·  A 查看透明度");
            int request=0;
            var all=new System.Collections.Generic.List<Button>();
            async void Channel(int n,int selected) {
                for(int i=0;i<all.Count;i++)Ui.Active(all[i],selected==i);
                int id=++request;
                try {
                    var next=await Task.Run(()=>Preview.Channel(p.Image,n,ct),ct);
                    if(!ct.IsCancellationRequested&&id==request)img.Source=next;
                }catch(OperationCanceledException){}catch(Exception){if(!ct.IsCancellationRequested)Hint("此图像无法拆分通道。");}
            }
            if(p.Image!=null) {
                string[] names={"原图","RGB","R","G","B","A"};int[] indices={-1,4,2,1,0,3};
                for(int i=0;i<names.Length;i++) {
                    int j=i;var b=Tool(names[i],()=>Channel(indices[j],j));all.Add(b);Ui.Active(b,i==0);
                }
            }
            Tool("−",()=>Zoom(zoom.ScaleX/1.35));Tool("适应",()=>Zoom(1));Tool("+",()=>Zoom(zoom.ScaleX*1.35));
            if(!string.IsNullOrEmpty(p.Text))ObjectProperties(p);
        }
        void ObjectProperties(Preview p) {
            Control box=null;Button toggle=null;
            toggle=Tool("对象属性",()=>{
                bool show=box==null||box.Visibility!=Visibility.Visible;
                if(box==null){box=SourceControl(p.Text,p.TextIndex,false,13);stage.Children.Add(box);}
                box.Visibility=Show(show);toggle.Content=show?"返回预览":"对象属性";
            });
        }
        void Model(MeshGeometry3D geometry) {
            var b=geometry.Bounds;
            double d=Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ));if(d<1e-15)throw new InvalidDataException("网格没有可见尺寸。");
            var scene=new Model3DGroup();
            var mat=new MaterialGroup();
            var diffuse=new DiffuseMaterial(Ui.Brush("#90C5F4"));mat.Children.Add(diffuse);
            mat.Children.Add(new SpecularMaterial(Ui.Brush("#8EBDEA"),32));
            var model=new GeometryModel3D(geometry,mat){BackMaterial=mat};
            var tr=new Transform3DGroup();
            tr.Children.Add(new TranslateTransform3D(-b.X-b.SizeX/2,-b.Y-b.SizeY/2,-b.Z-b.SizeZ/2));
            tr.Children.Add(new ScaleTransform3D(2/d,2/d,2/d));
            var yaw=new AxisAngleRotation3D(new Vector3D(0,1,0),-28);
            var pitch=new AxisAngleRotation3D(new Vector3D(1,0,0),17);
            tr.Children.Add(new RotateTransform3D(yaw));tr.Children.Add(new RotateTransform3D(pitch));model.Transform=tr;
            scene.Children.Add(model);scene.Children.Add(new AmbientLight(Color.FromRgb(75,83,98)));
            scene.Children.Add(new DirectionalLight(Color.FromRgb(236,235,226),new Vector3D(.4,-.8,-.6)));
            scene.Children.Add(new DirectionalLight(Color.FromRgb(83,118,190),new Vector3D(-.5,.3,.7)));
            var cam=new OrthographicCamera(new Point3D(0,0,6),new Vector3D(0,0,-1),new Vector3D(0,1,0),3.4);
            var view=new Viewport3D{Camera=cam,IsHitTestVisible=false};view.Children.Add(new ModelVisual3D{Content=scene});
            var grip=new Border{Child=view,Background=Brushes.Transparent,Cursor=Cursors.Hand};
            stage.Children.Add(grip);
            double scale=1;
            void Fit()=>cam.Width=3.0*Math.Max(1,grip.ActualWidth/Math.Max(1,grip.ActualHeight))*scale;
            grip.SizeChanged+=(s,e)=>Fit();
            var last=new Point();
            grip.MouseLeftButtonDown+=(s,e)=>{last=e.GetPosition(grip);grip.CaptureMouse();};
            grip.MouseLeftButtonUp+=(s,e)=>grip.ReleaseMouseCapture();
            grip.MouseMove+=(s,e)=>{
                if(!grip.IsMouseCaptured)return;
                var now=e.GetPosition(grip);yaw.Angle+=(now.X-last.X)*.55;pitch.Angle+=(now.Y-last.Y)*.55;last=now;
            };
            grip.MouseWheel+=(s,e)=>{
                double next=scale*(e.Delta>0?.85:1.18);
                if(next>0&&!double.IsInfinity(3*next)){scale=next;Fit();}
            };
            void Face(int a,int p){yaw.Angle=a;pitch.Angle=p;scale=1;Fit();}
            Tool("正视",()=>Face(0,0));Tool("侧视",()=>Face(90,0));Tool("顶视",()=>Face(0,90));
            Tool("重置",()=>Face(-28,17));
            bool neutral=false;Tool("切换材质",()=>{neutral=!neutral;diffuse.Brush=Ui.Brush(neutral?"#E7E0D8":"#90C5F4");});
        }

    }
}
