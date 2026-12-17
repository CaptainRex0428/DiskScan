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
            main.Window.ContentRendered+=(s,e)=>main.TestPreview(fixture,dir,args.Length>1&&args[1]!="--large"?Path.GetFullPath(args[1]):null,args.Contains("--large"));
            return app.Run(main.Window);
        }
        static void Create(string dir) {
            File.WriteAllText(Path.Combine(dir,"SM_Crate.obj"),"v -1 -1 -1\nv 1 -1 -1\nv 1 1 -1\nv -1 1 -1\nv -1 -1 1\nv 1 -1 1\nv 1 1 1\nv -1 1 1\nf 1 4 3 2\nf 5 6 7 8\nf 1 5 8 4\nf 2 3 7 6\nf 1 2 6 5\nf 3 4 8 7\n");
            File.WriteAllText(Path.Combine(dir,"Enemy.prefab"),"%YAML 1.1\n--- !u!1 &1\nGameObject:\n  m_Name: Enemy\n--- !u!4 &2\nTransform:\n  m_GameObject: {fileID: 1}\n  m_Father: {fileID: 0}\n--- !u!1 &3\nGameObject:\n  m_Name: Helmet\n--- !u!4 &4\nTransform:\n  m_GameObject: {fileID: 3}\n  m_Father: {fileID: 2}\n");
            File.WriteAllText(Path.Combine(dir,"Metal.mat"),"%YAML 1.1\n--- !u!21 &300\nMaterial:\n  m_Name: Metal\n  - _Smoothness: 0.35\n");
            File.WriteAllText(Path.Combine(dir,"Outline.usf"),"float4 MainPS(float2 uv) : SV_Target {\n  return float4(uv, 0.5, 1.0);\n}\n"+
                string.Concat(Enumerable.Repeat("// long shader source\n",12000))+"// EOF");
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
            var full=BitmapSource.Create(4096,256,96,96,PixelFormats.Bgra32,null,new byte[4096*256*4],4096*4);
            var wide=new PngBitmapEncoder();wide.Frames.Add(BitmapFrame.Create(full));
            using(var file=File.Create(Path.Combine(dir,"Wide.png")))wide.Save(file);
            using(var w=new BinaryWriter(File.Create(Path.Combine(dir,"SFX_Hit.wav")))) {
                const int samples=22050*42;
                w.Write(0x46464952);w.Write(36+samples*2);w.Write(0x45564157);w.Write(0x20746D66);w.Write(16);
                w.Write((short)1);w.Write((short)1);w.Write(22050);w.Write(44100);w.Write((short)2);w.Write((short)16);
                w.Write(0x61746164);w.Write(samples*2);
                for(int i=0;i<samples;i++)w.Write((short)(i>samples-22050?Math.Sin(i*.1)*18000:0));
            }
        }
    }
    internal sealed partial class Main {
        bool testsStarted;
        static void LargePreview(string dir) {
            var token=CancellationToken.None;
            string stl=Path.Combine(dir,"Large.stl");
            using(var writer=new BinaryWriter(File.Create(stl))) {
                writer.Write(new byte[80]);writer.Write(600001);
                var triangle=new byte[50];BitConverter.GetBytes(1f).CopyTo(triangle,24);BitConverter.GetBytes(1f).CopyTo(triangle,40);
                for(int i=0;i<600001;i++)writer.Write(triangle);
            }
            var mesh=Preview.Read(stl,token).Mesh;
            if(mesh.Positions.Count!=1800003||mesh.TriangleIndices.Count!=1800003)throw new Exception("Incomplete STL mesh");
            Console.WriteLine("OK STL with 1,800,003 vertices and 600,001 triangles");
            string path=Path.Combine(dir,"Large.glb");
            const int skip=200*1024*1024;
            string json="{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":"+(skip+36)+"}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36,\"byteOffset\":"+skip+"}],"+
                "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]}";
            while(json.Length%4!=0)json+=" ";
            using(var writer=new BinaryWriter(File.Create(path))) {
                writer.Write(0x46546c67);writer.Write(2);writer.Write(28+json.Length+skip+36);
                writer.Write(json.Length);writer.Write(0x4e4f534a);writer.Write(System.Text.Encoding.UTF8.GetBytes(json));
                writer.Write(skip+36);writer.Write(0x004e4942);writer.BaseStream.Seek(skip,SeekOrigin.Current);
                foreach(float f in new[]{0f,0f,0f,1f,0f,0f,0f,1f,0f})writer.Write(f);
            }
            var glb=Preview.Read(path,token).Mesh;
            if(glb.TriangleIndices.Count!=3||glb.Positions[1].X!=1)throw new Exception("Incomplete GLB mesh");
            Console.WriteLine("OK GLB with geometry beyond 200 MiB");
        }
        public async void TestPreview(string dir,string outputDir,string samples,bool large) {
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
                for(int i=0;i<3000&&activePreview==null&&(Txt("AssetHint").Text.StartsWith("正在")||Txt("AssetHint").Text.StartsWith("后台"));i++)await Task.Delay(100);
                Window.UpdateLayout();
                if(activePreview==null)throw new Exception(ext+" "+string.Join(" ",stage.Children.OfType<TextBlock>().Select(t=>t.Text)));
                Console.WriteLine(ext+" "+Txt("AssetInfo").Text);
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
                for(int i=0;i<100&&Find("Mask.png").Thumbnail==null;i++)await Task.Delay(50);
                Check(Find("Mask.png").Thumbnail!=null,"visible thumbnail loading");
                await Select("Wide.png");Check(activePreview.Image.PixelWidth==4096,"native pixels");
                await Select("Mask.png");Check(tools.Children.Count==9,"RGBA channels");
                ((Button)tools.Children[5]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Task.Delay(250);
                var mask=(BitmapSource)stage.Children.OfType<Image>().Single().Source;
                var pixel=new byte[4];mask.CopyPixels(new Int32Rect(2,2,1,1),pixel,4,0);
                Check(pixel[0]==0&&pixel[3]==255,"alpha extraction");
                Shot("alpha");
                await Select(".prefab");Check(stage.Children.OfType<TextBox>().Single().Text.Contains("  • Helmet"),"Unity hierarchy");
                Shot("unity");SetMini(false);await Select(".mat");
                Check(stage.Children.OfType<TextBox>().Single().Text.Contains("_Smoothness"),"material values");
                family=8;Refresh(false);await Wait();Check(page.Total==2,"Unity category");
                family=0;Refresh(false);await Wait();
                if(MediaTools.Available) {
                    await Select(".wav");Check(player!=null&&player.Length==42,"42s WAV probe");
                    var peaks=await Task.Run(()=>MediaTools.Waveform(activePreview.Media,CancellationToken.None));
                    Check(peaks.Last()>.4&&peaks.First()==0,"waveform includes final second");
                    player.ToggleMute();player.Seek(35,true);await Task.Delay(900);
                    Check(player.Position>35.05,"playback past 30s "+Txt("AssetHint").Text);Shot("audio");
                }
                table.SelectedItem=Find(".png");table.SelectedItem=Find(".obj");await Select(".usf");
                var virtualText=stage.Children.OfType<ListBox>().Single();
                var lastBlock=virtualText.Items.Cast<SourceRange>().Last();
                Check(player==null&&lastBlock.Content.EndsWith("// EOF")&&activePreview.Text.EndsWith("// EOF"),"rapid switch and full shader source");
                Shot("text-top");
                var scroll=FindChild<ScrollViewer>(virtualText);
                scroll.ScrollToEnd();await Task.Delay(180);Window.UpdateLayout();
                Check(virtualText.ItemContainerGenerator.ContainerFromItem(lastBlock)!=null,"virtual text reaches EOF");
                var endBox=FindChild<TextBox>(virtualText.ItemContainerGenerator.ContainerFromItem(lastBlock));
                Check(endBox.Text.EndsWith("// EOF")&&scroll.VerticalOffset>=scroll.ScrollableHeight-1,"last block bound and scrolled to bottom");
                Shot("text-end");
                var original=activePreview;
                await Select(".obj");await Select(".usf");
                Check(ReferenceEquals(original,activePreview),"cache hit for unchanged file");
                await Select(".obj");
                File.AppendAllText(Path.Combine(dir,"Outline.usf"),"\n// file modified");
                await Select(".usf");
                Check(!ReferenceEquals(original,activePreview)&&activePreview.Text.EndsWith("// file modified"),"cache invalidation on live changes");
                for(int i=0;i<12;i++){table.SelectedItem=Find(i%2==0?"Wide.png":".obj");await Task.Delay(9);}
                await Select(".mat");await Task.Delay(150);
                Check(activePreview.Summary.Contains("_Smoothness")&&stage.Children.OfType<TextBox>().Any(),"only final selection is displayed");
                Window.Width=1004;Window.Height=660;
                family=2;format=".png";FamilyButtons();Refresh(false);await Wait();
                Check(page.Total==2,"family and extension");
                await Select("Mask.png");Shot("compact");
                Expand(true);Shot("zoom");Expand(false);
                Studio(false);await Wait();Check(page.Total==8&&!assetView,"restore overview");
                if(samples!=null) {
                    custom=new Volume{Custom=true,Root=samples+"\\",Data=new Index(samples)};
                    new Scanner(custom.Data,CancellationToken.None).Run();
                    Navigate(custom,0);await Wait();Studio(true);await Wait();
                    foreach(var ext in table.Items.Cast<Row>().Select(r=>r.Name).Where(n=>n.EndsWith(".webm")||n.EndsWith(".mp4")).ToList()) {
                        await Select(ext);
                        for(int i=0;i<100&&player?.Length==0;i++)await Task.Delay(50);
                        Check(activePreview.Media.Video&&activePreview.Image!=null&&player.Length>0,"video poster");
                        if(ext.EndsWith(".webm"))Check(activePreview.Media.Audio,"WebM audio track");
                        var controls=(StackPanel)((Grid)stage.Children[0]).Children[1];
                        var slider=(Scrubber)controls.Children[0];
                        var buttons=((DockPanel)controls.Children[1]).Children.OfType<Button>().ToList();
                        Check(buttons.Count==6&&buttons.All(b=>b.Content is Viewbox),"icon controls");
                        void Click(int n)=>buttons[n].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        player.ToggleMute();Click(0);
                        for(int i=0;i<200&&player.Frames<5;i++)await Task.Delay(50);
                        Check(player.Playing&&player.Frames>=5,"playback "+Txt("AssetHint").Text);
                        Click(0);double at=player.Position;await Task.Delay(170);
                        Check(!player.Playing&&player.Position==at,"pause");
                        slider.Start();slider.Change(.5);slider.Commit(.5);await Task.Delay(500);
                        Check(Math.Abs(player.Position-player.Length*.5)<.01,"seek to 50%");
                        Shot("compact-"+ext);
                        Click(3);Check(player.Fullscreen,"enter fullscreen");
                        player.KeyDown(System.Windows.Input.Key.Escape);Check(!player.Fullscreen,"leave fullscreen");
                        Window.Width=1380;Window.Height=850;Window.UpdateLayout();
                        int frames=player.Frames;Click(0);await Task.Delay(800);
                        Check(player.Frames>frames,"resume after seek");Shot("video-"+ext);
                    }
                    Console.WriteLine("Blender "+Plugins.Blender+" UE "+Plugins.Unreal);
                    if(File.Exists(Path.Combine(samples,"Cube.fbx"))){
                        await Select("Cube.fbx");Check(activePreview.Mesh?.TriangleIndices.Count>0,"FBX geometry");
                    }
                    if(File.Exists(Path.Combine(samples,"Cube.uasset"))&&File.Exists(Path.Combine(samples,"PreviewTest.blend"))) {
                        family=1;FamilyButtons();family=0;FamilyButtons();
                        table.SelectedItem=Find("Cube.uasset");await Task.Delay(230);
                        Console.WriteLine("Switch away during UE initialization");
                    }
                    Preview cube=null,blend=null;
                    foreach(string asset in new[]{"PreviewTest.blend","Cube.uasset","AICON-Green.uasset","BasicShapeMaterial.uasset"}) {
                        if(!File.Exists(Path.Combine(samples,asset)))continue;
                        await Select(asset);var p=activePreview;
                        if(asset.EndsWith(".blend")){blend=p;Check(p.Mesh.Positions.Count==1160&&p.Mesh.TriangleIndices.Count==2316*3,"evaluated Blender objects");}
                        else if(asset.StartsWith("Cube")){cube=p;Check(p.Mesh?.TriangleIndices.Count>0&&p.Info.Contains("StaticMesh"),"Unreal geometry");}
                        else if(asset.StartsWith("AICON"))Check(p.Image?.PixelWidth==64&&p.Info.Contains("Texture2D"),"Unreal pixels");
                        else {
                            Check(p.Text?.Length>100&&p.Info.Contains("Material"),"Unreal material properties");
                            Check(p.Summary?.Contains("Roughness")==true,"Unreal material parameter list");
                        }
                        Shot(asset);
                        if(asset.StartsWith("Cube")) {
                            tools.Children.OfType<Button>().Single(b=>b.Content.ToString()=="对象属性").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                            Check(stage.Children.OfType<TextBox>().Single().Text.Contains("StaticMesh"),"Unreal properties toggle");
                        }
                    }
                    if(cube!=null&&blend!=null) {
                        await Select("PreviewTest.blend");Check(ReferenceEquals(blend,activePreview),"cached Blender scene");
                        await Select("Cube.uasset");Check(ReferenceEquals(cube,activePreview),"cached UE geometry");
                        previews.Clear();
                        await Select("PreviewTest.blend");Check(!ReferenceEquals(blend,activePreview)&&activePreview.Mesh!=null,"fresh Blender decode");
                        await Select("Cube.uasset");Check(!ReferenceEquals(cube,activePreview)&&activePreview.Mesh!=null,"fresh UE decode");
                        Check(Plugins.UnrealStarts==1&&Plugins.BlenderStarts==1,"one engine launch per type across decodes");
                    }
                }
                StopPreview();
                bool dialog=false;
                _=Window.Dispatcher.BeginInvoke(new Action(()=>{
                    foreach(Window w in Window.OwnedWindows)if(w.Title.Contains("解码插件")) {
                        dialog=true;w.DialogResult=false;break;
                    }
                }),System.Windows.Threading.DispatcherPriority.Loaded);
                PluginSettings();Check(dialog,"decoder settings dialog");
                if(large)await Task.Run(()=>LargePreview(dir));
                Console.WriteLine("PASS");
                Window.Close();
            }catch(Exception ex){Console.WriteLine(ex.ToString());StopPreview();if(externalPreview)Plugins.Close();Environment.Exit(1);}
        }
        static T FindChild<T>(DependencyObject root) where T:DependencyObject {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T match)return match;
                var found=FindChild<T>(child);if(found!=null)return found;
            }
            return null;
        }
    }
}
