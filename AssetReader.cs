using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace DiskScan {
    // Full previews and small list images have independent decode paths.
    internal sealed class Preview {
        public BitmapSource Image;
        public MeshGeometry3D Mesh;
        public MediaInfo Media;
        public bool LinkedData;
        public List<SourceRange> TextIndex,SummaryIndex;
        public string Scratch;
        public string Text,Summary,Info="",Hint="",Codec="";
        public void Release(){
            string folder=Scratch;Scratch=null;
            if(folder!=null)ThreadPool.QueueUserWorkItem(_=>Plugins.Clean(folder));
        }
        public int Width,Height;
        public static FileStream Open(string file) =>
            new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
        public static byte[] Prefix(Stream source,int count,CancellationToken ct) {
            if(source.CanSeek)count=(int)Math.Min(count,source.Length-source.Position);
            var b=new byte[count];int offset=0;
            while(offset<count) {
                ct.ThrowIfCancellationRequested();
                int n=source.Read(b,offset,Math.Min(65536,count-offset));
                if(n==0)break;
                offset+=n;
            }
            if(offset<count)Array.Resize(ref b,offset);
            return b;
        }
        public static Preview Read(string path,CancellationToken ct,bool small=false) {
            ct.ThrowIfCancellationRequested();
            if(!Path.IsPathRooted(path)||path.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType==DriveType.Network)
                throw new IOException("仅支持预览本地资产。");
            var f=new FileInfo(path);
            if(!f.Exists)throw new IOException("文件已移动、不可访问或路径过长，请按 F5 更新。");
            if((f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new IOException("不读取离线占位文件或链接。");
            var p=new Preview();
            var ext=f.Extension.ToLowerInvariant().TrimStart('.');
            var group=Assets.Group(f.Name);
            if(group==1 || ext=="blend")return Plugins.Decode(path,ext=="blend",ct);
            else if(group==2) {
                bool native=" png jpg jpeg bmp tif tiff gif ico ".Contains(" "+ext+" ");
                if(native) {
                    try {using(var source=Open(path))p.Decode(source,ct,small);}
                    catch(Exception ex) when(ex is NotSupportedException || ex is FileFormatException || ex is ArgumentException){p.Image=null;}
                }
                if(p.Image==null) {
                    p.DecodeBytes(MediaTools.Frame(path,false,ct,0,small),ct);
                    p.Codec="FFmpeg";
                }
                p.Info=p.Width+" × "+p.Height+" px";
            }else if(group==3) {
                p.Mesh=ModelReader.Load(path,ext,ct);
                p.Info=p.Mesh.Positions.Count.ToString("N0")+" 顶点    "+(p.Mesh.TriangleIndices.Count/3).ToString("N0")+" 三角面";
                p.Hint="静态几何  ·  拖动旋转，滚轮缩放";
            }else if(group==4||group==5) {
                p.Media=MediaInfo.Read(path,group==5,ct);
                p.Info=p.Media.Description;
                p.Hint="空格播放或暂停  ·  拖动进度条定位  ·  双击切换全屏";
                if(p.Media.Video)try {p.DecodeBytes(MediaTools.Frame(path,true,ct),ct);}
                    catch(Exception e) when(!(e is OperationCanceledException)){}
            }else if(group==6||group==7||group==8) {
                using(var s=Open(path)) {
                    var prefix=Prefix(s,512,ct);
                    bool unicode=prefix.Length>1 && ((prefix[0]==255&&prefix[1]==254)||(prefix[0]==254&&prefix[1]==255));
                    if(!unicode&&prefix.Contains((byte)0))throw new IOException("二进制资产没有可读的文本预览。");
                    s.Position=0;
                    var contents=new StringBuilder();
                    using(var reader=new StreamReader(s,Encoding.UTF8,true)){
                        char[] data=new char[32768];int n;
                        while((n=reader.Read(data,0,data.Length))!=0){ct.ThrowIfCancellationRequested();contents.Append(data,0,n);}
                    }
                    p.Text=contents.ToString();
                    if(ext=="unity"||ext=="prefab"||ext=="mat")p.Summary=UnitySummary.Make(p.Text,ext,ct);
                    p.Info=(group==6?"着色器源码":p.Summary!=null?"Unity 文本资产":"文本预览")+"  ·  "+p.Text.Length.ToString("N0")+" 字符";
                    p.Hint="只读  ·  不执行代码";
                }
            }else throw new IOException("当前格式不支持预览。");
            return p;
        }
        void DecodeBytes(byte[] bytes,CancellationToken ct) {using(var s=new MemoryStream(bytes))Decode(s,ct);}
        void Decode(Stream s,CancellationToken ct,bool small=false) {
            var frame=BitmapDecoder.Create(s,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
            Width=frame.PixelWidth;Height=frame.PixelHeight;
            if(Width<1||Height<1)throw new IOException("无效图像尺寸。");
            ct.ThrowIfCancellationRequested();
            s.Position=0;
            var image=new BitmapImage();image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            if(small && Math.Max(Width,Height)>96){
                if(Width>Height)image.DecodePixelWidth=96;else image.DecodePixelHeight=96;
            }
            image.StreamSource=s;image.EndInit();image.Freeze();Image=image;
        }
        public static BitmapSource Channel(BitmapSource source,int channel,CancellationToken ct) {
            if(channel<0)return source;
            var c=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            int w=c.PixelWidth,h=c.PixelHeight;
            var bytes=new byte[checked(w*h*4)];c.CopyPixels(bytes,w*4,0);
            for(int i=0;i<bytes.Length;i+=4) {
                if((i&262143)==0)ct.ThrowIfCancellationRequested();
                if(channel<4)bytes[i]=bytes[i+1]=bytes[i+2]=bytes[i+channel];
                bytes[i+3]=255;
            }
            var result=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);result.Freeze();return result;
        }

    }
}
