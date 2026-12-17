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
    // Only a selected item is read. Never execute scripts, mount packages or load editor plug-ins.
    internal sealed class Preview {
        public BitmapSource Image;
        public MeshGeometry3D Mesh;
        public byte[] Wave;
        public string Text,Summary,Info="",Hint="",Codec="";
        public bool Video;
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
        public static Preview Read(string path,CancellationToken ct) {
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
            if(group==1)p.Unreal(path,ct);
            else if(group==2) {
                bool native=" png jpg jpeg bmp tif tiff gif ico ".Contains(" "+ext+" ");
                if(native) {
                    try {using(var source=Open(path))p.Decode(source,ct);}
                    catch(Exception ex) when(ex is NotSupportedException || ex is FileFormatException || ex is ArgumentException){p.Image=null;}
                }
                if(p.Image==null) {
                    if(f.Length>512L*1024*1024)throw new IOException("此贴图超过 512 MB 解码上限。");
                    p.DecodeBytes(MediaTools.Frame(path,false,ct),ct);
                    p.Codec="FFmpeg";
                }
                p.Info=p.Width+" × "+p.Height+" px"+(p.Codec!=""?"  ·  预览尺寸":"");
            }else if(group==3) {
                if(ext=="blend")p.Blend(path,ct);
                else {
                    p.Mesh=ModelReader.Load(path,ext,ct);
                    p.Info=p.Mesh.Positions.Count.ToString("N0")+" 顶点    "+(p.Mesh.TriangleIndices.Count/3).ToString("N0")+" 三角面";
                    p.Hint="静态几何  ·  拖动旋转，滚轮缩放";
                }
            }else if(group==4) {
                if(MediaTools.Available) {
                    p.Wave=MediaTools.Audio(path,ct);
                    p.Info="试听  "+((p.Wave.Length-44)/44100d).ToString("0.0")+" 秒  ·  单声道";
                    p.Hint="波形与试听最多取前 30 秒";
                }else {p.Video=true;p.Info="系统音频播放器";}
            }else if(group==5) {
                p.Video=true;p.Info="视频预览";
                if(MediaTools.Available)try {
                    p.DecodeBytes(MediaTools.Frame(path,true,ct),ct);
                    p.Hint="首帧  ·  播放取决于 Windows 解码器";
                }catch(Exception ex) when(!(ex is OperationCanceledException)) {}
            }else if(group==6||group==7||group==8) {
                using(var s=Open(path)) {
                    var bytes=Prefix(s,196608,ct);
                    bool unicode=bytes.Length>1 && ((bytes[0]==255&&bytes[1]==254)||(bytes[0]==254&&bytes[1]==255));
                    if(!unicode&&bytes.Take(512).Any(b=>b==0))throw new IOException("二进制资产没有可读的文本预览。");
                    using(var reader=new StreamReader(new MemoryStream(bytes),Encoding.UTF8,true))p.Text=reader.ReadToEnd();
                    if(p.Text.Length>96000)p.Text=p.Text.Substring(0,96000);
                    if(ext=="unity"||ext=="prefab"||ext=="mat")p.Summary=UnitySummary.Make(p.Text,ext);
                    p.Info=(group==6?"着色器源码":p.Summary!=null?"Unity 文本资产":"文本预览")+"  ·  "+p.Text.Length.ToString("N0")+" 字符";
                    p.Hint=s.Length>bytes.Length || p.Text.Length==96000?"仅显示文件开头":"只读  ·  不执行代码";
                }
            }else throw new IOException("当前格式不支持预览。");
            return p;
        }
        void DecodeBytes(byte[] bytes,CancellationToken ct) {using(var s=new MemoryStream(bytes))Decode(s,ct);}
        void Decode(Stream s,CancellationToken ct) {
            var frame=BitmapDecoder.Create(s,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
            Width=frame.PixelWidth;Height=frame.PixelHeight;
            if(Width<1||Height<1||(long)Width*Height>110000000)throw new IOException("图像分辨率超过预览上限。");
            ct.ThrowIfCancellationRequested();
            s.Position=0;
            var image=new BitmapImage();image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            if(Math.Max(Width,Height)>2048){
                if(Width>Height)image.DecodePixelWidth=2048;else image.DecodePixelHeight=2048;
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
        static int Int(byte[] b,int p)=>BitConverter.ToInt32(b,p);
        static string UEString(byte[] bytes,ref int pos) {
            if(pos<0||pos+4>bytes.Length)return null;
            int len=Int(bytes,pos);pos+=4;
            if(len< -1024||len==0||len>1024)return null;
            int n=len<0?-2*len:len;
            if(pos+n>bytes.Length||bytes[pos+n-1]!=0)return null;
            string text=(len<0?Encoding.Unicode:Encoding.UTF8).GetString(bytes,pos,n).TrimEnd('\0');
            pos+=n;return text;
        }
        // Package versions move the summary fields. Validate candidates as thumbnail table
        // records instead of assuming a fixed UE version or displaying arbitrary binary payloads.
        void Unreal(string file,CancellationToken ct) {
            byte[] b;
            using(var s=Open(file))b=Prefix(s,8388608,ct);
            if(b.Length<32 || Int(b,0)!=unchecked((int)0x9E2A83C1))throw new IOException("未识别为普通 Unreal 包，可能已烘焙或拆分。");
            string kind=file.EndsWith(".umap",StringComparison.OrdinalIgnoreCase)?"World":"Unreal 资产";
            int offset=-1;
            for(int i=24;i<Math.Min(65536,b.Length-4);i++) {
                int p=Int(b,i);
                if(p<i+4 || p>b.Length-20)continue;
                int count=Int(b,p);if(count<=0||count>1024)continue;
                p+=4;
                var type=UEString(b,ref p);
                if(string.IsNullOrEmpty(type)||type.Length>96||type.Any(c=>!char.IsLetterOrDigit(c)&&c!='_'&&c!='/'&&c!='.'))continue;
                var name=UEString(b,ref p);if(string.IsNullOrEmpty(name)||p>b.Length-4)continue;
                int pointer=Int(b,p);
                if(pointer<24||pointer>b.Length-12||pointer>=p)continue;
                kind=type.Split('.').Last();offset=pointer;break;
            }
            bool Thumb(int p) {
                if(p<0||p>b.Length-20)return false;
                int width=Int(b,p),height=Int(b,p+4),size=Int(b,p+8);
                if(width<1||width>4096||height==0||height< -4096||height>4096||size<20||size>b.Length-p-12)return false;
                int start=p+12;
                if(!(b[start]==137&&b[start+1]==80&&b[start+2]==78&&b[start+3]==71) &&
                   !(b[start]==255&&b[start+1]==216&&b[start+2]==255))return false;
                try{
                    using(var data=new MemoryStream(b,start,size,false))Decode(data,ct);
                    if(Width==width&&Height==Math.Abs(height))return true;
                    Image=null;
                }catch(Exception ex) when(!(ex is OperationCanceledException)){Image=null;}
                return false;
            }
            if(!Thumb(offset)) {
                for(int i=12;i<b.Length-16;i++){
                    if((i&65535)==0)ct.ThrowIfCancellationRequested();
                    if((b[i]==137&&b[i+1]==80||b[i]==255&&b[i+1]==216)&&Thumb(i-12))break;
                }
            }
            if(kind=="Unreal 资产") {
                string names=Encoding.ASCII.GetString(b,0,Math.Min(b.Length,262144));
                foreach(var t in new[]{"MaterialInstanceConstant","AnimBlueprint","WidgetBlueprint","Blueprint","SkeletalMesh","StaticMesh","Texture2D","Material","SoundWave","NiagaraSystem","AnimSequence","DataTable"})
                    if(names.Contains("\0"+t+"\0")){kind=t+"（推测）";break;}
            }
            Info=kind+(Image!=null?"  ·  "+Width+" × "+Height:"");
            Hint=Image!=null?"Unreal 编辑器内嵌缩略图":"未找到可用缩略图  ·  未启动编辑器";
            var paths=new List<string>();
            for(int i=4;i<Math.Min(1048576,b.Length)-8 && paths.Count<48;i++) {
                if(b[i]!=47) continue;
                int pos=i-4;
                string value=UEString(b,ref pos);
                if(value==null||value.Length>240||value.Any(c=>char.IsControl(c)))continue;
                if(value.StartsWith("/Game/")||value.StartsWith("/Engine/")||value.StartsWith("/Script/"))
                    if(!paths.Contains(value))paths.Add(value);
            }
            Text=kind+"\n\n"+(paths.Count==0?"当前包没有提取到可识别的路径片段。":"包内路径片段（非完整依赖表）\n\n"+string.Join("\n",paths));
        }
        void Blend(string file,CancellationToken ct) {
            byte[] b;
            using(var s=Open(file)) {
                if(s.ReadByte()==31) {s.Position=0;using(var gz=new GZipStream(s,CompressionMode.Decompress))b=Prefix(gz,4194304,ct);}
                else {s.Position=0;b=Prefix(s,4194304,ct);}
            }
            if(b.Length>=4&&Int(b,0)==unchecked((int)0xFD2FB528))b=Zstd.Header(b);
            if(b.Length<40||Encoding.ASCII.GetString(b,0,7)!="BLENDER")throw new IOException("无法提取此版本或压缩格式的 Blender 缩略图。");
            for(int j=12;j<Math.Min(65536,b.Length-40);j++){
                if(Int(b,j)!=0x54534554)continue;
                foreach(int step in new[]{24,20,32}) {
                    int p=j+step,w=Int(b,p),h=Int(b,p+4);
                    if(w<=0||h<=0||w>1024||h>1024||p+8+4*w*h>b.Length)continue;
                    var a=new byte[4*w*h];
                    for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
                        int i=(y*w+x)*4,k=p+8+((h-1-y)*w+x)*4;
                        a[i]=b[k+2];a[i+1]=b[k+1];a[i+2]=b[k];a[i+3]=b[k+3];
                    }
                    Image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,a,w*4);Image.Freeze();
                    Width=w;Height=h;Info="Blender  ·  "+w+" × "+h;Hint="文件内嵌缩略图";return;
                }
            }
            throw new IOException("此 Blender 文件没有可读的内嵌缩略图。");
        }
    }
    // Optional Zstandard decoder from a system installation. Never probe the asset's directory.
    internal static class Zstd {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryExW(string name,IntPtr file,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)] static extern IntPtr GetProcAddress(IntPtr dll,string name);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr dll);
        [StructLayout(LayoutKind.Sequential)] struct Block {public IntPtr data; public ulong size,pos;}
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ulong Control(IntPtr s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ulong Read(IntPtr s,ref Block dest,ref Block src);
        public static unsafe byte[] Header(byte[] input) {
            string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Git\mingw64\bin\libzstd.dll");
            IntPtr dll=LoadLibraryExW(file,IntPtr.Zero,0x900);
            if(dll==IntPtr.Zero)throw new IOException("压缩的 Blender 缩略图需要标准路径安装的 Git for Windows 中的 Zstandard 库。");
            try {
                T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(GetProcAddress(dll,"ZSTD_"+name));
                var init=Fn<Control>("initDStream");var release=Fn<Control>("freeDStream");var read=Fn<Read>("decompressStream");
                var stream=Fn<Create>("createDStream")();if(stream==IntPtr.Zero)throw new IOException("无法创建解压缩器。");
                try {
                    var result=new byte[4194304];init(stream);
                    fixed(byte* src=input,dst=result) {
                        var a=new Block{data=(IntPtr)src,size=(ulong)input.Length};var b=new Block{data=(IntPtr)dst,size=(ulong)result.Length};
                        while(a.pos<a.size&&b.pos<b.size){
                            var prev=a.pos+b.pos;
                            if(read(stream,ref b,ref a)>int.MaxValue||prev==a.pos+b.pos)break;
                        }
                        return result;
                    }
                }finally{release(stream);}
            }finally{FreeLibrary(dll);}
        }
    }
    internal static class MediaTools {
        static readonly string Exe=Locate();
        public static bool Available=>Exe!=null;
        static string Locate() {
            foreach(string part in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')) {
                try {
                    string dir=part.Trim().Trim('"');
                    if(dir.Length<3||dir[1]!=':'||dir[2]!='\\')continue;
                    string f=Path.Combine(dir,"ffmpeg.exe");
                    if(File.Exists(f))return f;
                }catch(ArgumentException){}
            }
            return null;
        }
        static byte[] Run(string path,string before,string after,int limit,CancellationToken ct) {
            if(Exe==null)throw new IOException("此格式需要 FFmpeg。请将 ffmpeg.exe 所在目录加入 PATH 后重新启动。");
            ct.ThrowIfCancellationRequested();
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
            using(var proc=new Process()) {
                timeout.CancelAfter(15000);
                proc.StartInfo=new ProcessStartInfo(Exe,"-nostdin -v error -hide_banner -max_alloc 536870912 -threads 2 -protocol_whitelist file,pipe "+
                    before+" -i \""+path+"\" -map_metadata -1 -threads 2 "+after+" pipe:1") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    WorkingDirectory=Path.GetDirectoryName(Exe)
                };
                proc.Start();proc.BeginErrorReadLine();
                Action kill=()=>{try{if(!proc.HasExited)proc.Kill();}catch{}};
                try {
                    using(timeout.Token.Register(kill))
                    using(var buffer=new MemoryStream()) {
                        var bytes=new byte[65536];int n;
                        while((n=proc.StandardOutput.BaseStream.Read(bytes,0,bytes.Length))>0) {
                            if(buffer.Length+n>limit)throw new IOException("解码结果过大。");
                            buffer.Write(bytes,0,n);
                        }
                        proc.WaitForExit();
                        ct.ThrowIfCancellationRequested();
                        if(timeout.IsCancellationRequested)throw new IOException("预览超时。");
                        if(proc.ExitCode!=0||buffer.Length==0)throw new IOException("无法解码该文件，格式可能不受支持。");
                        return buffer.ToArray();
                    }
                }finally{kill();}
            }
        }
        public static byte[] Frame(string path,bool video,CancellationToken ct) {
            return Run(path,video?"-format_whitelist mov,matroska,avi,asf,webm,mp4,m4a,3gp,3g2,mj2":"-f image2 -pattern_type none",
                "-an -sn -frames:v 1 -vf \"scale='min(2048,iw)':'min(2048,ih)':force_original_aspect_ratio=decrease\" -f image2pipe -vcodec png",24000000,ct);
        }
        public static byte[] Audio(string path,CancellationToken ct) {
            var pcm=Run(path,"-format_whitelist mp3,wav,ogg,flac,aac,mov,mp4,m4a,3gp,3g2,mj2,asf,aiff","-t 30 -vn -sn -ac 1 -ar 22050 -f s16le",1400000,ct);
            using(var s=new MemoryStream())
            using(var w=new BinaryWriter(s)) {
                w.Write(0x46464952);w.Write(36+pcm.Length);w.Write(0x45564157);w.Write(0x20746D66);
                w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(22050);w.Write(44100);
                w.Write((short)2);w.Write((short)16);w.Write(0x61746164);w.Write(pcm.Length);w.Write(pcm);
                return s.ToArray();
            }
        }
    }
}
