using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Threading;
using System.Security.Principal;

namespace DiskScan {
    // Extra classification is reconstructed when loading a v1.1 snapshot.
    internal static class Assets {
        public static readonly string[] Labels={"全部资产","Unreal","贴图","模型","音频","视频","着色器","脚本与配置","Unity"};
        public static readonly string[][] Extensions={
            new string[0],
            "uasset umap".Split(' '),
            "png jpg jpeg webp bmp tga dds exr hdr psd tif tiff gif ico".Split(' '),
            "fbx obj glb gltf stl blend".Split(' '),
            "wav mp3 ogg flac aac m4a opus aif aiff wma".Split(' '),
            "mp4 mov m4v avi webm mkv wmv".Split(' '),
            "usf ush hlsl hlsli glsl frag vert geom comp cginc shader shadergraph wgsl compute gdshader".Split(' '),
            "uproject uplugin ini json yaml yml cs cpp h hpp lua py gd godot tscn tres usda xml".Split(' '),
            "unity prefab mat anim controller asset meta asmdef".Split(' ')
        };
        static readonly Dictionary<string,byte> Groups=new Dictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        static Assets(){
            for(byte i=1;i<Extensions.Length;i++)foreach(var ext in Extensions[i])Groups[ext]=i;
        }
        public static byte Group(string name) {
            int p=name.LastIndexOf('.');
            return p>0 && name.Length-p<=12 && Groups.TryGetValue(name.Substring(p+1),out byte group)?group:(byte)0;
        }
    }

    internal static class Kinds {
        public static readonly string[] Names={"视频","图片","音频","文档","压缩包","应用与系统","设计与模型","代码","其他"};
        static readonly Dictionary<string,byte> Map=new Dictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        static Kinds() {
            var types=new[]{
                "mp4 mkv mov avi webm wmv m4v flv mpg mpeg m2ts ts vob 3gp mts mxf rmvb f4v braw r3d",
                "jpg jpeg jfif png bmp gif heic heif avif webp tif tiff dng cr2 nef raw arw ico svg exr hdr tga dds",
                "flac wav mp3 aac ogg m4a opus wma midi mid ape alac aiff ac3 dts",
                "pdf doc docx xls xlsx ppt pptx txt log csv epub rtf md odt ods odp mobi chm wps et xlsm",
                "zip 7z rar tar gz tgz bz2 xz zst iso cab img lz4 tbz2 wim vhd vhdx",
                "dll exe sys msi apk pdb pak lib objcache bin ocx dat cache bak tmp dmp drv jar appx msix bundle so pyd",
                "psd psb ai blend blend1 obj stl step stp dwg dxf skp fbx max gltf glb ztl ma mb uasset umap abc usd usdz mdl zprj fig c4d prproj aep 3dm sbsar",
                "js jsx tsx cpp c h hpp cs py java php html css json yaml yml toml xml vue rs go sql rb kt swift lua sh bat ps1 ipynb"};
            for(byte i=0;i<types.Length;i++) foreach(var t in types[i].Split(' ')) Map[t]=i;
        }
        public static byte Get(string name) {
            int p=name.LastIndexOf('.');
            return p>=0 && name.Length-p<=12 && Map.TryGetValue(name.Substring(p+1),out byte k) ? k:(byte)8;
        }
    }

    internal struct Entry {
        public string Name;
        public long Bytes,Disk;
        public int Parent,End; // the subtree occupies [id, End); zero denotes a file
        public uint Modified;
        public byte Kind,Asset;
        public byte Flags; // bit 0: another hard link, bit 1: estimate, bit 2: inaccessible
        public bool Folder => End!=0;
        public long Size(bool disk)=>disk ? Disk : Bytes;
    }

    internal sealed class Index {
        const int Shift=14, Block=1<<Shift;
        readonly Entry[][] data=new Entry[32768][];
        int count;
        public volatile int Published;
        public readonly string Root;
        public readonly string Drive;
        public int Files,Folders,Errors,Links,Repeats,Estimates;
        public string Current="";
        public DateTime Stamp;
        public volatile bool Done;
        public long[] KindBytes=new long[9],KindDisk=new long[9];
        public int[] KindCount=new int[9];
        public Index(string path) {
            Root=path.EndsWith("\\")?path:path+"\\";
            Drive=Path.GetPathRoot(Root);
            Append(new Entry{Name=Root.TrimEnd('\\'),Parent=-1,End=int.MaxValue});
            Published=1;
        }
        public ref Entry Item(int id) => ref data[id>>Shift][id&(Block-1)];
        public int Append(Entry e) {
            int i=count;
            if((i&(Block-1))==0) data[i>>Shift]=new Entry[Block];
            Item(i)=e;
            count++;
            return i;
        }
        public int Count=>count;
        public string PathOf(int id) {
            if(id==0) return Root;
            var parts=new Stack<string>();
            while(id>0){ref Entry e=ref Item(id); parts.Push(e.Name); id=e.Parent;}
            return Root+string.Join("\\",parts);
        }
        public void FileStat(ref Entry e) {
            Files++; int k=e.Kind;
            KindCount[k]++;KindBytes[k]+=e.Bytes;KindDisk[k]+=e.Disk;
        }
    }

    internal sealed class Scanner {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int info,IntPtr buffer,uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern uint GetFileAttributesW(string path);
        const int Buf=65536;
        readonly Index v;
        readonly CancellationToken stop;
        readonly HashSet<long> ids=new HashSet<long>();
        IntPtr memory;
        public Scanner(Index v,CancellationToken token) {this.v=v;stop=token;}
        static uint Time(long ft) => (uint)Math.Max(0,Math.Min(uint.MaxValue,ft/10000000-11644473600L));
        static string LongPath(string p)=>p.StartsWith(@"\\")?@"\\?\UNC\"+p.Substring(2):@"\\?\"+p;
        // No file content reads. FILE_ID_BOTH_DIR_INFO supplies allocation and file ID in bulk.
        unsafe bool Read(int dir,string path,List<Entry> dirs) {
            string p=LongPath(path);
            uint a=GetFileAttributesW(p);
            if(a==uint.MaxValue || (a&16)==0 || (a&1024)!=0) return false;
            using(var h=CreateFileW(p,1,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)) {
                if(h.IsInvalid) return false;
                bool first=true;
                while(true) {
                    stop.ThrowIfCancellationRequested();
                    if(!GetFileInformationByHandleEx(h,10,memory,Buf)) {
                        int err=Marshal.GetLastWin32Error();
                        if(err==18 || err==2) return true;
                        if(first && (err==1 || err==50 || err==87 || err==124)) return Fallback(dir,path,dirs);
                        return false;
                    }
                    first=false;
                    byte* start=(byte*)memory;
                    byte* b=start;
                    while(true) {
                        int length=*(int*)(b+60);
                        if(length<0 || length>Buf-104 || b+104+length>start+Buf) return false;
                        string name=new string((char*)(b+104),0,length/2);
                        if(name!="." && name!="..") {
                            Add(dir,dirs,name,*(uint*)(b+56),*(long*)(b+40),*(long*)(b+48),*(long*)(b+96),Time(*(long*)(b+24)),false);
                        }
                        uint offset=*(uint*)b;
                        if(offset==0) break;
                        if(offset<104 || b+offset>start+Buf-104) return false;
                        b+=offset;
                    }
                }
            }
        }
        void Add(int dir,List<Entry> dirs,string name,uint attrs,long size,long allocation,long id,uint time,bool estimate) {
            if((attrs&1024)!=0) {v.Links++;return;}
            var e=new Entry{Name=name,Parent=dir,Modified=time};
            if((attrs&16)!=0) {e.End=int.MaxValue; dirs.Add(e); return;}
            e.Bytes=Math.Max(0,size);
            e.Disk=Math.Max(0,allocation);
            if(id!=0 && !ids.Add(id)) {e.Flags|=1; e.Disk=0;v.Repeats++;}
            if(estimate) {e.Flags|=2;v.Estimates++;}
            e.Kind=Kinds.Get(name);e.Asset=Assets.Group(name);
            v.Append(e);
            v.FileStat(ref e);
            ref Entry parent=ref v.Item(dir);
            parent.Bytes+=e.Bytes;parent.Disk+=e.Disk;
        }
        bool Fallback(int dir,string path,List<Entry> dirs) {
            try {
                foreach(var f in new DirectoryInfo(path).EnumerateFileSystemInfos()) {
                    stop.ThrowIfCancellationRequested();
                    long bytes=f is FileInfo fi?fi.Length:0;
                    Add(dir,dirs,f.Name,(uint)f.Attributes,bytes,bytes,0,Time(f.LastWriteTimeUtc.ToFileTimeUtc()),true);
                }
                return true;
            } catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) {return false;}
        }
        struct Work {public int Close; public Entry Dir; public string Path;}
        public void Run() {
            memory=Marshal.AllocHGlobal(Buf);
            try {
                var todo=new Stack<Work>();
                todo.Push(new Work{Path=v.Root,Close=-1});
                var dirs=new List<Entry>();
                while(todo.Count>0) {
                    stop.ThrowIfCancellationRequested();
                    var w=todo.Pop();
                    if(w.Close>=0){v.Item(w.Close).End=v.Count;continue;}
                    int id=w.Dir.Name==null?0:v.Append(w.Dir);
                    if(id!=0)v.Folders++;
                    v.Current=w.Path;
                    dirs.Clear();
                    if(!Read(id,w.Path,dirs)) {
                        v.Errors++;v.Item(id).Flags|=4;
                        if(id==0)throw new IOException("无法读取所选位置，请检查访问权限或磁盘连接。");
                    }
                    // The writer publishes only initialized rows. Propagate direct-file totals once per directory.
                    ref Entry folder=ref v.Item(id);
                    for(int p=folder.Parent;p>=0;p=v.Item(p).Parent) {
                        v.Item(p).Bytes+=folder.Bytes;
                        v.Item(p).Disk+=folder.Disk;
                    }
                    todo.Push(new Work{Close=id});
                    for(int j=dirs.Count-1;j>=0;j--) {
                        string path=(w.Path.EndsWith("\\")?w.Path:w.Path+"\\")+dirs[j].Name;
                        if(string.Equals(path,Cache.Base,StringComparison.OrdinalIgnoreCase)||
                           string.Equals(path,Cache.Legacy,StringComparison.OrdinalIgnoreCase))continue;
                        todo.Push(new Work{Close=-1,Dir=dirs[j],Path=path});
                    }
                    v.Published=v.Count;
                }
                v.Current="";v.Stamp=DateTime.Now;v.Done=true;
            } finally {Marshal.FreeHGlobal(memory);ids.Clear();}
        }
    }

    internal static class Cache {
        public static readonly string Base=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DiskScan","Indexes");
        public static readonly string Legacy=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PanJian","Indexes");
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetVolumeInformationW(string root,IntPtr name,int n,out uint serial,out uint max,out uint flags,IntPtr fs,int fsn);
        static readonly bool Elevated=new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        internal static string Location(string root) {
            if(root.Length!=3 || !GetVolumeInformationW(root,IntPtr.Zero,0,out uint sn,out uint m,out uint f,IntPtr.Zero,0))return null;
            return Path.Combine(Base,root[0]+"-"+sn.ToString("X8")+(Elevated?"-admin":"")+".pji");
        }
        const int Magic=0x504A4903;
        public static void Save(Index v,CancellationToken stop) {
            string file=Location(v.Root);
            if(file==null || !v.Done) return;
            Directory.CreateDirectory(Base);
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,262144))
                using(var w=new BinaryWriter(fs,Encoding.UTF8)) {
                    w.Write(Magic);w.Write(v.Stamp.ToBinary());w.Write(v.Count);
                    w.Write(v.Errors);w.Write(v.Links);w.Write(v.Repeats);w.Write(v.Estimates);
                    for(int i=0;i<v.Count;i++) {
                        if((i&16383)==0)stop.ThrowIfCancellationRequested();
                        ref Entry e=ref v.Item(i);
                        w.Write(e.Name);w.Write(e.Parent);w.Write(e.End);w.Write(e.Bytes);w.Write(e.Disk);
                        w.Write(e.Modified);w.Write(e.Kind);w.Write(e.Flags);
                    }
                    w.Write(Magic);
                }
                stop.ThrowIfCancellationRequested();
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            } finally {if(File.Exists(tmp))File.Delete(tmp);}
        }
        public static Index Load(string root,CancellationToken stop) {
            string file=Location(root);
            if(file==null)return null;
            if(!File.Exists(file)) {
                var old=Path.Combine(Legacy,Path.GetFileName(file));
                if(!File.Exists(old))return null;
                var previous=Read(old,root,stop);
                if(previous!=null) {
                    try {Directory.CreateDirectory(Base);File.Move(old,file);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                }
                return previous;
            }
            return Read(file,root,stop);
        }
        static Index Read(string file,string root,CancellationToken stop) {
            using(var fs=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,262144,FileOptions.SequentialScan))
            using(var r=new BinaryReader(fs,Encoding.UTF8)) {
                if(r.ReadInt32()!=Magic)return null;
                var v=new Index(root){Stamp=DateTime.FromBinary(r.ReadInt64())};
                int count=r.ReadInt32(); if(count<1||count>fs.Length/31)return null;
                v.Errors=r.ReadInt32();v.Links=r.ReadInt32();v.Repeats=r.ReadInt32();v.Estimates=r.ReadInt32();
                var stack=new Stack<int>();
                for(int i=0;i<count;i++) {
                    if((i&16383)==0)stop.ThrowIfCancellationRequested();
                    var e=new Entry{Name=r.ReadString(),Parent=r.ReadInt32(),End=r.ReadInt32(),Bytes=r.ReadInt64(),Disk=r.ReadInt64(),Modified=r.ReadUInt32(),Kind=r.ReadByte(),Flags=r.ReadByte()};
                    while(stack.Count>0 && v.Item(stack.Peek()).End<=i)stack.Pop();
                    if(e.Kind>8 || e.Disk<0 || e.Bytes<0 || e.Name.Length>32767 || e.Parent!=(stack.Count>0?stack.Peek():-1))return null;
                    if(i==0){
                        if(e.Name!=v.Item(0).Name||e.End!=count)return null;
                        v.Item(0)=e;
                    }else{
                        if(e.Parent<0||e.Name==""||e.Name=="."||e.Name==".."||e.Name.IndexOf('\\')>=0||e.Name.IndexOf('/')>=0||e.Name.IndexOf(':')>=0||e.Name.IndexOf('\0')>=0)return null;
                        if(e.Folder && (e.End<=i || e.End>v.Item(e.Parent).End))return null;
                        if(!e.Folder)e.Asset=Assets.Group(e.Name);
                        v.Append(e);
                        if(e.Folder)v.Folders++;else v.FileStat(ref e);
                    }
                    if(e.Folder)stack.Push(i);
                }
                if(r.ReadInt32()!=Magic || fs.Position!=fs.Length)return null;
                v.Published=v.Count; v.Done=true; return v;
            }
        }
    }
}

