// An untrusted seat selection names two existing INSERTs in one library.
// It cannot supply a source path or destination, dimensions or executable text.
using System;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PlotNib {
    [DataContract]
    internal sealed class FurnitureSelection {
        [DataContract]
        internal sealed class Item {
            [DataMember] public string name, handle;
            internal static Item Read(XElement x){
                Proposal.Fields(x,"name handle");
                var h=Proposal.S(x,"handle",16);
                Codec.Require(Regex.IsMatch(h,@"\A[1-9A-Fa-f][0-9A-Fa-f]{0,15}\z"),"图库中的实例句柄无效。");
                return new Item{name=Proposal.Symbol(x,"name"),handle=h.ToUpperInvariant()};
            }
        }
        internal const string Format="plotnib/office-furniture/1";
        [DataMember] public string format=Format, library;
        [DataMember] public Item desk, chair;
        internal static FurnitureSelection Parse(byte[] bytes){
            Codec.Require(bytes!=null&&bytes.Length>0&&bytes.Length<=8192,"选型清单为空或超过 8 KiB。");
            var o=Proposal.JsonRoot(bytes,6);
            Proposal.Fields(o,"format library desk chair");
            Codec.Require(Proposal.S(o,"format",40)==Format,"请选择工位选型清单。");
            var seats=new FurnitureSelection{library=Proposal.S(o,"library",64),
                desk=Item.Read(o.Element("desk")),chair=Item.Read(o.Element("chair"))};
            Codec.Require(Codec.IsSha(seats.library),"图库内容摘要无效。");
            Codec.Require(seats.desk.handle!=seats.chair.handle&&
                !String.Equals(seats.desk.name,seats.chair.name,StringComparison.OrdinalIgnoreCase),
                "办公桌、办公椅需要两个不同的已有图块。");
            return seats;
        }
    }
}
