using System.Runtime.InteropServices;

namespace Content.Android;

internal static class AndroidMonoRuntime
{
    public static unsafe void DisableBranchOptimization()
    {
        if (!NativeLibrary.TryLoad("libmonosgen-2.0.so", out var monoLib) ||
            !NativeLibrary.TryGetExport(monoLib, "mono_jit_parse_options", out var parseFn))
        {
            return;
        }

        var argPtr = Marshal.StringToHGlobalAnsi("-O=-branch");
        try
        {
            var argv = stackalloc nint[1];
            argv[0] = argPtr;
            var fn = (delegate* unmanaged[Cdecl]<int, nint*, int>)parseFn;
            fn(1, argv);
        }
        finally
        {
            Marshal.FreeHGlobal(argPtr);
        }
    }
}
