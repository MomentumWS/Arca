using System.IO;
using System.Text;

namespace Arca.Intro;

internal static partial class Film
{
    // Only original interface foley. Shape noise into a moving paper swish and a key press.
    static void WriteEffects(string path, string? stems = null)
    {
        const int rate=48000;
        var random=new Random(27121);
        var samples=new double[(int)(Cuts[^1]*rate)*2];
        var clicks = stems is null ? null : new double[samples.Length];
        void Noise(double at,double duration,double intensity,double filterA,double filterB,bool click,double pan)
        {
            var first=(int)(at*rate);
            var a=0d;
            var b=0d;
            for(int i=0;i<duration*rate;i++)
            {
                var t=i/(duration*rate);
                var value=random.NextDouble()*2-1;
                a+=(value-a)*filterA;
                b+=(value-b)*filterB;
                var env=click ? Math.Exp(-7*t)*Ease(t/.025) : Math.Pow(Math.Sin(Math.PI*t),3.8);
                var k=intensity*(a-b)*env;
                var side=click?pan:pan*(2*t-1);
                if (first+i >= samples.Length/2) break;
                samples[(first+i)*2]+=k*(1-side*.48);
                samples[(first+i)*2+1]+=k*(1+side*.48);
                if (click && clicks != null)
                {
                    clicks[(first+i)*2]+=k*(1-side*.48);
                    clicks[(first+i)*2+1]+=k*(1+side*.48);
                }
            }
        }
        void Tap(double at,double volume)
        {
            Noise(at,.056,volume,.34,.19,true,.18);
            Noise(at+.013,.105,volume*1.3,.081,.013,true,.25);
            Noise(at+.081,.038,volume*.7,.27,.12,true,.23);
        }
        foreach(var cut in Cuts.Skip(1).SkipLast(1)) Noise(cut-.055,.58,.66,.040,.012,false,.77);
        foreach(var stamp in new[]{.39,1.02,6.44,9.04,12.1,12.9,13.75,14.6,16.67,16.91,17.14,17.38,18.4,20.7,23.22,24.92,29.25,30.1,30.85,35.18,36.57,38.94,41.36,41.93,42.50,48.83,49.2,49.57,52.85})
            Tap(stamp,stamp is 24.92 or 38.94 or 9.04 or 20.7 ? .57 : .26);
        Noise(46.9,1.96,.27,.038,.005,false,1);
        var peak=samples.Max(x=>Math.Abs(x));
        short Level(double value) => checked((short)Math.Round(10500*value/peak));
        void WriteWav(string filename, Func<int, short> value)
        {
            using var writer = new BinaryWriter(new BufferedStream(File.Create(filename)), Encoding.ASCII);
            writer.Write("RIFF"u8); writer.Write(36+samples.Length*2);
            writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
            writer.Write(rate); writer.Write(rate*4); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(samples.Length*2);
            for (var i=0; i<samples.Length; i++) writer.Write(value(i));
        }
        WriteWav(path, i => Level(samples[i]));
        if (stems != null && clicks != null)
        {
            WriteWav(Path.Combine(stems,"A1-Clicks.wav"), i => Level(clicks[i]));
            // Subtract quantized samples so the sum is bit-exact even for simultaneous cues.
            WriteWav(Path.Combine(stems,"A2-Movement.wav"), i => checked((short)(Level(samples[i])-Level(clicks[i]))));
        }
    }
}
