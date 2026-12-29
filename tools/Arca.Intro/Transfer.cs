using System.Windows;
using System.Windows.Media;

namespace Arca.Intro;

internal static partial class Film
{
    static void Bundle()
    {
        Enter(.2,()=>Heading("一份 .arca 文件，装好三项设置",98,139,66,Fg));
        Frame("settings-backup",new Rect(10,68,796,359),96,329,1040,.3,()=>{
            Spotlight(new(35,335,373,45),1.05,3.16);
            Spotlight(new(409,335,375,45),3.18,5.5);
        });
        for(var i=0;i<3;i++)
        {
            var q=Ease((Time-1.1-i*.39)/1.04);
            var x=Mix(1125,1460,q);
            var y=Mix(615,445,q)-171*Math.Sin(q*Math.PI);
            Fade(Math.Sin(Math.PI*q),()=>{
                D.PushTransform(new RotateTransform(-12 + 26*q,x,y));
                Box(x-34,y-43,68,86,White,7);
                Box(x-21,y-23,31,6,"#6999EC",3);
                Box(x-21,y-6,43,6,"#BDD6FF",3);
                Box(x-21,y+11,38,6,"#BDD6FF",3);
                D.Pop();
            });
        }
        Enter(.5,()=>Folder(1286,390,1.38,Reveal(1.05,2.3)));
        Enter(2.53,()=>Label("创作工具.arca",1469,730,49,White,1,.5));
        Enter(3.4,()=>Label("可选密码加密",1469,819,33,Aqua,1,.5));
        Foot("示例数据  /  备份文件请保存到重装后仍能访问的磁盘");
    }
    static void Extract()
    {
        Enter(.2,()=>Heading("到了新电脑，先校验再提取",96,139,66,Fg));
        Frame("review-package",new Rect(8,52,984,257),102,276,1716,.23,()=>{
            Spotlight(new(150,75,636,42),.77,1.86);
            Spotlight(new(152,199,105,41),2.02,3.33);
            Spotlight(new(116,245,656,46),3.47,4.21);
            Spotlight(new(28,121,117,44),4.35);
            Pointer(422,269,86,150,4.94,.68);
        });
        for (int j=0;j<3;j++)
        {
            var i=j;
            var x=108+i*587;
            var captions=new[]{"打开备份","核对提取目录","校验文件"};
            var time=new[]{.9,2.5,4.5}[i];
            Enter(time,()=>{
                Box(x,811,64,5,Blue,2.5);
                Label(captions[i],x+88,778,42,Ink);
            });
        }
        Foot("默认提取到独立目录，注册表保存为 JSON");
    }
    static void Options()
    {
        Enter(.2,()=>Heading("写回软件之前，先核对这三项",97,142,66,Fg));
        Frame("review-environment",new Rect(10,178,980,128),105,290,1708,.34,()=>{
            Spotlight(new(28,198,132,43),1.02);
        });
        var rows=new[]{("文件冲突","保留原文件或先留副本"),("注册表","逐项确认写入"),("系统入口","按需重建开始菜单")};
        for(int i=0;i<rows.Length;i++)
        {
            var n=i;
            var x=108+i*580;
            Enter(1.36+i*.57,()=>{
                Line(x,619,x+515,619,"#B4C9E3");
                var u=Ease((Time-1.41-n*.57)/.50);
                Line(x,619,x+119*u,619,Blue,5);
                Label(rows[n].Item1,x,668,37,Text);
                Label(rows[n].Item2,x,755,46,Ink);
            });
        }
        Foot("有服务或驱动的软件请先用原厂安装器部署，按许可重新登录或激活");
    }
    static void Computer(double x,double y,double scale,double fill,bool right)
    {
        Move(x,y,scale);
        Box(170,259,70,47,"#5A8CBA",2);
        Box(109,302,190,12,"#AECEED",6);
        Box(0,0,410,271,"#A7CDF3",19);
        Box(8,8,394,255,"#122D4C",13);
        var c=right ? Aqua : Sky;
        Fade(fill,()=>{
            Box(36,35,323,17,c,5);
            for(int i=0;i<3;i++)
            {
                Box(39,84+i*54,80+i*16,13,"#6A8DAB",5);
                Box(186,82+i*54,150,16,"#204362",8);
                var knob=new[]{.63,.30,.83}[i];
                Box(186,82+i*54,147*knob,16,c,8);
                Dot(186+147*knob,90+i*54,12,White);
            }
        });
        EndMove();
    }
    static void Check()
    {
        Enter(.27,()=>Heading("换一台电脑，缩放还是 125%",95,139,66,White));
        Enter(.4,()=>Computer(137,331,1.21,1,false));
        Enter(.6,()=>Computer(1298,331,1.21,Reveal(2.5,.8),true));
        Enter(.76,()=>{
            Line(685,484,1252,484,"#3A5D7A",3);
            var u=Ease((Time-.82)/1.93);
            Line(685,484,Mix(685,1252,u),484,Aqua,4);
            Dot(Mix(685,1252,u),484,9,Aqua);
            Label("State.arca",966,389,40,Sky,3,.5);
        });
        CheckMark(1758,343,46,2.8,Aqua);
        Enter(.45,()=>Label("源电脑",385,776,41,Sky,1,.5));
        Enter(.72,()=>Label("目标电脑",1548,776,41,Aqua,1,.5));
        Enter(2.83,()=>Label("中文资料",968,595,38,White,1,.5));
        Enter(3.2,()=>Label("窗口布局",968,657,38,White,1,.5));
        Enter(3.57,()=>Label("125%  缩放",968,719,38,White,1,.5));
        Foot("跨机实测示意  /  两台独立 Windows，测试程序从新位置启动并读回资料");
    }
    static string[] ReleaseCode = [];
    static void DrawCode(int centerX, int centerY)
    {
        var modules=ReleaseCode.Length;
        var cell=538/modules;
        var w=cell*modules;
        var left=centerX-w/2;
        var top=centerY-w/2;
        Box(left-6,top+12,w+12,w+12,"#110E4280",29);
        Box(left-4,top-4,w+8,w+8,White,24);
        for(int row=0; row<modules; row++)
        {
            var line=ReleaseCode[row];
            for(int col=0; col<modules;)
            {
                if (line[col]=='0') { col++; continue; }
                var first=col;
                while (col<modules && line[col]=='1') col++;
                Box(left+first*cell,top+row*cell,(col-first)*cell,cell,Ink);
            }
        }
    }

    static void End()
    {
        Enter(.16,()=>Folder(113,145,.64,Reveal(.31,.66)));
        Enter(.24,()=>Heading("栖迁 Arca 1.3.0",102,340,104,Ink));
        Enter(.54,()=>Heading("正式版现已开放下载",109,512,57,Blue));
        Enter(.84,()=>{
            Label("Windows x64    /    GPL-3.0-only",114,663,35,Text,2);
            Label("github.com/MomentumWS/Arca",114,747,44,Ink,3);
        });
        Fade(Reveal(.10,.42),()=>DrawCode(1462,458));
        Enter(.74,()=>Label("扫码打开 GitHub 发行页",1462,762,39,Ink,1,.5));
        Enter(1.08,()=>{
            Label("MomentumWS",113,941,33,Blue,2);
            Label("仅迁移有权使用的软件和资料",1810,944,30,Text,0,1);
        });
    }
}
