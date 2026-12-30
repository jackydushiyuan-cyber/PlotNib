using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PlotNib {
    // A value-only representation of a model object. No ObjectId escapes the CAD thread.
    [DataContract] public sealed class Shape {
        [DataMember] public string Kind,Layer;
        [DataMember(EmitDefaultValue=false)] public string Name,Ref,Definition,Reason,LineType,Extra;
        [DataMember] public int Color,Weight;
        [DataMember] public double Scale;
        [DataMember] public double[] Data;
        public string Description {
            get{
                string s=String.IsNullOrEmpty(Name)?Kind:Name;
                return (s.Length>34?s.Substring(0,33)+"…":s)+"  ·  "+Layer;
            }
        }
        static string Num(double x){return x.ToString("0.###",CultureInfo.InvariantCulture);}
        public string Describe(){
            var d=Data;string more="";
            if(d==null||d.Length<2||!String.IsNullOrEmpty(Reason))return Description+"  "+Reason;
            switch(Kind){
                case "LINE":more=" → ("+Num(d[3])+", "+Num(d[4])+")";break;
                case "CIRCLE":case "ARC":
                    more="  R"+Num(d[6]);
                    if(Kind=="ARC")more+="  "+Num(d[8]*180/Math.PI)+"° 至 "+Num(d[9]*180/Math.PI)+"°";
                    break;
                case "INSERT":more="  旋转 "+Num(d[9]*180/Math.PI)+"°  缩放 "+Num(d[6])+" × "+Num(d[7]);break;
                case "TEXT":more="  字高 "+Num(d[9])+"  旋转 "+Num(d[11]*180/Math.PI)+"°";break;
                case "LWPOLYLINE":more="  "+((d.Length-7)/5)+" 顶点"+(d[d.Length-2]==1?"  闭合":"");break;
            }
            return Description+"  ("+Num(d[0])+", "+Num(d[1])+")"+more;
        }
        public static bool Near(double a,double b){return a==b||Math.Abs(a-b)<=1e-8;}
        static bool SameGeometry(Shape a,Shape b){
            if(a.Name!=b.Name||a.Data==null||b.Data==null||a.Data.Length!=b.Data.Length)return false;
            for(int i=0;i<a.Data.Length;i++)if(!Near(a.Data[i],b.Data[i]))return false;
            return true;
        }
        static bool SameDisplay(Shape a,Shape b){
            return a.Color==b.Color&&a.Weight==b.Weight&&a.LineType==b.LineType&&a.Extra==b.Extra&&Near(a.Scale,b.Scale);
        }
        static bool Compatible(Shape a,Shape b){
            return a!=null&&b!=null&&a.Kind==b.Kind&&a.Ref==b.Ref&&a.Definition==b.Definition&&a.Reason==b.Reason;
        }
        public static bool Same(Shape a,Shape b){
            return ReferenceEquals(a,b)||(Compatible(a,b)&&a.Layer==b.Layer&&SameDisplay(a,b)&&SameGeometry(a,b));
        }
        // Coordinates, text alignment and geometry are one indivisible group.
        // Only combine an independent layer/display edit with the other side.
        public static Shape Combine(Shape basis,Shape current,Shape incoming){
            if(!Compatible(basis,current)||!Compatible(basis,incoming)||basis.Reason!=null)return null;
            bool geometry=!SameGeometry(basis,incoming),display=!SameDisplay(basis,incoming),layer=basis.Layer!=incoming.Layer;
            if(geometry&&!SameGeometry(basis,current)&&!SameGeometry(current,incoming))return null;
            if(display&&!SameDisplay(basis,current)&&!SameDisplay(current,incoming))return null;
            if(layer&&basis.Layer!=current.Layer&&current.Layer!=incoming.Layer)return null;
            var result=(Shape)current.MemberwiseClone();
            if(geometry){result.Data=incoming.Data;result.Name=incoming.Name;}
            if(display){result.Scale=incoming.Scale;result.Color=incoming.Color;result.Weight=incoming.Weight;
                result.LineType=incoming.LineType;result.Extra=incoming.Extra;}
            if(layer)result.Layer=incoming.Layer;
            return result;
        }
        public static string Differences(Shape a,Shape b){
            if(a==null||b==null)return "";
            var items=new List<string>();
            if(a.Layer!=b.Layer)items.Add("图层 "+a.Layer+" → "+b.Layer);
            if(!SameDisplay(a,b))items.Add("显示属性");
            if(a.Ref!=b.Ref||a.Definition!=b.Definition)items.Add("定义变化");
            if(a.Kind=="TEXT"&&a.Name!=b.Name)items.Add("文字内容");
            if(!SameGeometry(a,b)){
                if(a.Data!=null&&b.Data!=null&&a.Data.Length==b.Data.Length&&a.Data.Length>=2&&
                   (!Near(a.Data[0],b.Data[0])||!Near(a.Data[1],b.Data[1])))
                    items.Add("起点偏移 ("+Num(b.Data[0]-a.Data[0])+", "+Num(b.Data[1]-a.Data[1])+")");
                else if(items.Count==0)items.Add("几何变化");
            }
            return String.Join("，",items);
        }
        public static void Validate(Shape s){
            if(s==null)return;
            Codec.Require(!String.IsNullOrEmpty(s.Kind)&&s.Kind.Length<=160&&s.Layer!=null&&s.Layer.Length<512&&
                (s.Name==null||s.Name.Length<=8192)&&s.Data!=null&&s.Data.Length<=50010&&s.Data.All(x=>Math.Abs(x)<=1e14)&&
                s.Scale>=0&&s.Scale<1e12,"记录包含无效的图元信息。");
            if(!String.IsNullOrEmpty(s.Reason))return;
            int n=s.Data.Length;var g=s.Data;
            bool valid=false;
            switch(s.Kind){
                case "LINE":valid=n==10;break;
                case "CIRCLE":valid=n==8&&g[6]>0;break;
                case "ARC":valid=n==10&&g[6]>0;break;
                case "INSERT":valid=n==10&&s.Name!=null&&s.Ref!=null&&Codec.IsSha(s.Definition)&&g[6]!=0&&g[7]!=0&&g[8]!=0;break;
                case "TEXT":valid=n==18&&s.Name!=null&&!s.Name.Contains("%<")&&!s.Name.Contains(">%")&&
                    g[9]>0&&g[10]>0&&g[14]>=0&&g[14]<=5&&g[15]>=0&&g[15]<=3;break;
                case "LWPOLYLINE":valid=n>=17&&(n-7)%5==0;break;
            }
            Codec.Require(valid&&s.Color>=0&&s.Color<=256&&s.LineType!=null&&s.Scale>0,"图元数据不完整，停止写图。");
        }
    }
    [DataContract] public sealed class Change {
        [DataMember] public string Handle;
        [DataMember(EmitDefaultValue=false)] public string Origin;
        public bool Foreign;
        [DataMember(EmitDefaultValue=false)] public Shape Before,After;
        public string Action {get{return Before==null?"新增":After==null?"删除":"修改";}}
        public string Label {get{return Action+"  #"+Handle+"  "+(After??Before).Description;}}
        public Change Reverse(){return new Change{Handle=Handle,Before=After,After=Before,Origin=Origin};}
        public static bool ValidOrigin(string s){return s!=null&&(Regex.IsMatch(s,@"\A[0-9a-f]{32}\z")||(s.StartsWith("#")&&ValidId(s.Substring(1))));}
        public static bool ValidId(string h){return h!=null&&Regex.IsMatch(h,@"\A[1-9A-F][0-9A-F]{0,15}\z");}
        public void Check(){
            Codec.Require(ValidId(Handle)&&(Origin==null||ValidOrigin(Origin))&&(Before!=null||After!=null),"图元号或内容无效。");
            Shape.Validate(Before);Shape.Validate(After);
        }
    }
    [DataContract] public sealed class Step {
        [DataMember] public string Parent,Base,Time,Command;
        [DataMember] public int Number;
        [DataMember] public List<Change> Items;
        public string When {get{return DateTime.ParseExact(Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime().ToString("HH:mm:ss");}}
        public static string Summary(IList<Change> items){
            int a=items.Count(x=>x.Before==null),d=items.Count(x=>x.After==null);
            return "新增 "+a+"   修改 "+(items.Count-a-d)+"   删除 "+d;
        }
        public static List<Change> Net(IEnumerable<Step> steps){
            var map=new Dictionary<string,Change>();
            foreach(var e in steps)foreach(var c in e.Items){
                Change old;
                if(map.TryGetValue(c.Handle,out old)){
                    Codec.Require(Shape.Same(old.After,c.Before),"#"+c.Handle+" 的操作记录不连续，请在 CAD 中核对。");
                    old.After=c.After;
                    if(c.Origin!=null)old.Origin=c.Origin;
                }else map[c.Handle]=new Change{Handle=c.Handle,Before=c.Before,After=c.After,Origin=c.Origin};
            }
            return map.Values.Where(c=>!Shape.Same(c.Before,c.After)).ToList();
        }
        public static Shape Lookup(IDictionary<string,Shape> table,string h){
            Shape s;return table.TryGetValue(h,out s)?s:null;
        }
        public static List<Change> Diff(IDictionary<string,Shape> a,IDictionary<string,Shape> b){
            var changes=new List<Change>();
            foreach(var k in a.Keys.Union(b.Keys)){
                var old=Lookup(a,k);var next=Lookup(b,k);
                if(!Shape.Same(old,next))changes.Add(new Change{Handle=k,Before=old,After=next});
            }
            return changes;
        }
    }
    public enum Decision { Ready, Same, Conflict, Blocked }
    public sealed class Review {
        public Change Delta; public Shape Current;
        public Decision Status;
        public string Why;
        public bool Collision {get{return (Delta.Before==null||Delta.Foreign)&&Current!=null&&Delta.After!=null&&(Delta.Foreign||!Shape.Same(Current,Delta.After));}}
        public string Handle {get{return Delta.Handle;}}
        public string StatusText {get{return Status==Decision.Ready?"可采用":Status==Decision.Same?"已一致":Status==Decision.Blocked?"需手动":Collision?"同号新增":"有冲突";}}
        public string Details {get{return StatusText+"  "+Delta.Label+"  "+Why;}}
        // A partial receipt may remap one birth to a handle that is also
        // named by a different, still pending birth in the same review.
        internal static Review Pick(IEnumerable<Review> rows,string token){
            var handle=token.TrimStart('+','#');
            var matches=rows.Where(r=>r.Handle==handle&&r.Status!=Decision.Same).Take(2).ToArray();
            Codec.Require(matches.Length<2,"图元号 #"+handle+" 对应多个待处理来源，请在面板逐项核对。");
            Codec.Require(matches.Length==1&&(matches[0].Status==Decision.Ready||
                (matches[0].Status==Decision.Conflict&&token.StartsWith("+",StringComparison.Ordinal))),
                "所选对象不可用或冲突未确认。");
            return matches[0];
        }
        public static Review Classify(Change c,Shape current){
            var r=new Review{Delta=c,Current=current,Status=Decision.Ready,Why=""};
            if((!c.Foreign&&Shape.Same(current,c.After))||(c.Foreign&&c.After==null)){r.Status=Decision.Same;return r;}
            foreach(var v in new[]{current,c.After,c.Before})if(v!=null&&!String.IsNullOrEmpty(v.Reason)){
                r.Status=Decision.Blocked;r.Why=v.Reason;return r;
            }
            if(c.Foreign||!Shape.Same(current,c.Before)){
                var merged=c.Foreign?null:Shape.Combine(c.Before,current,c.After);
                if(merged!=null){
                    r.Delta=new Change{Handle=c.Handle,Origin=c.Origin,Before=c.Before,After=merged};
                    if(Shape.Same(merged,current))r.Status=Decision.Same;
                    r.Why="保留本地独立修改  "+Shape.Differences(current,merged);
                    return r;
                }
                r.Status=Decision.Conflict;
                r.Why=r.Collision?"保留当前，另建一份":current==null?"当前已经删除":c.After==null?"对方删除，当前已改":"两边都改了此对象";
            }
            if(!r.Collision&&current!=null&&c.After!=null&&
                (current.Kind!=c.After.Kind||current.Ref!=c.After.Ref||current.Definition!=c.After.Definition)){
                r.Status=Decision.Blocked;r.Why="对象类型、样式引用或块定义不同";
            }
            if(r.Status==Decision.Ready)r.Why=Shape.Differences(current,c.After);
            return r;
        }
    }
    // Keep the second parent only while all accepted incoming results are
    // still present. This includes items that already matched at merge time.
    public sealed class PendingMerge {
        readonly Dictionary<string,Shape> targets=new Dictionary<string,Shape>();
        public string Source {get;private set;}
        public void Clear(){Source=null;targets.Clear();}
        public void Begin(string source,IList<Review> selected,IList<string> keys,IEnumerable<Review> rows){
            Codec.Require(Source==null&&(Codec.IsSha(source)||Codec.TreeReceipt(source))&&keys.Count==selected.Count,"合并来源不完整。");
            targets.Clear();
            foreach(var r in rows.Where(x=>x.Status==Decision.Same&&!x.Delta.Foreign))targets[r.Handle]=r.Current;
            for(int i=0;i<keys.Count;i++)targets[keys[i]]=selected[i].Delta.After;
            Source=source;
        }
        public bool Invalidate(IEnumerable<Change> changes){
            if(Source==null)return false;
            foreach(var c in changes){
                Shape wanted;
                if(targets.TryGetValue(c.Handle,out wanted)&&!Shape.Same(wanted,c.After)){Clear();return true;}
            }
            return false;
        }
    }
    public sealed class RevisionGraph {
        readonly Dictionary<string,Revision> byId;
        public RevisionGraph(IEnumerable<Revision> set){
            byId=set.ToDictionary(x=>x.Id);
            Codec.Require(byId.Values.All(x=>x.LinkFile==null||x.Links!=null),"需要加载图元来源索引。");
            foreach(var r in byId.Values)foreach(var id in new[]{r.First,r.Merged}){
                if(!String.IsNullOrEmpty(id))Codec.Require(byId.ContainsKey(id)&&byId[id].Number<r.Number,"方案来源缺失或指向了错误版本。");
            }
        }
        public Revision Parent(Revision v){
            Codec.Require(!String.IsNullOrEmpty(v.First)&&byId.ContainsKey(v.First),"起点没有更早的修改。");return byId[v.First];
        }
        public Revision ById(string id){return byId[id];}
        public string LastTreeRevision(Revision tip,string tree){
            var seen=Ancestors(tip);var prefix="wt:"+tree+":";
            var record=byId.Values.Where(r=>seen.Contains(r.Id)&&r.Worktree!=null&&r.Worktree.StartsWith(prefix,StringComparison.Ordinal))
                .OrderByDescending(r=>r.Number).FirstOrDefault();
            return record==null?null:record.Worktree.Substring(prefix.Length);
        }
        // Only births and remaps are stored. A handle may be taken independently
        // by both branches. Never use its spelling alone to identify a later edit.
        public Dictionary<string,string> Origins(Revision tip){
            var result=new Dictionary<string,string>();var path=new Stack<Revision>();
            for(var p=byId[tip.Id];p!=null;p=String.IsNullOrEmpty(p.First)?null:byId[p.First])path.Push(p);
            foreach(var r in path)if(r.Links!=null)foreach(var text in r.Links){
                var pair=(text??"").Split(':');
                Codec.Require(pair.Length==2&&Change.ValidId(pair[0])&&Change.ValidOrigin(pair[1]),"对象来源不完整，请使用整图比较。");
                result[pair[0]]=pair[1];
            }
            return result;
        }
        public static string Identity(Dictionary<string,string> table,string handle){
            string id;return table.TryGetValue(handle,out id)?id:"#"+handle;
        }
        static Dictionary<string,string> Inverse(Dictionary<string,string> ids,Dictionary<string,Shape> live){
            var map=new Dictionary<string,string>();
            foreach(var key in live.Keys){
                string id=Identity(ids,key);
                Codec.Require(!map.ContainsKey(id),"同一来源对应多个当前对象，请手动核对。");map[id]=key;
            }
            return map;
        }
        public static List<Change> Route(IEnumerable<Change> items,Dictionary<string,string> local,Dictionary<string,Shape> live){
            var back=Inverse(local,live);var output=new List<Change>();
            foreach(var item in items){
                string h;string id=item.Origin??"#"+item.Handle;
                bool match=back.TryGetValue(id,out h);
                if(!match)h=item.Handle;
                output.Add(new Change{Handle=h,Origin=id,Before=item.Before,After=item.After,Foreign=!match&&live.ContainsKey(h)});
            }
            return output;
        }
        public List<Change> Changes(Revision a,Dictionary<string,Shape> left,Revision b,Dictionary<string,Shape> right){
            var keysA=Inverse(Origins(a),left);var keysB=Inverse(Origins(b),right);
            var result=new List<Change>();
            foreach(var id in keysA.Keys.Union(keysB.Keys)){
                string ha,hb;
                Shape x=keysA.TryGetValue(id,out ha)?left[ha]:null,y=keysB.TryGetValue(id,out hb)?right[hb]:null;
                if(!Shape.Same(x,y))result.Add(new Change{Handle=hb??ha,Origin=id,Before=x,After=y});
            }
            return result;
        }
        HashSet<string> Ancestors(Revision node){
            var ids=new HashSet<string>();var q=new Stack<string>();q.Push(node.Id);
            while(q.Count>0){
                string id=q.Pop();if(!ids.Add(id))continue;var r=byId[id];
                if(!String.IsNullOrEmpty(r.First))q.Push(r.First);
                if(!String.IsNullOrEmpty(r.Merged))q.Push(r.Merged);
            }
            return ids;
        }
        public Revision Common(Revision a,Revision b){
            var common=Ancestors(a);common.IntersectWith(Ancestors(b));
            Codec.Require(common.Count>0,"找不到共同起点。");
            var best=common.Select(id=>byId[id]).OrderByDescending(r=>r.Number).First();
            common.ExceptWith(Ancestors(best));Codec.Require(common.Count==0,"存在多个共同起点，请逐版回迁。");
            return best;
        }
    }
}
