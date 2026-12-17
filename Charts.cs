using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Collections.Generic;

namespace DiskScan {
    internal static class Ui {
        public static SolidColorBrush Brush(string hex) {
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));b.Freeze();return b;
        }
        public static readonly Brush Blue=Brush("#235DE1"), Ink=Brush("#16223A"), Grey=Brush("#64748B"), Teal=Brush("#0C9B7B");
        public static readonly Brush[] KColors=new[]{"#3976F0","#08AE9A","#E9668B","#9567DC","#F29F34","#517095","#00A1D2","#83AF48","#A4B0C2"}.Select(Brush).ToArray();
        static readonly string[] units={"B","KB","MB","GB","TB","PB","EB"};
        public static string F(long n) {
            double x=n;int i=0;
            while(x>=1024 && i<units.Length-1){i++;x/=1024;}
            return x.ToString(i==0?"0":x>=100?"0.#":"0.##")+" "+units[i];
        }
        public static string P(double f)=>f<=0?"0%":f<.001?"<0.1%":(100*f).ToString("0.#")+"%";
        public static string Count(long n)=>n>=10000?(n/10000.0).ToString(n>=1000000?"0.#":"0.##")+" 万":n.ToString("N0");
        public static TextBlock T(string s,double size,Brush ink,bool bold=false) =>
            new TextBlock {Text=s,FontSize=size,Foreground=ink,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        public static TextBlock Glyph(string s,double size,Brush ink) {
            var t=T(s,size,ink);t.FontFamily=new FontFamily("Segoe MDL2 Assets");return t;
        }
        public static void Active(Button b,bool yes) {
            b.Background=yes?Brushes.White:Brushes.Transparent;
            b.Foreground=yes?Blue:Grey;
            b.FontWeight=yes?FontWeights.SemiBold:FontWeights.Normal;
            b.BorderBrush=yes?Brush("#E1E7F0"):Brushes.Transparent;
        }
    }
    internal sealed class Row : System.ComponentModel.INotifyPropertyChanged {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public ImageSource Thumbnail{get;private set;}
        public double SymbolSize=>Thumbnail==null?18:44;
        public void ShowThumbnail(ImageSource source){
            Thumbnail=source;
            PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(""));
        }
        public Hit Hit;
        public double Fraction {get;}
        public string Percent=>Ui.P(Fraction);
        public string Name=>Hit.E.Name;
        public string Date=>Hit.Date;
        public string Location=>Hit.Location;
        public string Value=>Ui.F(Hit.Size);
        public Visibility FileVisible=>Hit.E.Folder||Thumbnail!=null?Visibility.Collapsed:Visibility.Visible;
        public Visibility FolderVisible=>Hit.E.Folder?Visibility.Visible:Visibility.Collapsed;
        public string Icon=>Hit.E.Folder?"\uE8D5":Hit.E.Kind==0?"\uE714":Hit.E.Kind==1?"\uEB9F":Hit.E.Kind==2?"\uE8D6":Hit.E.Kind==4?"\uF012":"\uE8A5";
        public Brush Tint=>Hit.E.Folder?Amber:Ui.KColors[Hit.E.Kind];
        static readonly Brush Amber=Ui.Brush("#ECA527");
        public string Tip=>Hit.Full+"\n占用空间  "+Hit.E.Disk.ToString("N0")+" 字节     文件大小  "+Hit.E.Bytes.ToString("N0")+" 字节"+
           ((Hit.E.Flags&1)!=0?"\n这是硬链接，实际占用已计入另一条路径。":(Hit.E.Flags&4)!=0?"\n没有权限或枚举中断，统计可能不完整。":(Hit.E.Flags&2)!=0?"\n此文件的磁盘占用为估算值。":"")+
           (Hit.E.Folder?"\n双击进入文件夹":"\n双击在资源管理器中定位");
        public Visibility SubVisible {get;}
        public string Subline=>SubVisible==Visibility.Visible?System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant()+"   ·   "+Location:"";
        public Row(Hit h,long total,bool asset=false) {Hit=h; SubVisible=asset?Visibility.Visible:Visibility.Collapsed; Fraction=total<=0?0:Math.Min(1,(double)h.Size/total);}
    }

    internal sealed class Charts {
        readonly Canvas map,ring;
        readonly Panel legend;
        readonly TextBlock ringLabel;
        readonly Action<Hit> open;
        readonly Action<int> filter;
        Stats stats;
        bool prefix,rankOnly;
        static readonly Brush[] tiles=new[]{"#285EDD","#087F83","#7054C5","#407BD9","#B85837","#238479","#4A65A5","#AB5680","#3378A8","#755E9F","#577E91","#247693","#8071BB","#479490","#A46C4B","#8A9BB4"}.Select(Ui.Brush).ToArray();
        public Charts(Window w,Action<Hit> open,Action<int> filter) {
            map=(Canvas)w.FindName("Map");ring=(Canvas)w.FindName("Ring");legend=(Panel)w.FindName("Legend");
            ringLabel=(TextBlock)w.FindName("RingCount");
            this.open=open;this.filter=filter;
            map.SizeChanged+=(s,e)=>DrawMap();
        }
        public void UpdateRing(Stats scope) {
            DrawRing(scope);
        }
        public bool UpdateMap(Stats current,bool multi) {
            stats=current;prefix=multi;
            rankOnly=stats.Children>10 && stats.Top.Take(10).Sum(h=>h.Size)<stats.Total*.74;
            DrawMap();
            return rankOnly;
        }
        sealed class Tile {
            public long Weight;
            public string Name,Tip;
            public Hit? Item;
            public Brush Color;
        }
        void DrawMap() {
            map.Children.Clear();
            if(stats==null||stats.Total<=0||map.ActualWidth<10||map.ActualHeight<10)return;
            var items=new List<Tile>();
            long area=rankOnly?stats.Top.Take(10).Sum(h=>h.Size):stats.Total;
            long rest=area;
            foreach(Hit h in stats.Top) {
                if(rankOnly?items.Count>=10:((items.Count>0 && h.Size<.012*stats.Total) || (items.Count>=11 && stats.Children>12)))break;
                string name=(prefix?h.E.Parent==0?h.V.Drive:h.V.Drive[0]+" · ":"")+h.E.Name;
                items.Add(new Tile{Weight=h.Size,Name=name,Item=h,Tip=h.Full,Color=tiles[items.Count]});
                rest-=h.Size;
            }
            if(rest>0)items.Add(new Tile{Weight=rest,Name="其余 "+(stats.Children-items.Count).ToString("N0")+" 项",Color=tiles.Last(),Tip="其余项目合计 · 详见下方列表"});
            if(items.Count>0)Split(items,0,items.Count,area,new Rect(0,0,map.ActualWidth,map.ActualHeight));
        }
        // Binary area partitioning avoids unreadably thin tiles on wide or tall windows.
        void Split(List<Tile> items,int first,int end,long sum,Rect box) {
            if(end-first==1){Paint(items[first],box);return;}
            long left=items[first].Weight;
            int mid=first+1;
            while(mid<end-1 && Math.Abs((double)sum/2-left-items[mid].Weight)<Math.Abs((double)sum/2-left))left+=items[mid++].Weight;
            double f=(double)left/sum;
            var a=box;var b=box;
            if(box.Width>box.Height) {a.Width=box.Width*f;b.X+=a.Width;b.Width=Math.Max(0,box.Width-a.Width);}
            else {a.Height=box.Height*f;b.Y+=a.Height;b.Height=Math.Max(0,box.Height-a.Height);}
            Split(items,first,mid,left,a);Split(items,mid,end,sum-left,b);
        }
        void Paint(Tile t,Rect box) {
            double w=box.Width-3,h=box.Height-3;
            if(w<1||h<1)return;
            string size=Ui.F(t.Weight),ratio=Ui.P((double)t.Weight/stats.Total);
            var tile=new Border {Width=w,Height=h,CornerRadius=new CornerRadius(5),Background=t.Color,ClipToBounds=true,
                ToolTip=t.Tip+"\n"+size+"   ·   "+ratio};
            ToolTipService.SetInitialShowDelay(tile,140);
            if(t.Item.HasValue) {
                tile.Cursor=Cursors.Hand;
                tile.MouseLeftButtonUp+=(s,e)=>{if(e.ClickCount==1)open(t.Item.Value);};
                tile.MouseEnter+=(s,e)=>tile.Opacity=.87;tile.MouseLeave+=(s,e)=>tile.Opacity=1;
            }
            if(w>=36 && h>=18) {
                bool big=h>85 && w>140;
                var panel=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(big?14:6,0,big?10:5,0)};
                var label=Ui.T(t.Name,big?16:w>=100?13:12,Brushes.White,true);
                panel.Children.Add(label);
                if(h>=42) {
                    var sub=Ui.T(size+(w>168?"  ·  "+ratio:""),big?14:11.5,Brushes.White);
                    sub.Margin=new Thickness(0,big?5:2,0,0);sub.Opacity=.92;panel.Children.Add(sub);
                }
                tile.Child=panel;
            }
            Canvas.SetLeft(tile,box.Left+1.5);Canvas.SetTop(tile,box.Top+1.5);map.Children.Add(tile);
        }
        static Point At(double t)=>new Point(90+77*Math.Sin(t),90-77*Math.Cos(t));
        void DrawRing(Stats stats) {
            ring.Children.Clear();legend.Children.Clear();
            ringLabel.Text=stats==null?"—":Ui.Count(stats.Files);
            if(stats==null||stats.Total==0) {
                legend.Children.Add(Ui.T("暂无类型统计",13,Ui.Grey));return;
            }
            var kinds=Enumerable.Range(0,9).Where(i=>stats.Sizes[i]>0).OrderByDescending(i=>stats.Sizes[i]).ToList();
            double theta=0;
            long sum=stats.Sizes.Sum();
            foreach(int k in kinds) {
                long size=stats.Sizes[k];
                double f=(double)size/sum, span=2*Math.PI*f;
                double gap=kinds.Count==1?.00001:Math.Min(.026,span*.12);
                var path=new PathFigure{StartPoint=At(theta+gap/2),IsClosed=false,IsFilled=false};
                path.Segments.Add(new ArcSegment(At(theta+span-gap/2),new Size(77,77),0,span-gap>Math.PI,SweepDirection.Clockwise,true));
                var slice=new Path{Data=new PathGeometry(new[]{path}),Stroke=Ui.KColors[k],StrokeThickness=24,Cursor=Cursors.Hand};
                string tip=Kinds.Names[k]+"   "+Ui.F(size)+"  ·  "+Ui.P(f)+"\n"+stats.Numbers[k].ToString("N0")+" 个文件，点击筛选";
                slice.ToolTip=tip;ToolTipService.SetInitialShowDelay(slice,80);
                Action<bool> hover=on=>slice.StrokeThickness=on?29:24;
                slice.MouseEnter+=(s,e)=>hover(true);slice.MouseLeave+=(s,e)=>hover(false);
                slice.MouseLeftButtonUp+=(s,e)=>filter(k);
                ring.Children.Add(slice);theta+=span;
                var row=new DockPanel{LastChildFill=true,VerticalAlignment=VerticalAlignment.Center};
                var dot=new Ellipse{Width=8,Height=8,Fill=Ui.KColors[k],Margin=new Thickness(1,0,7,0)};
                row.Children.Add(dot);
                var value=Ui.T(Ui.F(size),12,Ui.Ink,true);
                DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
                row.Children.Add(Ui.T(Kinds.Names[k],12,Ui.Grey));
                var b=new Button{Content=row,ToolTip=tip,MaxHeight=23,Padding=new Thickness(3,2,3,2),HorizontalContentAlignment=HorizontalAlignment.Stretch,BorderThickness=new Thickness(0)};
                b.MouseEnter+=(s,e)=>hover(true);b.MouseLeave+=(s,e)=>hover(false);
                b.Click+=(s,e)=>filter(k);
                legend.Children.Add(b);
            }
        }
    }
}


