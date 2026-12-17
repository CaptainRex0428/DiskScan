using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;

namespace DiskScan {
    class Check {
        static void Test(string root,bool cache,bool load) {
            var watch=Stopwatch.StartNew();
            var tok=CancellationToken.None;
            Index v;
            if(load)v=Cache.Load(root,tok);
            else {
                v=new Index(root);
                var job=new Scanner(v,tok);
                job.Run();
            }
            Console.WriteLine($"{root} {watch.Elapsed.TotalSeconds:F2}s, {v.Files:N0} files {v.Folders:N0} dirs logical {v.Item(0).Bytes:N0} disk {v.Item(0).Disk:N0} skip {v.Errors} links {v.Links} repeats {v.Repeats} estimates {v.Estimates}");
            if(v.Item(0).End!=v.Count || v.Files+v.Folders+1!=v.Count || v.KindDisk.Sum()!=v.Item(0).Disk || v.KindBytes.Sum()!=v.Item(0).Bytes)throw new Exception("Invalid total");
            for(int i=0;i<v.Count;i++) {
                ref Entry e=ref v.Item(i);
                if(!e.Folder)continue;
                long bytes=0,disk=0;
                for(int j=i+1;j<e.End;) {
                    ref Entry c=ref v.Item(j);
                    if(c.Parent!=i)throw new Exception("Invalid parent");
                    bytes+=c.Bytes;disk+=c.Disk;
                    j=c.Folder?c.End:j+1;
                }
                if(e.Bytes!=bytes || e.Disk!=disk)throw new Exception("Incorrect size");
            }
            if(cache) {
                Cache.Save(v,tok);
                Console.WriteLine($"{root} verified & saved in {watch.Elapsed.TotalSeconds:F2}s");
            }
        }
        static void Main(string[] args) {
            Parallel.ForEach(args.Skip(1),r=>Test(Path.GetFullPath(r),args[0]=="save",args[0]=="load"));
        }
    }
}

