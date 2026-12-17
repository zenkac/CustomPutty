using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace EquipLink;

/// <summary>
/// Read-only command line for scripts and AI agents: <c>EquipLink.exe --cli &lt;command&gt; [options]</c>.
/// Prints exactly one JSON document. It never writes settings, starts PuTTY, opens a window
/// or prints a saved password; only the presence of a saved password is reported.
/// </summary>
public static class Cli
{
    public const int Ok=0,Failed=1,Usage=2,NotFound=3;
    public const int Schema=1;

    private sealed record Option(string Name,string Help,bool Flag=false);
    private sealed record Command(string Name,string Help,string Example,Option[] Options);
    private static readonly Option Data=new("--data",Product.Name+" 데이터 폴더 (기본값: %LOCALAPPDATA%\\"+Product.DataFolder+")");
    private static readonly Option[] Common=[Data,new("--out","JSON을 표준 출력 대신 이 파일에 UTF-8로 저장"),new("--ascii","한글 등 비ASCII 문자를 \\uXXXX로 이스케이프",true),new("--compact","들여쓰기 없이 한 줄로 출력",true)];
    private static readonly Command[] Commands=
    [
        new("help","명령, 옵션, 종료 코드 설명","EquipLink.exe --cli help",[]),
        new("info","버전, 데이터 위치, 항목 수, 작업공간(GUI) 실행 여부","EquipLink.exe --cli info",[]),
        new("equipment","등록된 설비 목록 (비밀번호는 출력하지 않고 저장 여부만 표시)","EquipLink.exe --cli equipment --group \"ETCH\"",
            [new("--id","설비 ID (32자리 16진수). 없으면 종료 코드 3"),new("--name","이름 일부 (대소문자 무시)"),new("--group","그룹 이름 (정확히, 대소문자 무시)"),new("--protocol","Telnet 또는 SSH"),new("--favorite","즐겨찾기만",true)]),
        new("ftp-sites","저장된 FTP 서버 목록 (비밀번호 제외)","EquipLink.exe --cli ftp-sites",[new("--id","사이트 ID. 없으면 종료 코드 3"),new("--name","이름 일부 (대소문자 무시)")]),
        new("snippets","명령 모음 (자주 쓰는 명령)","EquipLink.exe --cli snippets",[]),
        new("recent","최근 접속 기록, 최신순","EquipLink.exe --cli recent --limit 10",[new("--limit","최대 개수 1~100 (기본 20)")]),
        new("transfers","FTP 전송 기록, 최신순","EquipLink.exe --cli transfers --limit 20",[new("--limit","최대 개수 1~500 (기본 50)")]),
        new("logs","세션 로그 파일 목록, 최근 수정순 (설비 편집에서 '세션 로그'를 켠 설비만 생성)","EquipLink.exe --cli logs --equipment \"ETCH 01\"",
            [new("--equipment","설비 ID 또는 이름 (정확히, 대소문자 무시). 없으면 종료 코드 3"),new("--limit","최대 개수 1~1000 (기본 50)")]),
        new("log-tail","세션 로그 파일의 마지막 줄들 (터미널 제어 문자 제거)","EquipLink.exe --cli log-tail --file \"ETCH_01_20261217_093000_a1b2c3.log\" --lines 100",
            [new("--file","logs 명령의 file 또는 path 값. logs 폴더 밖의 파일은 거부"),new("--lines","줄 수 1~5000 (기본 200)"),
             new("--encoding","UTF-8, CP949, ISO-8859-1 중 하나. 생략하면 UTF-8로 읽고, UTF-8이 아니면 설비 인코딩(없으면 CP949)으로 읽음"),new("--raw","제어 문자를 지우지 않음",true)]),
    ];

    /// <summary>Entry point used by App: picks the output target, runs the command and writes the JSON.</summary>
    public static int Execute(string[] args)
    {
        string? outPath=null;var rest=new List<string>();
        for(int i=0;i<args.Length;i++)
        {
            if(args[i]=="--out" && i+1<args.Length && !args[i+1].StartsWith("--")){outPath=args[++i];continue;}
            rest.Add(args[i]);
        }
        if(outPath!=null)
        {
            var (code,json)=Run(rest.ToArray());
            try{File.WriteAllText(Path.GetFullPath(outPath),json+"\n",new UTF8Encoding(false));}
            catch(Exception exception)
            {
                WriteStdout(Fail("output",new CliError("output_failed","결과 파일을 쓰지 못했습니다: "+exception.Message,Failed),false).Json+"\n");
                return Failed;
            }
            return code;
        }
        var result=Run(rest.ToArray());
        WriteStdout(result.Json+"\n");
        return result.Code;
    }

    /// <summary>Runs one command and returns its exit code and JSON text. Never throws.</summary>
    public static (int Code,string Json) Run(string[] args)
    {
        string name=args.Length==0?"help":args[0];
        if(name is "--help" or "-h" or "/?")name="help";
        bool ascii=args.Contains("--ascii");
        bool compact=args.Contains("--compact");
        var previousRoot=AppPaths.OverrideRoot;
        try
        {
            var command=Commands.FirstOrDefault(c=>c.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
                ?? throw new CliError("unknown_command","알 수 없는 명령입니다: "+name+" · 'EquipLink.exe --cli help'로 목록을 확인하세요.",Usage);
            var options=ParseOptions(command,args.Skip(1).ToArray());
            if(options.TryGetValue("--data",out var data))AppPaths.OverrideRoot=Path.GetFullPath(data!);
            object? payload=command.Name switch
            {
                "help"=>Help(),
                "info"=>Info(),
                "equipment"=>EquipmentList(options),
                "ftp-sites"=>FtpSites(options),
                "snippets"=>LoadStore().Snippets.Select(s=>new{name=s.Name,command=s.Command}).ToArray(),
                "recent"=>LoadStore().Recent.Take(Limit(options,20,100)).Select(r=>new{at=r.At,name=r.Name,host=r.Host,port=r.Port,protocol=r.Protocol}).ToArray(),
                "transfers"=>LoadStore().TransferHistory.Take(Limit(options,50,500)).Select(t=>new{at=t.At,siteName=t.SiteName,host=t.Host,direction=t.Direction,localPath=t.LocalPath,remotePath=t.RemotePath,bytes=t.Bytes,status=t.Status,error=t.Error}).ToArray(),
                "logs"=>Logs(options),
                "log-tail"=>LogTail(options),
                _=>throw new CliError("unknown_command","알 수 없는 명령입니다: "+name,Usage)
            };
            var envelope=new Dictionary<string,object?>{["ok"]=true,["command"]=command.Name,["schema"]=Schema};
            if(payload is Array array)envelope["count"]=array.Length;
            envelope["data"]=payload;
            return (Ok,Serialize(envelope,ascii,compact));
        }
        catch(CliError error){return Fail(name,error,ascii,compact);}
        catch(Exception exception){return Fail(name,new CliError("failed",exception.Message,Failed),ascii,compact);}
        finally{AppPaths.OverrideRoot=previousRoot;}
    }

    private sealed class CliError(string code,string message,int exitCode):Exception(message)
    {
        public string Code{get;}=code;
        public int ExitCode{get;}=exitCode;
    }

    private static (int Code,string Json) Fail(string command,CliError error,bool ascii,bool compact=false)=>
        (error.ExitCode,Serialize(new Dictionary<string,object?>{["ok"]=false,["command"]=command,["schema"]=Schema,["error"]=new{code=error.Code,message=error.Message}},ascii,compact));

    private static string Serialize(object value,bool ascii,bool compact)=>JsonSerializer.Serialize(value,new JsonSerializerOptions
    {
        WriteIndented=!compact,
        Encoder=ascii?JavaScriptEncoder.Default:JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    private static Dictionary<string,string?> ParseOptions(Command command,string[] args)
    {
        var known=command.Options.Concat(Common).ToDictionary(o=>o.Name,StringComparer.OrdinalIgnoreCase);
        var result=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<args.Length;i++)
        {
            if(!known.TryGetValue(args[i],out var option))
                throw new CliError("unknown_option",$"'{command.Name}' 명령에 없는 옵션입니다: {args[i]}",Usage);
            if(option.Flag){result[option.Name]=null;continue;}
            if(i+1>=args.Length || args[i+1].StartsWith("--"))throw new CliError("missing_value",option.Name+" 옵션에 값이 필요합니다.",Usage);
            result[option.Name]=args[++i];
        }
        return result;
    }

    private static int Limit(Dictionary<string,string?> options,int fallback,int max)
    {
        if(!options.TryGetValue("--limit",out var text))return fallback;
        if(!int.TryParse(text,out int value) || value<1 || value>max)throw new CliError("invalid_value",$"--limit 값은 1~{max} 사이의 숫자여야 합니다.",Usage);
        return value;
    }

    private static AppStore LoadStore()
    {
        if(!File.Exists(AppPaths.Config))return new AppStore();
        string json;
        // The workspace replaces the file atomically; share access so a running app is never blocked.
        using(var stream=new FileStream(AppPaths.Config,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream,Encoding.UTF8))json=reader.ReadToEnd();
        try{return AppStore.Read(json);}
        catch(Exception exception){throw new CliError("settings_unreadable","설정 파일을 읽을 수 없습니다: "+AppPaths.Config+" · "+exception.Message,Failed);}
    }

    private static object Help()=>new
    {
        usage="EquipLink.exe --cli <command> [options]",
        description="EquipLink 데이터를 읽기만 하는 JSON 명령줄입니다. 설정을 바꾸거나 설비에 접속하지 않으며 비밀번호는 출력하지 않습니다.",
        commands=Commands.Select(c=>new{name=c.Name,description=c.Help,example=c.Example,options=c.Options.Select(o=>new{name=o.Name,description=o.Help,flag=o.Flag})}),
        commonOptions=Common.Select(o=>new{name=o.Name,description=o.Help,flag=o.Flag}),
        exitCodes=new Dictionary<string,string>{["0"]="성공",["1"]="실행 실패 (설정 파일 손상 등)",["2"]="잘못된 명령이나 옵션",["3"]="지정한 ID/이름/파일이 없음"},
        output="성공: {ok:true, command, schema, count?, data}. 실패: {ok:false, command, schema, error:{code, message}}",
        notes=new[]
        {
            "EquipLink.exe는 창 프로그램이라 PowerShell에서는 '| Out-String'으로 받거나 --out 파일을 쓰면 끝날 때까지 기다립니다.",
            "파이프와 파일에는 UTF-8로 씁니다. 받는 쪽이 UTF-8로 읽지 않으면 --ascii를 쓰세요.",
        }
    };

    private static object Info()
    {
        var store=LoadStore();
        var version=typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"";
        int plus=version.IndexOf('+');if(plus>=0)version=version[..plus];
        return new
        {
            app=Product.Name,
            version,
            dataRoot=AppPaths.Root,
            settingsFile=AppPaths.Config,
            settingsExists=File.Exists(AppPaths.Config),
            logsFolder=AppPaths.Logs,
            workspaceRunning=App.WorkspaceRunning(AppPaths.Root),
            counts=new{equipment=store.Equipment.Count,ftpSites=store.FtpSites.Count,snippets=store.Snippets.Count,recent=store.Recent.Count,transfers=store.TransferHistory.Count,logs=LogFiles().Count()}
        };
    }

    private static object EquipmentList(Dictionary<string,string?> options)
    {
        var store=LoadStore();IEnumerable<Equipment> items=store.Equipment;
        if(options.TryGetValue("--id",out var id))
        {
            items=items.Where(e=>e.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
            if(!items.Any())throw new CliError("not_found","해당 ID의 설비가 없습니다: "+id,NotFound);
        }
        if(options.TryGetValue("--name",out var name))items=items.Where(e=>e.Name.Contains(name!,StringComparison.OrdinalIgnoreCase));
        if(options.TryGetValue("--group",out var group))items=items.Where(e=>e.Group.Equals(group,StringComparison.OrdinalIgnoreCase));
        if(options.TryGetValue("--protocol",out var protocol))
        {
            if(!protocol!.Equals("Telnet",StringComparison.OrdinalIgnoreCase) && !protocol.Equals("SSH",StringComparison.OrdinalIgnoreCase))
                throw new CliError("invalid_value","--protocol 값은 Telnet 또는 SSH여야 합니다.",Usage);
            items=items.Where(e=>e.Protocol.Equals(protocol,StringComparison.OrdinalIgnoreCase));
        }
        if(options.ContainsKey("--favorite"))items=items.Where(e=>e.Favorite);
        return items.Select(e=>new
        {
            id=e.Id,name=e.Name,group=e.Group,host=e.Host,port=e.Port,protocol=e.Protocol,username=e.Username,
            hasSavedPassword=e.HasSavedPassword,autoLogin=e.AutoLogin,canAutoLogin=e.CanAutoLogin,
            encoding=e.Encoding,shell=e.Shell,favorite=e.Favorite,logSession=e.LogSession,
            x11=new{enabled=e.UseX11,mode=e.X11Mode,forwarded=e.ForwardX11,displayAddress=e.DisplayAddress},
            guiCommand=e.GuiCommand,notes=e.Notes,sftpInitialPath=e.SftpInitialPath,
            hasPrivateKey=!string.IsNullOrWhiteSpace(e.PrivateKeyPath),basePuttySession=e.BasePuttySession,lastOpened=e.LastOpened
        }).ToArray();
    }

    private static object FtpSites(Dictionary<string,string?> options)
    {
        IEnumerable<FtpSite> items=LoadStore().FtpSites;
        if(options.TryGetValue("--id",out var id))
        {
            items=items.Where(s=>s.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
            if(!items.Any())throw new CliError("not_found","해당 ID의 FTP 사이트가 없습니다: "+id,NotFound);
        }
        if(options.TryGetValue("--name",out var name))items=items.Where(s=>s.Name.Contains(name!,StringComparison.OrdinalIgnoreCase));
        return items.Select(s=>new{id=s.Id,name=s.Name,host=s.Host,port=s.Port,username=s.Username,hasSavedPassword=s.HasSavedPassword,initialPath=s.InitialPath,encoding=s.Encoding}).ToArray();
    }

    private static readonly Regex LogName=new(@"^(?<prefix>.+)_(?<date>\d{8}_\d{6})_[0-9a-f]{6}\.log$",RegexOptions.CultureInvariant);

    private static IEnumerable<FileInfo> LogFiles()=>Directory.Exists(AppPaths.Logs)
        ? new DirectoryInfo(AppPaths.Logs).EnumerateFiles("*.log",SearchOption.TopDirectoryOnly)
        : [];

    private static object Logs(Dictionary<string,string?> options)
    {
        var store=LoadStore();
        var byPrefix=new Dictionary<string,Equipment>(StringComparer.Ordinal);
        foreach(var item in store.Equipment)byPrefix.TryAdd(Rules.SafeFilename(item.Name),item);
        string? onlyPrefix=null;
        if(options.TryGetValue("--equipment",out var wanted))
        {
            var match=store.Equipment.FirstOrDefault(e=>e.Id.Equals(wanted,StringComparison.OrdinalIgnoreCase))
                ?? store.Equipment.FirstOrDefault(e=>e.Name.Equals(wanted,StringComparison.OrdinalIgnoreCase))
                ?? throw new CliError("not_found","해당 ID 또는 이름의 설비가 없습니다: "+wanted,NotFound);
            onlyPrefix=Rules.SafeFilename(match.Name);
        }
        var rows=new List<object>();
        foreach(var file in LogFiles().OrderByDescending(f=>f.LastWriteTimeUtc))
        {
            var parsed=LogName.Match(file.Name);
            string? prefix=parsed.Success?parsed.Groups["prefix"].Value:null;
            if(onlyPrefix!=null && prefix!=onlyPrefix)continue;
            Equipment? owner=prefix!=null && byPrefix.TryGetValue(prefix,out var found)?found:null;
            DateTime? started=parsed.Success && DateTime.TryParseExact(parsed.Groups["date"].Value,"yyyyMMdd_HHmmss",null,System.Globalization.DateTimeStyles.AssumeLocal,out var at)?at:null;
            rows.Add(new{file=file.Name,path=file.FullName,equipment=owner?.Name,equipmentId=owner?.Id,started=started is {} s?new DateTimeOffset(s):(DateTimeOffset?)null,size=file.Length,modified=new DateTimeOffset(file.LastWriteTime)});
        }
        return rows.Take(Limit(options,50,1000)).ToArray();
    }

    private static readonly Regex Escapes=new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",RegexOptions.CultureInvariant);
    private static readonly Regex Controls=new(@"[\x00-\x08\x0B-\x1F\x7F]",RegexOptions.CultureInvariant);

    /// <summary>Removes terminal escape sequences and control characters but keeps tabs and line breaks.</summary>
    public static string CleanTerminalText(string text)=>Controls.Replace(Escapes.Replace(text,""),"");

    private static object LogTail(Dictionary<string,string?> options)
    {
        if(!options.TryGetValue("--file",out var value))throw new CliError("missing_option","--file 옵션이 필요합니다. 'logs' 명령의 file 값을 넣으세요.",Usage);
        int count=200;
        if(options.TryGetValue("--lines",out var linesText) && (!int.TryParse(linesText,out count) || count<1 || count>5000))
            throw new CliError("invalid_value","--lines 값은 1~5000 사이의 숫자여야 합니다.",Usage);
        string folder=Path.GetFullPath(AppPaths.Logs).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(folder,value!));
        if(!path.StartsWith(folder,StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".log",StringComparison.OrdinalIgnoreCase))
            throw new CliError("outside_logs","EquipLink logs 폴더 안의 .log 파일만 읽을 수 있습니다: "+folder,Usage);
        if(!File.Exists(path))throw new CliError("not_found","로그 파일이 없습니다: "+path,NotFound);
        const int window=8*1024*1024;
        byte[] bytes;long size;bool cut;
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        {
            size=stream.Length;cut=size>window;
            if(cut)stream.Seek(-window,SeekOrigin.End);
            bytes=new byte[(int)Math.Min(size,window)];
            stream.ReadExactly(bytes);
        }
        int skip=0;
        if(cut)while(skip<3 && skip<bytes.Length && (bytes[skip]&0xC0)==0x80)skip++; // started inside a UTF-8 character
        string encodingName;string text;
        if(options.TryGetValue("--encoding",out var requested))
        {
            encodingName=NormalizeEncoding(requested!) ?? throw new CliError("invalid_value","--encoding 값은 UTF-8, CP949, ISO-8859-1 중 하나여야 합니다.",Usage);
            text=TextEncoding(encodingName).GetString(bytes,skip,bytes.Length-skip);
        }
        else
        {
            try{encodingName="UTF-8";text=new UTF8Encoding(false,true).GetString(bytes,skip,bytes.Length-skip);}
            catch(DecoderFallbackException)
            {
                var prefix=LogName.Match(Path.GetFileName(path));
                var owner=prefix.Success?LoadStore().Equipment.FirstOrDefault(e=>Rules.SafeFilename(e.Name)==prefix.Groups["prefix"].Value):null;
                encodingName=owner!=null && NormalizeEncoding(owner.Encoding) is {} configured && configured!="UTF-8"?configured:"CP949";
                text=TextEncoding(encodingName).GetString(bytes);
            }
        }
        text=text.Replace("\r\n","\n").Replace('\r','\n');
        if(!options.ContainsKey("--raw"))text=CleanTerminalText(text);
        var lines=text.Split('\n').ToList();
        if(cut && lines.Count>0)lines.RemoveAt(0); // the first line started mid-way
        if(lines.Count>0 && lines[^1].Length==0)lines.RemoveAt(lines.Count-1);
        bool truncated=cut || lines.Count>count;
        var tail=lines.Skip(Math.Max(0,lines.Count-count)).ToArray();
        return new{file=Path.GetFileName(path),path,size,modified=new DateTimeOffset(File.GetLastWriteTime(path)),encoding=encodingName,lines=tail.Length,truncated,text=string.Join("\n",tail)};
    }

    private static string? NormalizeEncoding(string name)=>name.Trim().ToUpperInvariant() switch
    {
        "UTF-8" or "UTF8"=>"UTF-8",
        "CP949" or "949" or "EUC-KR" or "KS_C_5601-1987"=>"CP949",
        "ISO-8859-1" or "LATIN1"=>"ISO-8859-1",
        _=>null
    };

    private static Encoding TextEncoding(string name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return name switch{"CP949"=>Encoding.GetEncoding(949),"ISO-8859-1"=>Encoding.Latin1,_=>new UTF8Encoding(false)};
    }

    // --- Standard output for a GUI-subsystem executable ---

    private const int StdOutput=-11;
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool WriteConsoleW(IntPtr console,string text,uint length,out uint written,IntPtr reserved);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr CreateFileW(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private static bool StdoutRedirected()
    {
        var handle=GetStdHandle(StdOutput);
        return handle!=IntPtr.Zero && handle!=new IntPtr(-1) && GetFileType(handle) is 1 or 3; // disk or pipe
    }

    /// <summary>Pipes and files receive UTF-8 bytes; a console receives UTF-16 text, so Korean shows correctly whatever its code page.</summary>
    private static void WriteStdout(string text)
    {
        if(StdoutRedirected())
        {
            using var stream=new FileStream(new SafeFileHandle(GetStdHandle(StdOutput),false),FileAccess.Write);
            stream.Write(new UTF8Encoding(false).GetBytes(text));stream.Flush();
            return;
        }
        var handle=GetStdHandle(StdOutput);
        bool opened=false;
        if(handle==IntPtr.Zero || handle==new IntPtr(-1))
        {
            if(!AttachConsole(unchecked((uint)-1)))return; // started without a console: nothing to print to
            handle=GetStdHandle(StdOutput);
            if(handle==IntPtr.Zero || handle==new IntPtr(-1)){handle=CreateFileW("CONOUT$",0xC0000000,2,IntPtr.Zero,3,0,IntPtr.Zero);opened=true;}
        }
        string console=text.Replace("\n","\r\n");
        WriteConsoleW(handle,console,(uint)console.Length,out _,IntPtr.Zero);
        if(opened)CloseHandle(handle);
    }
}
