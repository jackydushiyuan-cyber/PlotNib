using System;
using System.IO;
using System.Text;
using PlotNib;

class FurnitureTests {
    static int count;
    static byte[] Raw(string s){return Encoding.UTF8.GetBytes(s);}
    static void Reject(byte[] data){
        try{FurnitureSelection.Parse(data);}
        catch(InvalidDataException){count++;return;}
        throw new Exception("Unexpected acceptance of furniture selection");
    }
    static void Main(){
        var sha=new string('b',64);
        var good="{\"format\":\"plotnib/office-furniture/1\",\"library\":\""+sha+
            "\",\"desk\":{\"name\":\"办公桌\",\"handle\":\"a1\"},\"chair\":{\"name\":\"CHAIR\",\"handle\":\"71\"}}";
        var p=FurnitureSelection.Parse(Raw(good));
        var q=FurnitureSelection.Parse(Codec.Encode(p));
        if(q.library!=sha||q.desk.name!="办公桌"||q.desk.handle!="A1"||q.chair.name!="CHAIR"||q.chair.handle!="71")
            throw new Exception("Furniture selection did not round-trip");
        foreach(var test in new[]{
            good.Replace("office-furniture/1","office-furniture/2"), good.Replace(sha,sha.Substring(1)),
            good.Replace(sha,sha.ToUpperInvariant()),good.Replace(sha,"NEW"),
            good.Replace("a1","001"),good.Replace("71","A1"),good.Replace("a1","FFg"),
            good.Replace("a1","1A123456789ABCDEF"),good.Replace("a1","#AB"),good.Replace("办公桌","chair"),
            good.Replace("办公桌","../library.dwg"),good.Replace("办公桌","File:01"),good.Replace("办公桌","*U102"),
            good.Replace("办公桌","Line\\nchair"),good.Replace("办公桌","A\\u202eB"),good.Replace("办公桌"," 名称"),
            good.Replace("办公桌",new string('A',121)),good.Replace("CHAIR",""),
            good.Replace("\"desk\":","\"desk\":null,\"desk\":"),
            good.Replace("\"desk\":","\"de\\u0073k\":{},\"desk\":"),
            good.Replace("\"name\":","\"path\":\"file.dwg\",\"name\":"),
            good.Replace("\"name\":","\"name\":\"A\",\"name\":"),
            good.Replace("\"chair\":","\"script\":\"run\",\"chair\":"),
            good.Replace("\"chair\":","\"chair\":[],\"extra\":"),
            good.Replace("\"a1\"","17"),good.Replace("\"chair\":","\"chaiR\":"),
            good.Replace("\"library\":","\"library\":true,\"library\":"),
            good+"{}",good+",",good.Substring(0,good.Length-1)+",}", "[]","{}",""
        })Reject(Raw(test));
        Reject(new byte[8193]);Reject(new byte[]{0xff,0xfe,0xff});Reject(null);
        Console.WriteLine("PASS furniture manifest round-trip and "+count+" invalid inputs");
    }
}
