using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls;
using Shape=System.Windows.Shapes.Path;

namespace DiskScan {
    internal sealed class Scrubber : FrameworkElement {
        public Action Start;
        public Action<double> Change,Commit;
        public Func<double,string> Describe;
        double level;
        public double Level {get=>level;set{level=Math.Max(0,Math.Min(1,value));InvalidateVisual();}}
        double At(MouseEventArgs e)=>Math.Max(0,Math.Min(1,(e.GetPosition(this).X-6)/Math.Max(1,ActualWidth-12)));
        public Scrubber() {
            Height=22;Cursor=Cursors.Hand;
            MouseLeftButtonDown+=(s,e)=>{Start?.Invoke();CaptureMouse();Level=At(e);Change?.Invoke(level);e.Handled=true;};
            MouseMove+=(s,e)=>{if(Describe!=null)ToolTip=Describe(At(e));if(IsMouseCaptured){Level=At(e);Change?.Invoke(level);}InvalidateVisual();};
            MouseLeftButtonUp+=(s,e)=>{if(!IsMouseCaptured)return;Level=At(e);ReleaseMouseCapture();e.Handled=true;};
            LostMouseCapture+=(s,e)=>{Commit?.Invoke(level);InvalidateVisual();};
            MouseLeave+=(s,e)=>InvalidateVisual();
        }
        static readonly Brush Blue=Ui.Brush("#6099FF"),Rail=Ui.Brush("#465269");
        protected override void OnRender(DrawingContext c) {
            double w=Math.Max(0,ActualWidth-12),y=ActualHeight/2,h=IsMouseOver||IsMouseCaptured?6:4;
            c.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            c.DrawRoundedRectangle(Rail,null,new Rect(6,y-h/2,w,h),h/2,h/2);
            c.DrawRoundedRectangle(Blue,null,new Rect(6,y-h/2,w*level,h),h/2,h/2);
            c.DrawEllipse(Brushes.White,null,new Point(6+w*level,y),h/2+3,h/2+3);
        }
    }

    internal sealed class Player:IDisposable {
        const string PlayIcon="M6,3 L21,12 6,21 Z", PauseIcon="M5,4 H10 V20 H5 Z M14,4 H19 V20 H14 Z";
        const string Unmute="M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 Q19,12 16,15 M19,6 Q25,12 19,18";
        const string Mute="M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 L22,15 M16,15 L22,9";
        const string Fit="M3,9 V3 H9 M15,3 H21 V9 M21,15 V21 H15 M9,21 H3 V15";
        const string Shrink="M3,9 H9 V3 M15,3 V9 H21 M21,15 H15 V21 M9,21 V15 H3";
        const string Prev="M11,5 L3,12 11,19 Z M21,5 L13,12 21,19 Z",Next="M3,5 L11,12 3,19 Z M13,5 L21,12 13,19 Z";
        const string Loop="M3,11 V9 Q3,6 6,6 H19 M16,3 L19,6 16,9 M21,13 V15 Q21,18 18,18 H5 M8,15 L5,18 8,21";
        readonly Grid stage,root=new Grid{Background=Ui.Brush("#0C1221")};
        readonly Image picture=new Image{Stretch=Stretch.Uniform};
        readonly Grid view=new Grid{ClipToBounds=true,Background=Brushes.Transparent,Cursor=Cursors.Hand};
        readonly Scrubber seek=new Scrubber(),volume=new Scrubber{Width=67};
        readonly TextBlock clock=Ui.T("",12,Ui.Brush("#E4EBF8"),true);
        readonly Button play,speaker,full,repeat;
        readonly MediaInfo info;
        readonly Window owner;
        readonly Action<string> hint;
        readonly DispatcherTimer tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        readonly DispatcherTimer resize=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(220)};
        readonly DispatcherTimer drag=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(110)};
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        CancellationTokenSource current;
        Window fullscreen;
        Stopwatch watch;
        double offset,level=.55,dragTime;
        int playbackWidth,playbackHeight;
        bool muted,loop,disposed,wasPlaying;
        public bool Playing{get;private set;}
        public bool Fullscreen=>fullscreen!=null;
        public int Frames{get;private set;}
        public double Position=>offset+(watch==null?0:watch.Elapsed.TotalSeconds);
        public double Length=>info.Duration;
        public static string Time(double sec){
            sec=Math.Max(0,sec);
            return (sec>=3600?((long)(sec/3600)).ToString()+":":"")+((long)(sec/60)%60).ToString("00")+":"+((long)sec%60).ToString("00");
        }
        static void Icon(Button b,string data,string title,bool fill=false,bool active=false){
            var brush=active?Ui.Brush("#76B0FF"):Brushes.White;
            var d=new Canvas{Width=24,Height=24};
            d.Children.Add(new Shape{Data=Geometry.Parse(data),Stroke=brush,Fill=fill?brush:Brushes.Transparent,
                StrokeThickness=fill?1:1.85,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round});
            b.Content=new Viewbox{Width=20,Height=20,Child=d};
            b.ToolTip=title;System.Windows.Automation.AutomationProperties.SetName(b,title);
        }
        Button Control(string data,string label,Action fn,bool filled=false) {
            var b=new Button{Width=34,Height=34,Padding=new Thickness(0),Focusable=false,Cursor=Cursors.Hand,
                Style=(Style)owner.FindResource(typeof(Button)),Background=Brushes.Transparent};
            Icon(b,data,label,filled);
            b.MouseEnter+=(s,e)=>b.Background=Ui.Brush("#334461");
            b.MouseLeave+=(s,e)=>b.Background=Brushes.Transparent;
            b.Click+=(s,e)=>fn();return b;
        }
        public Player(Grid target,Window w,Preview data,Action<string> show) {
            hint=show;owner=w;stage=target;info=data.Media;
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            picture.Source=data.Image;view.Children.Add(picture);root.Children.Add(view);
            view.MouseLeftButtonDown+=(s,e)=>{if(e.ClickCount==2){Toggle();Full();}else Toggle();e.Handled=true;};
            var controls=new StackPanel{Background=Ui.Brush("#141E31")};
            Grid.SetRow(controls,1);root.Children.Add(controls);
            seek.Margin=new Thickness(9,2,9,0);seek.IsEnabled=Length>0;seek.Describe=f=>Time(f*Length);
            seek.Start=()=>{wasPlaying=Playing;Pause();};
            seek.Change=f=>{
                dragTime=f*Length;Display(dragTime);
                if(info.Video)drag.Start();
            };
            drag.Tick+=(s,e)=>{drag.Stop();if(!disposed&&seek.IsMouseCaptured)Still(dragTime);};
            seek.Commit=f=>{drag.Stop();if(!disposed)Seek(f*Length,wasPlaying);};
            controls.Children.Add(seek);
            var bar=new DockPanel{Margin=new Thickness(8,0,8,7)};
            play=Control(PlayIcon,"播放 (空格)",Toggle,true);
            var backward=Control(Prev,"后退 5 秒 (←)",()=>Jump(-5),true);
            var forward=Control(Next,"前进 5 秒 (→)",()=>Jump(5),true);
            speaker=Control(Unmute,"静音 (M)",ToggleMute);
            full=Control(Fit,"全屏 (F)",Full);
            repeat=Control(Loop,"循环播放",Repeat);
            foreach(var b in new[]{play,backward,forward})bar.Children.Add(b);
            foreach(FrameworkElement el in new FrameworkElement[]{full,repeat,volume,speaker}){DockPanel.SetDock(el,Dock.Right);bar.Children.Add(el);}
            clock.Margin=new Thickness(7,0,4,0);bar.Children.Add(clock);
            volume.Level=level;volume.Describe=f=>Math.Round(f*100)+"%";
            volume.Change=volume.Commit=f=>{level=f;muted=f<=0;Speaker();};
            speaker.IsEnabled=volume.IsEnabled=info.Audio;speaker.Opacity=volume.Opacity=info.Audio?1:.38;
            controls.Children.Add(bar);
            stage.Children.Add(root);
            root.SizeChanged+=(s,e)=>{
                double width=root.ActualWidth;
                foreach(var b in new[]{play,backward,forward,full,speaker,repeat})b.Width=width<390?28:34;
                volume.Width=width<390?47:67;
                repeat.Visibility=width<329||(width<390&&Length>=3600)?Visibility.Collapsed:Visibility.Visible;
                backward.Visibility=forward.Visibility=width<297?Visibility.Collapsed:Visibility.Visible;
                clock.FontSize=width<390?11:12;
            };
            view.SizeChanged+=(s,e)=>{resize.Stop();if(Playing&&info.Video&&!disposed)resize.Start();};
            resize.Tick+=(s,e)=>{
                resize.Stop();
                if(!Playing||disposed)return;
                OutputSize(out int width,out int height);
                if(width!=playbackWidth||height!=playbackHeight)Seek(Position,true);
            };
            tick.Tick+=(s,e)=>{if(Playing)Display(Position);};
            tick.Start();Display(0);
            if(Length<=0)FindDuration();
            else if(!info.Video)DrawWave();
        }
        async void FindDuration() {
            var ct=lifetime.Token;
            try{
                double seconds=await Task.Run(()=>info.PacketDuration(ct),ct);
                if(disposed)return;
                info.Duration=seconds;
                seek.IsEnabled=seconds>0;Display(Position);
            }catch(Exception){if(!disposed)hint("媒体中没有可用的时间戳，仍可尝试播放。");}
            if(!disposed&&!info.Video)DrawWave();
        }
        void OutputSize(out int width,out int height) {
            var dpi=VisualTreeHelper.GetDpi(view);
            double scale=Math.Min(1,Math.Min(view.ActualWidth*dpi.DpiScaleX/info.Width,view.ActualHeight*dpi.DpiScaleY/info.Height));
            if(view.ActualWidth<2||view.ActualHeight<2)scale=1;
            width=Math.Max(1,(int)Math.Round(info.Width*scale));
            height=Math.Max(1,(int)Math.Round(info.Height*scale));
        }
        void Display(double time) {
            if(Length>0)time=Math.Min(time,Length);
            if(!seek.IsMouseCaptured)seek.Level=Length>0?time/Length:0;
            clock.Text=Time(time)+"  /  "+(Length>0?Time(Length):"--:--");
        }
        void Repeat(){loop=!loop;Icon(repeat,Loop,loop?"关闭循环":"循环播放",false,loop);}
        void Speaker(){
            bool off=muted||level==0;
            volume.Level=off?0:level;
            Icon(speaker,off?Mute:Unmute,off?"取消静音 (M)":"静音 (M)");
        }
        public void ToggleMute(){muted=!(muted||level==0);if(level==0)level=.55;Speaker();}
        public void Full(){
            if(fullscreen!=null){fullscreen.Close();return;}
            stage.Children.Remove(root);
            var win=new Window{Owner=owner,WindowStyle=WindowStyle.None,WindowState=WindowState.Maximized,
                ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Background=Brushes.Black,Content=root};
#if TEST
            win.WindowState=WindowState.Normal;win.Left=win.Top=-32000;win.ShowActivated=false;
#endif
            fullscreen=win;
            win.PreviewKeyDown+=(s,e)=>{if(KeyDown(e.Key,e.IsRepeat))e.Handled=true;};
            win.Closed+=(s,e)=>{
                win.Content=null;fullscreen=null;
                if(!disposed)stage.Children.Add(root);
                Icon(full,Fit,"全屏 (F)");
            };
            Icon(full,Shrink,"退出全屏 (Esc)");win.Show();if(win.ShowActivated)win.Focus();
        }
        public bool KeyDown(Key k,bool repeatKey=false) {
            if(repeatKey&&(k==Key.Space||k==Key.F||k==Key.M))return true;
            switch(k){
                case Key.Space:Toggle();break;
                case Key.Left:Jump(-5);break;
                case Key.Right:Jump(5);break;
                case Key.M:ToggleMute();break;
                case Key.F:Full();break;
                case Key.Escape:if(fullscreen==null)return false;Full();break;
                default:return false;
            }
            return true;
        }
        public void Toggle(){if(Playing)Pause();else Start();}
        public void Pause(){
            double where=Position;
            current?.Cancel();watch=null;offset=where;Playing=false;
            Icon(play,PlayIcon,"播放 (空格)",true);Display(offset);
        }
        public void Jump(double by)=>Seek(Position+by,Playing);
        public void Seek(double seconds,bool resume){
            Pause();offset=Math.Max(0,seconds);if(Length>0)offset=Math.Min(Length,offset);Display(offset);
            if(resume)Start();
            else if(info.Video)Still(offset);
        }
        async void Still(double at){
            current?.Cancel();
            current=new CancellationTokenSource();var token=current.Token;
            if(Length>0&&at>=Length)at=Math.Max(0,Length-1/info.Fps);
            try {
                var pic=await Task.Run(()=>{
                    byte[] b=MediaTools.Frame(info.Path,true,token,at);
                    using(var s=new MemoryStream(b)){
                        var f=BitmapFrame.Create(s,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);f.Freeze();return f;
                    }
                },token);
                if(!token.IsCancellationRequested)picture.Source=pic;
            }catch(Exception e){if(!token.IsCancellationRequested && at<Length-.2)hint(e.Message);}
        }

        async void DrawWave() {
            var ct=lifetime.Token;
            try{
                var peaks=await Task.Run(()=>MediaTools.Waveform(info,ct),ct);
                if(ct.IsCancellationRequested)return;
                var g=new StreamGeometry();
                using(var c=g.Open())for(int i=0;i<peaks.Length;i++) {
                    double y=Math.Max(1,peaks[i]*140);
                    c.BeginFigure(new Point(i*2,150-y),false,false);c.LineTo(new Point(i*2,150+y),true,false);
                }
                g.Freeze();
                var canvas=new Canvas{Width=peaks.Length*2,Height=300};
                canvas.Children.Add(new Shape{Data=g,Stroke=Ui.Brush("#63DFCE"),StrokeThickness=1.35});
                view.Children.Add(new Viewbox{Margin=new Thickness(22),Child=canvas});
            }catch(Exception){if(!ct.IsCancellationRequested)hint("无法显示波形，仍可尝试播放。");}
        }
        async void Start() {
            if(disposed||Playing)return;
            WriteableBitmap surface=null;
            int width=0,height=0;
            if(info.Video) {
                try {
                    OutputSize(out width,out height);
                    surface=new WriteableBitmap(width,height,96,96,PixelFormats.Bgra32,null);
                }catch(Exception e){hint("无法创建视频画面  ·  "+e.Message);return;}
                playbackWidth=width;playbackHeight=height;
            }
            current?.Cancel();current=new CancellationTokenSource();
            var run=current;var ct=run.Token;
            if(Length>0&&offset>=Length-.02)offset=0;
            double from=offset;
            Playing=true;Icon(play,PauseIcon,"暂停 (空格)",true);
            var timer=new Stopwatch();watch=timer;
            int waiting=info.Video&&info.Audio?2:1;
            var ready=new ManualResetEventSlim(false);
            // Start the media clock when the first picture and the first sound buffer are ready.
            void Ready() {
                if(Interlocked.Decrement(ref waiting)==0){timer.Start();ready.Set();}
                ready.Wait(ct);
            }
            string input=MediaTools.Input(info.Path,from);
            var audio=info.Audio?Task.Run(()=>{
                bool signalled=false;
                try{
                    using(var job=MediaTools.Start(input+"-vn -sn -ac 2 -ar 48000 -f s16le pipe:1",ct))
                    using(var device=new WaveOutput()){
                        device.Play(job.Stdout,()=>muted?0:level,()=>{signalled=true;Ready();},ct);
                        job.Finish();
                    }
                } catch(Exception e) {
                    if(!ct.IsCancellationRequested) {
                        if(!info.Video)throw;
                        owner.Dispatcher.BeginInvoke(new Action(()=>{if(!ct.IsCancellationRequested)hint("音频不可用  ·  "+e.Message);}));
                    }
                } finally{if(!signalled&&!ct.IsCancellationRequested)Ready();}
            },ct):Task.CompletedTask;
            Task video=Task.CompletedTask;
            if(info.Video) {
                // Fit playback to the live viewport. Paused seeks and image inspection retain source resolution.
                video=Task.Run(()=>{
                    try {
                        string options=input+"-an -sn -map 0:v:0 -vf \"fps="+MediaTools.Num(info.Fps)+",scale="+width+":"+height+":flags=bilinear\" -pix_fmt bgra -f rawvideo pipe:1";
                        using(var job=MediaTools.Start(options,ct)){
                            var pixels=new byte[checked(width*height*4)];
                            long frame=0;
                            while(!ct.IsCancellationRequested) {
                                int done=0;
                                while(done<pixels.Length){
                                    int n=job.Stdout.Read(pixels,done,pixels.Length-done);
                                    if(n==0)break;
                                    done+=n;
                                }
                                if(done!=pixels.Length)break;
                                if(frame==0)Ready();
                                double target=frame++/info.Fps;
                                double wait=target-timer.Elapsed.TotalSeconds;
                                if(wait>0&&ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(wait)))break;
                                if(wait<-.085 && frame>1)continue;
                                owner.Dispatcher.Invoke(()=>{
                                    if(ct.IsCancellationRequested)return;
                                    surface.WritePixels(new Int32Rect(0,0,width,height),pixels,width*4,0);
                                    if(picture.Source!=surface)picture.Source=surface;
                                    Frames++;
                                },DispatcherPriority.Render,ct);
                            }
                            ct.ThrowIfCancellationRequested();job.Finish();
                            if(frame==0&&from<Length-.15)throw new IOException("未能解码视频帧。");
                            if(frame==0)Ready();
                        }
                    }catch(Exception ex){
                        if(!ct.IsCancellationRequested){
                            owner.Dispatcher.BeginInvoke(new Action(()=>{if(current==run){Pause();hint("视频播放失败  ·  "+ex.Message);}}));
                            run.Cancel();
                        }
                    }
                },ct);
            }
            try{
                await Task.WhenAll(audio,video);
                if(ct.IsCancellationRequested||disposed)return;
                Pause();offset=Length>0?Length:Position;Display(offset);
                if(loop){offset=0;Start();}
            }catch(Exception ex) {
                if(!ct.IsCancellationRequested&&!disposed){Pause();hint("播放失败  ·  "+ex.Message);}
            }finally{ready.Dispose();}
        }
        public void Dispose() {
            disposed=true;Playing=false;tick.Stop();drag.Stop();resize.Stop();lifetime.Cancel();current?.Cancel();
            if(fullscreen!=null)fullscreen.Close();
        }
    }
}
