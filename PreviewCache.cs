using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace DiskScan {
    // A budget for *retained* data only. Every cache miss can decode at full size.
    internal sealed class PreviewCache {
        const long Budget=384L*1024*1024;
        sealed class Item {
            public string Path,Stamp;
            public Preview Value;
            public long Bytes;
        }
        readonly Dictionary<string,LinkedListNode<Item>> items=new Dictionary<string,LinkedListNode<Item>>(StringComparer.Ordinal);
        readonly LinkedList<Item> recent=new LinkedList<Item>();
        readonly SemaphoreSlim localSlots=new SemaphoreSlim(2);
        long retained;
        int generation;
        public void Clear() {
            lock(items){generation++;items.Clear();recent.Clear();retained=0;}
        }
        static string Stamp(string path) {
            // Always check the live filesystem, even when the scan is an old snapshot.
            if(path.StartsWith(@"\\")||!Path.IsPathRooted(path))return null;
            var stamp=new StringBuilder();
            bool Append(string file) {
                var f=new FileInfo(file);
                if(!f.Exists){stamp.Append("/-");return false;}
                if((f.Attributes&(FileAttributes.Offline|FileAttributes.ReparsePoint))!=0)return false;
                stamp.Append('/').Append(f.Length).Append(':').Append(f.LastWriteTimeUtc.Ticks).Append(':').Append(f.CreationTimeUtc.Ticks);
                return true;
            }
            if(!Append(path))return null;
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext==".gltf")return null; // May refer to an independently editable .bin.
            if(ext==".uasset"||ext==".umap") {
                foreach(string sidecar in new[]{".uexp",".ubulk",".uptnl",".m.ubulk"})
                    if(!Append(Path.ChangeExtension(path,sidecar))&&File.Exists(Path.ChangeExtension(path,sidecar)))return null;
            }
            return stamp.ToString();
        }
        static long Size(Preview p){
            long bytes=16384+2L*(p.Text?.Length??0)+2L*(p.Summary?.Length??0);
            if(p.Image!=null)bytes+=(long)p.Image.PixelWidth*p.Image.PixelHeight*Math.Max(4,(p.Image.Format.BitsPerPixel+7)/8);
            if(p.Mesh!=null)bytes+=48L*p.Mesh.Positions.Count+8L*p.Mesh.TriangleIndices.Count;
            bytes+=48L*(p.TextIndex?.Count??0)+48L*(p.SummaryIndex?.Count??0);
            return bytes;
        }
        void Remove(LinkedListNode<Item> node) {
            retained-=node.Value.Bytes;
            recent.Remove(node);items.Remove(node.Value.Path);
        }
        // Executed off the dispatcher, including the file time checks.
        public async Task<Preview> Read(string path,bool external,bool rapid,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            int version;
            lock(items)version=generation;
            string stamp=Stamp(path);
            lock(items) {
                if(items.TryGetValue(path,out var node)){
                    if(stamp!=null&&stamp==node.Value.Stamp) {
                        recent.Remove(node);recent.AddFirst(node);
                        return node.Value.Value;
                    }
                    Remove(node);
                }
            }
            // Only coalesce an actual burst of selections. A normal click starts immediately.
            if(rapid)await Task.Delay(external?75:38,ct).ConfigureAwait(false);
            if(!external)await localSlots.WaitAsync(ct).ConfigureAwait(false);
            Preview result;
            try{ct.ThrowIfCancellationRequested();result=Preview.Read(path,ct);}
            finally{if(!external)localSlots.Release();}
            try {
                result.TextIndex=SourceRange.Index(result.Text,ct);
                result.SummaryIndex=SourceRange.Index(result.Summary,ct);
                if(stamp==null||ct.IsCancellationRequested||result.Scratch!=null||result.LinkedData)return result;
                long size=Size(result);
                if(size<=Budget&&stamp==Stamp(path)) {
                    lock(items){
                        if(generation!=version||ct.IsCancellationRequested)return result;
                        if(items.TryGetValue(path,out var old))Remove(old);
                        while(retained+size>Budget)Remove(recent.Last);
                        items[path]=recent.AddFirst(new Item{Path=path,Stamp=stamp,Bytes=size,Value=result});
                        retained+=size;
                    }
                }
            }catch(OperationCanceledException){result.Release();throw;}
            catch(IOException){}catch(UnauthorizedAccessException){}
            return result;
        }
    }
}
