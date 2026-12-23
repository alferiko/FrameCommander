using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FrameControlCenter;

internal sealed partial class FramePort
{
    const string PythonLibrary="lib/libpython3.14.so.1.0";
    const string PythonDigest="7fc97974786cb4fff877e4f332c571b73d29381b193c8560dc2ab3f8d2bf1883";

    // The pinned Linux bundle includes Python, its standard library and the
    // CLI as bytecode. No pip, global modules or desktop UI from that bundle.
    internal static async Task UnpackLinux(Stream archive,string directory,CancellationToken cancel)
    {
        using var gzip=new GZipStream(archive,CompressionMode.Decompress,true);
        using var tar=new TarReader(gzip);
        var root=Path.GetFullPath(directory)+"/";
        long total=0;
        while(await tar.GetNextEntryAsync(false,cancel) is {} item)
        {
            if(!item.Name.StartsWith("FramePort/",StringComparison.Ordinal) || item.EntryType==TarEntryType.Directory)continue;
            var name=item.Name["FramePort/".Length..];
            if(!(name.StartsWith("app/frameport/",StringComparison.Ordinal) ||
                 name.StartsWith("site-packages/",StringComparison.Ordinal) ||
                 name.StartsWith("python3.14/",StringComparison.Ordinal) ||
                 name is PythonLibrary or "lib/libpython3.so"))continue;
            if(item.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                name.Split('/').Any(s=>s is "" or "." or "..") ||
                (total=checked(total+item.Length))>384L<<20)throw new InvalidDataException();
            if(name.StartsWith("python3.14/",StringComparison.Ordinal))name="lib/"+name;
            var path=Path.GetFullPath(Path.Combine(root,name));
            if(!path.StartsWith(root,StringComparison.Ordinal))throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            if(item.DataStream!=null)await item.DataStream.CopyToAsync(output,cancel);
            if(output.Length!=item.Length)throw new InvalidDataException();
            if(OperatingSystem.IsLinux() && (item.Mode & UnixFileMode.UserExecute)!=0)
                File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserExecute|UnixFileMode.UserWrite);
        }
    }

    [DllImport("libdl.so.2")] static extern nint dlopen(string path,int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int PythonMain(int count,nint[] argv);

    // Keep CPython, imports and crash handling isolated in a short-lived child.
    // Accept only the CLI tasks used by Prepare and use the exact bundled ABI.
    internal static int RunLinuxWorker(string[] args)
    {
        if(args.Length==0 || args[0] is not ("--fcc-export" or "tools" or "scan" or "build"))return 2;
        var root=Environment.CurrentDirectory;
        var lib=Path.Combine(root,PythonLibrary);
        using(var input=File.OpenRead(lib))
            if(!Convert.ToHexString(SHA256.HashData(input)).Equals(PythonDigest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
        var library=dlopen(lib,0x102); // RTLD_NOW | RTLD_GLOBAL for Python extension modules.
        if(library==0)throw new IOException(L10n.T("native.couldNotStartFrameport"));
        var run=Marshal.GetDelegateForFunctionPointer<PythonMain>(NativeLibrary.GetExport(library,"Py_BytesMain"));
        bool export=args[0]=="--fcc-export";
        string[] command=[Path.Combine(root,"bin/python3.14"),"-I","-S","-B","-X","utf8","-c",
            "import sys; sys.path[:0]=sys.argv[1:3]; del sys.argv[1:3]\n"+
            (export?Resources.Read("fp_export.py"):"from frameport.cli import main; main()"),
            Path.Combine(root,"app"),Path.Combine(root,"site-packages"),..(export?args[1..]:args)];
        var argv=new nint[command.Length+1];
        try
        {
            for(int i=0;i<command.Length;i++)argv[i]=Marshal.StringToCoTaskMemUTF8(command[i]);
            return run(command.Length,argv);
        }
        finally{foreach(var p in argv)Marshal.FreeCoTaskMem(p);}
    }
}
