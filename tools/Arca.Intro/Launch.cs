using System.Windows;
using System.Windows.Media;

namespace Arca.Intro;

internal static partial class Film
{
    // Original Arca mark. Its documents, front pocket and arrow move independently.
    static void Folder(double x,double y,double scale,double open,Action? contents=null)
    {
        Move(x,y,scale);
        PathShape("M0,38 Q0,19 18,19 H83 Q91,19 98,26 L113,40 H246 Q270,40 270,61 V184 Q270,201 249,201 H22 Q0,201 0,178Z","#8CB5FF");
        if (open > 0)
        {
            D.PushTransform(new RotateTransform(-9*open,125,128));
            Box(24,68-79*open,180,112,"#B3EAFF",10);
            D.Pop();
            D.PushTransform(new RotateTransform(6*open,130,120));
            Box(67,60-105*open,171,135,White,11);
            Box(87,81-105*open,84,8,"#95B4F3",4);
            Box(87,100-105*open,117,8,"#CCDAFA",4);
            Box(87,119-105*open,68,8,"#CCDAFA",4);
            D.Pop();
        }
        contents?.Invoke();
        var front = new LinearGradientBrush(ColorOf("#659AFF").Color, ColorOf("#355ADA").Color, 77);
        D.DrawRoundedRectangle(front,null,new Rect(-2,69,274,137),21,21);
        var off = scale > .2 ? (1 - Ease(Time/.85))*-17 : 0;
        Line(96+off,138,178+off,138,White,13);
        Line(152+off,111,179+off,138,White,13);
        Line(152+off,165,179+off,138,White,13);
        EndMove();
    }
    static void CheckMark(double x,double y,double r,double t,string fill)
    {
        var p=Reveal(t,.44);
        if (p<=0) return;
        Move(x,y,p);
        Dot(0,0,r,fill);
        Line(-r*.43,0,-r*.12,r*.31,Ink,r*.13);
        Line(-r*.12,r*.31,r*.46,-r*.33,Ink,r*.13);
        EndMove();
    }
    static void Orbit(double cx, double cy, double radiusX, double radiusY, double t, bool front)
    {
        D.PushTransform(new RotateTransform(-15,cx,cy));
        D.PushClip(new RectangleGeometry(new Rect(cx-radiusX-24,front ? cy : cy-radiusY-24,
                                                 2*radiusX+48,radiusY+24)));
        D.DrawEllipse(null,new Pen(ColorOf(front ? "#79B7FF" : "#ADCFFF"),3),new Point(cx,cy),radiusX,radiusY);
        for (var i=0; i<3; ++i)
        {
            var a=t+i*Math.PI*2/3;
            var x=cx+Math.Cos(a)*radiusX;
            var y=cy+Math.Sin(a)*radiusY;
            Dot(x,y,12,White);
            Dot(x,y,9,i==1?"#4DB5FB":"#2C6CF9");
        }
        D.Pop();
        D.Pop();
    }

    static void Key(double x, double y, double w, string key, double press, double angle)
    {
        D.PushTransform(new RotateTransform(angle,x+w/2,y+41));
        Box(x,y+12,w,83,"#A5BAE1",18);
        var down = 10*Math.Exp(-Math.Pow((Time-press)/.105,2));
        Box(x,y+down,w,83,White,18);
        D.DrawRoundedRectangle(null,new Pen(ColorOf("#D0DFF9"),2),new Rect(x,y+down,w,83),18,18);
        Label(key,x+w/2,y+13+down,40,Blue,2,.5);
        D.Pop();
    }

    static void Opening()
    {
        double x=CompactCover?1068:1372, y=521, rx=CompactCover?323:445, ry=CompactCover?137:167;
        var clock=Time*.56+.8;
        var size=CompactCover?1.40:1.75+.17*Reveal(.36,.93);
        var bob=10*Math.Sin(Time*2);
        var shade=new RadialGradientBrush(ColorOf("#493664B7").Color,ColorOf("#003664B7").Color);
        D.DrawEllipse(shade,null,new Point(x,CompactCover?760:825),(CompactCover?250:370)-bob,CompactCover?34:45);
        Orbit(x,y+92,rx,ry,clock,false);
        Folder(x-135*size, y-68*size+bob, size, Reveal(.35,.92));
        Orbit(x,y+92,rx,ry,clock,true);
        Enter(.02,()=>Label("MomentumWS",114,130,43,Blue,2));
        Enter(.12,()=>Heading("栖迁 Arca",103,294,CompactCover?130:144,Ink));
        Enter(.46,()=>Heading("换一台电脑",114,531,CompactCover?66:76,Ink));
        Enter(.81,()=>Heading("带走熟悉的设置",114,634,CompactCover?66:76,Blue));
        Enter(1.16,()=>{
            Box(115,878,66,6,Blue,3);
            Label("1.3.0 正式版",206,848,43,Blue);
        });
    }

    static void Feature(string line1,string line2,string detail,string? more=null)
    {
        Enter(.21,()=>Heading(line1,101,303,68,Fg));
        Enter(.42,()=>Heading(line2,101,393,68,Accent));
        Enter(.75,()=>{
            Box(105,542,62,5,Accent);
            Label(detail,103,590,37,Sub,0);
            if(more!=null)Label(more,103,646,37,Sub,0);
        });
    }
    static void Foot(string text)
    {
        Enter(.8,()=>{
            Line(99,987,135,987,Accent,4);
            Label(text,157,962,32,Sub,0);
        },15);
    }
    static void Frame(string name,Rect region,double x,double y,double w,double at=.2,Action? overlay=null)
    {
        var p=Reveal(at,.66);
        if (p<=.001) return;
        var scale=w/region.Width;
        var h=region.Height*scale;
        Fade(p,()=>{
            Move(x+58*(1-p),y+16*(1-p));
            for (var j=1; j<=14; j++)
                Box(-j*1.65,7-j*.7,w+j*3.3,h+j*1.85,"#030A3878",16+j*1.55);
            Box(-2,-2,w+4,h+4,Dark?"#6682AA":"#D1E0F5",20);
            D.PushClip(new RectangleGeometry(new Rect(0,0,w,h),18,18));
            D.PushTransform(new ScaleTransform(scale,scale));
            var bmp=Screens[name];
            D.DrawImage(bmp, new Rect(-region.X,-region.Y,bmp.PixelWidth / 2.0,bmp.PixelHeight / 2.0));
            D.PushTransform(new TranslateTransform(-region.X,-region.Y));
            overlay?.Invoke();
            D.Pop();
            D.Pop();
            D.Pop();
            EndMove();
        });
    }
    static void Spotlight(Rect area,double at,double until=100)
    {
        var amount=Reveal(at,.45)*(1-Ease((Time-until)/.35));
        Fade(amount,()=>{
            var pen=new Pen(ColorOf("#4875F0"),2.3);
            D.DrawRoundedRectangle(ColorOf("#0A3463EF"),pen,area,9,9);
        });
    }
    static void Pointer(double fromX,double fromY,double x,double y,double click,double scale=1)
    {
        var p=Ease((Time-click+1.2)/1.2);
        Fade(Ease((Time-click+1.3)/.22)*(1-Ease((Time-click-.85)/.44)),()=>{
            var wave=Limit((Time-click)/.53);
            if(wave>0) Fade(1-wave,()=>Ring(x,y,7+wave*24,"#427DFF",2));
            var s=scale*(1-.19*Math.Exp(-Math.Pow((Time-click)/.12,2)));
            Move(Mix(fromX,x,p),Mix(fromY,y,p)-17*Math.Sin(p*Math.PI),s);
            PathShape("M0,0 L1,26 8,19 14,32 19,29 12,17 23,16 Z",Ink,White,2.2);
            EndMove();
        });
    }

    static void Home()
    {
        Feature("换机前","备份常用设置","扫描本机软件","或找回卸载后留下的设置");
        Frame("welcome-minimum",new Rect(105,127,770,446),695,194,1120,.17,()=>{
            Spotlight(new(130,228,720,126),1.09,2.45);
            Spotlight(new(493,510,138,43),2.71);
            Pointer(805,358,568,534,4.04,.82);
        });
        Enter(1.12,()=>{
            Key(111,751,142,"Ctrl",1.43,-4);
            Label("+",278,764,39,Text,2);
            Key(337,751,92,"F",1.5,4);
            Label("搜索软件",464,769,31,Text);
        });
    }

    static void Pictogram(int index, double x, double y, double k)
    {
        Move(x,y);
        var color = k > .4 ? Aqua : Sky;
        var stroke = new Pen(ColorOf(color),4) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
        if (index==0)
        {
            Ring(0,0,23,color,4);
            Ring(0,0,9,color,4);
            for (var j=0;j<8;j++)
            {
                var a=j*Math.PI/4+Time*.24;
                Line(Math.Cos(a)*25,Math.Sin(a)*25,Math.Cos(a)*31,Math.Sin(a)*31,color,5);
            }
        }
        else if (index==1)
        {
            D.PushTransform(new RotateTransform(8*Math.Sin(Time*2.2)));
            PathShape("M-10,8 L17,-25 Q25,-32 28,-23 L1,15 Z",color);
            PathShape("M-17,9 Q-28,11 -23,24 L-32,29 Q-7,34 -6,19 Z",color);
            D.Pop();
        }
        else if (index==2)
        {
            D.DrawRoundedRectangle(null,stroke,new Rect(-36,-23,72,46),8,8);
            for (var row=0;row<2;row++)
                for (var col=0;col<5;col++)
                    Dot(-24+col*12,row*11-12,3,color);
            Line(-16,12,16,12,color,4);
        }
        else
        {
            D.DrawRoundedRectangle(null,stroke,new Rect(-30,-24,60,48),5,5);
            var split=-9+9*Math.Sin(Time*2);
            Line(split,-23,split,23,color,3);
            Line(split,2,29,2,color,3);
        }
        EndMove();
    }

    static void Catalog()
    {
        var p=Ease((Time-.35)/1.2);
        Label(((int)Math.Round(22+28*p)).ToString(),111,200,307,White,2);
        Enter(.56,()=>Heading("款软件的位置规则",122,620,54,Sky));
        Enter(1.25,()=>Heading("本次新增 28 款",127,721,38,Sub,0));
        var rows=new[] { ("Blender","用户偏好"),("Krita","笔刷预设"),("KiCad","快捷键"),("PowerToys","窗口分区") };
        for(var i=0;i<rows.Length;i++)
        {
            int pos=i;
            Enter(.22+i*.22,()=>{
                var y=195+pos*169;
                var active=Ease((Time-1.37-pos*.82)/.24)*(pos==3 ? 1 : 1-Ease((Time-2.18-pos*.82)/.27));
                Fade(active,()=>{Box(770,y,1046,146,"#143B62",18);Box(770,y+20,7,106,Aqua,3);});
                Pictogram(pos,852,y+73,active);
                Label(rows[pos].Item1,939,y+35,53,White,2);
                Label(rows[pos].Item2,1760,y+43,42,active>.4 ? Aqua : Sky,1,1);
                if(pos<3)Line(790,y+157,1797,y+157,"#2A4968",1.5);
            },20);
        }
        Foot("按常用位置查找，具体内容以本机扫描结果为准");
    }

    static void Find()
    {
        Enter(.22,()=>Heading("搜一下 Blender，偏好设置在哪里？",96,136,64,Ink));
        var letters=Math.Clamp(1+(int)Math.Floor((Time-.58)/.145),1,7);
        Frame(letters==7?"rules-blender":"find-"+letters,new Rect(12,10,916,354),105,267,1710,.22,()=>{
            Spotlight(new(34,126,259,38),.72,1.81);
            Spotlight(new(329,189,563,154),1.93,3.65);
            Spotlight(new(762,22,159,46),3.9);
            Pointer(566,289,858,48,4.70,.68);
        });
        Foot("选择规则后，点“查找这款软件的设置”，再核对版本和文件位置");
    }

    static void Select()
    {
        Enter(.21,()=>Heading("选好快捷键，再带上代码片段",98,140,66,Fg));
        var checkedNow=Time>=2.92;
        Frame(checkedNow?"main-minimum":"two-settings",new Rect(350,214,675,346),104,303,984,.23,()=>{
            Spotlight(new(371,450,639,59),1.35,3.9);
            Pointer(666,386,389,471,2.92,.75);
        });
        Enter(.49,()=>Label("编辑器设置",1160,297,42,Text));
        var points=new[]{"用户设置","个人快捷键","代码片段"};
        for(var i=0;i<3;i++)
        {
            var n=i;
            var y=448+n*118;
            Enter(.79+i*.21,()=>{
                Ring(1183,y,23,"#B8C9E3",3);
                if (n<2 || checkedNow) CheckMark(1183,y,25,n==2?2.92:1.0+n*.25,"#8BE7CF");
                Label(points[n],1244,y-34,47,n==2 && !checkedNow?"#768BA7":Ink);
            });
        }
        Enter(3,()=>Label("已选 3 个位置",1160,823,37,Blue));
        Foot("示例数据  /  项目、素材和导出的文件也可以手动添加");
    }
}
