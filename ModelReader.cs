using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.IO.Compression;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace DiskScan {
    internal sealed class ModelReader {
        readonly CancellationToken token;
        readonly Point3DCollection points=new Point3DCollection();
        readonly Int32Collection tris=new Int32Collection();
        ModelReader(CancellationToken ct){token=ct;}
        static void Require(bool ok,string msg="文件不是支持的静态三角网格，或数据不完整。") {if(!ok)throw new InvalidDataException(msg);}
        void Vertex(double x,double y,double z) {
            Require(!double.IsInfinity(x)&&!double.IsInfinity(y)&&!double.IsInfinity(z)&&!double.IsNaN(x+y+z));

            if((points.Count&8191)==0)token.ThrowIfCancellationRequested();
            points.Add(new Point3D(x,y,z));
        }
        void Tri(int i,int j,int k) {
            if((tris.Count&8191)==0)token.ThrowIfCancellationRequested();

            Require((uint)i<points.Count && (uint)j<points.Count && (uint)k<points.Count);
            tris.Add(i);tris.Add(j);tris.Add(k);
        }
        public static MeshGeometry3D Load(string path,string ext,CancellationToken token) {
            var reader=new ModelReader(token);
            using(var fs=Preview.Open(path)) {

                switch(ext){
                    case "mesh":reader.Scene(fs);break;
                    case "obj":reader.Obj(fs);break;
                    case "stl":reader.Stl(fs);break;
                    case "fbx":reader.Fbx(fs);break;
                    case "gltf":case "glb":reader.Gltf(fs,path,ext=="glb");break;
                }
            }
            Require(reader.tris.Count>0&&reader.points.Count>0,"未找到三角面。当前只预览静态网格。");
            var geo=new MeshGeometry3D{Positions=reader.points,TriangleIndices=reader.tris};
            geo.Freeze();return geo;
        }
        void Scene(Stream s) {
            using(var r=new BinaryReader(s)) {
                Require(r.ReadUInt32()==0x31475344);
                while(s.Position<s.Length) {
                    int vertices=r.ReadInt32(),faces=r.ReadInt32(),offset=points.Count;
                    Require(vertices>0&&faces>0&&((long)vertices+faces)*12<=s.Length-s.Position);
                    for(int j=0;j<vertices;j++) {
                        double x=r.ReadSingle(),y=r.ReadSingle(),z=r.ReadSingle();
                        Vertex(x,z,-y);
                    }
                    for(int j=0;j<faces;j++) {
                        int i0=r.ReadInt32(),i1=r.ReadInt32(),i2=r.ReadInt32();
                        Require((uint)i0<vertices&&(uint)i1<vertices&&(uint)i2<vertices);
                        Tri(offset+i0,offset+i1,offset+i2);
                    }
                }
            }
        }
        static double Number(string s)=>double.Parse(s,NumberStyles.Float,CultureInfo.InvariantCulture);
        void Obj(Stream s) {
            var prefix=Preview.Prefix(s,2048,token);
            Require(!prefix.Contains((byte)0),"此 OBJ 是二进制文件，可能为编译产物。");
            s.Position=0;
            using(var reader=new StreamReader(s)){
                string line;int lines=0;
                while((line=reader.ReadLine())!=null) {
                    if((lines++&4095)==0)token.ThrowIfCancellationRequested();
                    line=line.TrimStart();
                    if(line.Length<3 || !char.IsWhiteSpace(line[1]) || (line[0]!='v'&&line[0]!='f'))continue;

                    string[] a=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                    if(a.Length<4)continue;
                    if(line[0]=='v'){Vertex(Number(a[1]),Number(a[2]),Number(a[3]));continue;}
                    int first=0,prev=0;
                    for(int i=1;i<a.Length && !a[i].StartsWith("#");i++) {
                        int index=int.Parse(a[i].Split('/')[0],CultureInfo.InvariantCulture);
                        int p=index<0?points.Count+index:index-1;
                        if(i==1)first=p;else if(i>=3)Tri(first,prev,p);
                        prev=p;
                    }
                }
            }
        }
        void Stl(Stream s) {
            var r=new BinaryReader(s);s.Position=80;
            uint n=r.ReadUInt32();
            if(84L+50L*n==s.Length) {
                for(int i=0;i<n;i++) {
                    s.Position+=12;
                    for(int k=0;k<3;k++) Vertex(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                    Tri(i*3,i*3+1,i*3+2);s.Position+=2;
                }
            }else{
                s.Position=0;
                using(var sr=new StreamReader(s)) {
                    string line;
                    while((line=sr.ReadLine())!=null) {
                        token.ThrowIfCancellationRequested();line=line.Trim();
                        if(!line.StartsWith("vertex ",StringComparison.OrdinalIgnoreCase))continue;
                        var a=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                        Vertex(Number(a[1]),Number(a[2]),Number(a[3]));
                        int k=points.Count;
                        if(k%3==0)Tri(k-3,k-2,k-1);
                    }
                }
            }
        }
        void Fbx(Stream fs) {
            var r=new BinaryReader(fs);
            bool binary=Encoding.ASCII.GetString(r.ReadBytes(18))=="Kaydara FBX Binary";
            if(!binary) {
                fs.Position=0;

                string text=new StreamReader(fs).ReadToEnd();int from=0;
                while((from=text.IndexOf("Vertices:",from,StringComparison.Ordinal))>=0) {
                    string[] Values() {
                        int start=text.IndexOf("a:",from,StringComparison.Ordinal);Require(start>=0);
                        int end=text.IndexOf('}',start);Require(end>start);
                        from=end+1;
                        return text.Substring(start+2,end-start-2).Split(new[]{',',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                    }
                    var a=Values();int asciiStart=points.Count;
                    for(int i=0;i+2<a.Length;i+=3)Vertex(Number(a[i]),Number(a[i+1]),Number(a[i+2]));
                    from=text.IndexOf("PolygonVertexIndex:",from,StringComparison.Ordinal);if(from<0)break;
                    Polygons(Values().Select(v=>int.Parse(v,CultureInfo.InvariantCulture)),asciiStart);
                }
                return;
            }
            fs.Position=23;bool wide=r.ReadUInt32()>=7500;
            long ReadOffset()=>wide?r.ReadInt64():r.ReadUInt32();
            var ancestors=new Stack<Tuple<long,int>>();
            long end=fs.Length;int baseId=-1;
            while(true) {
                if(fs.Position+(wide?25:13)<=end) {
                    token.ThrowIfCancellationRequested();
                    long next=ReadOffset();
                    if(next==0){fs.Position=end;continue;}
                    long properties=ReadOffset(),size=ReadOffset();
                    var name=Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                    Require(next<=end&&next>fs.Position&&size>=0 && size<=next-fs.Position);
                    if(name=="Objects"||name=="Geometry"||name=="Model") {
                        ancestors.Push(Tuple.Create(end,baseId));
                        end=next;baseId=-1;fs.Position+=size;continue;
                    }else if(properties>0 && (name=="Vertices" || name=="PolygonVertexIndex" && baseId>=0)) {
                        char t=(char)r.ReadByte();
                        int count=r.ReadInt32(),packed=r.ReadInt32(),bytes=r.ReadInt32();
                        Require(count>=0 && bytes>=0 && bytes<=next-fs.Position && (packed==0||packed==1));
                        Require(name=="Vertices"?(t=='d'||t=='f')&&count%3==0:t=='i');
                        using(var raw=new MemoryStream(r.ReadBytes(bytes))) {
                            Stream data=raw;
                            if(packed==1) {raw.Position=2;data=new DeflateStream(raw,CompressionMode.Decompress);}
                            using(var ar=new BinaryReader(data)){
                                if(name=="Vertices") {
                                    baseId=points.Count;
                                    double Get()=>t=='d'?ar.ReadDouble():ar.ReadSingle();
                                    for(int i=0;i<count;i+=3)Vertex(Get(),Get(),Get());
                                }else {
                                    IEnumerable<int> Indices() {
                                        for(int i=0;i<count;i++){
                                            if((i&8191)==0)token.ThrowIfCancellationRequested();
                                            yield return ar.ReadInt32();
                                        }
                                    }
                                    Polygons(Indices(),baseId);baseId=-1;
                                }
                            }
                        }
                    }
                    fs.Position=next;
                }else {
                    if(ancestors.Count==0)break;
                    fs.Position=end;
                    var parent=ancestors.Pop();end=parent.Item1;baseId=parent.Item2;
                }
            }
        }
        void Polygons(IEnumerable<int> indices,int start) {
            int n=0,prev=0,first=0;
            foreach(int index in indices) {
                int p=checked(start+(index<0?~index:index));
                if(n==0)first=p;else if(n>=2)Tri(first,prev,p);
                prev=p;n=index<0?0:n+1;
            }
        }
#pragma warning disable CS0649
        [DataContract]sealed class Doc {
            [DataMember]public Mesh[] meshes;
            [DataMember]public View[] bufferViews;
            [DataMember]public Access[] accessors;
            [DataMember]public Buffer[] buffers;
        }
        [DataContract]sealed class Mesh {[DataMember]public Part[] primitives;}
        [DataContract]sealed class Part {[DataMember]public Attr attributes;[DataMember]public int? indices;[DataMember]public int? mode;}
        [DataContract]sealed class Attr {[DataMember]public int? POSITION;}
        [DataContract]sealed class Buffer {[DataMember]public string uri;}
        [DataContract]sealed class Access {
            [DataMember]public int? bufferView;
            [DataMember]public long byteOffset;
            [DataMember]public int count,componentType;
            [DataMember]public string type;
        }
        [DataContract]sealed class View {[DataMember]public int buffer,byteStride;[DataMember]public long byteOffset,byteLength;}
#pragma warning restore CS0649
        void Gltf(Stream stream,string path,bool binary) {
            var r=new BinaryReader(stream);
            Stream data=stream;
            long start=0,length=0;
            var serializer=new DataContractJsonSerializer(typeof(Doc),new DataContractJsonSerializerSettings{MaxItemsInObjectGraph=int.MaxValue});
            Doc doc;
            if(binary){
                Require(r.ReadInt32()==0x46546c67 && r.ReadInt32()==2 && r.ReadUInt32()==stream.Length);
                int count=r.ReadInt32();
                Require(count>0&&count<=stream.Length-stream.Position-4&&r.ReadInt32()==0x4e4f534a);
                using(var json=new MemoryStream(Preview.Prefix(stream,count,token)))doc=(Doc)serializer.ReadObject(json);
                length=r.ReadUInt32();
                Require(length>0&&length<=stream.Length-stream.Position-4&&r.ReadInt32()==0x004e4942);
                start=stream.Position;
            }else doc=(Doc)serializer.ReadObject(stream);
            Require(doc.buffers!=null && doc.buffers.Length==1 && doc.meshes!=null,"仅支持单缓冲区的 glTF 静态模型。");
            if(!binary) {
                string uri=doc.buffers[0].uri??"";
                if(uri.StartsWith("data:")&&uri.Contains(";base64,"))data=new MemoryStream(Convert.FromBase64String(uri.Substring(uri.IndexOf(',')+1)));
                else {
                    string file=Uri.UnescapeDataString(uri);
                    Require(file.EndsWith(".bin",StringComparison.OrdinalIgnoreCase)&&file.IndexOfAny(Path.GetInvalidFileNameChars())<0&&Path.GetFileName(file)==file,"外部数据只支持同目录的 .bin 文件。");
                    string full=Path.Combine(Path.GetDirectoryName(path),file);
                    Require((File.GetAttributes(full)&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0);
                    data=Preview.Open(full);
                }
                length=data.Length;
            }
            // Seek to each accessor. A large embedded buffer can consist mostly of texture data.
            using(var reader=new BinaryReader(data)) {
                int OpenAccess(Access a,int componentBytes){
                    Require(a.bufferView.HasValue,"暂不支持稀疏或压缩网格。");
                    View v=doc.bufferViews[a.bufferView.Value];
                    long offset=checked(v.byteOffset+a.byteOffset);
                    int stride=v.byteStride==0?componentBytes:v.byteStride;
                    Require(v.buffer==0&&v.byteOffset>=0&&a.byteOffset>=0&&stride>=componentBytes&&a.count>0&&
                       checked(offset+(a.count-1L)*stride+componentBytes)<=Math.Min(length,checked(v.byteOffset+v.byteLength)));
                    data.Position=checked(start+offset);
                    return stride-componentBytes;
                }
                foreach(var mesh in doc.meshes)foreach(var part in mesh.primitives) {
                    token.ThrowIfCancellationRequested();
                    if((part.mode??4)!=4 || part.attributes?.POSITION==null)continue;
                    int baseId=points.Count;
                    Access pos=doc.accessors[part.attributes.POSITION.Value];
                    Require(pos.componentType==5126&&pos.type=="VEC3");
                    int skip=OpenAccess(pos,12);
                    for(int i=0;i<pos.count;i++) {
                        Vertex(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                        if(skip>0&&i+1<pos.count)data.Position+=skip;
                    }
                    if(!part.indices.HasValue) {
                        for(int i=0;i+2<pos.count;i+=3)Tri(baseId+i,baseId+i+1,baseId+i+2);
                    }else {
                        Access a=doc.accessors[part.indices.Value];
                        int n=a.componentType==5121?1:a.componentType==5123?2:a.componentType==5125?4:0;
                        Require(n>0&&a.type=="SCALAR");
                        int padding=OpenAccess(a,n),left=a.count;
                        int NextIndex(){
                            int i=n==1?reader.ReadByte():n==2?reader.ReadUInt16():reader.ReadInt32();
                            if(padding>0&&--left>0)data.Position+=padding;
                            Require(i>=0&&i<pos.count);return baseId+i;
                        }
                        for(int j=0;j+2<a.count;j+=3)Tri(NextIndex(),NextIndex(),NextIndex());
                    }
                }
            }
        }
    }
}
