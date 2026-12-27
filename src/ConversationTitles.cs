using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Workspace;

// Resolve the same short identifiers used in the inbox. Titles stay in memory.
internal sealed class ConversationTitles
{
    internal readonly string? Home;
    internal readonly string Local,Roaming;
    internal ConversationTitles(string? home=null,string? localData=null,string? roamingData=null){
        Home=home;
        Local=localData??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Roaming=roamingData??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    }

    internal static string Key(string app,string id)=>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(app+"|"+id)).AsSpan(0,8));

    static string Clean(string value){
        var s=new StringBuilder();
        foreach(var c in value){
            if(s.Length>=256)break;
            if(char.IsControl(c)){s.Append(' ');continue;}
            if(c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')continue;
            s.Append(c);
        }
        if(s.Length>0 && char.IsHighSurrogate(s[^1]))s.Length--;
        return s.ToString().Trim();
    }

    internal Dictionary<(string App,string Key),string> Lookup((string App,string Key)[] keys){
        var wanted=keys.ToHashSet();
        Dictionary<(string,string),string> found=new();
        void Put(string app,string id,string title,bool replace){
            if(id.Length is 0 or >256 || title.Length==0)return;
            var key=(app,Key(app,id));
            if(!wanted.Contains(key) || (!replace && found.ContainsKey(key)))return;
            var name=Clean(title);
            if(name!="")found[key]=name;
        }
        foreach(string app in keys.Select(k=>k.App).Distinct()){
            try{
                Client.All.FirstOrDefault(c=>c.Id==app)?.ReadTitles(this,(id,title,replace,_)=>Put(app,id,title,replace));
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){}
        }
        return found;
    }

    // Resolve only against this adapter's local index. Never write the original ID to history.
    internal (string Target,string Title)? Resolve(Client app,string key){
        (string Target,string Title)? found=null;
        bool ambiguous=false;
        try{
            app.ReadTitles(this,(id,title,replace,target)=>{
                if(id.Length is 0 or >256 || target.Length is 0 or >256 || Key(app.Id,id)!=key)return;
                if(found is {} old){
                    if(old.Target!=target)ambiguous=true;
                    if(!replace)return;
                }
                found=(target,Clean(title));
            });
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){}
        return ambiguous?null:found;
    }

    // Windows includes SQLite. Open client databases read-only and never query messages.
    internal static bool ReadPairs(string path,string query,Action<string,string> put)=>
        ReadRows(path,query,(first,second,_)=>put(first,second));

    internal static bool ReadRows(string path,string query,Action<string,string,string> put){
        if(!File.Exists(path))return false;
        nint db=0,stmt=0;
        try{
            if(sqlite3_open_v2(path,out db,1,0)!=0 || sqlite3_prepare_v2(db,query,-1,out stmt,0)!=0)return false;
            string Column(int i)=>Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,i))??"";
            bool third=sqlite3_column_count(stmt)>2;
            int rc;
            while((rc=sqlite3_step(stmt))==100)put(Column(0),Column(1),third?Column(2):"");
            return rc==101;
        }finally{
            if(stmt!=0)sqlite3_finalize(stmt);
            if(db!=0)sqlite3_close(db);
        }
    }
    const string Sqlite="winsqlite3.dll";
    [DllImport(Sqlite)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out nint db,int flags,nint vfs);
    [DllImport(Sqlite)] static extern int sqlite3_prepare_v2(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out nint stmt,nint tail);
    [DllImport(Sqlite)] static extern int sqlite3_step(nint stmt);
    [DllImport(Sqlite)] static extern int sqlite3_column_count(nint stmt);
    [DllImport(Sqlite)] static extern nint sqlite3_column_text(nint stmt,int i);
    [DllImport(Sqlite)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Sqlite)] static extern int sqlite3_close(nint db);
}
