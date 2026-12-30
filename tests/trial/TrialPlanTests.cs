// Data-only checks. The project stamps are synthetic; no drawing is opened or modified.
using PlotNib;
using System;
using System.IO;
using System.Linq;
using System.Text;

public static class TrialPlanTests {
    static int count;
    static readonly string Id=new string('a',64), First=new string('b',64), Second=new string('c',64);
    const string Line=@"{""op"":""line"",""layer"":""墙"",""a"":[0,-2.5e+1],""b"":[40,60]}";
    const string Move=@"{""op"":""move"",""handle"":""2a"",""by"":[3,0]}";
    const string Poly=@"{""op"":""polyline"",""layer"":""墙"",""closed"":true,""points"":[[0,0],[10,0],[5,10]]}";
    static byte[] Bytes(string json){return Encoding.UTF8.GetBytes(json);}
    static TrialPlan Read(string json){return TrialPlan.Parse(Bytes(json));}
    static string Single(string sha,string ops){
        return @"{""format"":""plotnib/1"",""base"":"""+sha+@""",""title"":""局部调整"",""operations"":["+ops+"]}";
    }
    static string Item(string name,string sha,string ops){
        return @"{""sheet"":"""+name+@""",""plan"":"+Single(sha,ops)+"}";
    }
    static string Trial(params string[] items){
        return @"{""format"":""plotnib/trial/1"",""project"":"""+Id+@""",""title"":""成套调整"",""drawings"":["+
            String.Join(",",items)+"]}";
    }
    static ProjectStamp Head(){
        return new ProjectStamp{Id=Id,Number=4,Sheets=new[]{
            new SheetRef{Name="plan.dwg",Sha=First},new SheetRef{Name="02 立面.dwg",Sha=Second},
            new SheetRef{Name="other.dwg",Sha=First}}};
    }
    static void Yes(bool value,string reason){if(!value)throw new Exception(reason);count++;}
    static void Refuse(Action parse,string reason){
        try{parse();}catch(InvalidDataException){count++;return;}
        throw new Exception("Unexpected acceptance: "+reason);
    }
    static void Reject(string json,string reason){Refuse(()=>Read(json),reason);}
    static string Repeat(int n){return String.Join(",",Enumerable.Repeat(Line,n));}

    static void Binding(){
        string a=Item("PLAN.dwg",First,Move),b=Item("02 立面.dwg",Second,Move+","+Poly);
        var trial=Read(Trial(a,b));
        Yes(trial.Project==Id&&trial.Title=="成套调整"&&trial.Items.Length==2,"root fields");
        Yes(trial.Items[0].Sheet=="PLAN.dwg"&&trial.Items[1].Plan.Base==Second&&
            trial.Items[1].Plan.Title=="局部调整"&&trial.Items[1].Plan.Ops[0].Handle=="2A"&&
            trial.Items[1].Plan.Ops[1].Points.Count==3,"preserved proposal and order");
        trial.Check(Head());count++;
        Read(Trial(a,Item("other.dwg",First,Move))).Check(Head());count++;
        Refuse(()=>trial.Check(null),"no head");
        var v=Head();v.Id=Second;Refuse(()=>trial.Check(v),"new project, same files");
        v=Head();v.Origin=Second;Refuse(()=>trial.Check(v),"worktree");
        v=Head();v.Label="copy";Refuse(()=>trial.Check(v),"worktree label without origin");
        v=Head();v.InheritedLinksId=Id;Refuse(()=>trial.Check(v),"untrusted inherited marker");
        v=Head();v.Sheets[1].Sha=First;Refuse(()=>trial.Check(v),"second file changed");
        v=Head();v.Sheets[0].Sha=Second;v.Sheets[1].Sha=First;Refuse(()=>trial.Check(v),"swapped baselines");
        v=Head();v.Sheets[1].Name="unknown.dwg";Refuse(()=>trial.Check(v),"unknown drawing");
        v=Head();v.Sheets[2].Name="Plan.dwg";Refuse(()=>trial.Check(v),"ambiguous master");
        v=Head();v.Sheets=null;Refuse(()=>trial.Check(v),"missing master files");
        Reject(Trial(a,a),"duplicate sheet");
        Reject(Trial(a,Item("plan.DWG",Second,Line)),"case-insensitive duplicate with a different hash");
        Reject(Trial(a,Item(@"\u0070lan.DWG",Second,Line)),"escaped duplicate name");
    }

    static void Structure(){
        string a=Item("plan.dwg",First,Line),j=Trial(a);
        foreach(var name in new[]{"",".dwg","file.dxf"," file.dwg","x.dwg ","../x.dwg",@"x\\y.dwg",
            @"C:\\x.dwg","x:y.dwg","con.dwg","LPT1.dwg","a*.dwg","a?.dwg","x\\u002fy.dwg",
            "a\\u202eb.dwg",new string('x',177)+".dwg"})Reject(Trial(Item(name,First,Line)),"path or invalid name "+name);
        foreach(string sha in new[]{"","NEW",Id.ToUpperInvariant(),Id.Substring(1),Id+"a",new string('g',64)}){
            Reject(j.Replace(Id,sha),"project SHA");
            Reject(j.Replace(First,sha),"drawing SHA");
        }
        foreach(string name in new[]{"branch","allow","path","commands","__type","worktree"}){
            var extra="{\""+name+"\":\"other\",";
            Reject(extra+j.Substring(1),"unknown root "+name);
            Reject(Trial(extra+a.Substring(1)),"unknown item "+name);
            Reject(j.Replace(@"{""format"":""plotnib/1""",extra+@"""format"":""plotnib/1"""),"unknown plan "+name);
            Reject(j.Replace(Line,extra+Line.Substring(1)),"unknown operation "+name);
        }
        foreach(string key in new[]{"format","project","title","drawings","sheet","plan","base","operations","op","a"})
            Reject(j.Replace("\""+key+"\":","\"missing-key\":"),"missing "+key);
        Reject(j.Replace(@"""title"":""成套调整"",",""),"missing project title");
        Reject(j.Replace(@",""plan"":"+Single(First,Line),""),"missing plan");
        Reject(j.Replace(@"""sheet"":""plan.dwg"",",""),"missing sheet");
        Reject(j.Replace("plotnib/trial/1","plotnib/trial/2"),"batch schema");
        Reject(j.Replace("plotnib/1","plotnib/trial/1"),"nested schema");
        Reject(j.Replace(a,"null"),"null drawing");
        Reject(j.Replace(Single(First,Line),"[]"),"plan is not an object");
        Reject(j.Replace("["+a+"]",a),"drawings must be an array");
        Reject(j.Replace("["+Line+"]",Line),"operations must be an array");
        Reject(j.Replace("plan.dwg","x\\n.dwg"),"newline in name");
        foreach(string key in new[]{"format","title","sheet","plan","base","operations","op","layer"}){
            string literal="\""+key+"\":";
            string escaped="\"\\u"+((int)key[0]).ToString("x4")+key.Substring(1)+"\":";
            Reject(j.Replace(literal,literal+"\"fake\","+literal),"duplicate key "+key);
            Reject(j.Replace(literal,literal+"\"fake\","+escaped),"escaped duplicate key "+key);
        }
        Reject(j.Replace(@"""title"":""成套调整""",@"""title"":""成套调整"",""\u0074itle"":""成套调整"""),
            "duplicate valid title after decoding");
        Reject(j.Replace(@"""op"":""line""",@"""\u006fp"":""line"",""op"":""line"""),
            "duplicate valid operation after decoding");
        Reject(j.Replace(@"""base"":"""+First+@""",",""),"missing nested baseline");
        Reject(j.Replace(@"""project"":"""+Id+@""",",""),"missing project id");
        Reject(j.Replace(@",""operations"":["+Line+"]",""),"missing nested operations");
        Yes(Read(j.Replace(@"""project""",@"""\u0070roject""")).Project==Id,"escaped singleton key");
    }

    static void Limits(){
        string j=Trial(Item("plan.dwg",First,Line));
        Reject(Trial(),"empty drawing list");
        var names=Enumerable.Range(1,33).Select(i=>Item("sheet"+i+".dwg",First,Line)).ToArray();
        Yes(Read(Trial(names.Take(32).ToArray())).Items.Length==32,"32 sheets");
        Reject(Trial(names),"33 sheets");
        Reject(Trial(Item("plan.dwg",First,"")),"empty operation list");
        string a=Item("plan.dwg",First,Repeat(251));
        Yes(Read(Trial(a,Item("front.dwg",Second,Repeat(249)))).Items.Sum(s=>s.Plan.Ops.Count)==500,"500 total");
        Reject(Trial(a,Item("front.dwg",Second,Repeat(250))),"501 across two sheets");
        string points=String.Join(",",Enumerable.Repeat("[0,0],[1,0]",1000));
        string pathOp=Poly.Replace("true","false").Replace("[0,0],[10,0],[5,10]",points);
        string max=String.Join(",",Enumerable.Repeat(pathOp,10));
        Yes(Read(Trial(Item("plan.dwg",First,max))).Items[0].Plan.Ops.Sum(o=>o.Points.Count)==20000,
            "2000 points per polyline and 20000 per sheet");
        Reject(Trial(Item("plan.dwg",First,max+","+Poly)),"over 20000 vertices on one sheet");
        Reject(Trial(Item("plan.dwg",First,pathOp.Replace(points,points+",[2,0]"))),"2001 vertices");
        Yes(Read(j.Replace("成套调整",new string('x',140))).Title.Length==140,"140 project title");
        foreach(string s in new[]{""," a","b ","a\\nb","x\\u2028y","x\\u061cy","x\\u200fy","x\\u200ey",
            "x\\ufffey","x\\uffffy","x\\ud800","\\udc00",new string('a',141)})
            Reject(j.Replace("成套调整",s),"title invalid");
        Reject(j.Replace("局部调整",new string('x',101)),"nested title over 100");
        Yes(Read(j.Replace("成套调整","\\ud83d\\ude00")).Title.Length==2,"valid surrogate pair");
        Refuse(()=>TrialPlan.Parse(null),"null");
        Refuse(()=>TrialPlan.Parse(new byte[0]),"empty");
        Refuse(()=>TrialPlan.Parse(new byte[]{255,254,0,1}),"invalid utf8");
        Reject(new string('[',6000)+new string(']',6000),"excess nesting");
        var full=Bytes(j+new string(' ',Proposal.Max-Bytes(j).Length));
        Yes(full.Length==1024*1024&&TrialPlan.Parse(full).Items.Length==1,"1 MiB inclusive");
        var tooLong=full.Concat(new byte[]{32}).ToArray();
        Refuse(()=>TrialPlan.Parse(tooLong),"1 MiB plus one");
        var path=Path.Combine(Path.GetTempPath(),"dt-trial-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllBytes(path,full);
        TrialPlan.Read(path).Check(Head());count++;
        File.WriteAllBytes(path,tooLong);
        Refuse(()=>TrialPlan.Read(path),"overlong file");
        File.WriteAllBytes(path,Bytes("\ufeff"+Single("NEW",Line)));
        Yes(Proposal.Read(path).Base=="NEW","single file and optional UTF8 BOM");
    }

    static void SingleCompatibility(){
        string standalone=Single("NEW",Line),j=Trial(Item("plan.dwg",First,Line));
        Yes(Proposal.Parse(Bytes(standalone)).Ops.Single().A[1]==-25,"NEW with exponent");
        Refuse(()=>Proposal.Parse(Bytes(Single("NEW",Move))),"NEW still refuses handles");
        Refuse(()=>Proposal.Parse(Bytes(j)),"single parser cannot apply batch");
        Reject(standalone,"trial parser cannot apply standalone");
        string copy=Move.Replace("move","copy");
        string[] ops={Line,Poly,@"{""op"":""circle"",""layer"":""A"",""center"":[2,4],""radius"":5}",
            @"{""op"":""arc"",""layer"":""A"",""center"":[2,4],""radius"":5,""start"":10,""end"":270}",
            @"{""op"":""text"",""layer"":""A"",""at"":[0,0],""rotation"":0,""height"":5,""text"":""批注""}",
            @"{""op"":""insert"",""layer"":""A"",""at"":[1,0],""rotation"":0,""scale"":1,""block"":""C1""}",
            copy,Move,@"{""op"":""setText"",""handle"":""2b"",""text"":""更正""}",
            @"{""op"":""setLayer"",""handle"":""2c"",""layer"":""B""}"};
        var list=String.Join(",",ops);
        var one=Proposal.Parse(Bytes(Single(First,list)));
        var nested=Read(Trial(Item("plan.dwg",First,list))).Items.Single().Plan;
        Yes(one.Ops.Count==10&&one.Ops.Select(x=>x.ToString()).SequenceEqual(nested.Ops.Select(x=>x.ToString())),
            "all ten operations share the same validation");
        foreach(string invalid in new[]{Move+","+Move,Move+","+copy,Line.Replace("line","execute"),
            Line.Replace("40","\"40\""),Line.Replace("40","1e309"),Poly.Replace("true","\"true\""),
            Line.Replace("墙","../x"),Line.Replace("墙","Defpoints"),Line.Replace("40,60","0,-25")}){
            Refuse(()=>Proposal.Parse(Bytes(Single(First,invalid))),"bad original op");
            Reject(Trial(Item("plan.dwg",First,invalid)),"bad nested op");
        }
        Yes(Proposal.Parse(Bytes(standalone.Replace("40","0e-30"))).Ops[0].B[0]==0,"zero exponent");
        foreach(string token in new[]{"00","01","-01","2.",".5","1e","NaN","true","1e+","-","2,","true false","n","false}","1e-999"}){
            Refuse(()=>Proposal.Parse(Bytes(standalone.Replace("40",token))),"bad standalone number "+token);
            Reject(j.Replace("40",token),"bad batch number "+token);
        }
        foreach(string tail in new[]{",","{}","[]","null","/*tail*/","\0"}){
            Refuse(()=>Proposal.Parse(Bytes(standalone+tail)),"single trailing data");
            Reject(j+tail,"trial trailing data");
        }
        Reject(j.Replace("]}", "],}"),"trailing comma");
        Reject(j.Replace("成套调整","\\q"),"unknown escape");
        Reject(j.Replace("成套调整","\\u123g"),"invalid unicode escape");
        foreach(string fragment in new[]{" ","t","nul","false","-","[]","{","{\":\"","[1,","{\"x\":0,"})
            Reject(fragment,"truncated document or wrong root");
    }

    public static void Main(){
        Binding();Structure();Limits();SingleCompatibility();
        Console.WriteLine("PASS "+count+" trial and proposal checks");
    }
}
