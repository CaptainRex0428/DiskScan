using System;
using System.Linq;
using System.Text;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DiskScan {
    internal static class Plugins {
        static readonly string Settings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DiskScan","decoders.txt");
        static readonly string Temp=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"DiskScan-Decoders"));
        public static string Blender="",Unreal="";
        public static bool BlendEnabled=true,UEEnabled=true;
#if TEST
        public static int UnrealStarts,BlenderStarts;
#endif
        public static string FindBlender() {
            var roots=new List<string>();
            string registered=Environment.GetEnvironmentVariable("TOOLS_ROOT");
            if(string.IsNullOrEmpty(registered)) {
                try {
                    string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".turing","bindings.json");
                    if(File.Exists(file)) {
                        var m=System.Text.RegularExpressions.Regex.Match(File.ReadAllText(file),"\"TOOLS_ROOT\"\\s*:\\s*\"([^\"]+)\"");
                        if(m.Success)registered=m.Groups[1].Value.Replace(@"\\",@"\");
                    }
                }catch{}
            }
            if(!string.IsNullOrEmpty(registered))roots.Add(Path.Combine(registered,"blender"));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation"));
            foreach(string root in roots)try{
                if(!Directory.Exists(root))continue;
                foreach(string folder in Directory.GetDirectories(root).OrderByDescending(n=>n)) {
                    var file=Path.Combine(folder,"blender.exe");
                    if(File.Exists(file))return file;
                }
            }catch{}
            return "";
        }
        public static string FindUnreal() {
            var locations=new List<string>();
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Epic Games\Unreal Engine\Builds"))
                    if(key!=null)foreach(string n in key.GetValueNames())locations.Add(key.GetValue(n) as string);
                using(var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\EpicGames\Unreal Engine"))
                    if(key!=null)foreach(string n in key.GetSubKeyNames())using(var part=key.OpenSubKey(n))locations.Add(part?.GetValue("InstalledDirectory") as string);
            }catch{}
            string chosen="";Version best=new Version(0,0);
            foreach(string root in locations)try{
                if(string.IsNullOrEmpty(root))continue;
                string exe=Path.GetFullPath(Path.Combine(root,@"Engine\Binaries\Win64\UnrealEditor-Cmd.exe"));
                if(!File.Exists(exe))continue;
                var f=FileVersionInfo.GetVersionInfo(exe);
                var ver=new Version(f.FileMajorPart,f.FileMinorPart,f.FileBuildPart);
                if(chosen==""||ver>best){chosen=exe;best=ver;}
            }catch{}
            return chosen;
        }
        static Plugins() {
            try{
                var settings=File.ReadAllLines(Settings);
                if(settings.Length>=4) {
                    Blender=settings[0];Unreal=settings[1];BlendEnabled=settings[2]=="1";UEEnabled=settings[3]=="1";
                }
            }catch{}
            if(!File.Exists(Blender))Blender=FindBlender();
            if(!File.Exists(Unreal))Unreal=FindUnreal();
        }
        public static void Save(string blender,string unreal,bool blend,bool ue) {
            Directory.CreateDirectory(Path.GetDirectoryName(Settings));
            File.WriteAllLines(Settings,new[]{blender,unreal,blend?"1":"0",ue?"1":"0"});
            Blender=blender;Unreal=unreal;BlendEnabled=blend;UEEnabled=ue;
            ThreadPool.QueueUserWorkItem(_=>{blenderWorker.Prepare(false);ueWorker.Prepare(false);});
        }
        static string Q(string p)=>"\""+p+"\"";
        static void Script(string name,string output) {
            using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using(var f=new FileStream(Path.Combine(output,name),FileMode.CreateNew,FileAccess.Write))
                resource.CopyTo(f);
        }
        // Each process is private to this DiskScan instance. Only one job can touch
        // a worker at a time, and no wait for it occurs on the WPF dispatcher.
        sealed class Worker {
            readonly bool blend;
            readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
            readonly Timer idle;
            Process process;
            string root,program;
            long lastUse;
            long initialBytes;
            bool retire;
            public Worker(bool isBlender){
                blend=isBlender;
                idle=new Timer(_=>{
                    if(!gate.Wait(0))return;
                    try {
                        if(Stopwatch.GetTimestamp()-lastUse>=90L*Stopwatch.Frequency)Stop();
                    }finally{gate.Release();}
                },null,Timeout.Infinite,Timeout.Infinite);
            }
            void Start(string exe){
                root=Path.Combine(Temp,Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                program=exe;
                Script("Worker.py",root);Script(blend?"Blender.py":"Unreal.py",root);
                string script=Q(Path.Combine(root,"Worker.py"));
                string args;
                if(blend)args="--background --factory-startup --disable-autoexec --python-exit-code 1 --python "+script;
                else {
                    Directory.CreateDirectory(Path.Combine(root,"Content"));
                    var host=Path.Combine(root,"DiskScanHost.uproject");
                    File.WriteAllText(host,"{\"FileVersion\":3,\"Plugins\":[{\"Name\":\"PythonScriptPlugin\",\"Enabled\":true},{\"Name\":\"EditorScriptingUtilities\",\"Enabled\":true}]}");
                    args=Q(host)+" -run=pythonscript -script="+script+
                        " -nullrhi -unattended -nosplash -nop4 -nosound -NoLiveCoding -NoShaderCompile -NoCrashDialog -NoAutoSave -NoAnalytics -NoEpicPortal -stdout";
                }
                process=Process.Start(new ProcessStartInfo(exe,args){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
                    WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardError=true,RedirectStandardOutput=true});
                process.BeginOutputReadLine();process.BeginErrorReadLine();
#if TEST
                if(blend)BlenderStarts++;else UnrealStarts++;
#endif
            }
            void Stop(){
                idle.Change(Timeout.Infinite,Timeout.Infinite);
                if(process!=null){
                    try{if(!process.HasExited)process.Kill();process.WaitForExit();}
                    catch(Exception){}
                    process.Dispose();process=null;
                }
                Clean(root);root=null;retire=false;initialBytes=0;
            }
            public void Close(){
                gate.Wait();
                try{Stop();}finally{gate.Release();}
            }
            void ArmIdle() {
                lastUse=Stopwatch.GetTimestamp();
                idle.Change(91000,Timeout.Infinite);
            }
            public void Prepare(bool start){
                if(!gate.Wait(0))return;
                try{
                    if(shuttingDown)return;
                    string exe=blend?Blender:Unreal;
                    bool enabled=(blend?BlendEnabled:UEEnabled)&&File.Exists(exe);
                    if(process!=null&&(!enabled||process.HasExited||program!=exe||retire))Stop();
                    if(start&&enabled&&process==null)Start(exe);
                    if(process!=null)ArmIdle();
                }catch{Stop();}finally{gate.Release();}
            }
            void WaitFor(string path,CancellationToken ct,bool inFlight=false) {
                while(!File.Exists(path)){
                    // Let near-complete exports finish on a rapid selection change.
                    // The UI never waits for this grace period or displays the old job.
                    if(inFlight&&ct.IsCancellationRequested&&!shuttingDown) {
                        for(int i=0;i<16&&!File.Exists(path)&&!process.HasExited;i++)Thread.Sleep(10);
                        if(File.Exists(path))return;
                    }
                    ct.ThrowIfCancellationRequested();
                    if(process.HasExited)throw new IOException("解码器已退出，请检查文件版本、插件与依赖。退出码 "+process.ExitCode);
                    ct.WaitHandle.WaitOne(12);
                }
            }
            public void Read(string source,string folder,CancellationToken ct){
                gate.Wait(ct);
                bool sent=false;
                string content=null;
                try {
                    ct.ThrowIfCancellationRequested();
                    string exe=blend?Blender:Unreal;
                    if(!(blend?BlendEnabled:UEEnabled)||!File.Exists(exe))throw new IOException(blend?
                        "请在「解码插件」中启用 Blender 并选择 blender.exe。":"请在「解码插件」中启用 Unreal 并选择 UnrealEditor-Cmd.exe。");
                    if(process!=null&&(process.HasExited||program!=exe||retire))Stop();
                    if(process==null)Start(exe);
                    string job=Path.GetFileName(folder);
                    if(blend)File.WriteAllText(Path.Combine(folder,"source.txt"),source);
                    else {
                        content=Path.Combine(root,"Content",job);
                        UseUnreal(source,folder,content,ct);
                    }
                    WaitFor(Path.Combine(root,"ready"),ct);
                    if(initialBytes==0){process.Refresh();initialBytes=process.PrivateMemorySize64;}
                    ct.ThrowIfCancellationRequested();
                    string tmp=Path.Combine(root,"pending.tmp");
                    File.WriteAllText(tmp,job,Encoding.ASCII);
                    File.Move(tmp,Path.Combine(root,"pending"));
                    sent=true;
                    WaitFor(Path.Combine(folder,"complete"),ct,true);
                    sent=false;
                    // Editors can retain imported data across jobs. Restart between jobs
                    // if the resident process grew substantially, never limit a decode.
                    process.Refresh();retire=process.PrivateMemorySize64-initialBytes>1024L*1024*1024;
                    ct.ThrowIfCancellationRequested();
                    if(!File.Exists(Path.Combine(folder,"result.txt"))){
                        string failure=Path.Combine(folder,"failure.txt");
                        throw new IOException(File.Exists(failure)?File.ReadAllText(failure):"解码器未返回可用数据。");
                    }
                }catch {
                    // A cancelled job must not continue writing into an abandoned folder.
                    // If still launching, keep the worker available for the new selection.
                    if(sent||process==null||process.HasExited)Stop();
                    throw;
                }finally{
                    try{
                        if(root!=null&&content!=null&&Directory.Exists(content)) {
                            try{Directory.Delete(content,true);}catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                        if(process!=null)ArmIdle();
                    }finally{gate.Release();}
                }
            }
        }
        static readonly Worker blenderWorker=new Worker(true),ueWorker=new Worker(false);
        static volatile bool shuttingDown;
        public static void Warm(bool blend){(blend?blenderWorker:ueWorker).Prepare(true);}
        public static void Close(){shuttingDown=true;blenderWorker.Close();ueWorker.Close();}
        internal static void Clean(string folder){
            if(string.IsNullOrEmpty(folder))return;
            try {
                string path=Path.GetFullPath(folder);
                if(Path.GetDirectoryName(path)==Temp&&Guid.TryParseExact(Path.GetFileName(path),"N",out _)&&
                   Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)
                    Directory.Delete(path,true);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        static void Copy(string from,string to,CancellationToken ct) {
            if((File.GetAttributes(from)&FileAttributes.ReparsePoint)!=0)throw new IOException("不跟随资产链接。");
            using(var src=Preview.Open(from))
            using(var dst=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] buffer=new byte[1024*1024];int n;
                while((n=src.Read(buffer,0,buffer.Length))>0){ct.ThrowIfCancellationRequested();dst.Write(buffer,0,n);}
            }
        }
        static void UseUnreal(string path,string folder,string content,CancellationToken ct) {
            Directory.CreateDirectory(content);
            string name=Path.GetFileNameWithoutExtension(path);
            if(name.IndexOfAny(new[]{' ','.','\'',';','#','&','!','%','+'})>=0)name="ImportedAsset";
            foreach(string ext in new[]{Path.GetExtension(path),".uexp",".ubulk",".uptnl",".m.ubulk"}) {
                string from=Path.Combine(Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path)+ext);
                if(File.Exists(from))Copy(from,Path.Combine(content,name+ext),ct);
            }
            File.WriteAllText(Path.Combine(folder,"package.txt"),"/Game/"+Path.GetFileName(content)+"/"+name);
        }
        public static Preview Decode(string path,bool blend,CancellationToken ct) {
            var folder=Path.Combine(Temp,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            bool retain=false;
            try {
                (blend?blenderWorker:ueWorker).Read(path,folder,ct);
                ct.ThrowIfCancellationRequested();
                var info=File.ReadAllText(Path.Combine(folder,"result.txt")).Trim();
                string asset=null;
                foreach(var name in new[]{"scene.mesh","decoded.obj","decoded.fbx","decoded.png","decoded.exr","decoded.tga","decoded.bmp","decoded.hdr","decoded.wav"}){
                    string candidate=Path.Combine(folder,name);
                    if(File.Exists(candidate)&&new FileInfo(candidate).Length>0){asset=candidate;break;}
                }
                string props=null;
                foreach(string name in new[]{"object.t3d","properties.txt"}){
                    string prop=Path.Combine(folder,name);
                    if(File.Exists(prop)){props=File.ReadAllText(prop);break;}
                }
                string overview=Path.Combine(folder,"overview.txt");
                string summary=File.Exists(overview)?File.ReadAllText(overview):null;
                var p=new Preview();
                if(asset!=null) {
                    if(asset.EndsWith(".mesh")) {
                        p.Mesh=ModelReader.Load(asset,"mesh",ct);
                        p.Info=p.Mesh.TriangleIndices.Count/3+" 三角面";
                    }else {
                        try {p=Preview.Read(asset,ct);}
                        catch(Exception e) when((props??summary)!=null && !(e is OperationCanceledException)) {
                            p.Hint="几何或图像解析失败，显示对象属性。";
                        }
                    }
                }
                if(p.Mesh!=null)p.Hint="拖动旋转  ·  滚轮缩放  ·  当前静态几何";
                else if(p.Image!=null)p.Hint="由 Unreal 导出的纹理像素  ·  滚轮缩放";
                else if(p.Media==null&&p.Hint=="")p.Hint="Unreal 对象属性  ·  只读";
                p.Text=props??summary;
                if(summary!=null&&props!=null) {
                    if(p.Mesh!=null||p.Image!=null)p.Text=summary+"\r\n\r\n"+props;
                    else p.Summary=summary;
                }
                p.Info=info+(string.IsNullOrEmpty(p.Info)?"":"  ·  "+p.Info);
                p.LinkedData=blend&&File.Exists(Path.Combine(folder,"linked"));
                if(p.Media!=null){p.Scratch=folder;retain=true;}
                return p;
            }finally{if(!retain)Clean(folder);}
        }
    }

    internal sealed partial class Main {
        void PluginSettings() {
            var w=new Window{Title="DiskScan  ·  解码插件",Owner=Window,Width=620,SizeToContent=SizeToContent.Height,
                ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=Brushes.White,FontFamily=Window.FontFamily,FontSize=13};
            var stack=new StackPanel();w.Content=new Border{Padding=new Thickness(24),Background=Brushes.White,Child=stack};
            stack.Children.Add(Ui.T("解码插件",20,Ui.Ink,true));
            var note=new TextBlock{Text="仅预览可信资产。筛选 Unreal 或 .blend 时提前启动解码器，连续浏览时复用，空闲约 90 秒后退出。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Grey,Margin=new Thickness(0,6,0,3)};
            stack.Children.Add(note);
            Button MakeButton(string label,Action action) {
                var b=new Button{Content=label,Padding=new Thickness(12,6,12,6),Margin=new Thickness(7,0,0,0),Style=(Style)Window.FindResource("outline")};
                b.Click+=(s,e)=>action();return b;
            }
            TextBox Add(string label,string exe,string path,bool on,string description,out CheckBox toggle) {
                toggle=new CheckBox{Content=label,IsChecked=on,FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,20,0,8)};
                stack.Children.Add(toggle);
                var line=new DockPanel();
                var text=new TextBox{Text=path,Padding=new Thickness(8,5,8,5),VerticalContentAlignment=VerticalAlignment.Center,BorderBrush=Ui.Brush("#D4DDEB")};
                var pick=MakeButton("选择程序",()=>{
                    var choose=new OpenFileDialog{Title="选择 "+exe,Filter=exe+"|"+exe,CheckFileExists=true};
                    if(choose.ShowDialog(w)==true)text.Text=choose.FileName;
                });
                DockPanel.SetDock(pick,Dock.Right);line.Children.Add(pick);line.Children.Add(text);stack.Children.Add(line);
                stack.Children.Add(new TextBlock{Text=description,TextWrapping=TextWrapping.Wrap,Foreground=Ui.Grey,Margin=new Thickness(0,7,0,0)});
                return text;
            }
            var bPath=Add("Blender  ·  .blend 真实网格","blender.exe",Plugins.Blender,Plugins.BlendEnabled,
                "读取当前帧可见物体、实例与修改器，禁用文件自动脚本。",out var bOn);
            var uPath=Add("Unreal Engine  ·  .uasset / .umap","UnrealEditor-Cmd.exe",Plugins.Unreal,Plugins.UEEnabled,
                "需要引擎的 Python 插件。用临时项目读取资产副本，依赖缺失时部分对象无法载入。",out var uOn);
            var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,24,0,0)};
            row.Children.Add(MakeButton("重新检测",()=>{bPath.Text=Plugins.FindBlender();uPath.Text=Plugins.FindUnreal();}));
            row.Children.Add(MakeButton("取消",()=>w.DialogResult=false));
            var save=MakeButton("保存",()=>{
                try{
                    string b=bPath.Text.Trim().Trim('"'),u=uPath.Text.Trim().Trim('"');
                    bool Valid(string p,string name)=>string.IsNullOrEmpty(p)|| (Path.IsPathRooted(p)&&Path.GetFileName(p).Equals(name,StringComparison.OrdinalIgnoreCase)&&File.Exists(p));
                    if(!Valid(b,"blender.exe")||!Valid(u,"UnrealEditor-Cmd.exe"))throw new IOException("请核对解码程序的绝对路径。");
                    Plugins.Save(b,u,bOn.IsChecked==true,uOn.IsChecked==true);w.DialogResult=true;
                }catch(Exception ex){MessageBox.Show(w,ex.Message,"DiskScan");}
            });
            save.Background=Ui.Blue;save.Foreground=Brushes.White;row.Children.Add(save);stack.Children.Add(row);
            if(w.ShowDialog()==true) {
                previews.Clear();
                if(assetView&&table.SelectedItem!=null)PreviewSelected();
            }
        }
    }
}
