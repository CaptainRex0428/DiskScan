using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;

namespace DiskScan {
    internal struct Scope {
        public Index V;
        public int Id,Limit;
        public Scope(Index v,int i=0) { V=v; Id=i; Limit=Math.Min(v.Published,v.Item(i).End); }
    }

    internal struct Hit {
        public readonly Index V;
        public readonly int Id;
        public readonly long Size;
        public Hit(Index v,int i,bool disk) { V=v; Id=i; Size=v.Item(i).Size(disk); }
        public ref Entry E=>ref V.Item(Id);
        public string Full=>V.PathOf(Id);
        public string Location=>V.PathOf(E.Parent);
        public string Date=>E.Modified==0?"—":new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(E.Modified).ToLocalTime().ToString("yyyy-MM-dd  HH:mm");
    }

    internal sealed class Stats {
        public long Total,Files,Folders;
        public readonly long[] Sizes=new long[9];
        public readonly int[] Numbers=new int[9];
        public List<Hit> Top=new List<Hit>();
        public int Children;
        void Rank(Hit h) {
            int j=Top.Count;
            if(j<15 || h.Size>Top[j-1].Size) {
                while(j>0 && h.Size>Top[j-1].Size)j--;
                Top.Insert(j,h);
                if(Top.Count>15)Top.RemoveAt(15);
            }
        }
        public void Include(Hit h) {
            Total+=h.Size;
            if(h.Size>0) {Children++;Rank(h);}
        }
        public void Merge(Stats part) {
            Total+=part.Total;Children+=part.Children;
            foreach(var h in part.Top)Rank(h);
        }
        public static Stats Make(Scope[] scope,bool disk,CancellationToken stop) {
            var s=new Stats();
            foreach(var part in scope) {
                Index v=part.V;
                if(part.Id==0) {
                    s.Files+=v.Files;s.Folders+=v.Folders;
                    for(int k=0;k<9;k++) {s.Sizes[k]+=(disk?v.KindDisk:v.KindBytes)[k];s.Numbers[k]+=v.KindCount[k];}
                }
                for(int i=part.Id+1;i<part.Limit;) {
                    if((i&8191)==0)stop.ThrowIfCancellationRequested();
                    ref Entry e=ref v.Item(i);
                    if(e.Parent==part.Id) {
                        s.Include(new Hit(v,i,disk));
                    }
                    if(part.Id!=0) {
                        if(e.Folder)s.Folders++;
                        else {s.Files++;s.Sizes[e.Kind]+=e.Size(disk);s.Numbers[e.Kind]++;}
                    }
                    i=(part.Id==0 && e.Folder)?e.End:i+1;
                }
            }
            return s;
        }
    }
    internal enum Mode {Both,Files,Folders}
    internal enum Sort {Size,Name,Date}
    internal sealed class Search {
        public Scope[] Parts;
        public Mode Mode;
        public bool AllLevels,Disk,Desc;
        public Sort Sort;
        public int Kind=-1;
        public int Asset=-1;
        public string Extension="";
        public long Min;
        public string Text="";
        public Hit? Anchor;
        public bool Back;
        public const int Limit=500;
        Pattern[] names,paths;
        public bool Recurse=>Asset>=0||AllLevels||Text.Trim().Length>0||Kind>=0||Min>0;
        public bool Filtered=>Mode!=Mode.Both||Text.Trim().Length>0||Kind>=0||Min>0;
        sealed class Pattern {
            readonly string term,upper,lower;
            readonly bool ascii,plain,suffix;
            public Pattern(string value) {
                suffix=value.StartsWith("*",StringComparison.Ordinal) && value.LastIndexOf('*')==0 && value.IndexOf('?')<0;
                term=suffix?value.Substring(1):value;
                ascii=term.All(c=>c<128);
                plain=term.IndexOf('*')<0 && term.IndexOf('?')<0;
                lower=term.ToLowerInvariant();upper=term.ToUpperInvariant();
            }
            public bool Match(string candidate) {
                if(!plain)return Wildcard(candidate,term);
                if(term.Length==0)return true;
                if(!ascii) return suffix?candidate.EndsWith(term,StringComparison.OrdinalIgnoreCase):candidate.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0;
                int end=candidate.Length-term.Length;
                if(end<0)return false;
                char a=lower[0],b=upper[0];
                for(int i=suffix?end:0;i<=end;i++) {
                    char c=candidate[i];
                    if(c!=a && c!=b)continue;
                    int j=1;
                    for(;j<lower.Length;j++) {
                        c=candidate[i+j];
                        if(c!=lower[j] && c!=upper[j])break;
                    }
                    if(j==lower.Length)return true;
                }
                return false;
            }
        }
        static bool Wildcard(string candidate,string term) {
            // Wildcard patterns match the entire name (or entire path for path patterns).
            int i=0,j=0,star=-1,from=0;
            while(i<candidate.Length) {
                if(j<term.Length && term[j]=='*') {star=j++;from=i;}
                else if(j<term.Length && (term[j]=='?' || char.ToUpperInvariant(term[j])==char.ToUpperInvariant(candidate[i]))) {i++;j++;}
                else if(star>=0){j=star+1;i=++from;}
                else return false;
            }
            while(j<term.Length&&term[j]=='*')j++;
            return j==term.Length;
        }
        void Prepare() {
            var words=new List<string>();
            bool quoted=false;
            var part=new StringBuilder();
            foreach(char c in Text.Replace('/','\\')) {
                if(c=='"'){quoted=!quoted;continue;}
                if(!quoted&&char.IsWhiteSpace(c)){
                    if(part.Length>0) {words.Add(part.ToString());part.Clear();}
                }else part.Append(c);
            }
            if(part.Length>0)words.Add(part.ToString());
            names=words.Where(w=>!w.Contains("\\")).Select(w=>new Pattern(w)).ToArray();
            paths=words.Where(w=>w.Contains("\\")).Select(w=>new Pattern(w)).ToArray();
        }
        bool Accept(Index v,int i,ref Entry e) {
            if(Asset>=0 && (e.Folder || e.Asset==0 || (Asset!=0 && Asset!=e.Asset) ||
                (Extension.Length>0 && !e.Name.EndsWith(Extension,StringComparison.OrdinalIgnoreCase))))return false;
            if((Mode==Mode.Folders&&!e.Folder)||(Mode==Mode.Files&&e.Folder))return false;
            if(Kind>=0 && (e.Folder||Kind!=e.Kind))return false;
            if(e.Size(Disk)<Min)return false;
            foreach(var term in names)if(!term.Match(e.Name))return false;
            if(paths.Length>0) {
                string path=v.PathOf(i);
                foreach(var term in paths)if(!term.Match(path))return false;
            }
            return true;
        }
        public int Compare(Hit a,Hit b) {
            int c=Sort==Sort.Name?StringComparer.OrdinalIgnoreCase.Compare(a.E.Name,b.E.Name):
                Sort==Sort.Date?a.E.Modified.CompareTo(b.E.Modified):a.Size.CompareTo(b.Size);
            if(c!=0)return (Desc^Back)?-c:c;
            c=ReferenceEquals(a.V,b.V)?a.Id.CompareTo(b.Id):string.CompareOrdinal(a.V.Root,b.V.Root);
            return Back?-c:c;
        }
        void Each(CancellationToken stop,Action<Hit> fn) {
            Prepare();
            bool all=Recurse;
            foreach(var p in Parts) {
                stop.ThrowIfCancellationRequested();
                Index v=p.V;
                int checks=0;
                for(int i=p.Id+1;i<p.Limit;) {
                    if((++checks&4095)==0)stop.ThrowIfCancellationRequested();
                    ref Entry e=ref v.Item(i);
                    if(Accept(v,i,ref e))fn(new Hit(v,i,Disk));
                    i=(!all&&e.Folder)?e.End:i+1;
                }
            }
        }
        // Maintain the best page in a bounded max heap, including when millions match.
        public Page Run(CancellationToken stop) {
            if(!Recurse||Parts.Sum(p=>(long)p.Limit-p.Id)<240000)return RunCore(stop);
            // Each partition keeps only its best page; the global page is in their union.
            var ranges=new List<Scope>();
            foreach(var p in Parts) {
                // Do not split a matched directory across workers: its children are already in its size.
                if(Filtered && Mode!=Mode.Files) {ranges.Add(p);continue;}
                for(int start=p.Id;start+1<p.Limit;start+=250000)
                    ranges.Add(new Scope{V=p.V,Id=start,Limit=Math.Min(p.Limit,start+250001)});
            }
            var pages=new Page[ranges.Count];
            var options=new ParallelOptions{CancellationToken=stop,MaxDegreeOfParallelism=Math.Min(8,Math.Max(1,Environment.ProcessorCount-1))};
            Parallel.For(0,ranges.Count,options,i=>{
                var part=(Search)MemberwiseClone();
                part.Parts=new[]{ranges[i]};
                pages[i]=part.RunCore(stop);
            });
            var merged=new Page();
            foreach(var p in pages){merged.Total+=p.Total;merged.Rows.AddRange(p.Rows);merged.Map.Merge(p.Map);}
            merged.Rows.Sort(Compare);
            if(merged.Rows.Count>Limit)merged.Rows.RemoveRange(Limit,merged.Rows.Count-Limit);
            if(Back)merged.Rows.Reverse();
            return merged;
        }
        Page RunCore(CancellationToken stop) {
            var page=new Page();
            var a=page.Rows;
            bool chart=Filtered;
            Index covered=null;
            int end=0;
            Each(stop,h=>{
                page.Total++;
                if(chart && (h.V!=covered || h.Id>=end)) {
                    page.Map.Include(h);
                    if(h.E.Folder) {covered=h.V;end=h.E.End;}
                }
                if(Anchor.HasValue && Compare(h,Anchor.Value)<=0)return;
                if(a.Count<Limit) {
                    int child=a.Count;
                    a.Add(h);
                    while(child>0){
                        int p=(child-1)/2;
                        if(Compare(h,a[p])<=0)break;
                        a[child]=a[p];child=p;
                    }
                    a[child]=h;
                }else if(Compare(h,a[0])<0) {
                    int p=0;
                    while(2*p+1<Limit) {
                        int c=2*p+1;
                        if(c+1<Limit && Compare(a[c+1],a[c])>0)c++;
                        if(Compare(h,a[c])>=0)break;
                        a[p]=a[c];p=c;
                    }
                    a[p]=h;
                }
            });
            a.Sort(Compare);
            if(Back)a.Reverse();
            return page;
        }
        static string Csv(string value) {
            string trimmed=value.TrimStart();
            if(trimmed.Length>0 && "=+-@".IndexOf(trimmed[0])>=0)value="'"+value;
            return "\""+value.Replace("\"","\"\"")+"\"";
        }
        public int Export(string file,CancellationToken stop) {
            int count=0;
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var w=new StreamWriter(tmp,false,new UTF8Encoding(true),65536)) {
                    w.WriteLine("名称,类型,完整路径,占用空间(字节),文件大小(字节),修改时间,备注");
                    Each(stop,h=>{
                        ref Entry e=ref h.E;
                        w.WriteLine(Csv(e.Name)+","+(e.Folder?"文件夹":Kinds.Names[e.Kind])+","+Csv(h.Full)+","+e.Disk+","+e.Bytes+","+h.Date+","+
                          ((e.Flags&4)!=0?"读取受限":(e.Flags&1)!=0?"硬链接已计入其他路径":(e.Flags&2)!=0?"空间为估计值":""));
                        count++;
                    });
                }
                stop.ThrowIfCancellationRequested();
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
                return count;
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal sealed class Page {
        public readonly Stats Map=new Stats();
        public readonly List<Hit> Rows=new List<Hit>(Search.Limit);
        public int Total;
    }
}

