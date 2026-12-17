using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;

namespace DiskScan {
    // Text-serialized Unity scenes and prefabs are a series of linked YAML documents.
    internal static class UnitySummary {
        sealed class Record {
            public string Kind="",Id="",Name="",Owner="",Parent="",Script="";
            public readonly List<string> Components=new List<string>();
            public readonly List<Record> Children=new List<Record>();
        }
        static string Field(string s,string token) {
            int a=s.IndexOf(token,StringComparison.Ordinal);
            if(a<0)return "";
            string tail=s.Substring(a+token.Length).TrimStart();
            int n=tail.IndexOfAny(new[]{' ',',','}'});
            return n<0?tail:tail.Substring(0,n);
        }
        public static string Make(string text,string ext,System.Threading.CancellationToken ct) {
            var records=new List<Record>();
            var properties=new List<string>();
            Record obj=null;
            using(var source=new StringReader(text)) {
                string raw;
                while((raw=source.ReadLine())!=null) {
                    ct.ThrowIfCancellationRequested();
                    string line=raw.Trim();
                    if(line.StartsWith("--- !u!")) {
                        obj=new Record{Id=Field(line,"&")};records.Add(obj);
                    }else if(obj!=null) {
                        if(obj.Kind==""&&line.EndsWith(":"))obj.Kind=line.TrimEnd(':');
                        if(line.StartsWith("m_Name:"))obj.Name=line.Substring(7).Trim().Trim('"');
                        if(line.StartsWith("m_GameObject:"))obj.Owner=Field(line,"fileID:");
                        if(line.StartsWith("m_Father:"))obj.Parent=Field(line,"fileID:");
                        if(line.StartsWith("m_Script:"))obj.Script=Field(line,"guid:");
                        if(obj.Kind=="Material" && (line.StartsWith("- _")||line.StartsWith("m_Shader:")||line.StartsWith("m_Texture:")||line.StartsWith("m_CustomRenderQueue:")))
                            properties.Add(line.StartsWith("m_Texture:")?"    "+line:line.TrimStart('-',' '));
                    }
                }
            }
            if(records.Count==0)return null;
            if(ext=="mat") {
                var mat=records.FirstOrDefault(r=>r.Kind=="Material");
                return mat==null?null:"Unity 材质    "+mat.Name+"\n\n"+string.Join("\n",properties);
            }
            var objects=new Dictionary<string,Record>();
            var transforms=new Dictionary<string,Record>();
            foreach(var r in records) {
                if(r.Kind=="GameObject")objects[r.Id]=r;
                else if(r.Kind=="Transform"||r.Kind=="RectTransform")transforms[r.Id]=r;
            }
            foreach(var r in records)if(objects.TryGetValue(r.Owner,out var go)) {
                if(r.Kind=="Transform"||r.Kind=="RectTransform")go.Parent=r.Parent;
                else go.Components.Add(r.Kind+(r.Script.Length>8?" ("+r.Script.Substring(0,8)+")":""));
            }
            var roots=new List<Record>();
            foreach(var go in objects.Values) {
                if(transforms.TryGetValue(go.Parent,out var t)&&objects.TryGetValue(t.Owner,out var parent)&&parent!=go)parent.Children.Add(go);
                else roots.Add(go);
            }
            var sb=new StringBuilder();
            sb.AppendLine((ext=="unity"?"Unity 场景":"Unity 预制体")+"    "+objects.Count+" 个对象");
            sb.AppendLine("已读取的序列化对象与组件\n");
            var seen=new HashSet<Record>();
            var todo=new Stack<Tuple<Record,int>>();
            void Append(Record r,int depth) {
                ct.ThrowIfCancellationRequested();
                if(!seen.Add(r))return;
                string pad=new string(' ',depth*2);
                sb.AppendLine(pad+(r.Children.Count>0?"▾ ":"• ")+(string.IsNullOrEmpty(r.Name)?"#"+r.Id:r.Name));
                if(r.Components.Count>0)sb.AppendLine(pad+"  "+string.Join(" · ",r.Components));
                for(int i=r.Children.Count-1;i>=0;i--)todo.Push(Tuple.Create(r.Children[i],depth+1));
            }
            for(int i=roots.Count-1;i>=0;i--)todo.Push(Tuple.Create(roots[i],0));
            while(todo.Count>0){var pair=todo.Pop();Append(pair.Item1,pair.Item2);}
            if(objects.Count==0)sb.AppendLine(string.Join("\n",records.Select(r=>r.Kind+"  "+r.Name)));
            return sb.ToString();
        }
    }
}
