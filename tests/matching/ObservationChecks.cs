// Optional replay of bundled real-DWG observations, without loading a CAD host.
// Compile with WindowMatching.cs and /reference:System.Web.Extensions.dll.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;
using PlotNib;

internal static class ObservationChecks {
    static void Check(bool value,string detail) {if(!value)throw new Exception(detail);}
    sealed class View {
        internal readonly string[] Handles;
        internal readonly WindowSpan[] Spans;
        internal View(Row view,bool reverse) {
            Row blocks=(Row)view["blocks"];
            Handles=blocks.Keys.ToArray();
            if(reverse)Array.Reverse(Handles);
            double baseline=(string)view["sheet"]=="plan"?0:900;
            Check((string)view["units"]=="mm","fixture units");
            Spans=Handles.Select(id=>{
                Row obs=(Row)blocks[id];
                // Source values already use the shared axis. No handle or XData sent to solver.
                return new WindowSpan(Convert.ToDouble(obs["y"])==baseline?"L1/south":null,
                    Convert.ToDouble(obs["left"]),Convert.ToDouble(obs["right"]),
                    new[]{Convert.ToDouble(obs["innerRatio"])},mirrored:(bool)obs["mirrored"]);
            }).ToArray();
        }
    }
    public static int Main(string[] args) {
        if(args.Length!=1) {
            Console.Error.WriteLine("Specify the bundled observations.json");
            return 2;
        }
        Row db=(Row)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(args[0]));
        Row snapshots=(Row)db["snapshots"];
        Row bindings=(Row)db["binding"];
        var truth=bindings.Values.Cast<Row>().ToDictionary(v=>(string)v["plan"],v=>(string)v["front"]);
        string firstFront=(string)((Row)bindings["W17"])["front"];
        int runs=0, exact=0, review=0, missing=0, recreated=0, supported=0, invalid=0;
        var plans=snapshots.Where(v=>(string)((Row)v.Value)["sheet"]=="plan");
        var fronts=snapshots.Where(v=>(string)((Row)v.Value)["sheet"]=="front");
        foreach(var p in plans)foreach(var f in fronts) {
            var a=new View((Row)p.Value,false);
            var b=new View((Row)f.Value,true);
            var r=WindowMatching.Suggest(a.Spans,b.Spans);
            string sample=p.Key+" + "+f.Key;
            runs++;
            foreach(var pair in r.Exact.Concat(r.Review)) {
                string ph=a.Handles[pair.Plan], fh=b.Handles[pair.Front];
                if(!truth.ContainsKey(ph)) {
                    // A geometrically identical rebuilt opening must never be auto-bound.
                    Check(p.Key=="sameplace" && fh==firstFront,sample+" unbound suggestion");
                    recreated++;
                    continue;
                }
                Check(truth[ph]==fh,sample+" wrong known pair");
                if(r.PlanStatus[pair.Plan]=="exact")exact++;
                else review++;
            }
            for(int i=0;i<a.Spans.Length;i++) {
                if(!a.Spans[i].Usable) {
                    invalid++;
                    Check(r.PlanStatus[i]=="unsupported",sample+" expected unsupported");
                }else if(truth.ContainsKey(a.Handles[i])) {
                    supported++;
                    if(r.PlanStatus[i]=="unmatched")missing++;
                }
            }
            if(p.Key=="definition")Check(r.Review.Length==2,sample+" shared definition review");
            if(p.Key=="rollback" && f.Key=="front")Check(r.Exact.Length==2,sample+" restored geometry");
            if(p.Key=="wide_fixed" && f.Key=="front_alt")
                Check(r.Review.Length==1 && Math.Abs(r.Review[0].WidthDelta+100)<0.0001,sample+" width conflict");
        }
        Console.WriteLine("Views {0}, supported known {1}, exact {2}, review {3}, unmatched {4}, unsupported {5}, rebuilt lookalikes {6}",
            runs,supported,exact,review,missing,invalid,recreated);
        Check(runs==76 && supported==132 && exact==76 && review==54 && missing==2 &&
            invalid==16 && recreated==4,"unexpected bundled observation result");
        Console.WriteLine("PASS observation replay, identity intentionally withheld");
        return 0;
    }
}
