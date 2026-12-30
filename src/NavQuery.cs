using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;

namespace PlotNib {
    // A deliberately small input language. Never turn user text into CAD commands.
    public sealed class NavRequest {
        public string action, file, layout, query, handle, text, block, expectedFile;
        public int pid;
        public long expires;
        public bool show;
    }
    public sealed class NavHit {
        public string handle, name, layer, kind, layout, file;
        public double x,y;
    }
    public sealed class NavAnswer {
        public string action,code,message,file,layout,url;
        public bool ok,reused,unchanged,panelVisible;
        public int pid;
        public string[] selection,documents,layouts;
        public double[] view;
        public NavHit[] candidates = new NavHit[0];
        public NavHit target;
    }
    internal sealed class NavError:Exception {
        internal string Code;
        internal NavError(string code,string why):base(why){Code=code;}
    }
    internal class NavQuery {
        internal string Layout,Value,Kind,File,Search;
        internal static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        internal static string LayoutName(string value){return value=="模型"?"Model":value;}
        internal static void Need(bool valid,string code,string why){if(!valid)throw new NavError(code,why);}
        static string Strip(string s){
            return s.Trim().Trim('「','」','“','”','"').Trim();
        }
        internal static NavQuery Parse(NavRequest r) {
            Need(new[]{r.query,r.handle,r.text,r.block}.Count(s=>!String.IsNullOrWhiteSpace(s))==1,
                "invalid_query","输入一处文字、图块名或 #句柄，例如「定位文字 办公室」。");
            var q=new NavQuery{Layout=LayoutName(r.layout), File=r.file, Kind="any"};
            if(!String.IsNullOrWhiteSpace(r.query)){
                string s=r.query.Trim();
                Need(s.Length<=256&&!s.Any(Char.IsControl),"invalid_query","请一次输入一个位置，最多 256 个字符。");
                var f=Regex.Match(s,@"^打开\s*[「“""]?(.+?\.dwg)[」”""]?\s*[,，]\s*(.+)$",RegexOptions.IgnoreCase);
                if(f.Success){
                    Need(String.IsNullOrEmpty(r.file)||Same(r.file,f.Groups[1].Value),"wrong_document","指定的图纸与当前目标不同，请先选定图纸。");
                    q.File=f.Groups[1].Value;s=f.Groups[2].Value;
                }
                q.Search=s;
                var m=Regex.Match(s,@"^(?:在|切到|切换到|转到)\s*(?:布局\s*)?(.+?)(?:\s*布局)?(?:里|中)?\s*(?:[,，]\s*|(?=定位|查找|找到|选中|高亮))(.+)$");
                if(m.Success){
                    var layout=LayoutName(Strip(m.Groups[1].Value));
                    Need(!String.IsNullOrWhiteSpace(layout)&&
                        (String.IsNullOrWhiteSpace(q.Layout)||Same(q.Layout,layout)),"wrong_layout","布局条件有冲突，请指定一个布局。");
                    q.Layout=layout;s=m.Groups[2].Value;
                }
                s=Regex.Replace(s,@"^(?:请|帮我)?(?:定位到|定位|找到|查找|选中|高亮|找一下|找)\s*","").Trim();
                if(s.StartsWith("#")||s.StartsWith("句柄")){
                    q.Kind="handle";s=Regex.Replace(s,@"^(?:句柄\s*)?#?","");
                }else if(s.StartsWith("文字")||s.StartsWith("图块")){
                    q.Kind=s.StartsWith("文字")?"text":"block";s=s.Substring(2);
                }
                q.Value=Strip(s);
            }else if(!String.IsNullOrWhiteSpace(r.handle)){
                q.Kind="handle";q.Value=r.handle.Trim().TrimStart('#');
            }else if(!String.IsNullOrWhiteSpace(r.text)){
                q.Kind="text";q.Value=r.text;
            }else{q.Kind="block";q.Value=r.block;}
            Need(!String.IsNullOrWhiteSpace(q.Value)&&q.Value.Length<=256&&!q.Value.Any(Char.IsControl),"invalid_query","请输入要查找的具体内容。");
            if(q.Kind=="handle"){
                Need(Regex.IsMatch(q.Value,"^[1-9A-Fa-f][0-9A-Fa-f]{0,15}$"),"invalid_handle","句柄应为 # 后接十六进制编号。");
                q.Value=q.Value.ToUpperInvariant();
            }
            return q;
        }
        internal bool Match(string kind,string value) {
            return (Kind=="any"||Kind==kind)&&Same(value,Value);
        }
    }
}
