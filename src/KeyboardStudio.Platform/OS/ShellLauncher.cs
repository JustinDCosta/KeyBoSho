using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeyboardStudio.Platform.OS;

/// <summary>
/// Opens apps, files, folders and URLs for "Launch" actions. When the engine runs elevated, the
/// request is handed to the desktop shell (Explorer) so the launched program runs with normal
/// user rights instead of inheriting administrator rights from the engine.
/// </summary>
public static class ShellLauncher
{
    public static void Launch(string target, string? arguments)
    {
        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (ProcessInfo.IsCurrentProcessElevated)
        {
            if (TryShellExecuteAsDesktopUser(target, arguments, workingDirectory: null, showCommand: 1)) return;
            // Explorer opens targets with the user's normal rights; arguments are not supported this way.
            using var p = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = false });
            return;
        }

        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;
        var dir = TryGetDirectory(target);
        if (dir is not null) psi.WorkingDirectory = dir;
        using var _ = Process.Start(psi);
    }

    private static string? TryGetDirectory(string target)
    {
        try
        {
            return Path.IsPathRooted(target) && File.Exists(target) ? Path.GetDirectoryName(target) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks the desktop's shell view to run ShellExecute, so the new process is started by Explorer.
    /// Works from elevated and non-elevated processes alike.
    /// </summary>
    public static bool TryShellExecuteAsDesktopUser(string file, string? arguments, string? workingDirectory, int showCommand)
    {
        object? shellWindows = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (type is null) return false;
            shellWindows = Activator.CreateInstance(type);
            if (shellWindows is not IShellWindows windows) return false;

            object location = 0; // CSIDL_DESKTOP
            object empty = null!; // marshals as VT_EMPTY
            var desktop = windows.FindWindowSW(ref location, ref empty, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (desktop is not IServiceProvider provider) return false;

            var sidTopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iidShellBrowser = typeof(IShellBrowser).GUID;
            provider.QueryService(ref sidTopLevelBrowser, ref iidShellBrowser, out var browserObj);
            if (browserObj is not IShellBrowser browser) return false;

            browser.QueryActiveShellView(out var view);
            var iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
            view.GetItemObject(SVGIO_BACKGROUND, ref iidDispatch, out var folderView);

            dynamic fv = folderView;
            dynamic app = fv.Application;
            app.ShellExecute(file, arguments ?? string.Empty, workingDirectory ?? string.Empty, "open", showCommand);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            if (shellWindows is not null && Marshal.IsComObject(shellWindows)) Marshal.ReleaseComObject(shellWindows);
        }
    }

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_BACKGROUND = 0;

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
        void RegisterPending(int lThreadId, [MarshalAs(UnmanagedType.Struct)] ref object pvarloc, [MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot, int swClass, out int plCookie);
        void Revoke(int lCookie);
        void OnNavigate(int lCookie, [MarshalAs(UnmanagedType.Struct)] ref object pvarLoc);
        void OnActivated(int lCookie, bool fActive);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarLoc, [MarshalAs(UnmanagedType.Struct)] ref object pvarLocRoot, int swClass, out int pHWND, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out nint phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void InsertMenusSB(nint hmenuShared, nint lpMenuWidths);
        void SetMenuSB(nint hmenuShared, nint holemenuRes, nint hwndActiveObject);
        void RemoveMenusSB(nint hmenuShared);
        void SetStatusTextSB(nint pszStatusText);
        void EnableModelessSB(bool fEnable);
        void TranslateAcceleratorSB(nint pmsg, ushort wID);
        void BrowseObject(nint pidl, uint wFlags);
        void GetViewStateStream(uint grfMode, out nint ppStrm);
        void GetControlWindow(uint id, out nint phwnd);
        void SendControlMsg(uint id, uint uMsg, nint wParam, nint lParam, out nint pret);
        void QueryActiveShellView(out IShellView ppshv);
        void OnViewWindowActive(IShellView pshv);
        void SetToolbarItems(nint lpButtons, uint nButtons, uint uFlags);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(out nint phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void TranslateAccelerator(nint pmsg);
        void EnableModeless(bool fEnable);
        void UIActivate(uint uState);
        void Refresh();
        void CreateViewWindow(nint psvPrevious, nint pfs, nint psb, nint prcView, out nint phWnd);
        void DestroyViewWindow();
        void GetCurrentInfo(nint pfs);
        void AddPropertySheetPages(uint dwReserved, nint pfn, nint lparam);
        void SaveViewState();
        void SelectItem(nint pidlItem, uint uFlags);
        void GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }
}
