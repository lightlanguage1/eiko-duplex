using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

// Read only UIA on a dedicated thread bound to the same private desktop.
// O(visited nodes) time and space. Never invoke provider input methods.
public sealed class PrivateTree {
    const uint DesktopRights = 0xC3;
    const int MaxNodes = 128, MaxDepth = 12, MaxLabel = 80;
    [DllImport("user32", CharSet=CharSet.Unicode)]
    static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("user32")] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32")] static extern bool CloseDesktop(IntPtr desktop);
    readonly CacheRequest cache = new CacheRequest();
    readonly TreeWalker walker = TreeWalker.ControlViewWalker;
    readonly List<object> rows = new List<object>();
    int remaining = MaxNodes;
    int process;

    // Do not read values or descend into password or foreign process controls.
    bool Record(AutomationElement element, int parent) {
        var current = element.Cached;
        if (current.ProcessId != process || current.IsPassword || current.IsOffscreen)
            return false;
        var bounds = current.BoundingRectangle;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
        string label = current.Name ?? "";
        rows.Add(new {
            parent, role = current.ControlType.ProgrammaticName.Substring("ControlType.".Length),
            label = label.Substring(0, Math.Min(label.Length, MaxLabel)),
            selected = true.Equals(element.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty, true)),
            enabled = current.IsEnabled, handle = current.NativeWindowHandle,
            identity = element.GetRuntimeId(), automation = current.AutomationId,
            bounds = new [] { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom }
        });
        return true;
    }

    // Keep the traversal rooted at the caller's HWND, never the global desktop.
    void Visit(AutomationElement element, int parent, int depth) {
        remaining--;
        if (!Record(element, parent) || depth >= MaxDepth || remaining <= 0) return;
        int index = rows.Count;
        var child = walker.GetFirstChild(element, cache);
        while (child != null && remaining > 0) {
            Visit(child, index, depth+1);
            if (remaining > 0) child = walker.GetNextSibling(child, cache);
        }
    }

    // Fail the complete sample if its root has been replaced.
    object[] Read(int owner, IntPtr window) {
        process = owner;
        var root = AutomationElement.FromHandle(window);
        if (root.Current.NativeWindowHandle != window.ToInt32()) throw new InvalidOperationException();
        if (root.Current.ProcessId != owner) throw new InvalidOperationException("owner");
        var password = new AndCondition(
            new PropertyCondition(AutomationElement.IsPasswordProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        if (root.FindFirst(TreeScope.Subtree, password) != null)
            throw new UnauthorizedAccessException("protected");
        if (Environment.GetEnvironmentVariable("OMNI_CHECK_ONLY") == "1")
            return new object[0];
        cache.Add(AutomationElement.ProcessIdProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.NativeWindowHandleProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(SelectionItemPattern.IsSelectedProperty);
        Visit(root.GetUpdatedCache(cache), 0, 0);
        return rows.ToArray();
    }

    // The helper exits after one sample, bounding unresponsive providers.
    public static object[] Capture(string name, int owner, long window) {
        if (name != "Default" && !name.StartsWith("Omni_", StringComparison.Ordinal)) throw new ArgumentException();
        IntPtr desktop = OpenDesktop(name, 0, false, DesktopRights);
        if (desktop == IntPtr.Zero) throw new InvalidOperationException("desktop");
        object[] snapshot = null;
        Exception failure = null;
        Thread worker = new Thread(delegate() {
            try {
                if (!SetThreadDesktop(desktop)) throw new InvalidOperationException("binding");
                snapshot = new PrivateTree().Read(owner, new IntPtr(window));
            } catch (Exception error) { failure = error; }
        });
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        worker.Join();
        CloseDesktop(desktop);
        if (failure != null) throw failure;
        return snapshot;
    }

    // Accept only environment values passed by the private workspace worker.
    public static void Main() {
        var name = Environment.GetEnvironmentVariable("OMNI_DESKTOP");
        int owner = Int32.Parse(Environment.GetEnvironmentVariable("OMNI_OWNER"));
        long window = Int64.Parse(Environment.GetEnvironmentVariable("OMNI_WINDOW"));
        try {
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.WriteLine(serializer.Serialize(Capture(name, owner, window)));
        } catch (Exception error) {
            Console.Error.WriteLine(error.GetType().Name);
            Environment.ExitCode = 1;
        }
    }
}
