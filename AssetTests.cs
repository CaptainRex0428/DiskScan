using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;

namespace DiskScan {
    internal static class AssetTests {
        [STAThread] public static int Main(string[] args) {
            string dir=Path.GetFullPath(args.Length>0?args[0]:"test-results");
            Directory.CreateDirectory(dir);
            string fixture=Path.Combine(dir,"GameArt-"+Guid.NewGuid().ToString("N").Substring(0,6));
            Directory.CreateDirectory(fixture);
            Create(fixture);
            var app=new Application();
            var main=new Main();
            main.Window.WindowStartupLocation=WindowStartupLocation.Manual;
            main.Window.Left=-32000;main.Window.Top=-32000;
            main.Window.ShowInTaskbar=false;main.Window.ShowActivated=false;
            main.Window.ContentRendered+=(s,e)=>main.TestPreview(fixture,dir);
            return app.Run(main.Window);
        }
        static void Create(string dir) {
            File.WriteAllText(Path.Combine(dir,"SM_Crate.obj"),"v -1 -1 -1\nv 1 -1 -1\nv 1 1 -1\nv -1 1 -1\nv -1 -1 1\nv 1 -1 1\nv 1 1 1\nv -1 1 1\nf 1 4 3 2\nf 5 6 7 8\nf 1 5 8 4\nf 2 3 7 6\nf 1 2 6 5\nf 3 4 8 7\n");
            File.WriteAllText(Path.Combine(dir,"Enemy.prefab"),"%YAML 1.1\n--- !u!1 &1\nGameObject:\n  m_Name: Enemy\n--- !u!4 &2\nTransform:\n  m_GameObject: {fileID: 1}\n  m_Father: {fileID: 0}\n--- !u!1 &3\nGameObject:\n  m_Name: Helmet\n--- !u!4 &4\nTransform:\n  m_GameObject: {fileID: 3}\n  m_Father: {fileID: 2}\n");
            File.WriteAllText(Path.Combine(dir,"Metal.mat"),"%YAML 1.1\n--- !u!21 &300\nMaterial:\n  m_Name: Metal\n  - _Smoothness: 0.35\n");
            File.WriteAllText(Path.Combine(dir,"Outline.usf"),"float4 MainPS(float2 uv) : SV_Target {\n  return float4(uv, 0.5, 1.0);\n}\n");
            File.WriteAllText(Path.Combine(dir,"Unknown.dat"),"filtered");
            var pixels=new byte[256*256*4];
            for(int i=0;i<65536;i++){
                int x=i%256,y=i/256;
                pixels[i*4]=190;pixels[i*4+1]=(byte)y;pixels[i*4+2]=(byte)x;
                pixels[i*4+3]=(byte)((x-128)*(x-128)+(y-128)*(y-128)<14300?255:0);
            }
            var image=BitmapSource.Create(256,256,96,96,PixelFormats.Bgra32,null,pixels,1024);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            string png=Path.Combine(dir,"T_Orb_Mask.png");
            using(var file=File.Create(png))encoder.Save(file);
            using(var w=new BinaryWriter(File.Create(Path.Combine(dir,"T_Orb.uasset")))) {
                byte[] data=File.ReadAllBytes(png);
                w.Write(0x9e2a83c1);w.Write(new byte[24]);w.Write(44+data.Length);
                w.Write(256);w.Write(256);w.Write(data.Length);w.Write(data);
                w.Write(1);w.Write(10);w.Write(System.Text.Encoding.ASCII.GetBytes("Texture2D\0"));
                w.Write(6);w.Write(System.Text.Encoding.ASCII.GetBytes("T_Orb\0"));w.Write(32);
            }
            using(var w=new BinaryWriter(File.Create(Path.Combine(dir,"SFX_Hit.wav")))) {
                w.Write(0x46464952);w.Write(36+44100);w.Write(0x45564157);w.Write(0x20746D66);w.Write(16);
                w.Write((short)1);w.Write((short)1);w.Write(22050);w.Write(44100);w.Write((short)2);w.Write((short)16);
                w.Write(0x61746164);w.Write(44100);
                for(int i=0;i<22050;i++)w.Write((short)(Math.Sin(i*.1)*22000*Math.Exp(-i/4500d)));
            }
        }
    }
    internal sealed partial class Main {
        bool testsStarted;
        public async void TestPreview(string dir,string outputDir) {
            if(testsStarted)return;
            testsStarted=true;
            void Check(bool ok,string label) {if(!ok)throw new Exception(label);Console.WriteLine("OK "+label);}
            void Shot(string name) {
                Window.UpdateLayout();
                var view=(FrameworkElement)Window.Content;
                var pic=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
                pic.Render(view);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(pic));
                using(var file=File.Create(Path.Combine(outputDir,name+".png")))encoder.Save(file);
            }
            async Task Wait(){
                for(int i=0;i<200 && (refreshing||typing.IsEnabled);i++)await Task.Delay(40);
                await Task.Delay(60);
            }
            Row Find(string ext)=>table.Items.Cast<Row>().First(r=>r.Name.EndsWith(ext));
            async Task Select(string ext) {
                table.SelectedItem=Find(ext);await Task.Delay(200);
                for(int i=0;i<200&&Txt("AssetHint").Text.StartsWith("正在");i++)await Task.Delay(40);
                Window.UpdateLayout();
            }
            try{
                custom=new Volume{Custom=true,Root=dir+"\\",Data=new Index(dir)};
                new Scanner(custom.Data,CancellationToken.None).Run();
                Navigate(custom,0);await Wait();
                Check(page.Total==8,"original mixed list");
                InspectRow(Find(".obj"));await Wait();await Task.Delay(350);
                Check(assetView&&page.Total==1&&stage.Children.OfType<Border>().Any(),"OBJ viewport from original selection");
                Check(Txt("AssetInfo").Text.Contains("12 三角面"),"OBJ triangulation");
                Shot("model");
                Studio(false);await Wait();Studio(true);await Wait();
                Check(page.Total==7&&page.Rows.All(h=>h.E.Asset>0),"filter all asset types");
                SetMini(true);
                for(int i=0;i<60&&(Find(".png").Thumbnail==null||Find(".uasset").Thumbnail==null);i++)await Task.Delay(50);
                Check(Find(".png").Thumbnail!=null&&Find(".uasset").Thumbnail!=null,"visible thumbnail loading");
                await Select(".png");Check(tools.Children.Count==9,"RGBA channels");
                ((Button)tools.Children[5]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Task.Delay(250);
                var mask=(BitmapSource)stage.Children.OfType<Image>().Single().Source;
                var pixel=new byte[4];mask.CopyPixels(new Int32Rect(2,2,1,1),pixel,4,0);
                Check(pixel[0]==0&&pixel[3]==255,"alpha extraction");
                Shot("alpha");
                await Select(".uasset");Check(stage.Children.OfType<Image>().Any()&&Txt("AssetInfo").Text.Contains("Texture2D"),"Unreal thumbnail table");
                ((Button)tools.Children[1]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(stage.Children.OfType<TextBox>().Single().Visibility==Visibility.Visible,"Unreal package details");
                await Select(".prefab");Check(stage.Children.OfType<TextBox>().Single().Text.Contains("  • Helmet"),"Unity hierarchy");
                Shot("unity");SetMini(false);await Select(".mat");
                Check(stage.Children.OfType<TextBox>().Single().Text.Contains("_Smoothness"),"material values");
                family=8;Refresh(false);await Wait();Check(page.Total==2,"Unity category");
                family=0;Refresh(false);await Wait();
                if(MediaTools.Available) {
                    await Select(".wav");Check(sound!=null,"FFmpeg wave decoding");
                    string probe=Path.Combine(outputDir,"playback.mp4");
                    if(File.Exists(probe)) {
                        StopPreview();
                        var movie=await Task.Run(()=>Preview.Read(probe,CancellationToken.None));
                        Check(movie.Video&&movie.Image!=null,"video poster");
                        stage.Children.Clear();Video(movie,probe,CancellationToken.None);player.IsMuted=true;
                        ((Button)tools.Children[0]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        for(int i=0;i<100&&player.Position.TotalMilliseconds<100;i++)await Task.Delay(50);
                        Check(player.NaturalVideoWidth>0&&player.Position.TotalMilliseconds>=100,"video playback");
                        ((Button)tools.Children[1]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Shot("video");
                    }
                }
                table.SelectedItem=Find(".png");table.SelectedItem=Find(".uasset");await Select(".usf");
                Check(sound==null&&stage.Children.OfType<TextBox>().Single().Text.Contains("MainPS"),"rapid switch cancels older reads");
                Window.Width=1004;Window.Height=660;
                family=2;format=".png";FamilyButtons();Refresh(false);await Wait();
                Check(page.Total==1,"family and extension");
                await Select(".png");Shot("compact");
                Expand(true);Shot("zoom");Expand(false);
                Studio(false);await Wait();Check(page.Total==8&&!assetView,"restore overview");
                Window.Close();
            }catch(Exception ex){Console.WriteLine(ex.ToString());Environment.Exit(1);}
        }
    }
}
