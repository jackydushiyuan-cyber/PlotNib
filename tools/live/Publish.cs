// Use the same transaction, origin and version verification as DWGWTNEW.
// Only new worktrees are published. No web route writes or merges a primary.
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace PlotNib {
    public sealed partial class ProjectStore {
        string Publish(string project,string label,string stage,Dictionary<string,string> expected){
            var head=Head();
            Codec.Require(head!=null && head.Id==project && head.Origin==null,"需要主稿当前提交。请重新导出会审快照。");
            PlainChain(stage);
            foreach(var name in expected.Keys){ SimpleName(name,true);head.Sheet(name); }
            return CheckoutCore(head,label,true,(fork,start)=>{
                var ids=new List<string>();
                foreach(var member in start.Sheets){
                    var h=fork.Sheet(member.Name);
                    string hash;
                    if(!expected.TryGetValue(member.Name,out hash)){ids.Add(member.Id);continue;}
                    var file=Path.Combine(stage,member.Name);
                    Codec.Plain(file);
                    Codec.Require(Codec.IsSha(hash)&&hash!=member.Sha&&Codec.HashFile(file)==hash,"候选图纸变化或未修改。");
                    var prev=h.EnsureCurrent();
                    Codec.Require(member.Matches(prev),"工作副本已变化。");
                    string temp=Path.Combine(fork.DirectoryPath,".live-"+Guid.NewGuid().ToString("N")+".dwg");
                    File.Copy(file,temp,false);
                    Codec.Require(Codec.HashFile(temp)==hash,"暂存图纸已变化。");
                    File.Replace(temp,h.FilePath,null);
                    var saved=h.Capture("AI 协作",label,true);
                    Codec.Require(saved.Parent==prev.Id&&saved.Sha256==hash,"工作副本校验失败。");
                    ids.Add(saved.Id);
                }
                var tip=expected.Count==0?start:fork.Commit(start.Id,"AI 协作 "+label,ids.ToArray());
                Codec.Require(tip.Origin==head.Id&&tip.Sheets.Count(s=>s.Sha!=start.Sheet(s.Name).Sha)==expected.Count,
                              "工作副本范围不符。");
                Codec.Require(fork.Verify(CancellationToken.None).Issues.Count==0,"工作副本历史校验失败。");
                return tip;
            });
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            try{
                if(args.Length<4||args.Length%2!=0)throw new ArgumentException();
                var files=new Dictionary<string,string>(Names);
                for(int i=4;i<args.Length;i+=2)files.Add(args[i],args[i+1]);
                var p=new ProjectStore(args[0]);
                Console.WriteLine(p.Publish(args[1],args[2],args[3],files));
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e.Message);return 2;}
        }
    }
}
