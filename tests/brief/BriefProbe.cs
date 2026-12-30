using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using PlotNib;

class BriefProbe {
    static void Require(bool ok) {
        if (!ok) throw new Exception("OfficeBrief cross-check failed.");
    }
    static void Reject(Action action) {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unexpectedly accepted an invalid office brief.");
    }
    static void LocalChecks() {
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        int count = 0;
        for (int w = 1500; w <= 2100; w += 100)
            foreach (int h in new int[] { 3360, 3600, 3840 })
                for (int s = 900; s <= 1800; s += 100) {
                    var data = OfficeBrief.Create(w,h,s).Bytes();
                    var obj = OfficeBrief.Read(data);
                    Require(obj.WindowWidth == w && obj.FloorHeight == h && obj.LobbySetback == s);
                    Require(obj.Entries.Length == 0 && obj.SourceSha256 == null);
                    Require(!obj.HasConcept && obj.Entry==0 && obj.Canopy==2900 && !obj.Paired);
                    Require(data[0] == (byte)'{' && data[data.Length-1] == (byte)'}');
                    for (int entry=-1;entry<=1;entry++)
                        foreach (int canopy in new[]{2900,4200})
                            foreach (bool paired in new[]{false,true}) {
                                var bytes=OfficeBrief.Create(w,h,s,entry,canopy,paired).Bytes();
                                var proposal=OfficeBrief.Read(bytes);
                                Require(proposal.HasConcept && proposal.Entry==entry && proposal.Canopy==canopy &&
                                    proposal.Paired==paired && proposal.WindowWidth==w &&
                                    proposal.FloorHeight==h && proposal.LobbySetback==s);
                                Require(Convert.ToBase64String(proposal.Bytes())==Convert.ToBase64String(bytes));
                            }
                    count++;
                }
        Require(count==210);
        Reject(()=>OfficeBrief.Read(null));
        Reject(()=>OfficeBrief.Read(new byte[]{0xc0,0xaf}));
        Reject(()=>OfficeBrief.Read(new byte[OfficeBrief.MaxBytes+1]));
        Reject(()=>OfficeBrief.Create(1501,3600,1500));
        Reject(()=>OfficeBrief.Create(1500,3500,1500));
        Reject(()=>OfficeBrief.Create(1500,3600,805));
        string json=Encoding.UTF8.GetString(OfficeBrief.Create(1800,3600,1500).Bytes());
        var concept=Encoding.UTF8.GetString(OfficeBrief.Create(1800,3600,1500,-1,4200,true).Bytes());
        Require(concept==json.Replace("brief/1","brief/2").Replace("}",",\"entry\":-1,\"canopy\":4200,\"paired\":true}"));
        foreach(string broken in new[]{
            concept.Replace("brief/2","brief/1"), json.Replace("brief/1","brief/2"),
            concept.Replace(",\"entry\":-1",""), concept.Replace(",\"canopy\":4200",""),
            concept.Replace(",\"paired\":true",""),concept.Replace("-1","- 1"),concept.Replace("-1","2"),
            concept.Replace("-1","01"), concept.Replace("-1","-0"), concept.Replace("-1","\"-1\""),
            concept.Replace("4200","3600"),concept.Replace("4200","4200.0"),
            concept.Replace("true","1"),concept.Replace("true","\"true\""),concept.Replace("true","null"),
            concept.Replace("true","true,\"entry\":1"),concept.Replace("true","true,\"other\":false"),
            json.Replace("\"sourceSha256\":null","\"entry\":0")
        }) Reject(()=>OfficeBrief.Read(Encoding.UTF8.GetBytes(broken)));
        var sourceBound=OfficeBrief.Read(Encoding.UTF8.GetBytes(
            concept.Replace("null","\""+new string('a',64)+"\"").Replace("[]","[\"rule_id\"]")));
        Require(sourceBound.HasConcept && sourceBound.Entry==-1 && sourceBound.Paired &&
            sourceBound.Entries[0]=="rule_id" && sourceBound.SourceSha256==new string('a',64));
        var linked=OfficeBrief.Read(Encoding.UTF8.GetBytes(
            json.Replace("null","\""+new string('b',64)+"\"").Replace("[]","[\"sample\",\"second\"]")));
        Require(linked.Entries.Length==2 && linked.SourceSha256==new string('b',64));
        linked.Entries[1]="../test";
        Reject(()=>linked.Bytes());
    }
    public static void Main() {
        LocalChecks();
        string line;
        while ((line = Console.ReadLine()) != null) {
            try {
                var brief = OfficeBrief.Read(Convert.FromBase64String(line));
                Console.WriteLine(Convert.ToBase64String(brief.Bytes()));
            } catch (InvalidDataException) { Console.WriteLine("INVALID"); }
        }
    }
}
