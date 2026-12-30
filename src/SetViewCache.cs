// A disposable, current-user index of verified byte ranges. A hit avoids the
// native DWG decoder only. It never bypasses the project's integrity checks.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace PlotNib {
    [DataContract] internal sealed class SetCachePart {
        [DataMember] public string Name,Sha,Unit,Digest;
        [DataMember(EmitDefaultValue=false)] public string TrialBlock;
        [DataMember] public int Offset,Length;
    }
    [DataContract] internal sealed class SetCacheSnapshot {
        [DataMember] public string File,Sha;
        [DataMember] public int Length;
        [DataMember] public SetCachePart[] Parts;
    }

    internal sealed class SetViewCache {
        internal const string Filename="set-view-cache-v2.bin";
        internal const int IndexLimit=128*1024,PageLimit=8,ReadLimit=2*SetView.MaxBytes;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        // This list controls reuse of a frozen view only. TrialDrawing still
        // reopens the DWG and applies its independent edit policy.
        static readonly string[] Simple={"LINE","LWPOLYLINE","ARC","CIRCLE","TEXT","MTEXT","INSERT","SOLID","POINT","DIMENSION"};
        readonly string dir,index;
        readonly byte[] scope;
        readonly List<SetCacheSnapshot> pages=new List<SetCacheSnapshot>();
        readonly List<SetCachePart> written=new List<SetCachePart>();
        readonly List<string> metrics=new List<string>();
        readonly Dictionary<string,byte[]> hits=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        readonly Dictionary<string,SetCachePart> identities=new Dictionary<string,SetCachePart>(StringComparer.Ordinal);
        readonly HashSet<string> noStore=new HashSet<string>(StringComparer.Ordinal);
        string previous;
        bool disabled;
        int parsed,used;
        long indexBytes,readBytes,fromCache,indexWritten;
        readonly Stopwatch native=new Stopwatch();
        internal bool Recovered;
        internal long OutputWritten;
        internal readonly Stopwatch Total=Stopwatch.StartNew(),Verify=new Stopwatch(),Lookup=new Stopwatch(),
            Project=new Stopwatch(),Render=new Stopwatch(),Publish=new Stopwatch(),SaveIndex=new Stopwatch();
        static string Ms(Stopwatch watch){return watch.Elapsed.TotalMilliseconds.ToString("0.00",CultureInfo.InvariantCulture);}
        internal static byte[] Scope(ProjectStamp head){
            // Rebuilds, host changes, projects and individual Windows users
            // intentionally do not share a decoder's output.
            return Utf8.GetBytes("plotnib/set-view-cache/2|"+head.Series+"|"+
                typeof(SetView).Module.ModuleVersionId+"|"+typeof(Database).Module.ModuleVersionId+"|"+
                AppDomain.CurrentDomain.FriendlyName);
        }
        internal SetViewCache(string meta,ProjectStamp head){
            dir=Path.Combine(meta,"tasks");
            index=Path.Combine(dir,Filename);
            scope=Scope(head);
        }

        static byte[] ReadOnly(string path,int limit){
            ProjectStore.PlainChain(path);
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.SequentialScan)){
                Codec.Require(stream.Length>=0&&stream.Length<=limit,"缓存大小异常。");
                byte[] data=new byte[(int)stream.Length];
                for(int i=0;i<data.Length;){
                    int n=stream.Read(data,i,data.Length-i);
                    Codec.Require(n>0,"缓存读取不完整。");i+=n;
                }
                return data;
            }
        }
        static bool Unit(string name){
            UnitsValue unit;
            return !String.IsNullOrEmpty(name)&&Enum.TryParse(name,out unit)&&unit!=UnitsValue.Undefined&&
                Enum.IsDefined(typeof(UnitsValue),unit)&&unit.ToString()==name;
        }
        static bool Reviewable(string block){
            return block==null||block=="format"||block=="structure";
        }
        static bool Complete(ContextRow r){
            if(r==null||r.guard!=null||(r.locked&&!r.protectedGeometry)||r.partial||r.parts==null||r.parts.Count==0||!PlainType(r.type))return false;
            // Placement is needed to instantiate a symbol, not to display its
            // already projected geometry. Never fabricate a missing placement.
            if(r.type=="INSERT")return !String.IsNullOrWhiteSpace(r.block);
            // Hidden labels are valid. Only reuse dimensions with a measured
            // span (aligned or rotated) and a complete graphical projection.
            if(r.type=="DIMENSION")return r.measure.HasValue&&r.measure.Value>=0&&!Double.IsInfinity(r.measure.Value);
            return true;
        }
        internal static bool Eligible(DrawingContext ctx){
            return ctx!=null&&!ctx.library&&Reviewable(ctx.trialBlock)&&ctx.incomplete==0&&Unit(ctx.unit)&&
                ctx.selected!=null&&ctx.selected.Count==0&&ctx.rows.Count>0&&ctx.layers.Count>0&&ctx.rows.All(Complete);
        }
        internal void Exclude(SheetRef s){noStore.Add(s.Name);}
        internal static bool PlainType(string type){return Simple.Contains(type);}
        static bool Matches(SetCachePart p,SheetRef s){return p.Name==s.Name&&p.Sha==s.Sha;}
        static void Validate(SetCacheSnapshot p){
            Codec.Require(p!=null&&p.Length>0&&p.Length<=SetView.MaxBytes&&Codec.IsSha(p.Sha)&&
                Regex.IsMatch(p.File??"",@"\Aset-view-p[0-9]{4,10}-[0-9a-f]{16}\.json\z")&&
                p.Parts!=null&&p.Parts.Length>0&&p.Parts.Length<=SetView.MaxSheets,"缓存指向无效。");
            int end=0;var names=new HashSet<string>(ProjectStore.Names);
            foreach(var e in p.Parts){
                Codec.Require(e!=null&&Codec.IsSha(e.Sha)&&Codec.IsSha(e.Digest)&&Unit(e.Unit)&&Reviewable(e.TrialBlock)&&
                    e.Offset>end&&e.Length>0&&e.Length<=p.Length-e.Offset&&names.Add(e.Name),"缓存记录异常。");
                ProjectStore.SimpleName(e.Name,true);
                end=e.Offset+e.Length;
            }
        }
        // Only the inner drawing is reusable. The surrounding version always
        // comes from the current project commit, including after a restore.
        [DataContract] sealed class ProjectionHeader {
            [DataMember(IsRequired=true)] public string format{get;set;}
            [DataMember(IsRequired=true)] public string name{get;set;}
            [DataMember(IsRequired=true)] public string sha{get;set;}
            [DataMember(IsRequired=true)] public string unit{get;set;}
            [DataMember(IsRequired=true)] public int incomplete{get;set;}
            [DataMember(IsRequired=true)] public string[] selected{get;set;}
            [DataMember] public string trialBlock{get;set;}
        }
        static void VerifyIdentity(byte[] bytes,SetCachePart e){
            // LoadPage has verified both hashes against this build's protected
            // index. Do not walk millions of coordinates just to read metadata.
            // Canonical row boundaries cannot appear in escaped drawing text.
            const string marker=",\"rows\":[";
            var text=Utf8.GetString(bytes);
            int first=text.IndexOf(marker,StringComparison.Ordinal);
            int end=text.LastIndexOf("],\"selected\":",StringComparison.Ordinal);
            Codec.Require(first>0&&end>first+marker.Length&&text[first+marker.Length]=='{'&&text[end-1]=='}'&&
                text.IndexOf(",\"layers\":[{",StringComparison.Ordinal)>0&&text.IndexOfAny(new[]{'<','>','&'})<0,
                "缓存投影不完整。");
            int start=first+marker.Length;
            var h=Codec.Decode<ProjectionHeader>(Utf8.GetBytes(text.Remove(start,end-start)));
            Codec.Require(h!=null&&h.format=="dwg-context/1"&&h.name==e.Name&&h.sha==e.Sha&&
                h.unit==e.Unit&&h.trialBlock==e.TrialBlock&&h.incomplete==0&&h.selected!=null&&h.selected.Length==0,
                "缓存图名、内容或单位不对应。");
        }
        void LoadPage(SetCacheSnapshot page,SheetRef[] needs){
            var chosen=page.Parts.Where(p=>needs.Any(s=>Matches(p,s))&&!hits.ContainsKey(p.Name)).ToArray();
            if(chosen.Length==0||readBytes+page.Length>ReadLimit)return;
            readBytes+=page.Length;
            byte[] raw=ReadOnly(Path.Combine(dir,page.File),page.Length);
            Codec.Require(raw.Length==page.Length&&Codec.Hash(raw)==page.Sha,"缓存源文件被改动。");
            var accepted=new Dictionary<string,byte[]>();
            foreach(var p in chosen){
                var piece=new byte[p.Length];
                Buffer.BlockCopy(raw,p.Offset,piece,0,p.Length);
                Codec.Require(Codec.Hash(piece)==p.Digest,"缓存投影被改动。");
                VerifyIdentity(piece,p);
                accepted.Add(p.Name,piece);
            }
            foreach(var p in chosen){
                hits.Add(p.Name,accepted[p.Name]);
                identities.Add(p.Name,p);
            }
        }
        internal void Load(SheetRef[] needs){
            Lookup.Start();
            try{
                ProjectStore.PlainChain(index);
                if(Directory.Exists(index)){disabled=true;return;}
                if(!File.Exists(index))return;
                byte[] disk=ReadOnly(index,IndexLimit);
                previous=Codec.Hash(disk);indexBytes=disk.Length;
                byte[] raw=ProtectedData.Unprotect(disk,scope,DataProtectionScope.CurrentUser);
                var loaded=Codec.Decode<SetCacheSnapshot[]>(raw);
                Codec.Require(loaded!=null&&loaded.Length<=PageLimit,"缓存页数异常。");
                foreach(var p in loaded)Validate(p);
                pages.AddRange(loaded);
                // Prefer one five-sheet snapshot over several partial exports.
                var best=pages.OrderByDescending(p=>p.Parts.Count(c=>needs.Any(s=>Matches(c,s)))).ToArray();
                foreach(var page in best){
                    if(hits.Count==needs.Length)break;
                    try{LoadPage(page,needs);}
                    catch(Exception e){
                        if(e is OutOfMemoryException)throw;
                        pages.Remove(page);
                    }
                }
            }catch(Exception e){
                if(e is OutOfMemoryException)throw;
                if(previous==null)disabled=true;
                pages.Clear();hits.Clear();identities.Clear();
            }finally{Lookup.Stop();}
        }

        internal bool Fetch(SheetRef sheet,out byte[] bytes){
            if(!hits.TryGetValue(sheet.Name,out bytes)){
                native.Start();parsed++;return false;
            }
            hits.Remove(sheet.Name);fromCache+=bytes.Length;used++;return true;
        }
        internal void Parsed(){native.Stop();}
        internal void Record(SheetRef sheet,DrawingContext decoded,byte[] bytes,int offset,Stopwatch timer){
            bool hit=decoded==null,ok=hit||(!noStore.Contains(sheet.Name)&&Eligible(decoded));
            if(ok)written.Add(new SetCachePart{Name=sheet.Name,Sha=sheet.Sha,
                Unit=hit?identities[sheet.Name].Unit:decoded.unit,
                TrialBlock=hit?identities[sheet.Name].TrialBlock:decoded.trialBlock,
                Digest=Codec.Hash(bytes),Offset=offset,Length=bytes.Length});
            metrics.Add("PLOTNIB_SET_SOURCE n="+(metrics.Count+1)+" version="+sheet.Version+" sha="+sheet.Sha+
                " status="+(hit?"hit":"miss")+" bytes="+bytes.Length+" ms="+Ms(timer));
        }
        void Replace(byte[] data){
            ProjectStore.PlainChain(index);
            if(previous==null){Codec.NewFile(index,data);return;}
            Codec.Require(Codec.Hash(ReadOnly(index,IndexLimit))==previous,"缓存索引被改动。");
            string temp=Path.Combine(dir,"sv-"+Guid.NewGuid().ToString("N").Substring(0,16)+".tmp");
            bool owned=false;
            try{
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    owned=true;stream.Write(data,0,data.Length);stream.Flush(true);
                }
                ProjectStore.PlainChain(index);
                File.Replace(temp,index,null);
                owned=false;
            }finally{if(owned){ProjectStore.PlainChain(temp);File.Delete(temp);}}
        }
        internal void Save(string prefix,byte[] json){
            if(disabled||written.Count==0)return;
            SaveIndex.Start();
            try{
                var page=new SetCacheSnapshot{File=Path.GetFileName(prefix)+".json",Sha=Codec.Hash(json),
                    Length=json.Length,Parts=written.ToArray()};
                Validate(page);
                if(pages.Any(p=>p.File==page.File&&p.Sha==page.Sha))return;
                var keep=new List<SetCacheSnapshot>{page};
                keep.AddRange(pages.Where(p=>p.File!=page.File).Take(PageLimit-1));
                byte[] data=ProtectedData.Protect(Codec.Encode(keep.ToArray()),scope,DataProtectionScope.CurrentUser);
                Codec.Require(data.Length<=IndexLimit,"缓存索引过大。");
                Replace(data);indexBytes=indexWritten=data.Length;
            }catch(Exception e){
                if(e is OutOfMemoryException)throw;
                // A disposable index cannot block publication of a verified view.
            }finally{SaveIndex.Stop();}
        }
        internal void Report(Action<string> emit){
            Total.Stop();
            if(emit==null)return;
            if(Recovered){
                emit("原预览文件与预期内容不一致，已保留原件并使用备用文件名。");
            }
            foreach(var line in metrics)emit(line);
            emit("PLOTNIB_SET_CACHE hits="+used+"/"+metrics.Count+" parsed="+parsed+" readBytes="+readBytes+
                " reusedBytes="+fromCache+" indexBytes="+indexBytes+" indexWritten="+indexWritten+" outputWritten="+OutputWritten);
            emit("PLOTNIB_SET_TIMING totalMs="+Ms(Total)+" verifyMs="+Ms(Verify)+" lookupMs="+Ms(Lookup)+
                " encodeMs="+(Project.Elapsed-native.Elapsed).TotalMilliseconds.ToString("0.00",CultureInfo.InvariantCulture)+
                " parseMs="+Ms(native)+" renderMs="+Ms(Render)+
                " publishMs="+Ms(Publish)+" indexMs="+Ms(SaveIndex));
        }
    }
}
