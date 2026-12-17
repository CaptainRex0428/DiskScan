using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace DiskScan {
    // Small files use a normal selectable text box. For large files keep a
    // lightweight range index; only materialize the blocks in the viewport.
    internal sealed class SourceRange {
        readonly string source;
        readonly int first,count;
        public string Content=>source.Substring(first,count);
        SourceRange(string text,int start,int end){source=text;first=start;count=end-start;}
        public static List<SourceRange> Index(string text,CancellationToken ct) {
            if(text==null||text.Length<65536)return null;
            var result=new List<SourceRange>();
            int start=0;
            while(start<text.Length){
                ct.ThrowIfCancellationRequested();
                int next=start+Math.Min(text.Length-start,4096);
                int end=next;
                if(next<text.Length) {
                    int line=text.LastIndexOf('\n',next-1,next-start);
                    if(line>=start) {
                        next=line+1;end=line;
                        if(end>start&&text[end-1]=='\r')end--;
                    }else {
                        if(char.IsHighSurrogate(text[next-1])||text[next-1]=='\r')next--;
                        end=next;
                    }
                }
                result.Add(new SourceRange(text,start,end));start=next;
            }
            return result;
        }
    }

    internal sealed partial class Main {
        Control SourceControl(string source,List<SourceRange> ranges,bool wrap,double size) {
            var font=new FontFamily("Consolas, Microsoft YaHei UI");
            var ink=Ui.Brush("#D5E6F9");
            var wrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap;
            if(ranges==null)return new TextBox{
                Text=source,Background=Ui.Brush("#192234"),Foreground=ink,CaretBrush=Brushes.White,
                IsReadOnly=true,FontFamily=font,Padding=new Thickness(14),FontSize=size,BorderThickness=new Thickness(0),
                TextWrapping=wrapping,AcceptsReturn=true,IsUndoEnabled=false,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto
            };
            var list=new ListBox{
                Background=Ui.Brush("#192234"),Foreground=ink,FontFamily=font,Padding=new Thickness(10),FontSize=size,
                BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,ItemsSource=ranges
            };
            VirtualizingPanel.SetIsVirtualizing(list,true);
            VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
            VirtualizingPanel.SetCacheLength(list,new VirtualizationCacheLength(.5));
            ScrollViewer.SetCanContentScroll(list,true);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,wrap?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto);
            var style=new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.FocusableProperty,false));
            list.ItemContainerStyle=style;
            var part=new FrameworkElementFactory(typeof(TextBox));
            part.SetBinding(TextBox.TextProperty,new Binding("Content"){Mode=BindingMode.OneWay});
            part.SetValue(TextBox.IsReadOnlyProperty,true);
            part.SetValue(TextBox.IsUndoEnabledProperty,false);
            part.SetValue(TextBox.TextWrappingProperty,wrapping);
            part.SetValue(Control.BorderThicknessProperty,new Thickness(0));
            part.SetValue(Control.PaddingProperty,new Thickness(0));
            part.SetValue(Control.BackgroundProperty,Ui.Brush("#192234"));
            part.SetValue(Control.ForegroundProperty,ink);
            part.SetValue(TextBox.CaretBrushProperty,Brushes.White);
            part.SetValue(TextBox.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
            part.SetValue(TextBox.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
            list.ItemTemplate=new DataTemplate{VisualTree=part};
            return list;
        }
        void ReadOnlyText(Preview p) {
            Control current=null;
            string value=null;
            bool wrap=false;double size=13;
            void Put(string text) {
                value=text;
                if(current!=null)stage.Children.Remove(current);
                current=SourceControl(text,text==p.Text?p.TextIndex:p.SummaryIndex,wrap,size);
                stage.Children.Add(current);
            }
            Put(p.Summary??p.Text);
            if(p.Summary!=null){
                Tool("结构与属性",()=>Put(p.Summary));
                Tool(p.Info.Contains("·  UE ")?"序列化属性":"源文件",()=>Put(p.Text));
            }
            Tool("换行",()=>{
                wrap=!wrap;
                if(current is TextBox box)box.TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap;
                else Put(value);
            });
            Tool("A−",()=>current.FontSize=size=Math.Max(10,size-1));
            Tool("A+",()=>current.FontSize=size=Math.Min(28,size+1));
            if(p.TextIndex!=null||p.SummaryIndex!=null)Tool("复制全部",()=>Copy(value));
        }
    }
}
