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
    static void Orbits(double cx,double cy,double size)
    {
        for (var i=0;i<3;i++)
        {
            var r=size*(.58+i*.21);
            Ring(cx,cy,r,"#293966B2",1.6);
            var angle = i*2.55 + (Time*.33)*(i==1 ? -1 : 1);
            Dot(cx+Math.Cos(angle)*r,cy+Math.Sin(angle)*r,6+i*1.4,i==0?White:i==1?Aqua:Sky);
        }
        for(var i=0;i<60;i++)
        {
            var a=i*Math.PI/30;
            var inner=size-(i%5==0?18:7);
            Line(cx+inner*Math.Cos(a),cy+inner*Math.Sin(a),cx+size*Math.Cos(a),cy+size*Math.Sin(a),"#604174B1",2);
        }
    }
    static void Opening()
    {
        const double x=1362, y=529;
        Orbits(x,y,373);
        var size=1.31+.17*Reveal(0,.95);
        Folder(x-135*size, y-82*size+6*Math.Sin(Time*1.6),size,Reveal(.22,1.02));
        Enter(.04,()=>Label("MomentumWS",114,164,35,Sky,2));
        Enter(.24,()=>Heading("栖迁 Arca",102,325,133,White));
        Enter(.52,()=>Heading("换一台电脑。",111,556,67,"#BEDCFF"));
        Enter(.86,()=>Heading("带走熟悉的设置。",111,657,67,White));
        Enter(1.24,()=>{
            Box(115,889,64,5,Sky);
            Label("1.3  功能预览",204,865,34,Sky);
        });
    }
    static void Feature(string line1,string line2,string detail,string? more=null)
    {
        Enter(.21,()=>Heading(line1,101,303,68,Fg));
        Enter(.42,()=>Heading(line2,101,393,68,Accent));
        Enter(.75,()=>{
            Box(105,542,62,5,Accent);
            Label(detail,103,590,32,Sub,0);
            if(more!=null)Label(more,103,642,32,Sub,0);
        });
    }
    static void Foot(string text)
    {
        Enter(.8,()=>{
            Line(99,987,135,987,Accent,4);
            Label(text,157,964,28,Sub,0);
        },15);
    }
    static void Frame(string name,Rect region,double x,double y,double w,double at=.2,Action? overlay=null)
    {
        var p=Reveal(at,.79);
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
        Feature("重装之前，","先做一份备份。","扫描本机软件，","也能直接查找某款软件的设置。");
        Frame("welcome-minimum",new Rect(0,0,980,660),691,160,1125,.17,()=>{
            Spotlight(new(130,228,720,126),1.09,2.45);
            Spotlight(new(493,510,138,43),2.71);
            Pointer(805,358,568,534,4.04,.86);
        });
        Foot("首页也可以直接打开已有的 .arca 文件。");
    }
    static void Catalog()
    {
        var p=Ease((Time-.4)/1.1);
        Label(((int)Math.Round(22+28*p)).ToString(),104,220,305,White,2);
        Enter(.61,()=>Heading("款软件的位置规则",118,631,50,Sky));
        Enter(1.19,()=>Heading("本次新增 28 款",121,717,34,Sub,0));
        var rows=new[] { ("Blender","用户偏好"),("Krita","笔刷预设"),("KiCad","快捷键"),("PowerToys","自定义窗口分区") };
        for(var i=0;i<rows.Length;i++)
        {
            int pos=i;
            Enter(.27+i*.28,()=>{
                var y=230+pos*151;
                var active=Ease((Time-.8-pos*.83)/.25)*(pos==3 ? 1 : 1-Ease((Time-1.62-pos*.83)/.30));
                Fade(active,()=>{Box(783,y,1021,134,"#153D60",4);Box(783,y,7,134,Aqua);});
                Label(rows[pos].Item1,833,y+32,50,White,2);
                Label(rows[pos].Item2,1756,y+40,40,Sky,1,1);
                Line(783,y+142,1804,y+142,"#31516F",1.5);
            },20);
        }
        Foot("规则按常见位置查找。实际可用的项目取决于软件版本和保存路径。");
    }
    static void Find()
    {
        Feature("只想找回","一款软件的设置？","输入软件名，","查看它通常把资料存在哪里。");
        Frame("rules-blender",new Rect(0,0,940,680),707,135,1100,.25,()=>{
            Spotlight(new(34,126,259,38),.98,2.06);
            Spotlight(new(329,189,563,154),2.16,3.83);
            Spotlight(new(762,22,159,46),3.91);
            Pointer(563,289,861,51,4.94,.84);
        });
        Foot("安装清单里找不到软件时，也能查找保留在标准目录里的设置。");
    }
    static void Select()
    {
        Enter(.21,()=>Heading("哪些要带走，由你勾选。",98,140,66,Fg));
        var checkedNow=Time>=2.92;
        Frame(checkedNow?"main-minimum":"two-settings",new Rect(350,118,675,481),104,275,928,.23,()=>{
            Spotlight(new(371,450,639,59),1.35,3.9);
            Pointer(666,571,389,471,2.92,.75);
        });
        Enter(.49,()=>Label("以编辑器为例",1160,297,42,Text));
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
        Foot("示例数据  /  可以手动添加项目、素材和导出的文件。");
    }
}
