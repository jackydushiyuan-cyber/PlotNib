// Project-local source evidence frozen when an editable worktree is created.
// This is not a confirmation or a remote reference. The worktree can be verified
// offline and never consults a later owner link head to decide what it inherited.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;

namespace PlotNib {
    [DataContract]
    sealed class InheritedLinkSource {
        [DataMember] public string EventId;
        [DataMember] public ObjectLinkRecord Record;
    }

    [DataContract]
    sealed class InheritedLinkSnapshot {
        [DataMember] public string Format,SourceSeries,SourceProjectId,SourceHeadId,Label;
        [DataMember] public int SourceNumber,SourceEvents,Skipped;
        [DataMember] public bool Historical;
        [DataMember] public InheritedLinkSource[] Entries;
    }

    public sealed partial class ProjectStore {
        const string SeedFormat="plotnib/inherited-links/1";
        const int MaxSeedBytes=32*1024*1024;
        string SeedPath {get{return Path.Combine(Meta,"links.seed");}}

        // Called within the source Checkout lease. The public ObjectLinks method
        // takes the same lock and must never be called here.
        byte[] FreezeLinks(ProjectStamp selected,string label){
            var seed=new InheritedLinkSnapshot{Format=SeedFormat,SourceSeries=selected.Series,SourceProjectId=selected.Id,
                SourceNumber=selected.Number,Label=label,Historical=selected.Id!=Head().Id,
                SourceHeadId="",Entries=new InheritedLinkSource[0]};
            if(!seed.Historical){
                var book=LoadLinks();
                Codec.Require(book.Latest.Id==selected.Id&&book.Latest.Origin==null,"关联来源项目已变化。");
                var views=LinkViews(book,false,true,CancellationToken.None);
                seed.SourceHeadId=book.Head;seed.SourceEvents=book.Events.Count;
                seed.Entries=views.Where(v=>v.Current).Select(v=>new InheritedLinkSource{
                    EventId=v.Record.Id,Record=v.Record}).ToArray();
                seed.Skipped=views.Length-seed.Entries.Length;
            }
            var bytes=Codec.Encode(seed);
            Codec.Require(bytes.Length<=MaxSeedBytes,"继承的关联记录超过 32 MiB，请先缩小工作副本的关联范围。");
            return bytes;
        }

        // Called only by Initialize under the unpublished worktree's own lease.
        string InstallLinkSeed(ProjectStamp source,string label,byte[] bytes){
            if(bytes==null)return null;
            Codec.Require(source!=null&&source.Origin==null&&bytes.Length<=MaxSeedBytes,"工作副本关联来源无效。");
            var seed=Codec.Decode<InheritedLinkSnapshot>(bytes);
            Codec.Require(seed!=null&&seed.Format==SeedFormat&&seed.SourceSeries==source.Series&&seed.SourceProjectId==source.Id&&
                seed.SourceNumber==source.Number&&seed.Label==label,"工作副本关联清单与来源不符。");
            Codec.Plain(SeedPath);
            Codec.NewFile(SeedPath,bytes);
            var id=Codec.Hash(bytes);
            Codec.Require(Codec.HashFile(SeedPath)==id,"工作副本关联清单写入校验失败。");
            return id;
        }

        InheritedLinkSnapshot ReadLinkSeed(ProjectStamp start,CancellationToken cancel){
            Codec.Plain(SeedPath);
            Codec.Require(!Directory.Exists(SeedPath),"工作副本关联路径异常。");
            if(start.InheritedLinksId==null){
                Codec.Require(!File.Exists(SeedPath),"工作副本含未登记的关联清单，请核对起点。");
                return null;
            }
            Codec.Require(start.Number==1&&start.Origin!=null&&File.Exists(SeedPath)&&
                new FileInfo(SeedPath).Length<=MaxSeedBytes,"工作副本关联清单缺失或过大。");
            var bytes=File.ReadAllBytes(SeedPath);
            Codec.Require(Codec.Hash(bytes)==start.InheritedLinksId,"工作副本继承的关联摘要不匹配。");
            var seed=Codec.Decode<InheritedLinkSnapshot>(bytes);
            Codec.Require(seed!=null&&seed.Format==SeedFormat&&seed.Entries!=null&&
                seed.SourceSeries!=null&&Regex.IsMatch(seed.SourceSeries,@"\A[0-9a-f]{32}\z")&&seed.SourceSeries!=start.Series&&
                seed.SourceProjectId==start.Origin&&seed.Label==start.Label&&seed.SourceNumber>0&&seed.SourceNumber<100000000&&
                seed.SourceEvents>=0&&seed.SourceEvents<100000000&&seed.Skipped>=0&&
                seed.Entries.Length<=seed.SourceEvents-seed.Skipped&&(!seed.Historical||seed.SourceEvents==0)&&
                (seed.SourceEvents==0?seed.SourceHeadId=="":Codec.IsSha(seed.SourceHeadId)),
                "工作副本的关联来源信息无效。");
            int prior=0;
            foreach(var item in seed.Entries){
                cancel.ThrowIfCancellationRequested();
                Codec.Require(item!=null&&item.Record!=null&&Codec.IsSha(item.EventId)&&
                    Codec.Hash(Codec.Encode(item.Record))==item.EventId,"继承的关联与原记录摘要不符。");
                var r=item.Record;r.Id=item.EventId;
                DateTime time;
                Codec.Require(r.Format==LinkFormat&&r.Series==seed.SourceSeries&&
                    ((r.Action=="确认"&&r.Target==null)||(r.Action=="重新确认"&&r.Number>1&&Codec.IsSha(r.Target)&&r.Target!=r.Id))&&
                    r.Number>prior&&r.Number<=seed.SourceEvents&&(r.Number!=seed.SourceEvents||r.Id==seed.SourceHeadId)&&
                    (r.Number==1?r.Parent=="":Codec.IsSha(r.Parent))&&Codec.IsSha(r.ProjectId)&&
                    r.ProjectNumber>0&&r.ProjectNumber<=seed.SourceNumber&&
                    (r.ProjectNumber!=seed.SourceNumber||r.ProjectId==seed.SourceProjectId)&&
                    DateTime.TryParseExact(r.Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out time)&&time.Kind==DateTimeKind.Utc,
                    "工作副本缺少有效的原确认依据。");
                prior=r.Number;
                LinkText(r.Note,160);
                if(r.Context!=null)LinkText(r.Context,2048);
                var plan=start.Sheet(r.PlanName);var front=start.Sheet(r.FrontName);
                Codec.Require(!Same(plan.Name,front.Name)&&plan.Name==r.PlanName&&front.Name==r.FrontName&&
                    r.PlanSha==plan.Sha&&r.FrontSha==front.Sha&&Change.ValidId(r.PlanHandle)&&Change.ValidId(r.FrontHandle),
                    "继承的关联与副本起点图纸不一致。");
            }
            return seed;
        }

        void ApplyLinkSeed(LinkBook book,CancellationToken cancel){
            var seed=ReadLinkSeed(book.Start,cancel);
            if(seed==null){
                if(book.Start.Origin!=null)book.InheritanceIssue="旧工作副本未保存建立时的关联依据，未自动继承。";
                return;
            }
            book.SourceHeadId=seed.SourceHeadId;
            if(seed.Historical)book.InheritanceIssue="副本从历史节点建立，未带入主稿后续的关联。";
            else if(seed.Skipped!=0)book.InheritanceIssue="建立副本时有 "+seed.Skipped+" 条待核关联未带入。";
            book.IndexBytes+=new FileInfo(SeedPath).Length;
            foreach(var item in seed.Entries)book.Inherit(item.Record);
        }

        void MatchLinkSeed(ProjectStamp start,ProjectStamp anchor){
            var seed=ReadLinkSeed(start,CancellationToken.None);
            if(seed!=null)Codec.Require(seed.SourceSeries==anchor.Series&&seed.SourceNumber==anchor.Number&&seed.SourceProjectId==anchor.Id,
                "工作副本关联来源与主项目节点不一致。");
        }
    }
}
