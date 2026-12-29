using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Arca.Intro;

internal static partial class Film
{
    const int Width = 1920, Height = 1080, Fps = 24;
    // Layout is in 1920x1080 units. All timeline cues use seconds, never wall clock.
    static readonly double[] Cuts = [0, 5, 10.5, 16, 22, 28, 34, 40, 46, 52, 58];
    static readonly string[] Sections = ["", "开始", "位置规则", "查找设置", "选择内容", "创建备份", "核对文件", "恢复设置", "两台电脑", ""];
    const string Ink = "#0B2140", Text = "#4C6582", Blue = "#315DDD", Sky = "#81CEFF", Ice = "#E3EDFF", Aqua = "#63EDCF", White = "#FFFFFF";
    static readonly Dictionary<string, BitmapImage> Screens = [];
    static readonly Dictionary<string, SolidColorBrush> Palette = [];
    static readonly Dictionary<(string, double, string, int), FormattedText> TypeCache = [];
    static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    static DrawingContext D = null!;
    static double Time;
    static bool Dark;
    static bool CompactCover;
    static string Fg => Dark ? White : Ink;
    static string Sub => Dark ? "#B2CAE1" : Text;
    static string Accent => Dark ? Sky : Blue;
    static int Count => (int)(Cuts[^1] * Fps);

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--edit"))
            throw new ArgumentException("Supply the FFmpeg executable and the destination, optionally --edit.");
        var dest = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
        foreach (var name in new[] { "welcome-minimum", "rules-blender", "main-minimum", "two-settings", "settings-backup", "review-package", "review-environment", "find-1", "find-2", "find-3", "find-4", "find-5", "find-6" })
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath("artifacts/ui/arca-" + name + ".png"));
            image.EndInit();
            image.Freeze();
            Screens.Add(name, image);
        }

        var qr = File.ReadAllLines("artifacts/qr.txt");
        if (qr.Length < 29 || qr.Any(row => row.Length != qr.Length || row.Any(ch => ch is not ('0' or '1'))))
            throw new InvalidDataException("Invalid release QR matrix");
        ReleaseCode = qr;
        if (args.Length == 3)
        {
            RenderEdit(args[0], dest);
            return;
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        var target = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        void Render(double seconds)
        {
            var scene = Math.Max(0, Array.FindLastIndex(Cuts, c => c <= seconds));
            scene = Math.Min(scene, Cuts.Length - 2);
            using (D = visual.RenderOpen())
            {
                var elapsed = seconds - Cuts[scene];
                if (scene == 0 || elapsed >= .46)
                    DrawScene(scene, elapsed, seconds);
                else
                {
                    var k = Ease(elapsed / .46);
                    DrawScene(scene - 1, Cuts[scene] - Cuts[scene - 1], seconds);
                    if (scene is 1 or 4 or 7)
                    {
                        D.PushTransform(new TranslateTransform(0, Height * (1-k)));
                        DrawScene(scene, elapsed, seconds);
                        D.Pop();
                    }
                    else if (scene is 3 or 6 or 9)
                    {
                        D.PushClip(new EllipseGeometry(new Point(1336,510), k*1560,k*1560));
                        DrawScene(scene, elapsed, seconds);
                        D.Pop();
                    }
                    else
                    {
                        var x = Mix(-310, Width+30, k);
                        D.PushClip(Geometry.Parse(FormattableString.Invariant($"M 0,0 L {x+230},0 {x},1080 0,1080 Z")));
                        DrawScene(scene, elapsed, seconds);
                        D.Pop();
                        if (k > .002 && k < .998) Line(x+230,0,x,1080,"#78C7FF",7);
                    }
                }
            }
            target.Clear();
            target.Render(visual);
        }
        void Save(string filename)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using var stream = File.Create(Path.Combine(dest, filename));
            encoder.Save(stream);
        }
        Render(3.5);
        Save("Arca-1.3-cover.png");
        CompactCover = true;
        Render(3.5);
        var crop = new CroppedBitmap(target, new Int32Rect(0,0,1440,1080));
        var compact = new PngBitmapEncoder();
        compact.Frames.Add(BitmapFrame.Create(crop));
        using (var output = File.Create(Path.Combine(dest,"Arca-1.3-cover-4x3.png"))) compact.Save(output);
        CompactCover = false;
        // Separate plate for offline review. Its pixels are generated from the final film renderer.
        var contact = new DrawingVisual();
        using (var overview = contact.RenderOpen())
        {
            for (int i = 0; i < Sections.Length; i++)
            {
                Render(Cuts[i+1] - 1.0);
                var frame = target.Clone();
                frame.Freeze();
                overview.DrawImage(frame, new Rect(i % 2 * 704, i / 2 * 396, 704, 396));
            }
        }
        var sheet = new RenderTargetBitmap(1408, 1980, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(contact);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(sheet));
        using (var output = File.Create(Path.Combine(dest, "scenes.png"))) png.Save(output);

        var fx = Path.Combine(Path.GetTempPath(), "Arca-UI-" + Guid.NewGuid().ToString("N") + ".wav");
        WriteEffects(fx);
        var launch = new ProcessStartInfo(args[0])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        };
        foreach (var arg in new[] {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "rawvideo",
            "-pixel_format", "bgra", "-video_size", "1920x1080", "-framerate", "24", "-i", "pipe:0",
            "-i", fx, "-vf", "scale=out_color_matrix=bt709:flags=lanczos,format=yuv420p",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
            "-c:v", "libx264", "-crf", "16", "-preset", "fast", "-g", "48", "-threads", "4",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-movflags", "+faststart",
            "-metadata", "title=栖迁 Arca 1.3.0 正式版", "-metadata", "artist=MomentumWS",
            Path.Combine(dest, "Arca-1.3-Intro.mp4")
        }) launch.ArgumentList.Add(arg);
        using var process = Process.Start(launch) ?? throw new InvalidOperationException("FFmpeg could not start.");
        var buffer = new byte[Width * Height * 4];
        using (var stream = process.StandardInput.BaseStream)
        {
            for (var i = 0; i < Count; i++)
            {
                Render(i / (double)Fps);
                target.CopyPixels(buffer, Width * 4, 0);
                stream.Write(buffer);
                if (i % 120 == 0) Console.WriteLine($"Encoded frame {i} of {Count}");
            }
        }
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException("Encoding failed.");
        Console.WriteLine($"PASS video frames={Count} duration={Cuts[^1]}s");
    }

    static double Limit(double n) => Math.Clamp(n, 0, 1);
    static double Ease(double n) { n = Limit(n); return n * n * (3 - 2 * n); }
    static double Reveal(double start, double duration = .62) => 1 - Math.Pow(1 - Limit((Time - start) / duration), 4);
    static double Mix(double a, double b, double p) => a + (b - a) * p;
    static SolidColorBrush ColorOf(string hex)
    {
        if (!Palette.TryGetValue(hex, out var color))
        {
            color = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            color.Freeze();
            Palette.Add(hex, color);
        }
        return color;
    }

    static void Box(double x, double y, double w, double h, string color, double r = 0) =>
        D.DrawRoundedRectangle(ColorOf(color), null, new Rect(x, y, w, h), r, r);
    static void Line(double x, double y, double xx, double yy, string color, double width = 2) =>
        D.DrawLine(new Pen(ColorOf(color), width) {StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round}, new(x,y), new(xx,yy));
    static void Ring(double x, double y, double radius, string color, double width) =>
        D.DrawEllipse(null, new Pen(ColorOf(color), width), new(x,y), radius, radius);
    static void Dot(double x, double y, double radius, string color) =>
        D.DrawEllipse(ColorOf(color), null, new(x,y), radius, radius);
    static void PathShape(string data, string fill, string? stroke = null, double thickness = 1) =>
        D.DrawGeometry(ColorOf(fill), stroke is null ? null : new Pen(ColorOf(stroke), thickness) { LineJoin = PenLineJoin.Round }, Geometry.Parse(data));
    static void Move(double x, double y, double scale = 1)
    {
        D.PushTransform(new TranslateTransform(x, y));
        D.PushTransform(new ScaleTransform(scale, scale));
    }
    static void EndMove() { D.Pop(); D.Pop(); }
    static void Fade(double alpha, Action body)
    {
        if (alpha <= 0) return;
        if (alpha < 1) D.PushOpacity(alpha);
        body();
        if (alpha < 1) D.Pop();
    }
    static void Enter(double at, Action body, double shift = 34)
    {
        var p = Reveal(at);
        if (p <= 0) return;
        D.PushTransform(new TranslateTransform(0, shift * (1-p)));
        Fade(p,body);
        D.Pop();
    }
    static void Label(string value, double x, double y, double size, string hex, int style=1, double anchor=0)
    {
        var id = (value,size,hex,style);
        if (!TypeCache.TryGetValue(id, out var text))
        {
            var face = style switch { 2 => "Segoe UI", 3 => "Consolas", _ => "Microsoft YaHei UI" };
            text = new FormattedText(value, Chinese, FlowDirection.LeftToRight, new Typeface(new FontFamily(face), FontStyles.Normal,
                style == 0 || style == 3 ? FontWeights.Normal : FontWeights.Bold, FontStretches.Normal), size, ColorOf(hex), 1);
            TypeCache[id]=text;
        }
        var left = x - text.Width * anchor;
        if (left < 0 || left + text.Width > Width) throw new InvalidDataException("Text outside composition: "+value);
        D.DrawText(text, new Point(left, y));
    }
    static void Glow(double x,double y,double r,string color, double opacity)
    {
        var rgb = ColorOf(color).Color;
        var wash = new RadialGradientBrush(rgb,Color.FromArgb(0,rgb.R,rgb.G,rgb.B)) { Opacity = opacity };
        D.DrawEllipse(wash, null, new(x,y), r,r);
    }
    static void DrawScene(int i, double elapsed, double seconds)
    {
        Time=elapsed;
        Dark = i is 2 or 5 or 8;
        Box(0,0,Width,Height, Dark ? "#091D36" : i is 0 or 9 ? White : "#F6F9FF");
        if (i is 0 or 9)
        {
            Glow(CompactCover?1068:1370,530,CompactCover?604:808,"#C8E7FF",.80);
            Glow(CompactCover?1020:1180,620,CompactCover?465:634,"#BCD6FF",.43);
        }
        else
        {
            if (!Dark) Glow(1620,440,890,"#D6E8FF",.74);
            else Glow(1440,410,940,"#163C64",.66);
            Folder(90,51,.16,1);
            Label("栖迁 Arca",151,48,30,Fg);
            Line(313,54,313,86,Dark?"#365675":"#C2D1E6");
            Label("1.3.0",340,48,28,Sub,2);
            Label(Sections[i],1828,48,29,Sub,1,1);
        }
        switch (i)
        {
            case 0: Opening();break;
            case 1: Home();break;
            case 2: Catalog();break;
            case 3: Find();break;
            case 4: Select();break;
            case 5: Bundle();break;
            case 6: Extract();break;
            case 7: Options();break;
            case 8: Check();break;
            case 9: End();break;
        }
        if (i is >0 and <9)
        {
            Box(0,0,Width,5,Dark?"#234161":"#DEE8F8");
            Box(0,0,Width*seconds/Cuts[^1],5,Dark?Sky:Blue);
        }
    }
}
