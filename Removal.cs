using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace DiskScan {
    // Build an immutable replacement, preserving the identities of ancestors and prior siblings.
    internal static class Removal {
        static int Find(Index v,string full) {
            if(!full.StartsWith(v.Root,StringComparison.OrdinalIgnoreCase))return -1;
            int id=0;
            foreach(string part in full.Substring(v.Root.Length).Split('\\')) {
                int child=-1;
                for(int j=id+1;j<v.Item(id).End;) {
                    ref Entry current=ref v.Item(j);
                    if(current.Name.Equals(part,StringComparison.Ordinal)){child=j;break;}
                    j=current.Folder?current.End:j+1;
                }
                if(child<0)return -1;
                id=child;
            }
            return id;
        }
        public static Index Apply(Index source,Hit deleted) {
            if(source==null)return null;
            if(deleted.E.Folder && Target.Within(source.Root.TrimEnd('\\'),deleted.Full))return null;
            int first=deleted.V==source?deleted.Id:Find(source,deleted.Full);
            if(first<=0)return source;
            Entry cut=source.Item(first);
            int end=cut.Folder?cut.End:first+1;
            int n=end-first;
            var result=new Index(source.Root){Stamp=source.Stamp,Links=source.Links};
            for(int i=0;i<source.Count;i++) {
                if(i==first){i=end-1;continue;}
                Entry row=source.Item(i);
                if(row.Parent>=end)row.Parent-=n;
                if(row.End>=end)row.End-=n;
                if(i==0)result.Item(0)=row;
                else {
                    result.Append(row);
                    if(row.Folder)result.Folders++;else result.FileStat(ref row);
                }
                if((row.Flags&1)!=0)result.Repeats++;
                if((row.Flags&2)!=0)result.Estimates++;
                if((row.Flags&4)!=0)result.Errors++;
            }
            for(int p=cut.Parent;p>=0;p=result.Item(p).Parent) {
                result.Item(p).Bytes-=cut.Bytes;
                result.Item(p).Disk-=cut.Disk;
            }
            if(cut.Parent>0) {
                try {
                    var m=Directory.GetLastWriteTimeUtc(result.PathOf(cut.Parent));
                    if(m.Year>=1970)result.Item(cut.Parent).Modified=(uint)(m.ToFileTimeUtc()/10000000-11644473600L);
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            result.Published=result.Count;
            result.Done=true;
            return result;
        }
    }

    internal sealed partial class Main {
        bool removing;
        bool CanDelete(Row row) => row!=null && !busy && !exporting && !removing && !refreshing &&
            !typing.IsEnabled && !closing && row.Hit.Id>0 && row.Hit.V.Done &&
            (row.Hit.E.Flags&4)==0 && row.Hit.V==OwnerOf(row.Hit)?.Data;
        Volume OwnerOf(Hit hit)=>volumes.Find(v=>v.Data==hit.V)??(custom?.Data==hit.V?custom:null);
        void DeleteButton() {
            var button=Btn("Delete");
            button.IsEnabled=CanDelete(table.SelectedItem as Row);
            button.ToolTip=busy?"请等待扫描结束或停止扫描后再删除":exporting?"请等待导出结束":
                table.SelectedItem is Row row && (row.Hit.E.Flags&4)!=0?"此项目读取受限":
                button.IsEnabled?"移入 Windows 回收站 (Delete)":"选择一个文件或文件夹后删除";
        }
        void OpenBin() {
            try {
                var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                Process.Start(new ProcessStartInfo(explorer,"shell:RecycleBinFolder"){UseShellExecute=false});
            }catch(Exception ex){Warn("无法打开回收站。\n"+ex.Message);}
        }
        Window Confirmation(Target t) {
            bool folder=t.Hit.E.Folder;
            var w=new Window{Owner=Window,Title="DiskScan  ·  确认删除",Width=530,SizeToContent=SizeToContent.Height,
                ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Brushes.White,FontFamily=Window.FontFamily,FontSize=13,UseLayoutRounding=true};
            var stack=new StackPanel();
            w.Content=new Border{Padding=new Thickness(24,19,24,21),Background=Brushes.White,Child=stack};
            var header=new DockPanel();
            var icon=Ui.Glyph("\uE74D",21,Ui.Brush("#B82F3F"));icon.Margin=new Thickness(0,0,10,0);
            header.Children.Add(icon);
            header.Children.Add(Ui.T(folder?"将此文件夹移入回收站？":"将此文件移入回收站？",19,Ui.Ink,true));
            stack.Children.Add(header);
            var detail=new StackPanel();
            var path=new TextBlock{Text=t.Full,TextWrapping=TextWrapping.Wrap,FontSize=14,Foreground=Ui.Ink,FontWeight=FontWeights.SemiBold};
            detail.Children.Add(new ScrollViewer{Content=path,MaxHeight=134,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            var sizes=Ui.T("占用空间  "+Ui.F(t.Hit.E.Disk)+"     文件大小  "+Ui.F(t.Hit.E.Bytes)+
                (folder?"     已索引子项  "+(t.Hit.E.End-t.Hit.Id-1).ToString("N0"):""),12,Ui.Grey);
            sizes.Margin=new Thickness(0,8,0,0);detail.Children.Add(sizes);
            stack.Children.Add(new Border{Child=detail,Padding=new Thickness(13,11,13,11),CornerRadius=new CornerRadius(8),
                Background=Ui.Brush("#F2F5FA"),Margin=new Thickness(0,16,0,13)});
            if(folder)stack.Children.Add(new TextBlock{Text="文件夹内的所有内容都会一起移走，包括未显示和未索引的项目。",Foreground=Ui.Brush("#A53930"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)});
            stack.Children.Add(new TextBlock{Text="可在 Windows 回收站中还原。移入回收站后仍会占用磁盘空间。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Grey});
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,21,0,0)};
            var cancel=new Button{Content="取消",Style=(Style)Window.FindResource("outline"),IsCancel=true,IsDefault=true,Width=84,Height=37};
            var send=new Button{Name="ConfirmRecycle",Content="移入回收站",Style=(Style)Window.FindResource(typeof(Button)),
                Background=Ui.Brush("#C43645"),Foreground=Brushes.White,Width=115,Height=37,Margin=new Thickness(10,0,0,0)};
            actions.Children.Add(cancel);actions.Children.Add(send);stack.Children.Add(actions);
            cancel.Click+=(s,e)=>w.DialogResult=false;
            send.Click+=(s,e)=>w.DialogResult=true;
            w.Loaded+=(s,e)=>cancel.Focus();
            return w;
        }
        async void RemoveSelected() {
            var row=table.SelectedItem as Row;
            if(!CanDelete(row))return;
            bool confirmed=false;
            try {
                var t=new Target(row.Hit);
                if(Confirmation(t).ShowDialog()!=true || row!=table.SelectedItem || !CanDelete(row))return;
                removing=true;
                if(assetView)StopPreview();
                var content=(FrameworkElement)Window.Content;
                content.IsEnabled=false;
                Status();
                await Recycler.SendAsync(t,new WindowInteropHelper(Window).Handle);
                confirmed=true;
                var main=volumes.Find(v=>string.Equals(v.Root,row.Hit.V.Drive,StringComparison.OrdinalIgnoreCase));
                bool saved=true;
                if(main!=null) {
                    Index previous=main.Data;
                    Index updated=await Task.Run(()=>Removal.Apply(previous,row.Hit));
                    if(updated!=previous) {
                        main.Data=updated;
                        if(inVolume==previous)inVolume=updated;
                        try{await Task.Run(()=>Cache.Save(updated,CancellationToken.None));}
                        catch(Exception){saved=false;}
                    }
                    main.Refresh();
                }
                if(custom!=null && custom.Data!=null) {
                    Index previous=custom.Data;
                    custom.Data=await Task.Run(()=>Removal.Apply(previous,row.Hit));
                    if(inVolume==previous)inVolume=custom.Data;
                    if(custom.Data==null)custom=null;
                }
                note="已移入回收站  ·  "+row.Name+(saved?"":"   ·   未能写入索引，请按 F5 更新");
                Sidebar();
            } catch(Exception ex) {
                Warn((confirmed?"已移入回收站，索引未能完整更新，请按 F5 重新扫描。\n":"未能完成移入回收站操作。\n")+ex.Message);
            } finally {
                if(removing) {
                    removing=false;
                    ((FrameworkElement)Window.Content).IsEnabled=true;
                    if(confirmed){table.UnselectAll();Refresh(true);}
                    else {DeleteButton();Status();if(assetView)PreviewSelected();}
                }
            }
        }
    }
}
