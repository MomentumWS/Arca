using System.Windows;
using System.Windows.Media;

namespace Arca.Intro;

internal static partial class Film
{
    static void Bundle()
    {
        Enter(.2,()=>Heading("三项设置，打包成一个文件。",98,139,66,Fg));
        Frame("settings-backup",new Rect(0,0,816,423),96,316,1000,.3,()=>{
            Spotlight(new(35,335,373,45),1.05,3.16);
            Spotlight(new(409,335,375,45),3.18,5.5);
        });
        for(var i=0;i<3;i++)
        {
            var q=Ease((Time-1.1-i*.39)/1.04);
            var x=Mix(1092,1460,q);
            var y=Mix(603,436,q)-125*Math.Sin(q*Math.PI);
            Fade(Math.Sin(Math.PI*q),()=>{
                Box(x-34,y-43,68,86,White,7);
                Box(x-21,y-23,31,6,"#6999EC",3);
                Box(x-21,y-6,43,6,"#BDD6FF",3);
                Box(x-21,y+11,38,6,"#BDD6FF",3);
            });
        }
        Enter(.5,()=>Folder(1286,390,1.38,Reveal(1.05,2.3)));
        Enter(2.53,()=>Label("创作工具.arca",1469,730,49,White,1,.5));
        Enter(3.4,()=>Label("可选密码加密",1469,819,33,Aqua,1,.5));
        Foot("示例数据  /  选择重装后仍可访问的磁盘，单独保管密码。");
    }
    static void Extract()
    {
        Feature("到了新电脑，","先查看备份。","核对资料和目标目录，","默认提取到独立的文件夹。");
        Frame("review-package",new Rect(0,0,1000,720),695,138,1110,.28,()=>{
            Spotlight(new(150,75,636,42),.94,2.25);
            Spotlight(new(152,199,105,41),2.3,3.93);
            Spotlight(new(28,121,117,44),3.96);
            Pointer(440,282,86,150,4.94,.95);
        });
        Foot("校验会检查备份内容。请只打开来源可信的文件。");
    }
    static void Options()
    {
        Enter(.2,()=>Heading("需要写回时，逐项确认。",97,142,66,Fg));
        Frame("review-environment",new Rect(10,178,980,128),105,290,1708,.34,()=>{
            Spotlight(new(28,198,132,43),1.02);
        });
        var rows=new[]{("文件冲突","默认保留已有内容"),("注册表","默认导出 JSON"),("系统入口","按需重建开始菜单")};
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
        Foot("请使用原厂安装器部署依赖，并按许可重新登录或激活。");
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
        Enter(.27,()=>Heading("换了路径，设置还在。",95,139,66,White));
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
        Foot("跨机实测示意  /  隔离测试程序从开始菜单启动，读取迁移后的资料与设置。");
    }
    static void End()
    {
        var u=Reveal(.25,.83);
        Folder(960-135*(.65+.16*u),222+35*(1-u),.65+.16*u,u);
        Enter(.4,()=>Heading("栖迁 Arca",960,446,105,White,1,.5));
        Enter(.69,()=>Heading("带走设置，也带走你的工作习惯。",960,620,48,Sky,1,.5));
        Enter(1.1,()=>{
            Label("1.3  功能预览    /    Windows x64    /    MomentumWS",960,784,32,White,1,.5);
            Label("github.com/MomentumWS/Arca",960,844,32,"#BBCEE8",3,.5);
        });
        Enter(1.54,()=>Label("仅迁移有权使用的软件和资料。",960,970,26,"#AEC5DF",0,.5));
        Fade(Ease((Time-5.48)/.52),()=>Box(0,0,Width,Height,"#091D36"));
    }
}
