using System.IO;
using System.Text;
using System.Text.Json;

namespace EquipLink;

/// <summary>Checks the read-only JSON command line against fixture data. Nothing is connected.</summary>
public static class CliTests
{
    private const string Secret="DPAPI-CIPHERTEXT-MUST-NOT-LEAK";

    public static void Run()
    {
        if(!App.IsTesting)throw new InvalidOperationException("CLI tests run only in an explicit test run.");
        var report=new StringBuilder();int failures=0;
        void Check(string label,bool ok){if(!ok)failures++;report.AppendLine((ok?"PASS: ":"FAIL: ")+label);}
        string testRoot=AppPaths.Root;Directory.CreateDirectory(testRoot);
        try
        {
            string root=Path.Combine(testRoot,"data");Directory.CreateDirectory(root);
            var etch=new Equipment{Name="ETCH 01",Group="ETCH",Host="192.0.2.11",Username="oper",EncryptedPassword=Secret,Favorite=true,LogSession=true,Notes="챔버 A · 재시작 금지"};
            var cvd=new Equipment{Name="CVD 설비",Group="CVD",Host="192.0.2.21",Protocol="SSH",Port=22,Username="root",Encoding="CP949",PrivateKeyPath=@"C:\keys\cvd.ppk"};
            var spare=new Equipment{Name="SPARE",Group="ETCH",Host="192.0.2.31"};
            var store=new AppStore
            {
                Equipment=[etch,cvd,spare],
                FtpSites=[new FtpSite{Name="장비 FTP",Host="192.0.2.50",Username="guest",EncryptedPassword=Secret}],
                Recent=[new(){Name="ETCH 01",Host="192.0.2.11",Port=23},new(){Name="CVD 설비",Host="192.0.2.21",Port=22,Protocol="SSH"}],
                TransferHistory=[new FtpTransferRecord{SiteName="장비 FTP",Host="192.0.2.50",Direction="download",LocalPath=@"C:\tmp\a.log",RemotePath="/logs/a.log",Bytes=10,Status="완료"}]
            };
            AppPaths.OverrideRoot=root;store.Save();AppPaths.OverrideRoot=testRoot;
            string logs=Path.Combine(root,"logs");Directory.CreateDirectory(logs);
            string etchLog=Rules.SafeFilename("ETCH 01")+"_20261217_093000_a1b2c3.log";
            File.WriteAllText(Path.Combine(logs,etchLog),"login: oper\r\n\x1b[1;32m$\x1b[0m ls\r\nalarm.log  recipe.txt\r\n\x1b]0;title\x07$ uptime\r\n 09:31 up 12 days\r\n",new UTF8Encoding(false));
            File.SetLastWriteTime(Path.Combine(logs,etchLog),new DateTime(2026,12,17,9,31,0));
            string cvdLog=Rules.SafeFilename("CVD 설비")+"_20261216_080000_d4e5f6.log";
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            File.WriteAllBytes(Path.Combine(logs,cvdLog),Encoding.GetEncoding(949).GetBytes("$ cat status\r\n챔버 압력 정상\r\n"));
            File.SetLastWriteTime(Path.Combine(logs,cvdLog),new DateTime(2026,12,16,8,5,0));
            File.WriteAllText(Path.Combine(logs,"manual-notes.log"),"free form\n");
            File.SetLastWriteTime(Path.Combine(logs,"manual-notes.log"),new DateTime(2026,1,1));
            var settingsBefore=File.ReadAllBytes(Path.Combine(root,"settings.json"));var settingsTime=File.GetLastWriteTimeUtc(Path.Combine(root,"settings.json"));
            var filesBefore=Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().ToArray();

            var outputs=new List<string>();
            (int Code,JsonElement Json) Cli(params string[] args)
            {
                var (code,json)=EquipLink.Cli.Run([..args,"--data",root]);
                outputs.Add(json);
                return (code,JsonDocument.Parse(json).RootElement.Clone());
            }
            JsonElement Data(JsonElement json)=>json.GetProperty("data");

            // help and info
            var (code,json)=Cli("help");
            var names=Data(json).GetProperty("commands").EnumerateArray().Select(c=>c.GetProperty("name").GetString()).ToArray();
            Check("help lists every command",code==0 && json.GetProperty("ok").GetBoolean() && names.SequenceEqual(["help","info","equipment","ftp-sites","snippets","recent","transfers","logs","log-tail"]));
            Check("No arguments prints help",EquipLink.Cli.Run([]).Code==0 && JsonDocument.Parse(EquipLink.Cli.Run([]).Json).RootElement.GetProperty("command").GetString()=="help");
            (code,json)=Cli("info");var counts=Data(json).GetProperty("counts");
            Check("info reports the data folder and item counts",code==0 && Data(json).GetProperty("dataRoot").GetString()==root && Data(json).GetProperty("settingsExists").GetBoolean()
                && counts.GetProperty("equipment").GetInt32()==3 && counts.GetProperty("ftpSites").GetInt32()==1 && counts.GetProperty("logs").GetInt32()==3);
            Check("info sees no workspace running for a test folder",!Data(json).GetProperty("workspaceRunning").GetBoolean());
            Check("info reports the app version",Data(json).GetProperty("version").GetString()?.Count(c=>c=='.')==2);
            using(new Mutex(true,App.InstanceMutexName(root),out bool owned))
                Check("info sees a workspace that owns the data folder",owned && Data(Cli("info").Json).GetProperty("workspaceRunning").GetBoolean());

            // equipment
            (code,json)=Cli("equipment");var first=Data(json)[0];
            Check("equipment lists every device with a count",code==0 && json.GetProperty("count").GetInt32()==3 && Data(json).GetArrayLength()==3);
            Check("equipment shows that a password is saved, not the password",first.GetProperty("hasSavedPassword").GetBoolean() && first.GetProperty("canAutoLogin").GetBoolean() && !first.TryGetProperty("encryptedPassword",out _));
            Check("equipment keeps notes and X11 settings",first.GetProperty("notes").GetString()=="챔버 A · 재시작 금지" && first.GetProperty("x11").GetProperty("enabled").GetBoolean());
            Check("equipment reports a private key without its path",Data(json)[1].GetProperty("hasPrivateKey").GetBoolean() && !outputs[^1].Contains("cvd.ppk"));
            Check("--name filters by part of the name, ignoring case",Data(Cli("equipment","--name","etch").Json).GetArrayLength()==1);
            Check("--group filters by group",Data(Cli("equipment","--group","etch").Json).GetArrayLength()==2);
            Check("--protocol filters by protocol",Data(Cli("equipment","--protocol","ssh").Json)[0].GetProperty("name").GetString()=="CVD 설비");
            Check("--favorite keeps favourites only",Data(Cli("equipment","--favorite").Json).GetArrayLength()==1);
            Check("--id returns one device",Data(Cli("equipment","--id",cvd.Id).Json)[0].GetProperty("host").GetString()=="192.0.2.21");
            (code,json)=Cli("equipment","--id","0123456789abcdef0123456789abcdef");
            Check("An unknown --id exits 3 with not_found",code==3 && !json.GetProperty("ok").GetBoolean() && json.GetProperty("error").GetProperty("code").GetString()=="not_found");
            Check("A filter without matches is an empty success",Cli("equipment","--name","nothing").Code==0);

            // other lists
            (code,json)=Cli("ftp-sites");
            Check("ftp-sites lists sites without passwords",code==0 && Data(json)[0].GetProperty("hasSavedPassword").GetBoolean() && Data(json)[0].GetProperty("name").GetString()=="장비 FTP");
            Check("snippets lists the default commands",Data(Cli("snippets").Json).GetArrayLength()==3);
            (code,json)=Cli("recent","--limit","1");
            Check("recent honours --limit and keeps newest first",code==0 && Data(json).GetArrayLength()==1 && Data(json)[0].GetProperty("name").GetString()=="ETCH 01");
            Check("transfers lists FTP history",Data(Cli("transfers").Json)[0].GetProperty("remotePath").GetString()=="/logs/a.log");

            // logs
            (code,json)=Cli("logs");
            Check("logs lists files newest first",code==0 && Data(json).GetArrayLength()==3 && Data(json)[0].GetProperty("file").GetString()==etchLog);
            Check("logs links a file to its device",Data(json)[0].GetProperty("equipmentId").GetString()==etch.Id && Data(json)[0].GetProperty("started").GetString()!.StartsWith("2026-12-17T09:30:00"));
            Check("logs leaves unrelated files unlinked",Data(json)[2].GetProperty("equipment").ValueKind==JsonValueKind.Null);
            (code,json)=Cli("logs","--equipment","cvd 설비");
            Check("logs --equipment filters by device name",code==0 && Data(json).GetArrayLength()==1 && Data(json)[0].GetProperty("file").GetString()==cvdLog);
            Check("logs --equipment accepts an ID",Data(Cli("logs","--equipment",etch.Id).Json).GetArrayLength()==1);
            Check("logs --equipment with an unknown device exits 3",Cli("logs","--equipment","nope").Code==3);

            // log-tail
            (code,json)=Cli("log-tail","--file",etchLog);var text=Data(json).GetProperty("text").GetString()!;
            Check("log-tail removes colours, titles and carriage returns",code==0 && text=="login: oper\n$ ls\nalarm.log  recipe.txt\n$ uptime\n 09:31 up 12 days" && Data(json).GetProperty("lines").GetInt32()==5 && !Data(json).GetProperty("truncated").GetBoolean());
            (code,json)=Cli("log-tail","--file",etchLog,"--lines","2");
            Check("log-tail --lines returns the last lines and marks truncation",Data(json).GetProperty("text").GetString()=="$ uptime\n 09:31 up 12 days" && Data(json).GetProperty("truncated").GetBoolean());
            Check("log-tail --raw keeps escape sequences",Data(Cli("log-tail","--file",etchLog,"--raw").Json).GetProperty("text").GetString()!.Contains('\x1b'));
            Check("log-tail accepts the full path from logs",Cli("log-tail","--file",Path.Combine(logs,etchLog)).Code==0);
            (code,json)=Cli("log-tail","--file",cvdLog);
            Check("log-tail reads a CP949 session with the device encoding",code==0 && Data(json).GetProperty("text").GetString()=="$ cat status\n챔버 압력 정상" && Data(json).GetProperty("encoding").GetString()=="CP949");
            Check("log-tail --encoding overrides detection",Data(Cli("log-tail","--file",cvdLog,"--encoding","ISO-8859-1").Json).GetProperty("encoding").GetString()=="ISO-8859-1");
            (code,json)=Cli("log-tail","--file",@"..\settings.json");
            Check("log-tail refuses files outside the logs folder",code==2 && json.GetProperty("error").GetProperty("code").GetString()=="outside_logs");
            Check("log-tail refuses another extension inside logs",Cli("log-tail","--file",Path.Combine(logs,"x.txt")).Code==2);
            Check("log-tail on a missing file exits 3",Cli("log-tail","--file","missing.log").Code==3);
            Check("log-tail without --file is a usage error",Cli("log-tail").Code==2);

            // usage errors
            (code,json)=Cli("delete-everything");
            Check("An unknown command exits 2 with unknown_command",code==2 && json.GetProperty("error").GetProperty("code").GetString()=="unknown_command");
            Check("An unknown option exits 2",Cli("equipment","--password").Code==2);
            Check("A missing option value exits 2",Cli("equipment","--name").Code==2);
            Check("An out-of-range --limit exits 2",Cli("recent","--limit","0").Code==2 && Cli("recent","--limit","x").Code==2);
            Check("An invalid --protocol exits 2",Cli("equipment","--protocol","ftp").Code==2);

            // formatting
            var ascii=EquipLink.Cli.Run(["snippets","--ascii","--data",root]).Json;
            Check("--ascii escapes Korean",!ascii.Any(c=>c>127) && ascii.Contains("\\uD604"));
            var compact=EquipLink.Cli.Run(["info","--compact","--data",root]).Json;
            Check("--compact prints one line",!compact.Contains('\n'));
            string outFile=Path.Combine(testRoot,"out.json");
            Check("--out writes UTF-8 JSON to a file",EquipLink.Cli.Execute(["equipment","--data",root,"--out",outFile])==0 && JsonDocument.Parse(File.ReadAllText(outFile)).RootElement.GetProperty("count").GetInt32()==3 && File.ReadAllText(outFile).Contains("CVD 설비"));

            // safety
            Check("No command printed a saved password",outputs.All(o=>!o.Contains(Secret)) && !File.ReadAllText(outFile).Contains(Secret));
            Check("Every output is a JSON object with ok and schema",outputs.All(o=>{var r=JsonDocument.Parse(o).RootElement;return r.TryGetProperty("ok",out _) && r.GetProperty("schema").GetInt32()==EquipLink.Cli.Schema;}));
            Check("The CLI left settings.json untouched",File.ReadAllBytes(Path.Combine(root,"settings.json")).SequenceEqual(settingsBefore) && File.GetLastWriteTimeUtc(Path.Combine(root,"settings.json"))==settingsTime);
            Check("The CLI created no files in the data folder",Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().SequenceEqual(filesBefore));
            Check("Run restores the data folder override",AppPaths.OverrideRoot==testRoot);

            string missing=Path.Combine(testRoot,"no-data-yet");
            (code,json)=(EquipLink.Cli.Run(["info","--data",missing]).Code,JsonDocument.Parse(EquipLink.Cli.Run(["info","--data",missing]).Json).RootElement);
            Check("A missing data folder reads as empty and is not created",code==0 && Data(json).GetProperty("counts").GetProperty("equipment").GetInt32()==0 && !Directory.Exists(missing));
            string broken=Path.Combine(testRoot,"broken");Directory.CreateDirectory(broken);File.WriteAllText(Path.Combine(broken,"settings.json"),"{ not json");
            (code,json)=(EquipLink.Cli.Run(["equipment","--data",broken]).Code,JsonDocument.Parse(EquipLink.Cli.Run(["equipment","--data",broken]).Json).RootElement);
            Check("A damaged settings file exits 1 with settings_unreadable",code==1 && json.GetProperty("error").GetProperty("code").GetString()=="settings_unreadable");
            Check("A damaged settings file is left as it was",File.ReadAllText(Path.Combine(broken,"settings.json"))=="{ not json");
        }
        catch(Exception exception){failures++;report.AppendLine("FAIL: "+exception);}
        finally{AppPaths.OverrideRoot=testRoot;File.WriteAllText(Path.Combine(testRoot,"cli-test-report.txt"),report.ToString());}
        if(failures>0)throw new InvalidOperationException(failures+" CLI checks failed");
    }
}
