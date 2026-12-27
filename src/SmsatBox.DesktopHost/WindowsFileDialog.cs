using System.Runtime.InteropServices;

namespace SmsatBox.DesktopHost;

internal static class WindowsFileDialog
{
    private const uint ConfirmOverwrite = 0x2;
    private const uint KeepWorkingDirectory = 0x8;
    private const uint ExistingDirectory = 0x800;
    private const uint ExplorerStyle = 0x80000;
    private const int PathCapacity = 32768;

    public static string? SelectCsvDestination()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("文件选择只支持 Windows");

        var filter = Marshal.StringToHGlobalUni("CSV (*.csv)\0*.csv\0\0");
        var path = Marshal.AllocHGlobal(PathCapacity * sizeof(char));
        try
        {
            var defaultName = "smsatbox.csv\0".ToCharArray();
            Marshal.Copy(defaultName, 0, path, defaultName.Length);
            var dialog = new OpenFileName
            {
                Size = Marshal.SizeOf<OpenFileName>(),
                Filter = filter,
                FilterIndex = 1,
                File = path,
                MaxFile = PathCapacity,
                Title = "导出 SMSATBOX 记录",
                Flags = ConfirmOverwrite | KeepWorkingDirectory | ExistingDirectory | ExplorerStyle,
                DefaultExtension = "csv",
            };
            if (GetSaveFileName(ref dialog)) return Marshal.PtrToStringUni(path);
            var error = CommDlgExtendedError();
            if (error != 0)
                throw new InvalidOperationException($"无法选择导出文件（{error}）");
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(path);
            Marshal.FreeHGlobal(filter);
        }
    }

    [DllImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileName(ref OpenFileName dialog);

    [DllImport("comdlg32.dll")]
    private static extern uint CommDlgExtendedError();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int Size;
        public IntPtr Owner;
        public IntPtr Module;
        public IntPtr Filter;
        public IntPtr CustomFilter;
        public int MaxCustomFilter;
        public int FilterIndex;
        public IntPtr File;
        public int MaxFile;
        public IntPtr FileTitle;
        public int MaxFileTitle;
        public string? InitialDirectory;
        public string? Title;
        public uint Flags;
        public short FileOffset;
        public short ExtensionOffset;
        public string? DefaultExtension;
        public IntPtr CustomData;
        public IntPtr Hook;
        public IntPtr TemplateName;
        public IntPtr Reserved;
        public uint ReservedFlags;
        public uint ExtendedFlags;
    }
}
