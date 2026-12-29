using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

namespace Studio;

public partial class StudioWindow
{
    static readonly string HostContextFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIArchiTec", "HostContext");
    readonly DispatcherTimer documentClock = new() { Interval = TimeSpan.FromSeconds(2) };
    ActiveDocumentSnapshot? verifiedDocument;
    string LiveTarget => Workspace.RhinoTarget(Target);

    void StartDocumentTracking()
    {
        documentClock.Tick += (_, _) => RefreshLiveHeader();
        documentClock.Start();
        RefreshLiveHeader();
    }

    string? ActiveProcessName(string target)
    {
        var host = Workspace.HostName(target);
        if (host is "Rhino" or "Grasshopper") return "Rhino";
        if (host == "Revit") return "Revit";
        if (SceneHost.Supports(host) && host != "3ds Max") return host;
        if (host == "3ds Max") return "3dsmax";
        var install = HostSetup.Find(installs, host, VersionName);
        return install == null ? null : Path.GetFileNameWithoutExtension(install.Exe);
    }

    ActiveDocumentSnapshot? ReadLocalDocument()
    {
        string target = LiveTarget;
        var host = Workspace.HostName(target);
        string? processName = ActiveProcessName(target);
        if (processName == null) return null;
        var folder = Path.Combine(HostContextFolder, host == "Grasshopper" ? "Rhino" : host);
        if (!Directory.Exists(folder)) return null;

        var processes = Process.GetProcessesByName(processName);
        try
        {
            var matches = new List<ActiveDocumentSnapshot>();
            foreach (var process in processes)
            {
                var file = Path.Combine(folder, process.Id + ".json");
                try
                {
                    if (!File.Exists(file) || File.GetLastWriteTimeUtc(file) < process.StartTime.ToUniversalTime()) continue;
                    using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (stream.Length > 16384 || JsonNode.Parse(stream) is not JsonObject record ||
                        (int?)record["schema"] != 1 || (int?)record["pid"] != process.Id) continue;
                    var edition = target.Split(" · ").ElementAtOrDefault(1);
                    if (SceneHost.Supports(host))
                    {
                        if (!SceneHost.MatchesEdition(edition, record["edition"]?.ToString() ?? "") ||
                            !RecentHeartbeat(host, process.Id)) continue;
                    }
                    else if (edition != null && !string.Equals(edition, record["edition"]?.ToString(), StringComparison.Ordinal)) continue;
                    if (host == "Grasshopper" && record["graph"] is JsonObject graph && graph["document"] is JsonValue definition)
                    {
                        record["document"] = definition.DeepClone();
                        record["view"] = "Active definition";
                    }
                    var snapshot = ActiveDocumentSnapshot.Create(target, record);
                    if (snapshot.Document != null) matches.Add(snapshot);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                                   InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            var frontmost = HostWindows.Frontmost(processes.Where(p => matches.Any(m => m.ProcessId == p.Id)));
            return matches.FirstOrDefault(x => x.ProcessId == frontmost) ??
                matches.FirstOrDefault(x => x.ProcessId == verifiedDocument?.ProcessId) ??
                (matches.Count == 1 ? matches[0] : null);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    void TrackDocument(ActiveDocumentSnapshot snapshot)
    {
        if (snapshot.Target != LiveTarget) return;
        verifiedDocument = snapshot;
        RefreshLiveHeader();
        if (ConnectPanel.Visibility == Visibility.Visible) UpdateSetup();
    }

    void RefreshLiveHeader()
    {
        if (LiveButton == null || Host.SelectedItem == null) return;
        if (verifiedDocument != null && (verifiedDocument.Target != LiveTarget ||
            verifiedDocument.ProcessId is int pid && !ProcessMatches(LiveTarget, pid))) verifiedDocument = null;
        var reported = ReadLocalDocument();
        if (verifiedDocument != null && reported != null &&
            (verifiedDocument.ProcessId != reported.ProcessId || verifiedDocument.Document != reported.Document))
            verifiedDocument = null;
        if (verifiedDocument == null && ConnectPanel.Visibility == Visibility.Visible && !busy &&
            !Workspace.Combined(AppName) && HandshakeStep.Text.StartsWith("✓")) UpdateSetup();
        var current = reported ?? verifiedDocument;
        ActiveDocumentName.Text = current?.Document ?? (current == null ? "No active document" : "Active document");
        ActiveDocumentDetail.Text = current == null ? "Check the connection to read the workspace." :
            string.Join("  ·  ", new[] { Workspace.HostName(current.Target), current.Edition, current.View }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        LiveButton.IsEnabled = current != null && Connections.Route(LiveTarget) != "Connector required";
        DocumentDot.Fill = Appearance.Paint(current == null ? "Idle" : "Success");
    }

    static bool RecentHeartbeat(string host, int pid)
    {
        var path = Path.Combine(HostContextFolder, "..", "Sessions", host, pid.ToString(), "heartbeat");
        try { return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromSeconds(12); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    bool ProcessMatches(string target, int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && string.Equals(process.ProcessName, ActiveProcessName(target), StringComparison.OrdinalIgnoreCase)
                && (!SceneHost.Supports(target) || RecentHeartbeat(Workspace.HostName(target), pid));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    async void OpenLiveDocument(object sender, RoutedEventArgs e)
    {
        await Run(async () =>
        {
            var target = LiveTarget;
            var context = await studio.ReadDocument(target).WaitAsync(TimeSpan.FromSeconds(7));
            var snapshot = ActiveDocumentSnapshot.Create(target, context);
            TrackDocument(snapshot);
            string? name = ActiveProcessName(target);
            if (name == null) throw new IOException("No Windows application was found for this document.");
            var candidates = Process.GetProcessesByName(name);
            try
            {
                int? pid = snapshot.ProcessId ?? ReadLocalDocument()?.ProcessId;
                var window = pid is int activePid ? candidates.SingleOrDefault(p => p.Id == activePid) :
                    candidates.Length == 1 ? candidates[0] : null;
                IntPtr handle = window?.MainWindowHandle ?? IntPtr.Zero;
                if (handle == IntPtr.Zero) throw new IOException("The host did not report a unique document window.");
                if (IsIconic(handle)) ShowWindow(handle, 9);
                if (!SetForegroundWindow(handle)) throw new IOException("Windows could not bring the active document to the front.");
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        });
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr handle, int command);
}
