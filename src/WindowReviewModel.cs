// All units have to be verified by the host before entering this module.
// No handles are used for automatic matching. Handles address saved observations only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace PlotNib {
    [DataContract]
    internal sealed class ReviewAxis {
        [DataMember(IsRequired=true)] public double X,Y,Degrees;

        internal static bool Finite(double x){return !Double.IsNaN(x)&&!Double.IsInfinity(x);}
        internal static string Num(double x){return x.ToString("0.####",CultureInfo.InvariantCulture);}
        internal static ReviewAxis Parse(string text){
            var items=(text??"").Replace('，',',').Split(',');
            Codec.Require(items.Length==3,"请按 X,Y,角度 输入，例如 10000,900,0。");
            var v=new double[3];
            for(int i=0;i<3;i++)Codec.Require(Double.TryParse(items[i].Trim(),NumberStyles.Float,
                CultureInfo.InvariantCulture,out v[i]),"坐标和角度只接受数字，用逗号分隔。");
            var axis=new ReviewAxis{X=v[0],Y=v[1],Degrees=v[2]};axis.Validate();return axis;
        }
        internal void Validate(){
            Codec.Require(Math.Abs(X)<=1e10&&Math.Abs(Y)<=1e10&&Math.Abs(Degrees)<=360,"基准点或方向角超出可用范围。");
        }
        public override string ToString(){return Num(X)+","+Num(Y)+","+Num(Degrees);}
        // Reject adjacent floors and unrelated wall rows before interval matching.
        internal WindowSpan Project(WindowInput input,string scope){
            double ux=Math.Cos(Degrees*Math.PI/180),uy=Math.Sin(Degrees*Math.PI/180);
            double a=input.X1-X,b=input.Y1-Y,c=input.X2-X,d=input.Y2-Y;
            if(Math.Abs(b*ux-a*uy)>.5||Math.Abs(d*ux-c*uy)>.5||
               Math.Abs((b-d)*ux-(a-c)*uy)>.01)return null;
            var cuts=input.Divisions!=null&&input.Divisions.Length<=64?input.Divisions:null;
            var span=WindowSpan.Project(scope,X,Y,ux,uy,input.X1,input.Y1,input.X2,input.Y2,cuts,
                "mm",true,input.Usable&&!input.Proxy,input.Mirrored);
            return span.Located&&span.Right-span.Left>.01&&Math.Abs(span.Left)<=1e11&&Math.Abs(span.Right)<=1e11?span:null;
        }
        internal WindowMeasure Measure(WindowInput input){
            var span=Project(input,"observed");
            if(span==null||!span.Complete||span.Mirrored||(input.Divisions!=null&&!span.Usable))return null;
            return new WindowMeasure{Left=span.Left,Right=span.Right,Divisions=span.Divisions};
        }
    }
    internal sealed class WindowInput {
        public string Handle,Name,Layer,Kind,Reason;
        public string ViewHint="unknown";
        internal bool Fits(bool plan){return ViewHint=="unknown"||ViewHint==(plan?"plan":"front");}
        public bool Usable,Mirrored,Proxy;
        public double X1,Y1,X2,Y2;
        public double[] Divisions;
        public string Description {
            get{return "#"+Handle+"    "+Name+"  "+Layer+"    ("+ReviewAxis.Num(X1)+", "+ReviewAxis.Num(Y1)+") → ("+
                ReviewAxis.Num(X2)+", "+ReviewAxis.Num(Y2)+")"+(!String.IsNullOrEmpty(Reason)?"    "+Reason:"");}
        }
    }
    [DataContract]
    internal sealed class WindowMeasure {
        [DataMember(IsRequired=true)] public double Left,Right;
        [DataMember(IsRequired=true)] public double[] Divisions;
        internal bool Valid(){
            if(!(Math.Abs(Left)<=1e11&&Math.Abs(Right)<=1e11&&Right-Left>.01))return false;
            if(Divisions==null)return true;
            if(Divisions.Length>64)return false;
            double last=0;
            foreach(var r in Divisions){if(!(r>last&&r<1))return false;last=r;}
            return true;
        }
        public double Width {get{return Right-Left;}}
        public override string ToString(){
            return ReviewAxis.Num(Left)+" → "+ReviewAxis.Num(Right)+"    宽 "+ReviewAxis.Num(Width)+" mm    "+
                (Divisions==null?"分格待核":Divisions.Length==0?"无中挺":"分格 "+String.Join(" / ",Divisions.Select(x=>ReviewAxis.Num(x*100)+"%")));
        }
        internal static bool SameWidth(WindowMeasure x,WindowMeasure y){return Math.Abs(x.Width-y.Width)<=.01;}
        internal static bool SamePosition(WindowMeasure x,WindowMeasure y){return Math.Abs(x.Left-y.Left)<=.01;}
        internal static bool SameRight(WindowMeasure x,WindowMeasure y){return Math.Abs(x.Right-y.Right)<=.01;}
        internal static bool SameDivisions(WindowMeasure x,WindowMeasure y){
            return x.Divisions!=null&&y.Divisions!=null&&x.Divisions.Length==y.Divisions.Length&&
                x.Divisions.Zip(y.Divisions,(a,b)=>Math.Abs(a-b)<=.00001).All(v=>v);
        }
    }
    [DataContract]
    internal sealed class WindowRegistration {
        [DataMember(IsRequired=true)] public string Format="plotnib/window-link/1",Scope;
        [DataMember(IsRequired=true)] public ReviewAxis PlanAxis,FrontAxis;
        [DataMember(IsRequired=true)] public WindowMeasure Plan,Front;
        // Optional parallel wall rows are local to a preview. Persist exactly the
        // baseline of the selected window so an audit is independent of this list.
        ReviewAxis[] parallel;
        internal static WindowRegistration Setup(string scope,string plan,string front){
            var parts=(plan??"").Replace('｜','|').Split('|');
            Codec.Require(parts.Length<=16,"一次最多比较同一平面内的 16 条平行基准。");
            var rows=parts.Select(ReviewAxis.Parse).ToArray();
            var origin=rows[0];
            double ux=Math.Cos(origin.Degrees*Math.PI/180),uy=Math.Sin(origin.Degrees*Math.PI/180);
            var offsets=new List<double>{0};
            for(int i=1;i<rows.Length;i++){
                var a=rows[i];
                Codec.Require(Math.Abs(Math.IEEERemainder(a.Degrees-origin.Degrees,360))<1e-9,
                    "同一立面的平面基准必须平行且同向。");
                double across=(a.Y-origin.Y)*ux-(a.X-origin.X)*uy;
                Codec.Require(offsets.All(t=>Math.Abs(t-across)>1.000001),"两条基准重合或过近，请去掉重复基准。");
                offsets.Add(across);
                rows[i]=new ReviewAxis{X=origin.X-uy*across,Y=origin.Y+ux*across,Degrees=origin.Degrees};
                rows[i].Validate();
            }
            var result=new WindowRegistration{Scope=Codec.Text(scope,64),PlanAxis=origin,parallel=rows,FrontAxis=ReviewAxis.Parse(front)};
            result.ValidateAxes();return result;
        }
        internal ReviewAxis PlanRow(WindowInput item){
            if(parallel==null||parallel.Length==1)return PlanAxis;
            return parallel.FirstOrDefault(a=>a.Project(item,Scope)!=null);
        }
        internal WindowMeasure MeasurePlan(WindowInput item){
            if(!item.Fits(true))return null;
            var axis=PlanRow(item);return axis==null?null:axis.Measure(item);
        }
        internal WindowMeasure MeasureFront(WindowInput item){return item.Fits(false)?FrontAxis.Measure(item):null;}
        internal bool Multiple {get{return parallel!=null&&parallel.Length>1;}}
        internal void ValidateAxes(){
            Codec.Require(Format=="plotnib/window-link/1"&&Codec.Text(Scope,64).Length>0&&PlanAxis!=null&&FrontAxis!=null,
                "需要明确同一楼层、墙面和基准点。");
            PlanAxis.Validate();FrontAxis.Validate();
        }
        internal void Validate(){
            ValidateAxes();Codec.Require(Plan!=null&&Front!=null&&Plan.Valid()&&Front.Valid(),"确认时的窗位置和分格记录不完整。");
        }
        internal string Save(){
            Validate();Codec.Require(!Multiple,"请先选定具体平面窗所在的基准。");
            var text=Encoding.UTF8.GetString(Codec.Encode(this));
            Codec.Require(text.Length<=2048,"分格数据过长，本次只能预览。");return text;
        }
        internal static WindowRegistration Read(string text){
            Codec.Require(!String.IsNullOrWhiteSpace(text)&&text.Length<=2048,"缺少已确认的基准。");
            var r=Codec.Decode<WindowRegistration>(Encoding.UTF8.GetBytes(text));
            Codec.Require(r!=null,"基准为空。");r.Validate();return r;
        }
    }
    [DataContract]
    internal sealed class WindowRow {
        [DataMember] public string PlanName,FrontName,PlanHandle,FrontHandle,Status,Reason,Scope,Link;
        [DataMember] public string PlanLabel,FrontLabel,SourceHeadId;
        [DataMember] public bool Inherited;
        [DataMember] public WindowMeasure Plan,Front,OldPlan,OldFront;
        [DataMember] public bool Stale;
        [DataMember] public ReviewAxis PlanAxis,FrontAxis;
        internal string Description {
            get{return WindowReviewModel.Title(Status)+"   "+(PlanHandle==null?"—":"#"+PlanHandle)+"  /  "+
                (FrontHandle==null?"—":"#"+FrontHandle)+"    "+Reason;}
        }
    }
    [DataContract]
    internal sealed class WindowReviewReport {
        [DataMember] public string Format="plotnib/window-review/1",Mode,ProjectId,Code,LinkHead;
        [DataMember] public bool ReadOnly=true;
        [DataMember] public List<WindowRow> Rows=new List<WindowRow>();
        [DataMember] public Dictionary<string,string> Sheets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        [DataMember] public List<string> Warnings=new List<string>();
        internal int Count(string status){return Rows.Count(r=>r.Status==status);}
    }
    internal static class WindowReviewModel {
        internal static string Title(string status){
            switch(status){
                case "exact":return "几何吻合";
                case "boundary":return "仅核窗边";
                case "review":return "差异候选";
                case "ambiguous":return "多个候选";
                case "unmatched":return "未匹配";
                case "current":return "已关联";
                case "drift":return "两图不一致";
                case "conflict":return "双方改动冲突";
                case "recheck":return "版本待核";
                case "missing":return "原表达缺失";
                case "blocked":return "对侧证据不足";
                default:return "待核实";
            }
        }
        internal static WindowRow Compare(WindowRegistration reg,WindowInput p,WindowInput f,bool stale){
            reg.Validate();
            var row=new WindowRow{Scope=reg.Scope,Stale=stale,PlanAxis=reg.PlanAxis,FrontAxis=reg.FrontAxis,
                OldPlan=reg.Plan,OldFront=reg.Front,Plan=p==null?null:reg.MeasurePlan(p),
                Front=f==null?null:reg.MeasureFront(f)};
            if(p==null||f==null){row.Status="missing";row.Reason="原句柄不再提供对应图元，请在 CAD 核对删除、重建或分解。";return row;}
            if(!p.Fits(true)||!f.Fits(false)){
                row.Status="unsupported";row.Reason="识别到的平立面表达与登记角色相反，请核实图纸顺序及图元身份。";return row;
            }
            if(row.Plan==null||row.Front==null){
                row.Status="unsupported";row.Reason="图元超出已核定的基准线、朝向或可读范围，请重新核对。";return row;
            }
            var conflicts=new List<string>();var mismatch=new List<string>();var changed=new List<string>();
            Action<string,Func<WindowMeasure,WindowMeasure,bool>> inspect=(label,same)=>{
                bool x=!same(reg.Plan,row.Plan),y=!same(reg.Front,row.Front);
                if(x||y)changed.Add((x&&y?"两图":x?"平面":"立面")+label);
                if(same(row.Plan,row.Front))return;
                if(x&&y&&same(reg.Plan,reg.Front))conflicts.Add(label);
                else mismatch.Add(label);
            };
            inspect("左边位置",WindowMeasure.SamePosition);
            inspect("宽度",WindowMeasure.SameWidth);
            inspect("右边位置",WindowMeasure.SameRight);
            bool unknown=new[]{reg.Plan,reg.Front,row.Plan,row.Front}.Any(w=>w.Divisions==null);
            if(!unknown)inspect("分格",WindowMeasure.SameDivisions);
            else if(row.Plan.Divisions!=null&&row.Front.Divisions!=null&&!WindowMeasure.SameDivisions(row.Plan,row.Front))
                mismatch.Add("当前分格");
            var reasons=new List<string>();
            if(conflicts.Count>0)reasons.Add(String.Join("、",conflicts)+"从同一取值改到不同结果");
            if(mismatch.Count>0)reasons.Add(String.Join("、",mismatch)+"不一致");
            if(changed.Count>0)reasons.Add(String.Join("、",changed)+"已变");
            if(unknown)reasons.Add(row.Plan.Divisions==null||row.Front.Divisions==null?"仅核对窗边，分格待核":"登记时分格不全，原分格待核");
            if(stale)reasons.Add("按旧句柄试读，请重验身份");
            row.Status=conflicts.Count>0?"conflict":mismatch.Count>0?"drift":stale||changed.Count>0?"recheck":unknown?"boundary":"current";
            row.Reason=reasons.Count==0?"已确认的窗边与分格一致。":String.Join("。",reasons)+"。";
            return row;
        }
        internal static List<WindowRow> Suggest(string planName,string frontName,WindowRegistration reg,
            IList<WindowInput> plan,IList<WindowInput> front,List<string> warnings){
            reg.ValidateAxes();
            var selected=new[]{new List<WindowInput>(),new List<WindowInput>()};
            var measured=new[]{new List<WindowMeasure>(),new List<WindowMeasure>()};
            var spans=new[]{new List<WindowSpan>(),new List<WindowSpan>()};
            for(int i=0;i<2;i++){
                var source=i==0?plan:front;
                int ignored=0,proxy=0,reversed=0;
                foreach(var item in source){
                    var axis=i==0?reg.PlanRow(item):reg.FrontAxis;
                    if(axis==null){ignored++;if(item.Proxy)proxy++;continue;}
                    var span=axis.Project(item,reg.Scope);
                    var m=axis.Measure(item);
                    // Keep an incompatible expression as an obstacle to a unique
                    // match, never promote a reversed pair to a usable observation.
                    if(span!=null&&!item.Fits(i==0)){
                        reversed++;m=null;span=new WindowSpan(reg.Scope,span.Left,span.Right,null,"mm",true,false);
                    }
                    if(m==null){ignored++;if(item.Proxy)proxy++;}
                    if(span==null)continue;
                    selected[i].Add(item);measured[i].Add(m);
                    // Edge-only keys participate in the same ambiguity test. They are
                    // never reported as fully measured or registered automatically.
                    spans[i].Add(m!=null&&m.Divisions==null?
                        new WindowSpan(reg.Scope,m.Left,m.Right,new double[0]):span);
                }
                if(ignored>0)warnings.Add((i==0?planName:frontName)+" 有 "+ignored+" 项位于其他基准线或证据不足，其中代理对象 "+proxy+" 项。");
                if(reversed>0)warnings.Add((i==0?planName:frontName)+" 有 "+reversed+" 项与所选平立面角色相反，请核对图纸顺序。");
            }
            var rows=new List<WindowRow>();
            var matches=WindowMatching.Suggest(spans[0],spans[1]);
            var used=new HashSet<int>();
            var pairs=matches.Exact.Concat(matches.Review).ToDictionary(x=>x.Plan);
            for(int i=0;i<selected[0].Count;i++){
                var row=new WindowRow{Scope=reg.Scope,PlanAxis=reg.PlanRow(selected[0][i]),FrontAxis=reg.FrontAxis,PlanName=planName,FrontName=frontName,
                    Plan=measured[0][i],PlanHandle=selected[0][i].Handle,PlanLabel=selected[0][i].Name,Status=matches.PlanStatus[i]};
                WindowPair pair;
                if(pairs.TryGetValue(i,out pair)){
                    int j=pair.Front;used.Add(j);
                    row.Front=measured[1][j];row.FrontHandle=selected[1][j].Handle;row.FrontLabel=selected[1][j].Name;
                    bool aligned=WindowMeasure.SamePosition(row.Plan,row.Front)&&WindowMeasure.SameRight(row.Plan,row.Front)&&
                        WindowMeasure.SameWidth(row.Plan,row.Front);
                    if(!aligned)row.Status="review";
                    if(row.Plan.Divisions==null||row.Front.Divisions==null){
                        row.Status=aligned?"boundary":"review";
                        row.Reason=(row.Status=="boundary"?"仅比对窗边":"窗边有偏移")+"，分格待核。立面相对平面两端偏移 "+
                            ReviewAxis.Num(pair.LeftDelta)+" / "+ReviewAxis.Num(pair.RightDelta)+" mm。";
                    }else row.Reason=row.Status=="exact"?"双向唯一候选，仍需人工确认。":
                        "立面相对平面两端偏移 "+ReviewAxis.Num(pair.LeftDelta)+" / "+ReviewAxis.Num(pair.RightDelta)+" mm。"+
                        (WindowMeasure.SameDivisions(row.Plan,row.Front)?"":"分格不同。");
                    if(!WindowMeasure.SameWidth(row.Plan,row.Front))row.Reason+="宽度差 "+ReviewAxis.Num(row.Front.Width-row.Plan.Width)+" mm。";
                }else row.Reason=Unpaired(selected[0][i],true,row.Status);
                rows.Add(row);
            }
            for(int j=0;j<selected[1].Count;j++)if(!used.Contains(j))rows.Add(new WindowRow{
                Scope=reg.Scope,PlanAxis=reg.Multiple?null:reg.PlanAxis,FrontAxis=reg.FrontAxis,PlanName=planName,FrontName=frontName,
                Front=measured[1][j],FrontHandle=selected[1][j].Handle,FrontLabel=selected[1][j].Name,
                Status=matches.FrontStatus[j],Reason=Unpaired(selected[1][j],false,matches.FrontStatus[j])});
            if(rows.Count==0)warnings.Add("选定的两条基准线上均未找到可比较的窗。请核对坐标、单位及宿主支持范围。");
            return rows;
        }
        static string Unpaired(WindowInput v,bool plan,string status){
            if(!v.Fits(plan))return "平立面类型相反，请检查图纸顺序。";
            if(status=="ambiguous")return "有重复或多个候选，请人工选择。";
            if(status=="blocked")return "对侧对象不满足量取条件，不能确认唯一对应关系。";
            if(status=="unsupported")return String.IsNullOrEmpty(v.Reason)?"当前图元缺少可靠的位置或分格证据。":v.Reason;
            return "未找到唯一"+(plan?"立面":"平面")+"对应项。";
        }
    }
}
