using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var destination = Path.GetFullPath(args.Length == 1 ? args[0] : "src/AppPort.Desktop/Assets");
        Directory.CreateDirectory(destination);
        var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
        var images = sizes.Select(Render).ToArray();
        using (var file = File.Create(Path.Combine(destination, "Arca.ico")))
        using (var writer = new BinaryWriter(file))
        {
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)images.Length);
            var offset = 6 + images.Length * 16;
            for (var i = 0; i < images.Length; i++)
            {
                writer.Write((byte)(sizes[i] == 256 ? 0 : sizes[i])); writer.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
                writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
                writer.Write(images[i].Length); writer.Write(offset); offset += images[i].Length;
            }
            foreach (var bytes in images) writer.Write(bytes);
        }
        File.WriteAllBytes(Path.Combine(destination, "Arca.png"), Render(512));
        File.WriteAllText(Path.Combine(destination, "Arca.svg"), """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256"><rect x="8" y="8" width="240" height="240" rx="56" fill="#EFF4FF"/><path d="M48 90 Q48 74 64 74 H103 Q109 74 115 80 L127 92 H192 Q208 92 208 108 V176 Q208 192 192 192 H64 Q48 192 48 176Z" fill="#9DB8F6"/><rect x="48" y="104" width="160" height="88" rx="14" fill="#5277E3"/><path d="M102 148 H153 M139 134 L153 148 L139 162" fill="none" stroke="white" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/></svg>
            """);
        Console.WriteLine("Generated Arca.ico / Arca.png / Arca.svg");
    }

    private static byte[] Render(int size)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(size / 256d, size / 256d));
            context.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(239, 244, 255)), null,
                new Rect(8, 8, 240, 240), 56, 56);
            context.DrawGeometry(new SolidColorBrush(Color.FromRgb(157, 184, 246)), null,
                Geometry.Parse("M48,90 Q48,74 64,74 L103,74 Q109,74 115,80 L127,92 L192,92 Q208,92 208,108 L208,176 Q208,192 192,192 L64,192 Q48,192 48,176 Z"));
            context.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(82, 119, 227)), null, new Rect(48, 104, 160, 88), 14, 14);
            var arrow = new Pen(Brushes.White, 9)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            context.DrawGeometry(null, arrow, Geometry.Parse("M102,148 L153,148 M139,134 L153,148 L139,162"));
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream(); encoder.Save(output); return output.ToArray();
    }
}
