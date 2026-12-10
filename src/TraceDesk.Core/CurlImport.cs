using System.Text;
namespace TraceDesk.Core;
public static class CurlImport
{
    public static Packet Parse(string input)
    {
        var args=new List<string>();var word=new StringBuilder();char quote='\0';bool started=false;
        for(int i=0;i<input.Length;i++)
        {
            char c=input[i];
            if(quote!='\'' && (c is '\\' or '^' or '\x60') && i+1<input.Length)
            {
                if(input[i+1]=='\n'){i++;continue;}
                if(input[i+1]=='\r' && i+2<input.Length && input[i+2]=='\n'){i+=2;continue;}
                if(c=='^' && input[i+1]=='"'){c='"';i++;}
                else if(c=='^' && input[i+1]=='\\' && i+2<input.Length && input[i+2]=='"')
                {word.Append('"');started=true;i+=2;continue;}
            }
            if(quote=='\0' && char.IsWhiteSpace(c))
            { if(started){args.Add(word.ToString());word.Clear();started=false;}continue; }
            started=true;
            if(c==quote){quote='\0';continue;}
            if(quote=='\0' && c is '\'' or '"'){quote=c;continue;}
            if(quote!='\'' && i+1<input.Length && (c=='^' || c=='\x60' || (c=='\\' && (quote=='\0'||input[i+1] is '"' or '\\'))))c=input[++i];
            word.Append(c);
        }
        if(quote!='\0')throw new FormatException("Незакрытая кавычка в cURL.");
        if(started)args.Add(word.ToString());
        byte[]? stdin=null;
        int command=0;
        // Recognize the two literal stdin forms emitted by CurlBash. Never run a shell.
        if(args.Count>=5 && args[0]=="printf" && args[1]=="%s" && args[3]=="|")
        {
            command=4;
            if(args.Count>=8 && args[4]=="base64" && args[5]=="-d" && args[6]=="|")
            {
                try{stdin=Convert.FromBase64String(args[2]);}
                catch(FormatException){throw new FormatException("Некорректные данные Base64 в команде cURL.");}
                command=7;
            }
            else stdin=Encoding.UTF8.GetBytes(args[2]);
        }
        if(args.Count<=command+1 || !(args[command].Equals("curl",StringComparison.OrdinalIgnoreCase)||args[command].Equals("curl.exe",StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("Вставьте команду curl или curl.exe.");
        var packet=new Packet();string? method=null;var data=new StringBuilder();
        bool readStdin=false, hasDataArgument=false, usesJson=false, suppressContentType=false, suppressAccept=false;
        for(int i=command+1;i<args.Count;i++)
        {
            string arg=args[i];
            string Next()=>++i<args.Count?args[i]:throw new FormatException("Нет значения для "+arg);
            if(arg.StartsWith("--",StringComparison.Ordinal) && arg.IndexOf('=') is int eq && eq>2)
            {args.Insert(i+1,arg[(eq+1)..]);arg=arg[..eq];}
            else if(arg.Length>2 && arg[0]=='-' && "XHdbA".Contains(arg[1]))
            {args.Insert(i+1,arg[2..]);arg=arg[..2];}
            switch(arg)
            {
                case "-X":case "--request":method=Next();break;
                case "--url":packet.Url=Next();break;
                case "-H":case "--header":
                    string header=Next();int colon=header.IndexOf(':');
                    if(colon<0 && header.EndsWith(';') && header.Length>1){packet.Headers.Add(new(header[..^1],""));break;}
                    if(colon<1)throw new FormatException("Некорректный заголовок.");
                    if(header.Equals("Content-Type:",StringComparison.OrdinalIgnoreCase)){suppressContentType=true;break;}
                    if(header.Equals("Accept:",StringComparison.OrdinalIgnoreCase)){suppressAccept=true;break;}
                    packet.Headers.Add(new(header[..colon],header[(colon+1)..].TrimStart()));break;
                case "-b":case "--cookie":packet.Headers.Add(new("Cookie",Next()));break;
                case "-d":case "--data":case "--data-binary":case "--data-raw":case "--json":
                    string body=Next();
                    if(stdin!=null && !readStdin && arg=="--data-binary" && body=="@-"){readStdin=true;break;}
                    if(body.StartsWith('@')&&arg!="--data-raw")throw new FormatException("Для импорта вставьте тело вместо ссылки на файл.");
                    if (arg == "--json") usesJson = true;
                    else if (data.Length > 0) data.Append('&');
                    data.Append(body);
                    hasDataArgument = true;
                    break;
                case "-A":case "--user-agent":packet.Headers.Add(new("User-Agent",Next()));break;
                case "-I":case "--head":method="HEAD";break;
                case "--disable":case "-q":case "--compressed":case "-g":case "--globoff":case "--location":case "-L":case "-s":case "-S":break;
                default:
                    if(arg.StartsWith('-'))throw new FormatException("Не поддерживается параметр "+arg);
                    if(packet.Url.Length>0)throw new FormatException("Введите один URL.");
                    packet.Url=arg;break;
            }
        }
        if(!Uri.TryCreate(packet.Url,UriKind.Absolute,out var u)||u.Scheme is not ("http" or "https"))throw new FormatException("Требуется полный HTTP(S) URL.");
        if(stdin!=null && (!readStdin || hasDataArgument)) throw new FormatException("Для тела из printf ожидается один параметр --data-binary @-.");
        bool hasData=readStdin || hasDataArgument;
        packet.Method=method??(hasData?"POST":"GET");
        packet.Body=stdin??Encoding.UTF8.GetBytes(data.ToString());
        if(hasData&&!suppressContentType&&!packet.Headers.Any(h=>h.Name.Equals("Content-Type",StringComparison.OrdinalIgnoreCase)))
            packet.Headers.Add(new("Content-Type",usesJson ? "application/json" : "application/x-www-form-urlencoded"));
        if (usesJson && !suppressAccept && !packet.Headers.Any(h => h.Name.Equals("Accept", StringComparison.OrdinalIgnoreCase)))
            packet.Headers.Add(new("Accept", "application/json"));
        return packet;
    }
}
