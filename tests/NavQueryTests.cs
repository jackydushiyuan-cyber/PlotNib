using System;
using PlotNib;

static class NavQueryTests {
    static void Check(bool pass){if(!pass)throw new Exception("navigation assertion failed");}
    static void Reject(string code,NavRequest request){
        try{NavQuery.Parse(request);}
        catch(NavError e){Check(e.Code==code);return;}
        throw new Exception("Expected "+code);
    }
    static void Main(){
        var a=NavQuery.Parse(new NavRequest{query=@"打开「D:\样图\首层.dwg」，切到「PN-A2」布局，定位文字「LOBBY」"});
        Check(a.File==@"D:\样图\首层.dwg"&&a.Layout=="PN-A2"&&a.Match("text","lobby")&&!a.Match("block","LOBBY"));
        var b=NavQuery.Parse(new NavRequest{query="在模型里，查找图块 电机"});
        Check(b.Layout=="Model"&&b.Match("block","电机")&&!b.Match("text","电机"));
        Check(NavQuery.Parse(new NavRequest{layout="Model",query="在模型里，查找文字 设备间"}).Layout=="Model");
        Check(NavQuery.Parse(new NavRequest{layout="模型",query="切到 Model，定位图块 电机"}).Layout=="Model");
        Check(NavQuery.Parse(new NavRequest{query="切到布局 A2，选中 #2ce"}).Value=="2CE");
        Check(NavQuery.Parse(new NavRequest{query="找办公室"}).Match("text","办公室"));
        Check(!NavQuery.Parse(new NavRequest{query="办公室"}).Match("text","综合办公室"));
        Check(NavQuery.Parse(new NavRequest{query="定位文字 *"}).Match("text","*"));
        Reject("wrong_document",new NavRequest{file="a.dwg",query="打开 b.dwg，定位 #2CE"});
        Reject("wrong_layout",new NavRequest{layout="Model",query="切到 A2，定位 #2CE"});
        Reject("invalid_handle",new NavRequest{query="句柄 2-CE"});
        Reject("invalid_query",new NavRequest{query="定位文字"});
        Reject("invalid_query",new NavRequest{query="A\nERASE"});
        Reject("invalid_query",new NavRequest{query="A",text="B"});
        Console.WriteLine("Navigation query tests passed.");
    }
}
