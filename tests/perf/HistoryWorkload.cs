// Synthetic byte fixtures for the history engine. The generated .dwg files have a
// valid six-byte prefix only. Do not open them in a CAD application.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PlotNib;

class HistoryWorkload {
    const int Chunk=256*1024;
    static readonly CancellationToken None=CancellationToken.None;
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    static void Blocked(Action action,string label){
        try{action();}catch(InvalidDataException){return;}
        catch(FileNotFoundException){return;}
        throw new Exception("Expected rejection: "+label);
    }
    static string Slice(History h,string key){
        return Path.Combine(h.Root,"objects",key.Substring(0,2),key.Substring(2)+".bin");
    }
    // Rewrite only our generated last manifest. Its file hash and its parent
    // are correct. Only a length/order/content check can detect the fault.
    static void CorruptManifest(string root,string mode){
        var h=Create(Path.Combine(root,mode),1,3*Chunk+37).Sheet("sheet-1.dwg");
        var data=File.ReadAllBytes(h.FilePath);data[Chunk+2]++;
        File.WriteAllBytes(h.FilePath,data);
        var r=h.Capture("save","fixture",true);
        var src=h.RecordFile(r);
        if(mode=="length")r.Bytes++;
        else if(mode=="ordered"){
            var tmp=r.Parts[1];r.Parts[1]=r.Parts[2];r.Parts[2]=tmp;
        }
        else if(mode=="header"){
            data[0]=0;
            var first=data.Take(Chunk).ToArray();
            r.Parts[0]=Codec.Hash(first);
            Codec.DirectoryAt(Path.GetDirectoryName(Slice(h,r.Parts[0])));
            Codec.NewFile(Slice(h,r.Parts[0]),first);
            r.Sha256=Codec.Hash(data);
            File.WriteAllBytes(h.FilePath,data);
        }
        else if(mode=="manifest")r.Sha256=h.Get(1).Sha256;
        else throw new ArgumentException(mode);
        var bytes=Codec.Encode(r);
        var dest=Path.Combine(Path.GetDirectoryName(src),"00000002-"+Codec.Hash(bytes)+".json");
        File.Move(src,src+".backup");
        Codec.NewFile(dest,bytes);
        Check(h.Get(2).Id==Codec.Hash(bytes),"Malformed test setup");
        Blocked(()=>h.Verify(None),mode);
        Console.WriteLine("PASS reject inconsistent "+mode);
    }
    static void Faults(string root){
        var twins=Path.Combine(root,"repeated");
        Check(!Directory.Exists(twins),"New sibling fixture required");
        Directory.CreateDirectory(twins);
        var shared=Fixture(123,Chunk);
        var twice=shared.Concat(shared).ToArray();
        var twinStore=new ProjectStore(twins);
        var pair=new[]{"a.dwg","b.dwg"};
        foreach(var name in pair)File.WriteAllBytes(twinStore.Sheet(name).FilePath,twice);
        var stamp=twinStore.Create(pair,"shared content");
        foreach(var name in pair)twinStore.Sheet(name).Capture("label","same content",true);
        twinStore.Commit(stamp.Id,"both saved");
        var individual=twinStore.Sheet(pair[0]).Verify(None);
        var combined=twinStore.Verify(None);
        Check(individual.Stored==Chunk&&individual.Raw==4*Chunk&&Field(individual,"PeakBlockReferences")==2&&
              combined.Issues.Count==0&&combined.Stored==Chunk&&combined.Chunks==1&&Field(combined,"Raw")==8*Chunk&&
              Field(combined,"PeakBlockReferences")==4,"Repeated positions and shared drawing reference count");
        Console.WriteLine("PASS one block repeated within two sheets, four revision references");
        var p=Create(Path.Combine(root,"changes"),1,2*Chunk+149);
        var h=p.Sheet("sheet-1.dwg");
        var old=File.ReadAllBytes(h.FilePath);
        var second=old.Take(Chunk+21).ToArray();
        File.WriteAllBytes(h.FilePath,second);h.Capture("save","short",true);
        File.WriteAllBytes(h.FilePath,old);h.Capture("save","old",true);
        var report=h.Verify(None);
        Check(report.Versions==3&&report.Blobs==2&&report.Chunks==4&&report.Stored==old.Length+21,
              "Short shared final block, blob folding");
        Check(Field(report,"ChunkReads")==4&&Field(report,"ChunkReuses")==1&&
              Field(report,"ChunkReadBytes")==old.Length+21&&Field(report,"ChunkReuseBytes")==Chunk,"Read accounting");
        var export=Path.Combine(p.DirectoryPath,"copy.dwg");
        h.Export(2,export);
        Check(File.ReadAllBytes(export).SequenceEqual(second),"Short export changed");
        Console.WriteLine("PASS mixed lengths, duplicates and exact export");
        var path=Slice(h,h.Head().Parts[0]);
        var good=File.ReadAllBytes(path);
        var bad=(byte[])good.Clone();bad[2345]++;
        Check(p.Verify(None).Issues.Count==0,"Cold audit");
        File.WriteAllBytes(path,bad);
        Check(p.Verify(None).Issues.Count>0,"Next project operation trusted stale data");
        Blocked(()=>h.Verify(None),"bad bytes after hit");
        var rejected=Path.Combine(p.DirectoryPath,"rejected.dwg");
        Blocked(()=>h.Export(3,rejected),"bad export");
        Check(!File.Exists(rejected),"Partial file left by failed export");
        File.WriteAllBytes(path,new byte[2]);Blocked(()=>h.Verify(None),"truncated");
        File.Move(path,path+".backup");Blocked(()=>h.Verify(None),"missing");
        File.WriteAllBytes(path,good);
        Check(p.Verify(None).Issues.Count==0,"Repaired audit");
        Console.WriteLine("PASS corruption after successful audit, export cleanup, truncation, missing and repair");
        var token=new CancellationTokenSource();
        bool cancelled=false;
        try{h.Verify(token.Token,(n,s)=>{if(n>0)token.Cancel();});}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled&&p.Verify(None).Issues.Count==0,"Cancellation");
        Console.WriteLine("PASS cancellation and retry");
        foreach(var mode in new[]{"length","ordered","header","manifest"})CorruptManifest(root,mode);
    }
    static byte[] Fixture(int seed,int size){
        var bytes=new byte[size];
        new Random(seed).NextBytes(bytes);Encoding.ASCII.GetBytes("AC1032").CopyTo(bytes,0);
        return bytes;
    }
    static ProjectStore Create(string dir,int count,int length){
        Check(!Directory.Exists(dir)&&!File.Exists(dir),"New folder required");
        Directory.CreateDirectory(dir);
        var project=new ProjectStore(dir);
        var names=Enumerable.Range(1,count).Select(i=>"sheet-"+i+".dwg").ToArray();
        for(int i=0;i<count;i++)File.WriteAllBytes(project.Sheet(names[i]).FilePath,Fixture(100+i,length));
        project.Create(names,"Synthetic storage fixture");
        return project;
    }
    // A single small edit per drawing and save. Every 16th save also contains
    // an unchanged label. Every eighth revision becomes a project stamp.
    static void Generate(string root,string mode,int count,int size,int n){
        var set=Create(Path.Combine(root,mode),count,size);
        var stamp=set.Head();
        var sheets=stamp.Sheets.Select(s=>set.Sheet(s.Name)).ToArray();
        var timer=Stopwatch.StartNew();
        for(int i=1;i<n;i++){
            foreach(var h in sheets){
                if(mode=="dense")File.WriteAllBytes(h.FilePath,Fixture(600+i,size));
                else if(mode!="labels"){
                    using(var file=new FileStream(h.FilePath,FileMode.Open,FileAccess.Write,FileShare.None)){
                        file.Position=(long)(((i*17L)%((size-1)/Chunk))*Chunk)+64;
                        file.Write(BitConverter.GetBytes(i),0,4);
                    }
                }
                h.Capture("save","step "+i,true);
                if(i%16==0)h.Capture("label","marker "+i,true);
            }
            if(i%8==0||i==n-1)stamp=set.Commit(stamp.Id,"stamp "+i);
        }
        timer.Stop();
        Console.WriteLine("GENERATE {0} saves={1} ms={2:F2}",mode,(n-1)*count,timer.Elapsed.TotalMilliseconds);
    }
    static long Field(object data,string name){
        var f=data.GetType().GetField(name);
        return f==null?-1L:Convert.ToInt64(f.GetValue(data));
    }
    static void Measure(string root,string mode,int rounds){
        var project=new ProjectStore(Path.Combine(root,mode));
        var stamp=project.Head();
        var histories=stamp.Sheets.Select(s=>project.Sheet(s.Name)).ToArray();
        var expected=histories.Select(h=>h.Head().Sha256).ToArray();
        for(int i=0;i<=rounds;i++){
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            int g2=GC.CollectionCount(2);
            var timer=Stopwatch.StartNew();
            var result=project.Verify(None);
            timer.Stop();
            int full=GC.CollectionCount(2)-g2;
            Check(result.Issues.Count==0&&result.Sheets==histories.Length,"Invalid project");
            if(Field(result,"ChunkReads")>=0){
                long refs=mode=="sparse"?2145:mode=="multi"?765:mode=="dense"?153:mode=="labels"?5:0;
                long reads=mode=="sparse"?129:mode=="multi"?125:mode=="dense"?153:mode=="labels"?5:0;
                if(refs>0)Check(Field(result,"ChunkReads")==reads&&Field(result,"ChunkReuses")==refs-reads,"Unexpected block reuse");
            }
            Check(project.Head().Id==stamp.Id&&histories.Select(h=>h.Head().Sha256).SequenceEqual(expected),"Verification wrote data");
            Console.WriteLine("CHECK {0} round={1} ms={2:F2} fullGC={3} sheets={4} stamps={5} revisions={6} blocks={7} storedBytes={8} indexBytes={9} reads={10} reused={11} readBytes={12} reusedBytes={13} rawBytes={14} peakReferences={15}",
                mode,i,timer.Elapsed.TotalMilliseconds,full,result.Sheets,result.Projects,result.Revisions,result.Chunks,
                result.Stored,result.Index,Field(result,"ChunkReads"),Field(result,"ChunkReuses"),Field(result,"ChunkReadBytes"),Field(result,"ChunkReuseBytes"),
                Field(result,"Raw"),Field(result,"PeakBlockReferences"));
        }
    }
    static int Main(string[] args){
        try{Run(args);return 0;}
        catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name+": "+ex.Message);return 1;}
    }
    static void Run(string[] args){
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        var root=AppDomain.CurrentDomain.BaseDirectory;
        if(args.Length==1&&args[0]=="faults"){Faults(root);return;}
        if(args.Length==1&&args[0]=="cad"){
            var dir=Path.Combine(root,"cad");
            Check(File.ReadAllText(Path.Combine(dir,"perf-only"))=="isolated fixture","Generated host test only");
            Measure(root,"cad",5);
            var history=new History(Path.Combine(dir,"bench.dwg"));
            var recs=history.Recent(Int32.MaxValue);
            Check(recs.Count==33&&recs.Select(r=>r.Sha256).Distinct().Count()==33,"Expected 33 distinct versions");
            Console.WriteLine("REFERENCE_BYTES={0} REFERENCE_BLOCKS={1}",recs.Sum(r=>r.Bytes),recs.Sum(r=>r.Parts.Count));
            var folder=Path.Combine(root,"verify-export");
            Check(!Directory.Exists(folder),"New export directory required");
            Directory.CreateDirectory(folder);
            foreach(var rec in recs){
                var dest=Path.Combine(folder,rec.Code+".dwg");
                history.Export(rec.Number,dest);
                Check(Codec.HashFile(dest)==rec.Sha256&&new FileInfo(dest).Length==rec.Bytes,"Export mismatch");
            }
            return;
        }
        if(args.Length==1&&args[0]=="generate"){
            Generate(root,"sparse",1,32*Chunk+127,65);
            Generate(root,"multi",5,8*Chunk+137,17);
            Generate(root,"dense",1,16*Chunk+79,9);
            Generate(root,"labels",5,16*1024,65);
            return;
        }
        if(args.Length==2&&args[0]=="measure"){
            int rounds=Int32.Parse(args[1]);
            Check(rounds>=1&&rounds<=20,"Use 1 to 20 rounds");
            foreach(var mode in new[]{"sparse","multi","dense","labels"})Measure(root,mode,rounds);
            return;
        }
        throw new ArgumentException("Unknown operation");
    }
}
