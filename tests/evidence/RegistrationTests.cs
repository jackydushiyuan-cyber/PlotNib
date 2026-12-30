// Synthetic geometry only. No AutoCAD references, drawings or project folders.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PlotNib;

internal static class RegistrationTests {
    static int count;
    static void Check(bool ok,string why){
        if(!ok)throw new InvalidDataException(why);
        count++;
    }
    static string Num(double x){return x.ToString("R",CultureInfo.InvariantCulture);}
    static void Reject(string plan){
        try{WindowRegistration.Setup("L1",plan,"0,900,0");}
        catch(InvalidDataException){count++;return;}
        throw new InvalidDataException("Invalid registration accepted "+plan);
    }
    static WindowInput Span(string id,double x,double y,double ux,double uy,double left,double right,double offset){
        return new WindowInput{Handle=id,Name="",Layer="",Kind="StaticBlock",Reason="",Usable=true,Proxy=false,
            X1=x+ux*left-uy*offset,Y1=y+uy*left+ux*offset,
            X2=x+ux*right-uy*offset,Y2=y+uy*right+ux*offset,Divisions=new[]{.3,.6}};
    }
    static List<WindowRow> Review(WindowRegistration settings,WindowInput[] plan,WindowInput[] front){
        return WindowReviewModel.Suggest("P","F",settings,plan,front,new List<string>());
    }
    static void Views(){
        var ctx=WindowRegistration.Setup("L1","0,0,0","0,900,0");
        var p=Span("A",0,0,1,0,50,1550,0);p.ViewHint="plan";
        var f=Span("B",0,900,1,0,50,1550,0);f.ViewHint="front";
        Check(Review(ctx,new[]{p},new[]{f}).Single().Status=="exact","Valid view order");
        ctx.Plan=ctx.MeasurePlan(p);ctx.Front=ctx.MeasureFront(f);
        var saved=WindowRegistration.Read(ctx.Save());
        var reversed=WindowRegistration.Setup("L1","0,900,0","0,0,0");
        var rows=Review(reversed,new[]{f},new[]{p});
        Check(rows.Count==2&&rows.All(r=>r.Status=="unsupported"),"Swapped sheets cannot be paired");
        Check(reversed.MeasurePlan(f)==null&&reversed.MeasureFront(p)==null,"Manual confirmation obeys view roles");
        f.ViewHint="plan";
        rows=Review(ctx,new[]{p},new[]{f});
        Check(rows.Any(r=>r.PlanHandle=="A"&&r.Status=="blocked"),"Wrong view on one side reserves the other");
        Check(WindowReviewModel.Compare(saved,p,f,false).Status=="unsupported","Recheck a changed expression");
        f.ViewHint="unknown";
        Check(Review(ctx,new[]{p},new[]{f}).Single().Status=="exact","Generic rectangular window has no forced role");
    }
    static void Rotation(int degrees){
        const double x=112345678.912345,y=-912345678.125;
        double radians=degrees*Math.PI/180,ux=Math.Cos(radians),uy=Math.Sin(radians);
        // Second origin moves 5000 along the same facade and 1700 perpendicular to it.
        string plan=Num(x)+","+Num(y)+","+Num(degrees)+"|"+
            Num(x+ux*5000-uy*1700)+","+Num(y+uy*5000+ux*1700)+","+Num(degrees);
        var context=WindowRegistration.Setup("L1",plan,"0,900,0");
        var p=new[]{Span("A",x,y,ux,uy,200,2000,0),Span("B",x,y,ux,uy,3500,5100,1700)};
        var f=new[]{Span("D",0,900,1,0,3500,5100,0),Span("C",0,900,1,0,200,2000,0)};
        var rows=Review(context,p,f);
        Check(rows.Count==2&&rows.All(r=>r.Status=="exact")&&rows.Single(r=>r.PlanHandle=="B").FrontHandle=="D",
            "Parallel registration or reversed input order, angle "+degrees);
        foreach(var row in rows){
            var a=p.Single(v=>v.Handle==row.PlanHandle);var b=f.Single(v=>v.Handle==row.FrontHandle);
            var pair=new WindowRegistration{Scope=context.Scope,PlanAxis=row.PlanAxis,FrontAxis=row.FrontAxis,
                Plan=row.Plan,Front=row.Front};
            var saved=WindowRegistration.Read(pair.Save());
            Check(WindowReviewModel.Compare(saved,a,b,false).Status=="current","Reloading the selected wall row");
            Check(WindowReviewModel.Compare(saved,null,b,false).Status=="missing","Deleted anchor");
            Check(WindowReviewModel.Compare(saved,a,b,true).Status=="recheck","Identity after revision change");
        }
        var duplicate=new[]{p[0],Span("B",x,y,ux,uy,200,2000,1700)};
        rows=Review(context,duplicate,new[]{f[1]});
        Check(rows.Count==3&&rows.All(r=>r.Status=="ambiguous"),"Two parallel walls share one projected interval");
        p[1].Divisions=null;
        Check(Review(context,p,f).Any(r=>r.Status=="boundary"&&r.PlanHandle=="B"),"Unknown partitions");
        f[0].X1+=100;f[0].X2+=100;
        Check(Review(context,p,f).Any(r=>r.Status=="review"&&r.PlanHandle=="B"),"Offset concealed by unknown partitions");
        p[1].Mirrored=true;p[1].Usable=false;
        Check(Review(context,p,f).Any(r=>r.Status=="blocked"&&r.FrontHandle=="D"),"Mirror must stay unresolved");
    }
    static void Main(){
        Reject("0,0,0|5000,0,0");
        Reject("0,0,0|5000,1,0");
        Reject("0,0,0|0,1000,180");
        Reject("0,0,0|0,1000,0.1");
        Reject(String.Join("|",Enumerable.Range(0,17).Select(i=>"0,"+(i*100)+",0")));
        Check(WindowRegistration.Setup("L1","0,0,0|5000,1500,360","0,900,0").Multiple,"0 and 360 degrees");
        Views();
        for(int degrees=-360;degrees<=360;degrees++)Rotation(degrees);
        Console.WriteLine("PASS "+count+" registration checks at 721 angles");
    }
}
