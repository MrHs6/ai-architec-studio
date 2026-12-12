using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Studio;

internal static class HostWindows
{
    internal static int? Frontmost(IEnumerable<Process> processes)
    {
        var handles = new Dictionary<IntPtr, int>();
        foreach (var process in processes)
        {
            try
            {
                if (process.MainWindowHandle is var handle && handle != IntPtr.Zero)
                    handles[handle] = process.Id;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        var visited = new HashSet<IntPtr>();
        for (var window = GetTopWindow(IntPtr.Zero); window != IntPtr.Zero && visited.Add(window); window = GetWindow(window, 2))
            if (handles.TryGetValue(window, out int pid)) return pid;
        return null;
    }

    [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle, uint command);
}
