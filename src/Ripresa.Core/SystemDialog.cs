using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// A window of the system's own that the filmed window has put over itself: the box that asks for a file or
// a folder (Windows). It is no part of the window, so nothing in it can be asked of the window; it is asked
// of the system: a button by its name, and the box the name of a file is written in. The film shows the
// product's own way to choose a file, not a stand-in for it.
internal static class SystemDialog
{
    // On the screen, in real pixels.
    public readonly record struct Box(int X, int Y, int W, int H);

    // What a name stands for in a dialog: where it is, and how it is used.
    public sealed record Thing(Box At, Action Use);

    // The dialog that is open over the window; 0 when there is none.
    public static nint Over(nint owner)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != owner || ClassOf(window) != "#32770") return true; // 4: its owner
            found = window;
            return false;
        }, 0);
        return found;
    }

    // What the camera films of it: the window as it is seen, without the edge that is only there to be dragged.
    public static Box Frame(nint window) => Aware(() =>
        DwmGetWindowAttribute(window, 9, out var seen, 16) == 0 ? Of(seen) : GetWindowRect(window, out var whole) ? Of(whole) : default);

    public static (int W, int H) Inside(nint window) => Aware(() => GetClientRect(window, out var inside) ? (inside.Right, inside.Bottom) : default);

    // How much larger than a pixel a point of it is drawn.
    public static double Scale(nint window) => GetDpiForWindow(window) is > 0 and var dots ? dots / 96.0 : 1;

    // The list of the shooter's own folders at its left: their names are not for a film.
    public static Box? Folders(nint dialog) => Aware<Box?>(() =>
        Children(dialog).Where(c => ClassOf(c) == "SysTreeView32" && IsWindowVisible(c))
            .Select(c => GetWindowRect(c, out var at) ? Of(at) : default).FirstOrDefault(b => b.W > 0) is { W: > 0 } tree ? tree : null);

    // A button of that name; else the box for a file's name, which takes the text as the name of the file.
    public static Thing? Find(nint dialog, string text) => Aware(() =>
    {
        var named = new List<(object Element, int Child, int Role, Box At)>();
        var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71"); // IAccessible
        if (AccessibleObjectFromWindow(dialog, 0xFFFFFFFC, ref iid, out var root) == 0 && root is not null) // its inside
            Walk(root, text, named, 0, new int[1]);
        if (named.FirstOrDefault(n => n.Role is 43 or 62) is { Element: { } button } pressed) // a button, or one with a list beside it
            return new Thing(pressed.At, () => Call(button, "accDoDefaultAction", pressed.Child));
        if (named.Count > 0) return new Thing(named[0].At, () => { });
        var box = Children(dialog).FirstOrDefault(c => ClassOf(c) == "Edit" && IsWindowVisible(c)
            && !Above(c, dialog).Any(a => ClassOf(a) is var kind && (kind.Contains("Search") || kind.Contains("Address") || kind.Contains("Breadcrumb"))));
        return box != 0 && GetWindowRect(box, out var at) ? new Thing(Of(at), () => SendMessage(box, 0x000C, 0, text)) : null; // WM_SETTEXT
    });

    // "Open (&O)" and "開く(O)" are "Open" and "開く".
    private static string Plain(string name) => Regex.Replace(name, @"\s*\(&?\w\)\s*$", "").Replace("&", "").Trim();

    private static void Walk(object element, string text, List<(object, int, int, Box)> named, int depth, int[] seen)
    {
        if (depth > 16 || ++seen[0] > 6000) return;
        Note(element, 0, text, named);
        if (Property(element, "accChildCount") is not int count || count is <= 0 or > 1000) return;
        var children = new object[count];
        if (AccessibleChildren(element, 0, count, children, out var got) < 0) return;
        foreach (var child in children.Take(got))
            if (child is int simple) Note(element, simple, text, named);
            else if (child is not null) Walk(child, text, named, depth + 1, seen);
    }

    private static void Note(object element, int child, string text, List<(object, int, int, Box)> named)
    {
        if (Property(element, "accName", child) is not string name || Plain(name) != text) return;
        var where = new object[] { 0, 0, 0, 0, child };
        var changed = new ParameterModifier(5);
        changed[0] = changed[1] = changed[2] = changed[3] = true;
        try { element.GetType().InvokeMember("accLocation", BindingFlags.InvokeMethod, null, element, where, [changed], null, null); }
        catch (Exception ex) when (ex is TargetInvocationException or COMException or ArgumentException) { return; }
        if (where[2] is int and > 0 && where[3] is int and > 0)
            named.Add((element, child, Property(element, "accRole", child) as int? ?? 0, new((int)where[0], (int)where[1], (int)where[2], (int)where[3])));
    }

    private static object? Property(object element, string name, int? child = null)
    {
        try { return element.GetType().InvokeMember(name, BindingFlags.GetProperty, null, element, child is { } of ? [of] : null); }
        catch (Exception ex) when (ex is TargetInvocationException or COMException or ArgumentException or MissingMemberException) { return null; }
    }

    private static void Call(object element, string name, int child) =>
        element.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, element, [child]);

    private static List<nint> Children(nint window)
    {
        var all = new List<nint>();
        EnumChildWindows(window, (child, _) => { all.Add(child); return true; }, 0);
        return all;
    }

    private static IEnumerable<nint> Above(nint window, nint top)
    {
        for (var parent = GetParent(window); parent != 0 && parent != top; parent = GetParent(parent)) yield return parent;
    }

    private static string ClassOf(nint window)
    {
        var name = new StringBuilder(256);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    private static Box Of(Rect r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    // In real pixels, whatever the screen's own scale is.
    private static T Aware<T>(Func<T> ask)
    {
        var scaled = SetThreadDpiAwarenessContext(-4);
        try { return ask(); }
        finally { SetThreadDpiAwarenessContext(scaled); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool Each(nint window, nint with);

    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint with);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, Each each, nint with);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint which);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect at);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect inside);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint window, uint message, nint first, string second);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int which, out Rect value, int size);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(nint window, uint which, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object? element);
    [DllImport("oleacc.dll")] private static extern int AccessibleChildren([MarshalAs(UnmanagedType.IDispatch)] object element, int first, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int got);
}
