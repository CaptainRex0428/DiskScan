using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace DiskScan {
    // A snapshot for the confirmation dialog. Recheck identity and metadata in the Shell callback.
    internal sealed class Target {
        [StructLayout(LayoutKind.Sequential)]
        struct FileState {
            public uint Attr,BornLow,BornHigh,ReadLow,ReadHigh,WriteLow,WriteHigh,Volume,LengthHi,LengthLo,Links,IdHi,IdLo;
            public long Length=>((long)LengthHi<<32)|LengthLo;
            public uint Seconds=>(uint)Math.Max(0,Math.Min(uint.MaxValue,(((long)WriteHigh<<32)|WriteLow)/10000000-11644473600L));
            public bool Same(FileState b)=>Volume==b.Volume && IdHi==b.IdHi && IdLo==b.IdLo &&
                BornLow==b.BornLow && BornHigh==b.BornHigh && WriteLow==b.WriteLow && WriteHigh==b.WriteHigh &&
                Length==b.Length && Attr==b.Attr;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileState data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern uint GetFileAttributesW(string path);
        public readonly Hit Hit;
        public readonly string Full;
        readonly FileState observed;
        public static bool Within(string path,string parent) {
            if(string.IsNullOrEmpty(parent))return false;
            string stem=parent.TrimEnd('\\');
            return path.Equals(stem,StringComparison.OrdinalIgnoreCase)||path.StartsWith(stem+"\\",StringComparison.OrdinalIgnoreCase);
        }
        static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static void CheckPath(string path) {
            if(path.Length<=3 || path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0 || path!=Path.GetFullPath(path))
                throw new IOException("无法安全识别此路径。");
            string root=path.Substring(0,3);
            if(new DriveInfo(root).DriveType!=DriveType.Fixed)
                throw new IOException("只支持将本机固定磁盘上的项目移入回收站。");
            if(Within(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
               Within(path,root+"$Recycle.Bin") || Within(path,root+"System Volume Information") ||
               Within(path,Cache.Base) || Within(path,Cache.Legacy) ||
               Within(Assembly.GetExecutingAssembly().Location,path) ||
               Within(Local,path) || Within(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),path))
                throw new IOException("该位置属于受保护的系统、用户或程序目录，无法在 DiskScan 中删除。");
            foreach(string dir in new[]{"Program Files","Program Files (x86)","ProgramData","Windows","Users","Recovery","Boot","EFI"})
                if(string.Equals(path,root+dir,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("无法删除系统目录。");
            string current=root;
            foreach(string part in path.Substring(3).Split('\\')) {
                if(part.Length==0 || part.EndsWith(".") || part.EndsWith(" ") || part==".." || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new IOException("路径包含 Windows 无法可靠处理的名称。");
                current=Path.Combine(current,part);
                uint attr=GetFileAttributesW(@"\\?\"+current);
                if(attr==uint.MaxValue)throw new IOException("无法访问目标，可能已移动或权限不足。请按 F5 更新索引。");
                if((attr&1024)!=0)throw new IOException("此路径存在链接或重解析点，已取消操作。");
            }
        }
        static FileState Inspect(string path) {
            CheckPath(path);
            using(var h=CreateFileW(@"\\?\"+path,128,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)) {
                if(h.IsInvalid || !GetFileInformationByHandle(h,out FileState state))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if((state.Attr&1024)!=0 || (state.IdHi|state.IdLo)==0)throw new IOException("无法确认项目身份，已停止操作。");
                return state;
            }
        }
        public Target(Hit hit) {
            if(hit.Id<=0 || !hit.V.Done || (hit.E.Flags&4)!=0)throw new IOException("不能删除扫描根目录或读取受限的项目。");
            Hit=hit;Full=hit.Full;
            observed=Inspect(Full);
            if(((observed.Attr&16)!=0)!=hit.E.Folder || (!hit.E.Folder && observed.Length!=hit.E.Bytes) ||
                observed.Seconds!=hit.E.Modified)
                throw new IOException("此项目与扫描时的记录不一致。请按 F5 重新扫描后再选择。");
        }
        public void Verify() {
            if(!observed.Same(Inspect(Full)))throw new IOException("确认期间项目已发生变化，请更新索引后重试。");
        }
    }

    // Only the Windows Recycle Bin path is implemented. There is no filesystem-delete fallback.
    internal static class Recycler {
        [ComImport,Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]class FileOperation {}
        [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation {
            void Advise(IntPtr sink,out uint cookie);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage(IntPtr msg);
            void SetProgressDialog(IntPtr dialog);
            void SetProperties(IntPtr values);
            void SetOwnerWindow(IntPtr owner);
            void ApplyPropertiesToItem(IntPtr item);
            void ApplyPropertiesToItems(IntPtr items);
            void RenameItem(IntPtr item,IntPtr name,IntPtr sink);
            void RenameItems(IntPtr items,IntPtr name);
            void MoveItem(IntPtr item,IntPtr dest,IntPtr name,IntPtr sink);
            void MoveItems(IntPtr items,IntPtr dest);
            void CopyItem(IntPtr item,IntPtr dest,IntPtr name,IntPtr sink);
            void CopyItems(IntPtr items,IntPtr dest);
            void DeleteItem(IntPtr item,[MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
            void DeleteItems(IntPtr items);
            void NewItem(IntPtr dest,uint attr,IntPtr name,IntPtr template,IntPtr sink);
            [PreserveSig]int PerformOperations();
            void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
        static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IntPtr item);
        [DllImport("shell32.dll",ExactSpelling=true,PreserveSig=false)]
        static extern void SHGetIDListFromObject(IntPtr obj,out IntPtr pidl);
        [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,PreserveSig=false)]
        static extern void SHGetNameFromIDList(IntPtr pidl,uint kind,out IntPtr name);
        internal static string ShellPath(IntPtr item) {
            SHGetIDListFromObject(item,out IntPtr pidl);
            try{
                SHGetNameFromIDList(pidl,0x80058000,out IntPtr name);
                try{return Marshal.PtrToStringUni(name);}
                finally{Marshal.FreeCoTaskMem(name);}
            } finally{Marshal.FreeCoTaskMem(pidl);}
        }
        public static Task SendAsync(Target target,IntPtr owner) {
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(()=>{
                try{Send(target,owner);completion.SetResult(true);}
                catch(Exception ex){completion.SetException(ex);}
            });
            worker.SetApartmentState(ApartmentState.STA);worker.Start();
            return completion.Task;
        }
        static void Send(Target target,IntPtr owner) {
            target.Verify();
            Guid iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            var op=(IFileOperation)new FileOperation();
            IntPtr item=IntPtr.Zero;
            try {
                SHCreateItemFromParsingName(target.Full,IntPtr.Zero,ref iid,out item);
                if(ShellPath(item)!=target.Full)throw new IOException("Windows 解析出的路径与所选路径不一致，操作已取消。");
                if(owner!=IntPtr.Zero)op.SetOwnerWindow(owner);
                const uint recycleOnDelete=0x80000,addUndoRecord=0x20000000,allowUndo=0x40,noConnectedElements=0x2000,
                    wantNukeWarning=0x4000,noErrorUi=0x400,earlyFailure=0x100000,silent=4;
                op.SetOperationFlags(recycleOnDelete|addUndoRecord|allowUndo|noConnectedElements|wantNukeWarning|noErrorUi|earlyFailure|silent);
                var sink=new RecycleSink(target);
                op.DeleteItem(item,sink);
                int hr=op.PerformOperations();
                op.GetAnyOperationsAborted(out bool aborted);
                if(sink.Rejected!=null)throw new IOException(sink.Rejected);
                if(sink.Error<0)Marshal.ThrowExceptionForHR(sink.Error);
                if(hr<0)Marshal.ThrowExceptionForHR(hr);
                if(aborted||!sink.Recycled)throw new IOException("Windows 未确认移入回收站，可能已取消或回收站无法接收。请检查原位置。");
            }finally {
                if(item!=IntPtr.Zero)Marshal.Release(item);
                Marshal.FinalReleaseComObject(op);
            }
        }
    }

    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink {
        [PreserveSig]int StartOperations();
        [PreserveSig]int FinishOperations(int hr);
        [PreserveSig]int PreRenameItem(uint f,IntPtr i,IntPtr n);
        [PreserveSig]int PostRenameItem(uint f,IntPtr i,IntPtr n,int hr,IntPtr r);
        [PreserveSig]int PreMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n);
        [PreserveSig]int PostMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r);
        [PreserveSig]int PreCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n);
        [PreserveSig]int PostCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r);
        [PreserveSig]int PreDeleteItem(uint flags,IntPtr item);
        [PreserveSig]int PostDeleteItem(uint flags,IntPtr item,int hr,IntPtr created);
        [PreserveSig]int PreNewItem(uint f,IntPtr d,IntPtr n);
        [PreserveSig]int PostNewItem(uint f,IntPtr d,IntPtr n,IntPtr t,uint a,int hr,IntPtr r);
        [PreserveSig]int UpdateProgress(uint total,uint current);
        [PreserveSig]int ResetTimer();
        [PreserveSig]int PauseTimer();
        [PreserveSig]int ResumeTimer();
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleSink : IProgressSink {
        const int Abort=unchecked((int)0x80004004);
        readonly Target target;
        internal RecycleSink(Target target){this.target=target;}
        internal string Rejected;
        internal bool Recycled;
        internal int Error;
        public int PreDeleteItem(uint flags,IntPtr item) {
            try {
                if((flags&0x80)==0)throw new IOException("此项目无法移入回收站，已阻止永久删除。");
                if(Recycler.ShellPath(item)!=target.Full)throw new IOException("操作路径与选择不一致，已取消。");
                target.Verify();
                return 0;
            }catch(Exception ex){Rejected=ex.Message;return Abort;}
        }
        public int PostDeleteItem(uint flags,IntPtr item,int hr,IntPtr created) {
            Error=hr;
            Recycled=hr>=0&&created!=IntPtr.Zero;
            return 0;
        }
        public int StartOperations()=>0;
        public int FinishOperations(int hr)=>0;
        public int PreRenameItem(uint f,IntPtr i,IntPtr n)=>Abort;
        public int PostRenameItem(uint f,IntPtr i,IntPtr n,int hr,IntPtr r)=>0;
        public int PreMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n)=>Abort;
        public int PostMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r)=>0;
        public int PreCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n)=>Abort;
        public int PostCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r)=>0;
        public int PreNewItem(uint f,IntPtr d,IntPtr n)=>Abort;
        public int PostNewItem(uint f,IntPtr d,IntPtr n,IntPtr t,uint a,int hr,IntPtr r)=>0;
        public int UpdateProgress(uint total,uint current)=>0;
        public int ResetTimer()=>0;
        public int PauseTimer()=>0;
        public int ResumeTimer()=>0;
    }
}
