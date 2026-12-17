using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Globalization;

namespace DiskScan {
    internal sealed class MediaInfo {
        public string Path,VideoCodec="",AudioCodec="";
        public double Duration,Fps=25;
        public int Width,Height;
        public bool Video=>Width>0&&Height>0;
        public bool Audio=>AudioCodec!="";
        public string Description=>(Video?Width+" × "+Height+"  ·  "+VideoCodec+"  ·  "+Fps.ToString("0.##")+" fps   ":"")+AudioCodec;
        // Some WebM recordings omit the duration. Derive it from stream timestamps
        // without decoding the frames, retaining the packet list, or blocking play.
        public double PacketDuration(CancellationToken ct) {
            double end=0;
            string args="-show_entries packet=pts_time,duration_time -of csv=p=0 "+MediaTools.Input(Path,0);
            using(var job=MediaTools.Start(args,ct,true)) {
                using(var reader=new StreamReader(job.Stdout)) {
                    string line;
                    while((line=reader.ReadLine())!=null) {
                        ct.ThrowIfCancellationRequested();
                        var fields=line.Split(',');
                        if(fields.Length<2||!double.TryParse(fields[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double at))continue;
                        double.TryParse(fields[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double length);
                        if(!double.IsInfinity(at+length)&&at+length>end)end=at+length;
                    }
                }
                job.Finish();
            }
            return end;
        }
        public static MediaInfo Read(string path,bool video,CancellationToken ct) {
            var info=new MediaInfo{Path=path};
            string args="-show_entries stream=codec_type,codec_name,width,height,avg_frame_rate,duration:format=duration -of default=noprint_wrappers=1 "+MediaTools.Input(path,0);
            string kind="",codec="";
            using(var job=MediaTools.Start(args,ct,true)) {
                var lines=job.Stdout;
                using(var reader=new StreamReader(lines)) {
                    string line;
                    while((line=reader.ReadLine())!=null) {
                        string[] kv=line.Split('=');
                        if(kv.Length!=2)continue;
                        string v=kv[1];int n;
                        switch(kv[0]) {
                            case "codec_name":codec=v.ToUpperInvariant();break;
                            case "codec_type":
                                kind=v;
                                if(v=="video"&&video&&info.VideoCodec=="")info.VideoCodec=codec;
                                else if(v=="audio"&&info.AudioCodec=="")info.AudioCodec=codec;
                                else kind="";
                                break;
                            case "width":if(kind=="video"&&int.TryParse(v,out n))info.Width=n;break;
                            case "height":if(kind=="video"&&int.TryParse(v,out n))info.Height=n;break;
                            case "avg_frame_rate":
                                var parts=v.Split('/');
                                if(kind=="video"&&parts.Length==2&&int.TryParse(parts[0],out int a)&&int.TryParse(parts[1],out int b)&&a>0&&b>0)info.Fps=(double)a/b;
                                break;
                            case "duration":
                                if(double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out var seconds)&&seconds>0&&!double.IsInfinity(seconds))
                                    info.Duration=Math.Max(info.Duration,seconds);
                                break;
                        }
                    }
                }
                job.Finish();
            }
            if(!info.Video&&!info.Audio)throw new IOException("未找到可解码的音频或视频流。");
            return info;
        }
    }
    internal sealed class MediaTools:IDisposable {
        static readonly string Exe=Find();
        public static bool Available=>Exe!=null;
        static string Find() {
            foreach(string part in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')) {
                try{
                    string dir=part.Trim().Trim('"');
                    if(dir.Length<3||dir[1]!=':'||dir[2]!='\\')continue;
                    string path=Path.Combine(dir,"ffmpeg.exe");
                    if(File.Exists(path))return path;
                }catch(ArgumentException){}
            }
            return null;
        }
        internal static string Num(double n)=>n.ToString("0.########",CultureInfo.InvariantCulture);
        internal static string Input(string path,double time)=>"-format_whitelist mov,matroska,avi,asf,webm,mp4,m4a,3gp,3g2,mj2,ogg,wav,mp3,aac,flac,aiff "+
            (time>0?"-ss "+Num(time)+" ":"")+"-i \""+path+"\" ";
        readonly Process proc;
        readonly CancellationToken token;
        readonly CancellationTokenRegistration registration;
        public Stream Stdout=>proc.StandardOutput.BaseStream;
        MediaTools(string options,CancellationToken ct,bool probe) {
            if(Exe==null)throw new IOException("未找到 FFmpeg，请把含 ffmpeg.exe 与 ffprobe.exe 的目录加入 PATH。");
            var file=probe?Path.Combine(Path.GetDirectoryName(Exe),"ffprobe.exe"):Exe;
            if(!File.Exists(file))throw new IOException("请将 ffprobe.exe 与 ffmpeg.exe 放在同一目录中。");
            token=ct;ct.ThrowIfCancellationRequested();
            var start=new ProcessStartInfo(file,"-v error -hide_banner -protocol_whitelist file,pipe "+(probe?"":"-nostdin -threads 3 ")+options) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
                WorkingDirectory=Path.GetDirectoryName(file)
            };
            proc=Process.Start(start);proc.BeginErrorReadLine();registration=ct.Register(Kill);
        }
        public static MediaTools Start(string opts,CancellationToken ct,bool probe=false)=>new MediaTools(opts,ct,probe);
        void Kill(){try{if(!proc.HasExited)proc.Kill();}catch{}}
        public void Finish() {
            proc.WaitForExit();token.ThrowIfCancellationRequested();
            if(proc.ExitCode!=0)throw new IOException("FFmpeg 无法读取该内容或解码格式。");
        }
        public void Dispose(){registration.Dispose();Kill();proc.Dispose();}
        public static byte[] Frame(string path,bool video,CancellationToken ct,double time=0,bool small=false) {
            string input=video?Input(path,time):"-f image2 -pattern_type none -i \""+path+"\" ";
            string filter=small?" -vf \"scale=96:96:force_original_aspect_ratio=decrease\" ":" ";
            using(var job=Start(input+"-an -sn -map_metadata -1 -frames:v 1"+filter+"-f image2pipe -vcodec png pipe:1",ct))
            using(var data=new MemoryStream()) {
                job.Stdout.CopyTo(data);job.Finish();
                if(data.Length==0)throw new IOException("没有可显示的帧。");
                return data.ToArray();
            }
        }
        public static double[] Waveform(MediaInfo info,CancellationToken token) {
            // Decimate the full audio stream into display columns. Playback uses a separate stereo stream.
            using(var job=Start(Input(info.Path,0)+" -vn -sn -ac 1 -ar 8000 -f s16le pipe:1",token)) {
                var peaks=new double[480];long pos=0;
                byte[] buf=new byte[16384];int n;
                while((n=job.Stdout.Read(buf,0,buf.Length))>0) {
                    for(int i=0;i<n-1;i+=2) {
                        int index=(int)Math.Min(peaks.Length-1,peaks.Length*pos++/Math.Max(1,info.Duration*8000));
                        peaks[index]=Math.Max(peaks[index],Math.Abs((int)BitConverter.ToInt16(buf,i))/32768.0);
                    }
                }
                job.Finish();return peaks;
            }
        }
    }

    // Small rotating PCM buffers keep audio memory independent of clip duration.
    internal sealed class WaveOutput:IDisposable {
        [StructLayout(LayoutKind.Sequential,Pack=2)]
        struct Format {public ushort format,channels;public uint rate,bytes;public ushort align,bits,extra;}
        [StructLayout(LayoutKind.Sequential)]
        struct Header {public IntPtr data;public uint length,recorded;public IntPtr user;public uint flags,loops;public IntPtr next,reserved;}
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr device,uint id,ref Format fmt,IntPtr cb,IntPtr arg,int flags);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr device,IntPtr h,int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr device,IntPtr h,int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr device,IntPtr h,int size);
        const int Chunk=4800;
        readonly IntPtr[] blocks=new IntPtr[5];
        readonly bool[] used=new bool[5];
        readonly int bytes=Marshal.SizeOf(typeof(Header));
        readonly IntPtr device;
        int next;
        public WaveOutput() {
            Format fmt=new Format{format=1,channels=2,rate=48000,bytes=192000,bits=16,align=4};
            if(waveOutOpen(out device,uint.MaxValue,ref fmt,IntPtr.Zero,IntPtr.Zero,0)!=0)throw new IOException("无法打开默认音频输出设备。");
            for(int i=0;i<blocks.Length;i++)blocks[i]=Marshal.AllocHGlobal(bytes+Chunk);
        }
        void Wait(int slot,CancellationToken ct) {
            while(used[slot] && (Marshal.PtrToStructure<Header>(blocks[slot]).flags&1)==0){
                ct.ThrowIfCancellationRequested();Thread.Sleep(3);
            }
            if(used[slot]){waveOutUnprepareHeader(device,blocks[slot],bytes);used[slot]=false;}
        }
        public void Play(Stream source,Func<double> volume,Action started,CancellationToken token) {
            var data=new byte[Chunk];bool first=true;
            while(true) {
                token.ThrowIfCancellationRequested();
                int n=0;
                while(n<data.Length) {int got=source.Read(data,n,data.Length-n);if(got==0)break;n+=got;}
                if(n==0)break;
                Wait(next,token);
                double gain=volume();
                for(int j=0;j<n-1;j+=2) {
                    short value=(short)(BitConverter.ToInt16(data,j)*gain);
                    data[j]=(byte)value;data[j+1]=(byte)(value>>8);
                }
                if(first){started();first=false;}
                IntPtr p=blocks[next];
                var h=new Header{data=IntPtr.Add(p,bytes),length=(uint)n};
                Marshal.Copy(data,0,h.data,n);
                Marshal.StructureToPtr(h,p,false);
                if(waveOutPrepareHeader(device,p,bytes)!=0)throw new IOException("无法准备音频流。");
                used[next]=true;
                if(waveOutWrite(device,p,bytes)!=0)throw new IOException("音频输出中断。");
                next=(next+1)%blocks.Length;
            }
            for(int i=0;i<blocks.Length;i++)Wait(i,token);
        }
        public void Dispose() {
            waveOutReset(device);
            for(int i=0;i<blocks.Length;i++) {
                if(used[i])waveOutUnprepareHeader(device,blocks[i],bytes);
                Marshal.FreeHGlobal(blocks[i]);
            }
            waveOutClose(device);
        }
    }
}
