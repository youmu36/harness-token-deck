using static System.IO.Path;

// Optional compatibility lane. Only this test process redirects the Windows provider.
bool legacy=false;
if (args is ["--sqlite", var library, ..])
{
    var handle = System.Runtime.InteropServices.NativeLibrary.Load(GetFullPath(library));
    System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
        typeof(SQLitePCL.SQLite3Provider_winsqlite3).Assembly,
        (name, _, _) => name is "winsqlite3" or "winsqlite3.dll" ? handle : IntPtr.Zero);
    args=args[2..];
    legacy=true;
}
// Explicit opt-in only. Ordinary groups never touch a cloud-synced directory.
if(args is ["--onedrive-folder-test",var run])
{
    await OneDriveRoundTrip.Run(run);
    return;
}
string? group=args switch
{
    []=>null,
    ["--group",var name]=>name,
    _=>throw new ArgumentException("Usage: Checks [--sqlite <legacy-library>] [--group <name>]")
};
await new CheckSuite(legacy).Run(group);
