using static System.IO.Path;

// Optional compatibility lane. Only this test process redirects the Windows provider.
if (args is not ([] or ["--sqlite", _]))
    throw new ArgumentException("Usage: Checks [--sqlite <legacy-library>]");
if (args is ["--sqlite", var library])
{
    var handle = System.Runtime.InteropServices.NativeLibrary.Load(GetFullPath(library));
    System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
        typeof(SQLitePCL.SQLite3Provider_winsqlite3).Assembly,
        (name, _, _) => name is "winsqlite3" or "winsqlite3.dll" ? handle : IntPtr.Zero);
}
await new CheckSuite(args.Length>0).Run();
