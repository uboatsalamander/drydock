// DryDock - Copyright (c) 2026 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DryDock;
// Read only new complete lines; native SteamCMD logs remain under steamcmd/logs.
internal sealed class SteamLogReader
{
    private readonly Store store;
    private readonly Dictionary<string,long> offsets=new();
    private readonly Dictionary<string,string> tails=new();
    private readonly Dictionary<string,byte[]> anchors=new();
    private readonly string[] names=["workshop_log.txt","content_log.txt","connection_log.txt","stderr.txt"];
    public SteamLogReader(Store store)
    {
        this.store=store;
        foreach(var name in names){var path=Path.Combine(store.Root,"steamcmd","logs",name);offsets[name]=0;tails[name]="";anchors[name]=[];
            try{using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete); offsets[name]=f.Length;anchors[name]=Anchor(f,offsets[name]);}
            catch(IOException){} catch(UnauthorizedAccessException){}}
    }
    private static byte[] Anchor(FileStream input,long offset)
    {
        var bytes=new byte[(int)Math.Min(64,offset)];input.Seek(offset-bytes.Length,SeekOrigin.Begin);
        int count=input.Read(bytes,0,bytes.Length);return bytes[..count];
    }
    public static string Redact(string line)=>Regex.Replace(Regex.Replace(line,@"\[a:1:\d+\]","[anonymous]"),@"(/manifest/\d+/\d+/)\d+","$1[redacted]");
    public List<string> Read()
    {
        var workshop=new List<string>();
        foreach(var name in names)
        {
            var path=Path.Combine(store.Root,"steamcmd","logs",name);
            if(!File.Exists(path))continue;
            try
            {
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                if(input.Length<offsets[name] || !Anchor(input,offsets[name]).SequenceEqual(anchors[name])){offsets[name]=0;tails[name]="";}
                input.Seek(offsets[name],SeekOrigin.Begin);
                // Bound each poll; preserve partial lines between polls.
                var bytes=new byte[(int)Math.Min(256*1024,input.Length-input.Position)];
                int count=input.Read(bytes,0,bytes.Length);offsets[name]+=count;anchors[name]=Anchor(input,offsets[name]);
                var lines=(tails[name]+Encoding.UTF8.GetString(bytes,0,count)).Split('\n');tails[name]=lines[^1];
                foreach(var raw in lines.Take(lines.Length-1))
                {
                    var line=raw.Trim();if(line.Length==0)continue;
                    if(name=="workshop_log.txt")workshop.Add(line);
                    bool keep=name switch {
                        "workshop_log.txt"=>Regex.IsMatch(line,@"requested by app|result\s*:|manifest|Access Denied|failed|error",RegexOptions.IgnoreCase)&&!line.Contains("No Error"),
                        "content_log.txt"=>Regex.IsMatch(line,@"Got \d+ download sources|update started|Downloading \d+ chunks|starting commit|timeout|failed|error",RegexOptions.IgnoreCase)&&!line.Contains("No Error"),
                        "connection_log.txt"=>Regex.IsMatch(line,@"ConnectionCompleted|RecvMsgClientLogOnResponse|Log session|timeout|failed|disconnect",RegexOptions.IgnoreCase)&&!line.Contains("PingWebSocketCM"),
                        _=>Regex.IsMatch(line,@"error|failed|timeout|warning",RegexOptions.IgnoreCase)
                    };
                    if(keep)store.Log($"[Steam/{name.Replace("_log.txt","")}] {Redact(line)}");
                }
            }
            catch(IOException ex){store.Log($"[Steam] Native log read {name}: {ex.Message}");}
            catch(UnauthorizedAccessException ex){store.Log($"[Steam] Native log read {name}: {ex.Message}");}
        }
        return workshop;
    }
}
