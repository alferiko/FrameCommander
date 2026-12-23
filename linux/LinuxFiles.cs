using System.Runtime.InteropServices;
using static FrameControlCenter.Native;

namespace FrameControlCenter;

internal static class LinuxFiles
{
    // Linux struct statx has the same layout on supported architectures.
    [StructLayout(LayoutKind.Explicit,Size=256)]
    struct Stat { [FieldOffset(28)] public ushort Mode; }
    [DllImport("libc", EntryPoint="statx")]
    static extern int Statx(int dir,string path,int flags,uint mask,out Stat stat);
    internal static bool Regular(string path) =>
        Statx(-100,path,0x100,1,out var stat)==0 && (stat.Mode & 0xf000)==0x8000;

    internal static string Thumbnail(byte[] data,int maxSide)
    {
        var stream=Input(data);
        nint pix=0,bytes=0;
        try
        {
            pix=gdk_pixbuf_new_from_stream_at_scale(stream,maxSide,maxSide,1,0,0);
            if(pix==0 || gdk_pixbuf_save_to_bufferv(pix,out bytes,out var size,"png",0,0,0)==0 || size>32*1024*1024)
                throw new IOException(L10n.T("native.unrecognizedImageFormat"));
            var output=new byte[(int)size];
            Marshal.Copy(bytes,output,0,output.Length);
            return "data:image/png;base64,"+Convert.ToBase64String(output);
        }
        finally
        {
            g_free(bytes);
            if(pix!=0)g_object_unref(pix);
            g_object_unref(stream);
        }
    }
}
