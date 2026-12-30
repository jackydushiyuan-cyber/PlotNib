// Strict data-only input. No paths, host commands, expressions or type loading.
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Runtime.Serialization.Json;
namespace PlotNib {
    public sealed class Op {
        public string Kind, Handle, Layer, Text, Block;
        public double[] A,B;
        public List<double[]> Points;
        public double Radius, Height, Rotation, Scale=1, Start, End;
        public bool Closed;
        static string Pt(double[] p){return String.Format(CultureInfo.InvariantCulture,"({0:G9}, {1:G9})",p[0],p[1]);}
        public override string ToString(){
            switch(Kind){
                case "line":return Layer+"  直线 "+Pt(A)+" → "+Pt(B);
                case "polyline":return Layer+"  "+(Closed?"闭合":"")+"多段线 "+Points.Count+" 点 "+String.Join(" → ",Points.Select(Pt));
                case "circle":return Layer+"  圆 "+Pt(A)+"  R "+Radius;
                case "arc":return Layer+"  圆弧 "+Pt(A)+"  R "+Radius+"  "+Start+"° → "+End+"°";
                case "text":return Layer+"  文字 "+Pt(A)+"  高 "+Height+"  "+Rotation+"°  "+Text;
                case "insert":return Layer+"  图块 "+Block+" "+Pt(A)+"  "+Rotation+"°  比例 "+Scale;
                case "move":return "#"+Handle+"  平移 "+Pt(A);
                case "copy":return "#"+Handle+"  复制 "+Pt(A);
                case "setText":return "#"+Handle+"  改文字为 "+Text;
                case "setLayer":return "#"+Handle+"  移至图层 "+Layer;
                default:throw new InvalidDataException("不支持的操作。");
            }
        }
    }
    public sealed class Proposal {
        public string Base,Title;
        public List<Op> Ops;
        public const int Max=1024*1024;
        static void Ok(bool b,string message){Codec.Require(b,message);}
        internal static bool Type(XElement e,string name){return e!=null&&(string)e.Attribute("type")==name;}
        internal static void Fields(XElement x,string list){
            Ok(Type(x,"object"),"需要 JSON 对象。");
            var allowed=list.Split(' ');var have=new HashSet<string>();
            foreach(var e in x.Elements())Ok(e.Name.NamespaceName==""&&allowed.Contains(e.Name.LocalName)&&have.Add(e.Name.LocalName),"包含重复或未支持的字段。");
        }
        internal static string S(XElement x,string key,int n) {
            Ok(Type(x,"object"),"需要 JSON 对象。");
            var e=x.Element(key);
            Ok(Type(e,"string")&&!e.HasElements,"缺少文字字段 "+key);
            string s=Codec.Text(e.Value,n);
            Ok(s.Length!=0&&s==e.Value&&!Regex.IsMatch(s,"[\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufffe\uffff]"),
                "文字为空、两端有空白或含换行、方向控制符等无效字符。");
            return s;
        }
        static double N(XElement e,double max=1.0e9,double min=-1.0e9){
            double d=0;
            Ok(Type(e,"number")&&Double.TryParse(e.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out d)&&d<=max&&d>=min,"坐标或数值无效。");
            if(d==0)Ok(!e.Value.TakeWhile(c=>c!='e'&&c!='E').Any(c=>c>='1'&&c<='9'),"数值过小，无法准确表示。");
            return d;
        }
        static double[] Point(XElement e){Ok(Type(e,"array")&&e.Elements().Count()==2,"需要二维坐标 [x,y]。");return e.Elements().Select(p=>N(p)).ToArray();}
        internal static string Symbol(XElement x,string key) {
            string s=S(x,key,120);
            Ok(s.IndexOfAny("\\/:;*?\"<>|,=\u0060".ToCharArray())<0&&!s.Equals("Defpoints",StringComparison.OrdinalIgnoreCase),"请使用普通图层或块名。");
            return s;
        }
        static string Label(XElement x){
            string s=S(x,"text",240);
            Ok(!s.Contains("%<")&&!s.Contains(">%")&&!s.Contains("\\")&&!s.Contains("%%")&&!s.Contains("{")&&!s.Contains("}"),"仅支持普通单行文字。");return s;
        }
        static void Different(double[] p,double[] q){Ok(p[0]!=q[0]||p[1]!=q[1],"起点和终点重合。");}
        internal static byte[] ReadSource(string path){
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                long size=f.Length;
                Ok(size>0&&size<=Max,"请选择不超过 1 MiB 的方案 JSON。");
                var bytes=new byte[(int)size];
                for(int at=0;at<bytes.Length;){
                    int n=f.Read(bytes,at,bytes.Length-at);Ok(n>0,"方案文件读取中断。");at+=n;
                }
                Ok(f.Length==size,"方案文件读取期间发生了变化。");
                return bytes;
            }
        }
        // The Framework JSON reader accepts extra roots, trailing commas and
        // malformed numbers. Check the grammar before building the shared tree.
        sealed class Syntax {
            readonly string source;
            int at;
            internal Syntax(string source){this.source=source;}
            static void Need(bool valid){Ok(valid,"方案 JSON 语法错误或嵌套过深。");}
            bool Take(char c){if(at>=source.Length||source[at]!=c)return false;at++;return true;}
            void Space(){while(at<source.Length&&" \r\n\t".IndexOf(source[at])>=0)at++;}
            void Quoted(){
                Need(Take('"'));
                bool high=false;
                while(!Take('"')){
                    Need(at<source.Length);
                    char c=source[at++];Need(c>=32);
                    if(c=='\\'){
                        Need(at<source.Length);
                        c=source[at++];
                        if(c=='u'){
                            int n=0;
                            for(int k=0;k<4;k++){
                                Need(at<source.Length);
                                int digit="0123456789abcdefABCDEF".IndexOf(source[at++]);Need(digit>=0);
                                n=16*n+(digit>=16?digit-6:digit);
                            }
                            c=(char)n;
                        }else Need("\"\\/bfnrt".IndexOf(c)>=0);
                    }
                    Need(Char.IsLowSurrogate(c)==high);high=Char.IsHighSurrogate(c);
                }
                Need(!high);
            }
            void Digits(){
                int first=at;
                while(at<source.Length&&source[at]>='0'&&source[at]<='9')at++;
                Need(at>first);
            }
            void Value(int depth){
                Space();Need(depth>0&&at<source.Length);
                char first=source[at];
                if(first=='{'||first=='['){
                    at++;Space();
                    char end=first=='{'?'}':']';
                    if(Take(end))return;
                    int members=0;
                    do{
                        // Even the largest valid array (polyline vertices) is bounded.
                        Ok(++members<=(first=='{'?32:2000),"方案字段或数组元素过多。");
                        if(first=='{'){Space();Quoted();Space();Need(Take(':'));}
                        Value(depth-1);Space();
                    }while(Take(','));
                    Need(Take(end));
                }else if(first=='"')Quoted();
                else if(first=='t'||first=='f'||first=='n'){
                    string token=first=='t'?"true":first=='f'?"false":"null";
                    Need(String.CompareOrdinal(source,at,token,0,token.Length)==0);at+=token.Length;
                }else{
                    Take('-');if(!Take('0'))Digits();
                    if(Take('.'))Digits();
                    if(Take('e')||Take('E')){if(!Take('+'))Take('-');Digits();}
                }
            }
            internal void Check(int depth){Value(depth);Space();Need(at==source.Length);}
        }
        internal static XElement JsonRoot(byte[] bytes,int depth) {
            Ok(bytes!=null&&bytes.Length>0&&bytes.Length<=Max,"方案为空或过大。");
            int skip=bytes.Length>=3&&bytes[0]==239&&bytes[1]==187&&bytes[2]==191?3:0;
            var utf8=new UTF8Encoding(false,true);
            var q=new XmlDictionaryReaderQuotas{MaxDepth=depth,MaxStringContentLength=4096,MaxArrayLength=50000,MaxNameTableCharCount=4096};
            XElement root;
            try{
                new Syntax(utf8.GetString(bytes,skip,bytes.Length-skip)).Check(depth);
                using(var reader=JsonReaderWriterFactory.CreateJsonReader(bytes,skip,bytes.Length-skip,utf8,q,null)){
                    root=XDocument.Load(reader,LoadOptions.PreserveWhitespace).Root;
                }
            }catch(DecoderFallbackException){throw new InvalidDataException("请使用 UTF-8 编码的方案 JSON。");}
            catch(XmlException){throw new InvalidDataException("方案 JSON 格式或嵌套层数不受支持。");}
            catch(FormatException){throw new InvalidDataException("方案 JSON 中有无效字符。");}
            Ok(root!=null,"方案为空。");
            foreach(var node in root.DescendantsAndSelf()){
                // Escaped JSON keys are emitted as <a:item item="...">. Restore
                // only simple names so Fields sees the decoded duplicates too.
                if(node.Name==XName.Get("item","item")){
                    var name=(string)node.Attribute("item");
                    Ok(name!=null&&Regex.IsMatch(name,@"\A[A-Za-z][A-Za-z0-9]{0,31}\z"),"字段名无效。");
                    node.Name=name;node.Attribute("item").Remove();
                    node.Attributes().Where(a=>a.IsNamespaceDeclaration).Remove();
                }
                Ok(node.Attributes().All(a=>a.Name=="type"),"不支持元数据或类型声明。");
            }
            return root;
        }
        public static Proposal Read(string path){return Parse(ReadSource(path));}
        public static Proposal Parse(byte[] bytes){return FromObject(JsonRoot(bytes,10));}
        internal static Proposal FromObject(XElement root) {
            Fields(root,"format base title operations");
            Ok(S(root,"format",40)=="plotnib/1","只接受 plotnib/1 修改清单。");
            var res=new Proposal{Base=S(root,"base",64),Title=S(root,"title",100),Ops=new List<Op>()};
            Ok(res.Base=="NEW"||Codec.IsSha(res.Base),"基线标识无效。");
            var arr=root.Element("operations");
            Ok(Type(arr,"array")&&arr.Elements().Count()>=1&&arr.Elements().Count()<=500,"每份清单需含 1 至 500 个操作。");
            var seen=new HashSet<string>();int total=0;
            foreach(var x in arr.Elements()){
                var o=new Op{Kind=S(x,"op",16)};
                string keys;
                switch(o.Kind){
                    case "line": keys="layer a b";o.A=Point(x.Element("a"));o.B=Point(x.Element("b"));Different(o.A,o.B);break;
                    case "polyline":
                        keys="layer points closed";var pts=x.Element("points");var closed=x.Element("closed");
                        Ok(Type(closed,"boolean")&&Type(pts,"array"),"多段线缺少点或闭合标志。");
                        o.Closed=closed.Value=="true";o.Points=pts.Elements().Select(Point).ToList();
                        total+=o.Points.Count;Ok(o.Points.Count>=(o.Closed?3:2)&&o.Points.Count<=2000&&total<=20000,"多段线点数超限。");
                        for(int i=1;i<o.Points.Count;i++)Different(o.Points[i-1],o.Points[i]);
                        if(o.Closed)Different(o.Points.First(),o.Points.Last());break;
                    case "circle":case "arc":
                        keys="layer center radius";o.A=Point(x.Element("center"));o.Radius=N(x.Element("radius"),1e8,1e-6);
                        if(o.Kind=="arc"){
                            keys+=" start end";o.Start=N(x.Element("start"),360,0);o.End=N(x.Element("end"),360,0);
                            Ok(o.Start%360!=o.End%360,"圆弧角度重合。");
                        }break;
                    case "text":case "insert":
                        keys="layer at rotation";o.A=Point(x.Element("at"));o.Rotation=N(x.Element("rotation"),360,-360);
                        if(o.Kind=="text"){keys+=" text height";o.Text=Label(x);o.Height=N(x.Element("height"),1e6,1e-5);}
                        else{keys+=" block scale";o.Block=Symbol(x,"block");o.Scale=N(x.Element("scale"),10000,0.0001);}
                        break;
                    case "move":case "copy":keys="handle by";o.A=Point(x.Element("by"));Different(o.A,new double[]{0,0});break;
                    case "setText":keys="handle text";o.Text=Label(x);break;
                    case "setLayer":keys="handle layer";break;
                    default:throw new InvalidDataException("清单含有未支持的操作。");
                }
                Fields(x,"op "+keys);
                if(keys.Contains("layer"))o.Layer=Symbol(x,"layer");
                if(keys.Contains("handle")){
                    o.Handle=S(x,"handle",16).ToUpperInvariant();
                    Ok(res.Base!="NEW"&&Regex.IsMatch(o.Handle,@"\A[0-9A-Fa-f]{1,16}\z")&&o.Handle[0]!='0',"句柄无效或新图引用了原图。");
                    Ok(!seen.Contains(o.Handle),"同一图元只能改一次，复制需在修改之前。");
                    if(o.Kind!="copy")seen.Add(o.Handle);
                }
                res.Ops.Add(o);
            }
            return res;
        }
    }
}
