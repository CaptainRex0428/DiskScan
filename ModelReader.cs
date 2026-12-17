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
        const int VertLimit=1200000, FaceLimit=600000, ByteLimit=192*1024*1024;
        readonly Point3DCollection points=new Point3DCollection();
        readonly Int32Collection tris=new Int32Collection();
        ModelReader(CancellationToken ct){token=ct;}
        static void Require(bool ok,string msg="文件不是支持的静态三角网格，或数据不完整。") {if(!ok)throw new InvalidDataException(msg);}
        void Vertex(double x,double y,double z) {
            Require(Math.Abs(x)<1e18 && Math.Abs(y)<1e18 && Math.Abs(z)<1e18);
            Require(points.Count<VertLimit,"模型超过 120 万个顶点的预览上限。");
            if((points.Count&8191)==0)token.ThrowIfCancellationRequested();
            points.Add(new Point3D(x,y,z));
        }
        void Tri(int i,int j,int k) {
            if((tris.Count&8191)==0)token.ThrowIfCancellationRequested();
            Require(tris.Count<FaceLimit*3,"模型超过 60 万个三角面的预览上限。");
            Require((uint)i<points.Count && (uint)j<points.Count && (uint)k<points.Count);
            tris.Add(i);tris.Add(j);tris.Add(k);
        }
        public static MeshGeometry3D Load(string path,string ext,CancellationToken token) {
            var reader=new ModelReader(token);
            using(var fs=Preview.Open(path)) {
                Require(fs.Length<=ByteLimit,"静态模型预览上限为 192 MB。");
                switch(ext){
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
                    Require(line.Length<=1000000);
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
                Require(fs.Length<48*1024*1024,"ASCII FBX 超过预览大小上限。");
                string text=new StreamReader(fs).ReadToEnd();int from=0;
                while((from=text.IndexOf("Vertices:",from,StringComparison.Ordinal))>=0) {
                    string[] Values() {
                        int start=text.IndexOf("a:",from,StringComparison.Ordinal);Require(start>=0);
                        int end=text.IndexOf('}',start);Require(end>start && end-start<32000000);
                        from=end+1;
                        return text.Substring(start+2,end-start-2).Split(new[]{',',' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                    }
                    var a=Values();int baseId=points.Count;
                    for(int i=0;i+2<a.Length;i+=3)Vertex(Number(a[i]),Number(a[i+1]),Number(a[i+2]));
                    from=text.IndexOf("PolygonVertexIndex:",from,StringComparison.Ordinal);if(from<0)break;
                    Polygons(Values().Select(v=>int.Parse(v,CultureInfo.InvariantCulture)),baseId);
                }
                return;
            }
            fs.Position=23;bool wide=r.ReadUInt32()>=7500;
            long ReadOffset()=>wide?r.ReadInt64():r.ReadUInt32();
            void ReadNodes(long end,int level) {
                int baseId=-1;
                while(fs.Position+(wide?25:13)<=end) {
                    token.ThrowIfCancellationRequested();
                    long next=ReadOffset();if(next==0)break;
                    long properties=ReadOffset(),size=ReadOffset();
                    var name=Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                    Require(next<=end&&next>fs.Position&&size>=0 && size<=next-fs.Position);
                    if(name=="Objects"||name=="Geometry"||name=="Model"&&level<2) {
                        Require(level<8);
                        fs.Position+=size;ReadNodes(next,level+1);
                    }else if(properties>0 && (name=="Vertices" || name=="PolygonVertexIndex" && baseId>=0)) {
                        char t=(char)r.ReadByte();
                        int count=r.ReadInt32(),packed=r.ReadInt32(),bytes=r.ReadInt32();
                        Require(count>=0&&count<=3*VertLimit && bytes>=0 && bytes<=next-fs.Position && bytes<=ByteLimit);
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
                                    var indices=new int[count];
                                    for(int i=0;i<count;i++)indices[i]=ar.ReadInt32();
                                    Polygons(indices,baseId);baseId=-1;
                                }
                            }
                        }
                    }
                    fs.Position=next;
                }
            }
            ReadNodes(fs.Length,0);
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
            [DataMember]public int byteOffset,count,componentType;
            [DataMember]public string type;
        }
        [DataContract]sealed class View {[DataMember]public int buffer,byteOffset,byteStride,byteLength;}
#pragma warning restore CS0649
        void Gltf(Stream stream,string path,bool binary) {
            var r=new BinaryReader(stream);byte[] json,bin=null;
            if(binary){
                Require(r.ReadInt32()==0x46546c67 && r.ReadInt32()==2 && r.ReadUInt32()==stream.Length);
                int count=r.ReadInt32();Require(count>0&&count<16000000&&r.ReadInt32()==0x4e4f534a);
                json=r.ReadBytes(count);
                int len=r.ReadInt32();Require(len>0&&len<=ByteLimit&&r.ReadInt32()==0x004e4942);bin=r.ReadBytes(len);
            }else {
                Require(stream.Length<=64000000);json=r.ReadBytes((int)stream.Length);
            }
            var serializer=new DataContractJsonSerializer(typeof(Doc),new DataContractJsonSerializerSettings{MaxItemsInObjectGraph=100000});
            var doc=(Doc)serializer.ReadObject(new MemoryStream(json));
            Require(doc.buffers!=null && doc.buffers.Length==1 && doc.meshes!=null,"仅支持单缓冲区的 glTF 静态模型。");
            if(bin==null) {
                string uri=doc.buffers[0].uri??"";
                if(uri.StartsWith("data:")&&uri.Contains(";base64,"))bin=Convert.FromBase64String(uri.Substring(uri.IndexOf(',')+1));
                else {
                    string file=Uri.UnescapeDataString(uri);
                    Require(file.EndsWith(".bin",StringComparison.OrdinalIgnoreCase)&&file.IndexOfAny(Path.GetInvalidFileNameChars())<0&&Path.GetFileName(file)==file,"外部数据只支持同目录的 .bin 文件。");
                    string full=Path.Combine(Path.GetDirectoryName(path),file);
                    Require((File.GetAttributes(full)&FileAttributes.ReparsePoint)==0);
                    using(var s=Preview.Open(full)){Require(s.Length<=ByteLimit);bin=Preview.Prefix(s,(int)s.Length,token);}
                }
            }
            int Start(Access a,int componentBytes,out int stride){
                Require(a.bufferView.HasValue,"暂不支持稀疏或压缩网格。");
                View v=doc.bufferViews[a.bufferView.Value];
                int start=checked(v.byteOffset+a.byteOffset);
                stride=v.byteStride==0?componentBytes:v.byteStride;
                Require(v.buffer==0&&v.byteOffset>=0&&a.byteOffset>=0&&stride>=componentBytes&&a.count>0&&
                   (long)start+(a.count-1L)*stride+componentBytes<=Math.Min(bin.Length,(long)v.byteOffset+v.byteLength));
                return start;
            }
            foreach(var mesh in doc.meshes)foreach(var part in mesh.primitives) {
                if((part.mode??4)!=4 || part.attributes?.POSITION==null)continue;
                int start=points.Count;
                Access pos=doc.accessors[part.attributes.POSITION.Value];
                Require(pos.componentType==5126&&pos.type=="VEC3");
                int off=Start(pos,12,out int step);
                for(int i=0;i<pos.count;i++,off+=step)
                    Vertex(BitConverter.ToSingle(bin,off),BitConverter.ToSingle(bin,off+4),BitConverter.ToSingle(bin,off+8));
                if(!part.indices.HasValue) {
                    for(int i=0;i+2<pos.count;i+=3)Tri(start+i,start+i+1,start+i+2);
                }else {
                    Access a=doc.accessors[part.indices.Value];
                    int n=a.componentType==5121?1:a.componentType==5123?2:a.componentType==5125?4:0;
                    Require(n>0&&a.type=="SCALAR");
                    int at=Start(a,n,out int stride);
                    int NextIndex(){int i=n==1?bin[at]:n==2?BitConverter.ToUInt16(bin,at):BitConverter.ToInt32(bin,at);at+=stride;Require(i>=0&&i<pos.count);return start+i;}
                    for(int j=0;j+2<a.count;j+=3)Tri(NextIndex(),NextIndex(),NextIndex());
                }
            }
        }
    }
}
