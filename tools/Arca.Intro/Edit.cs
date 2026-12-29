using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Arca.Intro;

internal static partial class Film
{
    static bool CleanPlates;
    static DrawingContext? TitleLayer;
    static readonly List<string> TitleText = [];

    static void Heading(string value, double x, double y, double size, string color, int style=1, double anchor=0)
    {
        if (!CleanPlates) { Label(value,x,y,size,color,style,anchor); return; }
        if (TitleLayer is null) return;
        var previous = D;
        D = TitleLayer;
        try
        {
            Label(value,x,y,size,color,style,anchor);
            TitleText.Add(value);
        }
        finally { D = previous; }
    }

    // Offline edit export. Each plate has its own time zero, no transition from another shot,
    // an independent 1080p transparent heading, and no audio baked into the picture.
    static void RenderEdit(string encoder, string root)
    {
        var media = Directory.CreateDirectory(Path.Combine(root,"Media")).FullName;
        var shots = Directory.CreateDirectory(Path.Combine(media,"Plates")).FullName;
        var titles = Directory.CreateDirectory(Path.Combine(media,"Titles")).FullName;
        WriteEffects(Path.Combine(root,"mix-reference.wav"),media);
        CleanPlates = true;
        var records = new List<object>();
        var pixels = new byte[Width * Height * 4];
        var bitmap = new RenderTargetBitmap(Width,Height,96,96,PixelFormats.Pbgra32);
        for (int scene = 0; scene < Sections.Length; scene++)
        {
            var visual = new DrawingVisual();
            var type = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
            TextOptions.SetTextFormattingMode(visual,TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(visual,TextRenderingMode.Grayscale);
            TextOptions.SetTextRenderingMode(type,TextRenderingMode.Grayscale);
            var start = (int)Math.Round(Cuts[scene]*Fps);
            var end = (int)Math.Round(Cuts[scene+1]*Fps);
            var label = scene switch {0 => "片头", 9 => "片尾", _ => Sections[scene]};
            var id = (scene + 1).ToString("00");
            var filename = $"Shot-{id}-Arca.mp4";
            var title = $"Title-{id}-Arca.png";
            var launch = new ProcessStartInfo(encoder) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            foreach (var arg in new[] {
                "-v","error","-nostdin","-f","rawvideo","-pixel_format","bgra","-video_size","1920x1080","-framerate","24","-i","pipe:0",
                "-an","-vf","scale=out_color_matrix=bt709:flags=lanczos,format=yuv420p","-colorspace","bt709","-color_primaries","bt709",
                "-color_trc","bt709","-c:v","libx264","-crf","14","-preset","fast","-threads","4","-g","24","-movflags","+faststart",
                Path.Combine(shots,filename)
            }) launch.ArgumentList.Add(arg);
            using var process = Process.Start(launch) ?? throw new IOException("FFmpeg failed to start.");
            TitleText.Clear();
            using (var output = process.StandardInput.BaseStream)
            {
                for(int i = start; i < end; i++)
                {
                    if(i == end-24) TitleLayer = type.RenderOpen();
                    using (D = visual.RenderOpen())
                        DrawScene(scene, (i-start)/(double)Fps, i/(double)Fps);
                    if (TitleLayer is not null)
                    {
                        TitleLayer.Close();
                        TitleLayer = null;
                    }
                    bitmap.Clear();
                    bitmap.Render(visual);
                    bitmap.CopyPixels(pixels,Width*4,0);
                    output.Write(pixels);
                }
            }
            process.WaitForExit();
            if (process.ExitCode != 0 || TitleText.Count == 0) throw new IOException("Failed plate / title export: "+label);
            bitmap.Clear();
            bitmap.Render(type);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(titles,title))) png.Save(stream);
            records.Add(new { id, label, start, end, filename, title, heading = TitleText.ToArray() });
            Console.WriteLine($"Exported {filename} and {title}, {end-start} frames.");
        }
        File.WriteAllText(Path.Combine(root,"shots.json"),JsonSerializer.Serialize(records));
    }
}
