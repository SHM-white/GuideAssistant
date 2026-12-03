using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace GuideAssistant.Services;

internal static class GameExecutablePath
{
    private const uint QueryLimitedInformation = 0x1000;

    internal static string? Normalize(string? value)
    {
        var input = value?.Trim().Trim('"');
        if (string.IsNullOrEmpty(input) || !System.IO.Path.IsPathFullyQualified(input)) return null;
        try
        {
            var path = System.IO.Path.GetFullPath(input);
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                path = @"\\" + path[8..];
            else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
                path = path[4..];
            return string.Equals(System.IO.Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
                ? path
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static string? ReadProcessPath(int processId)
    {
        using var process = OpenProcess(QueryLimitedInformation, false, unchecked((uint)processId));
        if (process.IsInvalid) return null;
        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        if (QueryFullProcessImageName(process, 0, buffer, ref size))
            return Normalize(buffer.ToString());
        if (Marshal.GetLastWin32Error() != 122) return null;
        buffer.EnsureCapacity(32768);
        size = (uint)buffer.Capacity;
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? Normalize(buffer.ToString()) : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
}
