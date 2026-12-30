// Standalone C# 5 test executable. Compile with src/WindowMatching.cs only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PlotNib;

internal static class WindowMatchingTests {
    const string Scope="L1/south";
    static readonly double[] Half={0.5};
    static WindowSpan W(double x,double width=1500,string scope=Scope) {
        return new WindowSpan(scope,x,x+width,Half);
    }
    static void Check(bool ok,string detail) {
        if(!ok)throw new Exception(detail);
    }
    static void Reject(Action action,string detail) {
        try {action();}catch(ArgumentException){return;}
        throw new Exception("Should have rejected "+detail);
    }
    static void Equal(double value,double expected) {
        Check(Math.Abs(value-expected)<1e-7,"numeric mismatch "+value+" vs "+expected);
    }
    static void Batch(string name,Action test) {
        test(); Console.WriteLine("OK "+name);
    }
    static WindowMatchResult Run(WindowSpan a,WindowSpan b) {
        return WindowMatching.Suggest(new[]{a},new[]{b});
    }
    static void Control() {
        var a=W(1500);var b=W(4500);
        var r=WindowMatching.Suggest(new[]{a,b},new[]{b,a});
        Check(r.Exact.Length==2 && r.Exact[0].Plan==0 && r.Exact[0].Front==1 &&
            r.Exact[1].Plan==1 && r.Exact[1].Front==0 && r.Review.Length==0,"input order");
        var moved=Run(W(1800),a);
        Check(moved.Review.Length==1 && moved.Exact.Length==0,"300 mm move");
        Equal(moved.Review[0].LeftDelta,-300);Equal(moved.Review[0].RightDelta,-300);
        Equal(moved.Review[0].WidthDelta,0);
        Equal(Run(W(1500,1800),W(1500,1700)).Review.Single().WidthDelta,-100);
        Check(Run(a,W(1800.1)).PlanStatus.Single()=="unmatched","over review limit");
        Check(Run(W(0,100),W(250,100)).PlanStatus.Single()=="unmatched","disjoint near spans");
        Check(Run(a,W(1500.009)).Exact.Length==1 && Run(a,W(1500.011)).Review.Length==1,"length tolerance");
        Check(Run(W(-1000),W(-1000)).Exact.Length==1,"negative stations");
        Check(Run(a,W(1500,1500,"L2/south")).PlanStatus.Single()=="unmatched","floor mismatch");
        Check(Run(a,W(1500,1500,"L1/north")).FrontStatus.Single()=="unmatched","elevation mismatch");
        var strict=WindowMatching.Suggest(new[]{a},new[]{W(1800)},reviewMm:0);
        Check(strict.Exact.Length==0 && strict.Review.Length==0 && strict.PlanStatus[0]=="unmatched","strict mode");
        var solo=WindowMatching.Suggest(new[]{a,b},new WindowSpan[0]);
        Check(solo.PlanStatus.All(s=>s=="unmatched") && solo.FrontStatus.Length==0,"no front");
        Check(WindowMatching.Suggest(new WindowSpan[0],new WindowSpan[0]).Exact.Length==0,"both empty");
    }
    static void Projection() {
        var a=WindowSpan.Project(Scope,100,200,3,4,1000,1400,1900,2600,Half);
        var b=WindowSpan.Project(Scope,10000,0,10,0,11500,900,13000,900,Half);
        Equal(a.Left,1500);Equal(a.Right,3000);
        Check(Run(a,b).Exact.Length==1,"non-unit rotated and translated views");
        var reversed=WindowSpan.Project(Scope,10000,5000,0,-2.2,10000,2000,10000,3500,new[]{0.1,0.4});
        Check(Run(reversed,new WindowSpan(Scope,1500,3000,new[]{0.6,0.9})).Exact.Length==1,"reverse asymmetric");
        Equal(reversed.Left,1500);Equal(reversed.Right,3000);
        Equal(reversed.Divisions[0],0.6);Equal(reversed.Divisions[1],0.9);
        Check(!WindowSpan.Project(Scope,0,0,1,0,2,0,1502,1,Half).Usable,"oblique endpoints");
        Check(!WindowSpan.Project(Scope,0,0,0,0,2,0,1502,0,Half).Usable,"zero axis");
        Check(!WindowSpan.Project(Scope,0,0,0,double.NaN,2,0,1502,0,Half).Usable,"unknown axis");
        Check(!WindowSpan.Project(Scope,0,0,1,0,2,0,1502,0,Half,mirrored:true).Usable,"mirrored insert");
    }
    static void Divisions() {
        var x=W(0);
        var unbroken=new WindowSpan(Scope,0,1500,new double[0]);
        Check(Run(unbroken,unbroken).Exact.Length==1,"verified fixed pane");
        Check(Run(unbroken,x).Review.Single().DivisionChanged,"changed count");
        Check(Run(x,new WindowSpan(Scope,0,1500,new[]{0.4000})).Review.Single().DivisionChanged,"changed proportion");
        Check(Run(x,new WindowSpan(Scope,0,1500,new[]{0.500001})).Exact.Length==1,"ratio tolerance");
        double[] values={0.2,0.7};
        var span=new WindowSpan(Scope,0,1500,values);
        values[0]=0.3;
        double[] copy=span.Divisions;copy[1]=0.5;
        Check(span.Divisions.SequenceEqual(new[]{0.2,0.7}),"isolated division evidence");
    }
    static void Invalid() {
        var a=W(0);
        var invalid=new WindowSpan[]{null,W(0,-5),W(0,0),W(double.PositiveInfinity),W(double.NaN),
            W(0,1500,null), W(0,1500," "),W(0,1500," L1/south"),
            new WindowSpan(Scope,0,1500,Half,"in"),new WindowSpan(Scope,0,1500,Half,""),
            new WindowSpan(Scope,0,1500,null),new WindowSpan(Scope,0,1500,Half,complete:false),
            new WindowSpan(Scope,0,1500,Half,visible:false),new WindowSpan(Scope,0,1500,Half,mirrored:true),
            new WindowSpan(Scope,0,1500,new[]{0.6,0.4}),new WindowSpan(Scope,0,1500,new[]{0.2,0.2}),
            new WindowSpan(Scope,0,1500,new[]{0.0}),new WindowSpan(Scope,0,1500,new[]{1.0}),
            new WindowSpan(Scope,0,1500,new[]{double.NaN}),new WindowSpan(Scope,0,1500,new[]{double.PositiveInfinity})};
        foreach(var bad in invalid) {
            var p=Run(bad,a);var q=Run(a,bad);
            Check(p.PlanStatus[0]=="unsupported" && q.FrontStatus[0]=="unsupported","unsupported");
            Check(p.Exact.Length+p.Review.Length+q.Exact.Length+q.Review.Length==0,"bad evidence leaked");
        }
        var hidden=new WindowSpan(Scope,0,1500,Half,visible:false);
        Check(Run(a,hidden).PlanStatus[0]=="blocked","no valid evidence");
        var shadow=WindowMatching.Suggest(new[]{a},new[]{hidden,a});
        Check(shadow.PlanStatus[0]=="ambiguous" && shadow.FrontStatus[0]=="unsupported" &&
              shadow.FrontStatus[1]=="ambiguous" && shadow.Exact.Length==0,"hidden competitor");
        Reject(()=>WindowMatching.Suggest(null,new[]{a}),"null source");
        Reject(()=>WindowMatching.Suggest(new[]{a},null),"null destination");
        foreach(double d in new[]{-1.0,double.NaN,double.PositiveInfinity}) {
            Reject(()=>WindowMatching.Suggest(new[]{a},new[]{a},d),"tolerance");
            Reject(()=>WindowMatching.Suggest(new[]{a},new[]{a},0.01,d),"review");
        }
        Reject(()=>WindowMatching.Suggest(new[]{a},new[]{a},10,5),"inverted limits");
    }
    static void Ambiguity() {
        var a=W(0);var near=W(150);
        var differentMullion=new WindowSpan(Scope,0,1500,new[]{0.35});
        foreach(var duplicates in new[]{new[]{a,a},new[]{a,differentMullion}}) {
            var p=WindowMatching.Suggest(duplicates,new[]{a,near});
            Check(p.Exact.Length+p.Review.Length==0 && p.PlanStatus.All(s=>s=="ambiguous") &&
                p.FrontStatus[0]=="ambiguous" && p.FrontStatus[1]=="unmatched","duplicate plan reserved");
            var f=WindowMatching.Suggest(new[]{a,near},duplicates);
            Check(f.Exact.Length+f.Review.Length==0 && f.FrontStatus.All(s=>s=="ambiguous") &&
                f.PlanStatus[0]=="ambiguous" && f.PlanStatus[1]=="unmatched","duplicate front reserved");
        }
        var r=WindowMatching.Suggest(new[]{near,a},new[]{a});
        Check(r.Exact.Single().Plan==1 && r.Review.Length==0 && r.PlanStatus[0]=="unmatched","near cannot steal exact");
        r=WindowMatching.Suggest(new[]{near,a},new[]{W(75)});
        Check(r.FrontStatus[0]=="ambiguous" && r.PlanStatus.All(s=>s=="ambiguous"),"two near candidates");
        r=WindowMatching.Suggest(new[]{W(0),W(.015)},new[]{W(.009),W(.02)});
        Check(r.PlanStatus.All(s=>s=="ambiguous") && r.FrontStatus.All(s=>s=="ambiguous"),
            "overlapping tolerances are not transitive");
        r=WindowMatching.Suggest(new[]{a,W(0,1500,"L2/south")},new[]{W(0,1500,"L2/south"),a});
        Check(r.Exact.Length==2 && r.Exact[0].Front==1,"same location on different floors");
    }

    // Deliberately simple independent all-pairs oracle on small, valid observations.
    static void Oracle(WindowSpan[] p,WindowSpan[] f,double tol,double loose) {
        var result=WindowMatching.Suggest(p,f,tol,loose);
        var ps=Enumerable.Repeat("unmatched",p.Length).ToArray();
        var fs=Enumerable.Repeat("unmatched",f.Length).ToArray();
        var pairs=new Dictionary<int,int>();
        foreach(var limit in new[]{tol,loose}) {
            var links=new List<Tuple<int,int>>();
            int[] pc=new int[p.Length], fc=new int[f.Length];
            for(int i=0;i<p.Length;i++)for(int j=0;j<f.Length;j++) {
                if(ps[i]!="unmatched" || fs[j]!="unmatched" || p[i].Scope!=f[j].Scope)continue;
                if(Math.Abs(p[i].Left-f[j].Left)>limit || Math.Abs(p[i].Right-f[j].Right)>limit)continue;
                pc[i]++;fc[j]++;links.Add(Tuple.Create(i,j));
            }
            foreach(var link in links) {
                int i=link.Item1, j=link.Item2;
                if(pc[i]!=1 || fc[j]!=1)ps[i]=fs[j]="ambiguous";
                else {
                    ps[i]=fs[j]=(limit==tol && p[i].Divisions[0]==f[j].Divisions[0]) ? "exact" : "review";
                    pairs.Add(i,j);
                }
            }
        }
        Check(result.PlanStatus.SequenceEqual(ps) && result.FrontStatus.SequenceEqual(fs),"oracle state");
        Check(result.Exact.Length+result.Review.Length==pairs.Count,"oracle cardinality");
        foreach(var item in result.Exact.Concat(result.Review)) {
            Check(pairs[item.Plan]==item.Front,"oracle identity");
            Equal(item.LeftDelta,f[item.Front].Left-p[item.Plan].Left);
            Equal(item.RightDelta,f[item.Front].Right-p[item.Plan].Right);
            pairs.Remove(item.Plan);
        }
        Check(!pairs.Any(),"oracle misses");
    }
    static WindowSpan[] RandomView(Random rng) {
        return Enumerable.Range(0,rng.Next(1,45)).Select(_=>{
            double left=125*rng.Next(-4,6)+rng.Next(0,3)*.007;
            return new WindowSpan("S"+rng.Next(3),left,left+1200+100*rng.Next(3),
                new[]{rng.Next(2)==0 ? 0.4 : 0.5});
        }).ToArray();
    }
    static void Differential() {
        var rng=new Random(1701);
        for(int round=0;round<1000;round++)Oracle(RandomView(rng),RandomView(rng),0.01,300);
    }
    static void Dense(int n) {
        var p=Enumerable.Range(0,n).Select(i=>W(i*1600)).ToArray();
        int collision=n/4;
        var f=p.Reverse().Concat(new[]{p[collision]}).ToArray();
        var clock=Stopwatch.StartNew();
        var r=WindowMatching.Suggest(p,f);
        clock.Stop();
        Check(r.Exact.Length==n-1 && r.Review.Length==0 && r.PlanStatus[collision]=="ambiguous","dense");
        Check(r.Exact.All(w=>w.Plan+w.Front==n-1 && w.Plan!=collision),"dense false match");
        Console.WriteLine("Dense {0} by {1}, exact {2}, ambiguous plan 1, {3} ms",n,f.Length,r.Exact.Length,clock.ElapsedMilliseconds);
        var copies=Enumerable.Repeat(W(1500),n).ToArray();
        clock.Restart();
        r=WindowMatching.Suggest(copies,copies);
        clock.Stop();
        Check(r.Exact.Length+r.Review.Length==0 && r.PlanStatus.All(s=>s=="ambiguous")
              && r.FrontStatus.All(s=>s=="ambiguous"),"coincident");
        Console.WriteLine("Coincident {0} by {0}, all ambiguous, {1} ms",n,clock.ElapsedMilliseconds);
    }
    public static void Main(string[] args) {
        Batch("control and displacement",Control);
        Batch("rotated, offset, reversed view",Projection);
        Batch("mullions",Divisions);
        Batch("incomplete or unsupported data",Invalid);
        Batch("exclusivity and reserved ambiguity",Ambiguity);
        Batch("1000 randomized all-pairs comparisons",Differential);
        Dense(args.Contains("--stress") ? 200000 : 20000);
        Console.WriteLine("PASS window matching");
    }
}
