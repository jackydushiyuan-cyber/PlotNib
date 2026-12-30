using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Microsoft.Win32.SafeHandles;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace PlotNib {
    public sealed partial class Commands {
        // No sidecar and no history dependency. A closed document cannot donate a
        // baseline to another document, even if their filenames happen to agree.
        static readonly ConditionalWeakTable<Document,XrefAudit> xrefFirst=new ConditionalWeakTable<Document,XrefAudit>();

        [CommandMethod("DWGPXREF",CommandFlags.NoUndoMarker)]
        public static void AuditXrefs(){
            var doc=Host.DocumentManager.MdiActiveDocument;
            if(doc==null)return;
            Action<string> say=s=>doc.Editor.WriteMessage("\n[PlotNib] "+s+"\n");
            try{
                var now=ReadXrefGraph(doc.Database,doc.IsNamedDrawing?doc.Name:"");
                XrefAudit first;
                if(xrefFirst.TryGetValue(doc,out first)&&first.HostPath!=now.HostPath){
                    xrefFirst.Remove(doc);first=null;
                }
                now.Report(first,say);
                if(first==null&&!now.Partial)xrefFirst.Add(doc,now);
            }catch(System.Exception){say("DWGPXREF 外参读取未完成，未核对；未更新会话基线。");}
        }

        static XrefAudit ReadXrefGraph(Database db,string host){
            const int maxNodes=256,maxEdges=1024;
            var result=new XrefAudit(host);
            // Include ghost nodes. Read only the graph already known to the editor;
            // never resolve, search support paths or open an xref drawing database.
            using(var graph=db.GetHostDwgXrefGraph(true))
            using(var tr=db.TransactionManager.StartOpenCloseTransaction()){
                int count=Math.Min(graph.NumNodes,maxNodes+1),edges=maxEdges;
                var ids=new Dictionary<IntPtr,int>();
                if(count==0||graph.GetXrefNode(0).UnmanagedObject!=graph.HostDrawing.UnmanagedObject){
                    result.Partial=true;return result;
                }
                result.Partial=graph.NumNodes>count;
                for(int i=0;i<count;i++)ids.Add(graph.GetXrefNode(i).UnmanagedObject,i);
                for(int i=1;i<count;i++){
                    var entry=new XrefAudit.Entry();result.Items.Add(entry);
                    try{
                        var node=graph.GetXrefNode(i);
                        entry.Name=node.Name;entry.Status=node.XrefStatus.ToString();
                        for(int j=0;j<node.NumIn;j++){
                            int parent;
                            if(edges--<=0||!ids.TryGetValue(node.In(j).UnmanagedObject,out parent)){
                                result.Partial=true;break;
                            }
                            entry.Parents.Add(parent);
                        }
                        var id=node.BlockTableRecordId;
                        if(id.IsNull||id.Database!=db){result.Partial=true;continue;}
                        var rec=(BlockTableRecord)tr.GetObject(id,OpenMode.ForRead);
                        entry.Key=rec.Handle.ToString();
                        entry.Mode=rec.IsFromOverlayReference?"叠加":rec.IsFromExternalReference?"附着":"未知";
                        entry.Path=XrefDisk.Relative(rec.PathName);
                        if(node.XrefStatus!=XrefStatus.Resolved)continue;
                        if(rec.XrefStatus!=XrefStatus.Resolved||entry.Mode=="未知"||entry.Parents.Count==0){
                            entry.Note="关系或状态不明确";continue;
                        }
                        // This is the already-loaded graph node, not a request to load a file.
                        var loaded=node.Database;
                        if(loaded!=null){
                            var source=loaded.OriginalFileName;
                            entry.Source=String.IsNullOrEmpty(source)?loaded.Filename:source;
                        }
                    }catch(System.Exception){result.Partial=true;entry.Note="节点信息不完整";}
                }
            }
            return result;
        }
    }

    internal sealed class XrefAudit {
        internal sealed class Entry {
            internal string Key,Name,Path,Source,Hash,Note,Mode="未知",Status="Unknown";
            internal readonly List<int> Parents=new List<int>();
            internal string Links;
        }
        internal readonly string HostPath;
        internal readonly List<Entry> Items=new List<Entry>();
        internal bool Partial;
        internal XrefAudit(string path){HostPath=path;}

        static string Label(string s){
            if(String.IsNullOrEmpty(s))return "?";
            var text=new StringBuilder();
            foreach(char c in s){
                if(text.Length>=240){text.Append("…");break;}
                text.Append(Char.IsControl(c)||Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format||
                    c=='%'||c=='"'||c=='\u2028'||c=='\u2029'?'?':c);
            }
            return text.ToString();
        }

        internal void Report(XrefAudit first,Action<string> say){
            var previous=new Dictionary<string,Entry>();
            if(first!=null)foreach(var old in first.Items)previous.Add(old.Key,old);
            say("DWGPXREF 当前图外参（#0 主图；parent 为上级编号）。仅限 CAD 当前依赖图，间接叠加可能不传递；不解析、不登记、不回退。" );
            say(first!=null?"与本图本次打开后首次快照比较，不自动更新。":Partial?"信息不完整，不建立基线。":"首次快照仅留在本次打开的文档内，关闭即失效。再次执行可比较。");
            int resolved=0,missing=0,hashed=0,changed=0,added=0;
            long budget=XrefDisk.MaxTotal;
            for(int i=0;i<Items.Count;i++){
                var item=Items[i];
                var parents=item.Parents.ConvertAll(p=>"#"+p);
                var links=item.Parents.ConvertAll(p=>p==0?"host":Items[p-1].Key);
                links.Sort(StringComparer.Ordinal);item.Links=String.Join(",",links);
                string state="未解析";
                if(item.Status=="FileNotFound"){missing++;state="缺失";}
                if(item.Status=="Resolved"){
                    resolved++;state="已解析";
                    if(item.Note==null)item.Hash=XrefDisk.Fingerprint(HostPath,item.Path,item.Source,ref budget,out item.Note);
                }
                item.Source=null;
                if(item.Hash!=null)hashed++;
                string diff="";
                if(first!=null&&item.Key!=null){
                    Entry old;
                    if(!previous.TryGetValue(item.Key,out old)){added++;diff=" 新增节点";}
                    else{
                        previous.Remove(item.Key);
                        bool relation=old.Status!=item.Status||old.Name!=item.Name||old.Mode!=item.Mode||old.Path!=item.Path||old.Links!=item.Links;
                        bool content=old.Hash!=null&&item.Hash!=null&&old.Hash!=item.Hash;
                        if(relation||content)changed++;
                        if(relation)diff+=" 关系/路径/状态变更";
                        if(content)diff+=" 磁盘指纹变更";
                        else if(item.Hash!=null)diff+=old.Hash==null?" 基线无指纹":" 磁盘指纹相同";
                    }
                }
                say("#"+(i+1)+" parent="+(parents.Count==0?"?":String.Join(",",parents))+" \""+Label(item.Name)+"\" "+item.Mode+" "+state+
                    " status="+item.Status+" path=\""+(item.Path==null?"[非安全相对路径或未知]":Label(item.Path))+"\" "+
                    (item.Hash==null?"未核对："+(item.Note??"无已解析来源"):"sha256="+item.Hash)+diff);
            }
            if(!Partial)foreach(var old in previous.Values)say("本次依赖图未见：\""+Label(old.Name)+"\"（不代表文件已删除）");
            say("DWGPXREF refs="+Items.Count+" resolved="+resolved+" missing="+missing+" fingerprinted="+hashed+" unchecked="+(Items.Count-hashed)+
                (first==null?" 无对照":(" changed="+changed+" added="+added+" absent="+(Partial?"?":previous.Count.ToString())))+
                (Partial?" 信息不完整或超限，未全部列出。":"")+" 指纹仅指本地磁盘文件，不代表内存内容、历史版本或全部依赖已核验。");
        }
    }

    internal static class XrefDisk {
        internal const long MaxFile=64L*1024*1024,MaxTotal=256L*1024*1024;

        // No path API that may expand a short name, resolve a link or probe a drive
        // is used on drawing-controlled strings. A nested BTR can retain stale paths.
        internal static string Relative(string s){
            if(String.IsNullOrEmpty(s)||s.Length>240)return null;
            s=s.Replace('/','\\');
            if(s.StartsWith(@".\",StringComparison.Ordinal))s=s.Substring(2);
            if(!s.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase))return null;
            foreach(string part in s.Split('\\')){
                if(part.Length==0||part[0]=='.'||part.Trim()!=part||part.EndsWith(".",StringComparison.Ordinal))return null;
                foreach(char c in part)if(Char.IsControl(c)||"<>:\"|?*~".IndexOf(c)>=0)return null;
                var stem=part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if(stem=="CON"||stem=="AUX"||stem=="NUL"||stem=="PRN"||stem=="CONIN$"||stem=="CONOUT$"||
                    (stem.Length==4&&(stem.StartsWith("LPT",StringComparison.Ordinal)||stem.StartsWith("COM",StringComparison.Ordinal))&&"0123456789¹²³".IndexOf(stem[3])>=0))return null;
            }
            return s;
        }

        internal static string Candidate(string host,string relative,string source){
            if(host==null||host.Length<4||host[1]!=':'||host[2]!='\\'||host.LastIndexOf('\\')<=2||
                !((host[0]>='A'&&host[0]<='Z')||(host[0]>='a'&&host[0]<='z'))||Relative(host.Substring(3))!=host.Substring(3))return null;
            string path=Relative(relative);
            if(path==null||String.IsNullOrEmpty(source)||source.Length>240)return null;
            string candidate=host.Substring(0,host.LastIndexOf('\\')+1)+path;
            if(String.Equals(candidate,host,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(candidate,source.Replace('/','\\'),StringComparison.OrdinalIgnoreCase))return null;
            return candidate;
        }

        internal static string Fingerprint(string host,string relative,string source,ref long budget,out string note){
            note="来源与本图目录下的安全相对路径不匹配";
            string path=Candidate(host,relative,source);
            if(path==null)return null;
            note="非普通本地文件、链接或文件不可读";
            try{
                using(var handle=OpenLocal(path)){
                    FileInfoNative info;
                    if(handle==null||handle.IsInvalid||!GetFileInformationByHandle(handle,out info)||info.Links!=1||
                        (info.Attributes&(0x10|0x400|0x1000|0x40000|0x400000))!=0)return null;
                    if(info.High!=0||info.Low>MaxFile||info.Low>budget){note="超过单图或本轮指纹限额";return null;}
                    budget-=info.Low;
                    using(var stream=new FileStream(handle,FileAccess.Read,65536))
                    using(var sha=SHA256.Create()){
                        byte[] bytes=sha.ComputeHash(stream);
                        if(stream.Position!=info.Low||stream.Length!=info.Low)return null;
                        note=null;return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
                    }
                }
            }catch(System.Exception){return null;}
        }

        // Windows 10+ only. Bind the drive to a local disk device, not a mapped
        // drive or SUBST target. Open once with OBJ_DONT_REPARSE on the entire
        // path (a preflight GetAttributes walk would race directory swaps).
        // Fail closed on unsupported hosts. No shared writers or delete access.
        static SafeFileHandle OpenLocal(string path){
            var drive=new StringBuilder(512);
            if(QueryDosDevice(path.Substring(0,2),drive,drive.Capacity)==0)return null;
            string volume=drive.ToString();const string prefix=@"\Device\HarddiskVolume";
            if(!volume.StartsWith(prefix,StringComparison.Ordinal)||volume.Length==prefix.Length)return null;
            for(int i=prefix.Length;i<volume.Length;i++)if(volume[i]<'0'||volume[i]>'9')return null;
            string name=volume+path.Substring(2);
            var text=new UnicodeString{Length=(ushort)(name.Length*2),MaximumLength=(ushort)(name.Length*2+2)};
            var obj=new ObjectAttributes{Length=Marshal.SizeOf(typeof(ObjectAttributes)),Attributes=0x1000|0x40};
            try{
                text.Buffer=Marshal.StringToHGlobalUni(name);
                obj.Name=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
                Marshal.StructureToPtr(text,obj.Name,false);
                SafeFileHandle handle;IoStatus io;
                // FILE_GENERIC_READ; synchronous non-directory, no recall, open
                // final reparse point itself (rejected via handle attributes).
                int status=NtOpenFile(out handle,0x120089,ref obj,out io,1,0x20|0x40|0x400000|0x200000);
                if(status==0)return handle;
                if(handle!=null)handle.Dispose();return null;
            }finally{Marshal.FreeHGlobal(obj.Name);Marshal.FreeHGlobal(text.Buffer);}
        }
        [StructLayout(LayoutKind.Sequential)]struct UnicodeString {public ushort Length,MaximumLength;public IntPtr Buffer;}
        [StructLayout(LayoutKind.Sequential)]struct ObjectAttributes {public int Length;public IntPtr Root,Name;public int Attributes;public IntPtr Security,Quality;}
        [StructLayout(LayoutKind.Sequential)]struct IoStatus {public IntPtr Status,Information;}
        [StructLayout(LayoutKind.Sequential)]struct FileInfoNative {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,High,Low,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern uint QueryDosDevice(string drive,StringBuilder target,int length);
        [DllImport("ntdll.dll")]static extern int NtOpenFile(out SafeFileHandle handle,uint access,ref ObjectAttributes obj,out IoStatus io,uint share,uint options);
        [DllImport("kernel32.dll")]static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
    }
}
