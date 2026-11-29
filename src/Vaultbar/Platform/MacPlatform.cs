using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;

namespace Vaultbar.Platform;

[SupportedOSPlatform("macos")]
internal sealed class MacPlatform(string? pasteboardName = null, string lockNotification = "com.apple.screenIsLocked") : IPlatform
{
    private static Action? s_onHotkey;
    private static Action? s_onLock;
    private nint _hotkeyRef;
    private bool _hotkeyHandlerInstalled;
    private nint _lastTarget;

    internal static readonly Dictionary<string, uint> KeyCodes = new()
    {
        ["A"] = 0, ["S"] = 1, ["D"] = 2, ["F"] = 3, ["H"] = 4, ["G"] = 5, ["Z"] = 6, ["X"] = 7, ["C"] = 8, ["V"] = 9,
        ["B"] = 11, ["Q"] = 12, ["W"] = 13, ["E"] = 14, ["R"] = 15, ["Y"] = 16, ["T"] = 17, ["1"] = 18, ["2"] = 19,
        ["3"] = 20, ["4"] = 21, ["6"] = 22, ["5"] = 23, ["9"] = 25, ["7"] = 26, ["8"] = 28, ["0"] = 29, ["O"] = 31,
        ["U"] = 32, ["I"] = 34, ["P"] = 35, ["L"] = 37, ["J"] = 38, ["K"] = 40, ["N"] = 45, ["M"] = 46, ["Space"] = 49, ["Backslash"] = 42,
        ["F1"] = 122, ["F2"] = 120, ["F3"] = 99, ["F4"] = 118, ["F5"] = 96, ["F6"] = 97, ["F7"] = 98, ["F8"] = 100,
        ["F9"] = 101, ["F10"] = 109, ["F11"] = 103, ["F12"] = 111, ["F13"] = 105, ["F14"] = 107, ["F15"] = 113, ["F16"] = 106,
        ["F17"] = 64, ["F18"] = 79, ["F19"] = 80, ["F20"] = 90,
    };

    public unsafe string? StartHotkey(Hotkey hk, Action onPressed)
    {
        if (!KeyCodes.TryGetValue(hk.Key, out var code)) return $"Unsupported hotkey key {hk.Key}";
        const uint cmdKey = 0x100, shiftKey = 0x200, optionKey = 0x800, controlKey = 0x1000;
        var mods = (hk.Super ? cmdKey : 0) | (hk.Shift ? shiftKey : 0) | (hk.Alt ? optionKey : 0) | (hk.Ctrl ? controlKey : 0);

        s_onHotkey = onPressed;
        var target = Carbon.GetApplicationEventTarget();
        // One handler for every hotkey registered after it: a second one would run the action twice per press.
        if (!_hotkeyHandlerInstalled)
        {
            var spec = new Carbon.EventTypeSpec { EventClass = 0x6B657962 /* 'keyb' */, EventKind = 5 /* kEventHotKeyPressed */ };
            var installed = Carbon.InstallEventHandler(target, (nint)(delegate* unmanaged<nint, nint, nint, int>)&OnHotkey, 1, &spec, 0, 0);
            if (installed != 0) return $"Could not install hotkey handler ({installed})";
            _hotkeyHandlerInstalled = true;
        }
        var err = Carbon.RegisterEventHotKey(code, mods, new Carbon.EventHotKeyID { Signature = 0x62777174, Id = 1 }, target, 0, out _hotkeyRef);
        if (err == 0) return null;
        _hotkeyRef = 0;
        return $"{hk} could not be registered ({err}).";
    }

    public void StopHotkey()
    {
        if (_hotkeyRef != 0) Carbon.UnregisterEventHotKey(_hotkeyRef);
        _hotkeyRef = 0;
    }

    [UnmanagedCallersOnly]
    private static int OnHotkey(nint nextHandler, nint ev, nint userData)
    {
        try
        {
            s_onHotkey?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write($"hotkey: {Log.Shape(ex)}");
        }
        return 0;
    }

    public ForeignWindow? CaptureForeground()
    {
        var workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel("sharedWorkspace"));
        var app = ObjC.Send(workspace, ObjC.Sel("frontmostApplication"));
        if (app == 0) return null;
        var pid = ObjC.SendInt(app, ObjC.Sel("processIdentifier"));
        if (pid == Environment.ProcessId) return null;

        ObjC.Send(app, ObjC.Sel("retain"));
        if (_lastTarget != 0) ObjC.Send(_lastTarget, ObjC.Sel("release"));
        _lastTarget = app;

        var name = ObjC.ToManaged(ObjC.Send(app, ObjC.Sel("localizedName"))) ?? "";
        var known = Browsers.IsBrowserBundle(ObjC.ToManaged(ObjC.Send(app, ObjC.Sel("bundleIdentifier"))));
        var address = MacBrowserAddress.Read(pid, known);
        // An app not on the list that shows a web page is treated as the browser it is.
        var browser = known || Browsers.IsWebAddress(address);
        return new ForeignWindow(app, Ax.FocusedWindowTitle(pid) ?? "", name, pid) { IsBrowser = browser, Address = browser ? address : null, KnownBrowser = known };
    }

    public TimeSpan? SystemIdleTime() =>
        TimeSpan.FromSeconds(Cg.CGEventSourceSecondsSinceLastEventType(Cg.CombinedSessionState, Cg.AnyInputEventType));

    public string? BrowserAddress(ForeignWindow browser) => MacBrowserAddress.Read(browser.Pid, browser.KnownBrowser);

    public Vault.IQuickUnlockProvider QuickUnlock { get; } = new MacTouchId(new NativeTouchId(), Path.Combine(Paths.CacheDir, "touch-id-key.dat"));

    public PixelPoint? AnchorPoint(ForeignWindow? target) => null;

    public void AttachWindow(Window window)
    {
        // Without these the bar drags the user to the Space it last opened on, and cannot appear over a full-screen app.
        const nint moveToActiveSpace = 1 << 1, fullScreenAuxiliary = 1 << 8;
        if (NsWindow(window) is var nsWindow and not 0)
            ObjC.Send(nsWindow, ObjC.Sel("setCollectionBehavior:"), moveToActiveSpace | fullScreenAuxiliary);
    }

    private static nint NsWindow(Window window)
    {
        if (window.TryGetPlatformHandle() is not { Handle: not 0 } handle) return 0;
        return handle.HandleDescriptor == "NSWindow" ? handle.Handle : ObjC.Send(handle.Handle, ObjC.Sel("window"));
    }

    public void ExcludeFromCapture(Window window, bool exclude)
    {
        const int sharingNone = 0, sharingReadOnly = 1;
        if (NsWindow(window) is var nsWindow and not 0) ObjC.Send(nsWindow, ObjC.Sel("setSharingType:"), exclude ? sharingNone : sharingReadOnly);
    }

    public void AfterShow()
    {
        var nsApp = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));
        ObjC.Send(nsApp, ObjC.Sel("unhideWithoutActivation"));
        if (ObjC.SendBool(nsApp, ObjC.Sel("respondsToSelector:"), ObjC.Sel("activate")))
            ObjC.Send(nsApp, ObjC.Sel("activate"));
        else
            ObjC.Send(nsApp, ObjC.Sel("activateIgnoringOtherApps:"), 1);
    }

    public void AfterStart(bool shown)
    {
        // Avalonia activates the app when it finishes launching, which would take focus at every login.
        if (!shown) HideApp();
    }

    // An accessory app keeps activation after its last window closes, so without this nothing has focus.
    public void AfterHide() => HideApp();

    private static void HideApp() => ObjC.Send(ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication")), ObjC.Sel("hide:"), 0);

    public string? AutoTypeUnavailableReason(ForeignWindow? target)
    {
        if (target is null) return "no previous app to fill";
        if (Ax.AXIsProcessTrusted() == 0)
        {
            Ax.PromptForAccess();
            return "allow Vaultbar under System Settings › Privacy & Security › Accessibility";
        }
        return null;
    }

    public async Task<AutoTypeResult> AutoTypeAsync(ForeignWindow? target, IReadOnlyList<TypeStep> steps, Action hideWindow)
    {
        if (target is null) return AutoTypeResult.TargetNotFocused;
        const ulong modifierMask = 0x20000 | 0x40000 | 0x80000 | 0x100000;
        for (var i = 0; i < 100 && (Cg.CGEventSourceFlagsState(1) & modifierMask) != 0; i++)
            await Task.Delay(20);

        hideWindow();
        ObjC.Send(target.Handle, ObjC.Sel("activateWithOptions:"), 2);
        var workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel("sharedWorkspace"));
        var ok = false;
        for (var i = 0; i < 50 && !ok; i++)
        {
            await Task.Delay(20);
            var front = ObjC.Send(workspace, ObjC.Sel("frontmostApplication"));
            ok = front != 0 && ObjC.SendInt(front, ObjC.Sel("processIdentifier")) == target.Pid;
        }
        if (!ok) return AutoTypeResult.TargetNotFocused;
        await Task.Delay(80);

        // The window too, not only the app: another window of the same browser (a pop-up from another tab) taking focus
        // halfway must not get the rest of the password.
        var window = Ax.FocusedWindow(target.Pid);
        try
        {
            // NSRunningApplication returns its properties atomically, so the check is safe off the main thread.
            return await Task.Run(() => AutoTyper.Run(steps, new Cg.Keyboard(),
                () => ObjC.SendBool(target.Handle, ObjC.Sel("isActive")) && (window == 0 || Ax.IsFocusedWindow(target.Pid, window))));
        }
        finally
        {
            if (window != 0) Ax.CFRelease(window);
        }
    }

    internal static readonly string[] ConcealedMarkers = ["org.nspasteboard.ConcealedType", "org.nspasteboard.TransientType"];

    public Task<object?> SetClipboardAsync(string text)
    {
        var pb = Pasteboard();
        // Current host only keeps the copy off Universal Clipboard; the nspasteboard.org markers keep it out of clipboard history apps.
        const nint currentHostOnly = 1;
        ObjC.SendLong(pb, ObjC.Sel("prepareForNewContentsWithOptions:"), currentHostOnly);
        ObjC.Send(pb, ObjC.Sel("setString:forType:"), ObjC.NSString(text), ObjC.NSString("public.utf8-plain-text"));
        foreach (var marker in ConcealedMarkers)
            ObjC.Send(pb, ObjC.Sel("setString:forType:"), ObjC.NSString(""), ObjC.NSString(marker));
        return Task.FromResult<object?>(ObjC.SendLong(pb, ObjC.Sel("changeCount")));
    }

    public Task ClearClipboardAsync(object token)
    {
        var pb = Pasteboard();
        if (token is long count && ObjC.SendLong(pb, ObjC.Sel("changeCount")) == count)
            ObjC.SendLong(pb, ObjC.Sel("clearContents"));
        return Task.CompletedTask;
    }

    private nint Pasteboard() => pasteboardName is null
        ? ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("generalPasteboard"))
        : ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("pasteboardWithName:"), ObjC.NSString(pasteboardName));

    public void OpenUrl(Vault.WebAddress address)
    {
        var psi = new ProcessStartInfo("open") { UseShellExecute = false };
        psi.ArgumentList.Add(address.Value);
        Process.Start(psi)?.Dispose();
    }

    public bool OpenVaultAccessSettings(string? storePath)
    {
        OpenSystemSettings("com.apple.preference.security?" + (Vault.DesktopStore.IsAppContainer(storePath) ? "Privacy_FilesAndFolders" : "Privacy_AllFiles"));
        return true;
    }

    public bool AutoTypeNeedsPermission => Ax.AXIsProcessTrusted() == 0;

    public void OpenAutoTypePermissionSettings() => OpenSystemSettings("com.apple.preference.security?Privacy_Accessibility");

    public void OpenKeyboardShortcutSettings() => OpenSystemSettings("com.apple.Keyboard-Settings.extension");

    private static void OpenSystemSettings(string pane)
    {
        var psi = new ProcessStartInfo("open") { UseShellExecute = false };
        psi.ArgumentList.Add("x-apple.systempreferences:" + pane);
        Process.Start(psi)?.Dispose();
    }

    public unsafe void WatchSystemLock(Action onLock)
    {
        s_onLock = onLock;
        var cls = ObjC.objc_allocateClassPair(ObjC.Class("NSObject"), "VaultbarLockObserver", 0);
        var selector = ObjC.Sel("systemLocked:");
        ObjC.class_addMethod(cls, selector, (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnSystemLock, "v@:@");
        ObjC.objc_registerClassPair(cls);
        var observer = ObjC.Send(ObjC.Send(cls, ObjC.Sel("alloc")), ObjC.Sel("init"));

        // NSApplication suspends distributed notifications while inactive, which is nearly always for this app,
        // so a screen lock would otherwise only arrive the next time the bar opens.
        const nint deliverImmediately = 4;
        ObjC.Observe(ObjC.Send(ObjC.Class("NSDistributedNotificationCenter"), ObjC.Sel("defaultCenter")),
            ObjC.Sel("addObserver:selector:name:object:suspensionBehavior:"), observer, selector, ObjC.NSString(lockNotification), 0, deliverImmediately);

        var workspaceCenter = ObjC.Send(ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel("sharedWorkspace")), ObjC.Sel("notificationCenter"));
        foreach (var name in new[] { "NSWorkspaceWillSleepNotification", "NSWorkspaceSessionDidResignActiveNotification" })
            ObjC.Observe(workspaceCenter, ObjC.Sel("addObserver:selector:name:object:"), observer, selector, ObjC.NSString(name), 0);
    }

    [UnmanagedCallersOnly]
    private static void OnSystemLock(nint self, nint selector, nint notification)
    {
        try
        {
            s_onLock?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write($"system lock: {Log.Shape(ex)}");
        }
    }

    public void Dispose()
    {
        s_onLock = null;
        StopHotkey();
    }

    private static unsafe class Carbon
    {
        private const string Lib = "/System/Library/Frameworks/Carbon.framework/Carbon";

        [StructLayout(LayoutKind.Sequential)]
        public struct EventTypeSpec
        {
            public uint EventClass;
            public uint EventKind;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct EventHotKeyID
        {
            public uint Signature;
            public uint Id;
        }

        [DllImport(Lib)] public static extern nint GetApplicationEventTarget();
        [DllImport(Lib)] public static extern int InstallEventHandler(nint target, nint handler, uint numTypes, EventTypeSpec* list, nint userData, nint outRef);
        [DllImport(Lib)] public static extern int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyID id, nint target, uint options, out nint outRef);
        [DllImport(Lib)] public static extern int UnregisterEventHotKey(nint hotKey);
    }

    internal static class ObjC
    {
        private const string Lib = "/usr/lib/libobjc.A.dylib";

        [DllImport(Lib, EntryPoint = "objc_getClass")] public static extern nint Class([MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport(Lib, EntryPoint = "sel_registerName")] public static extern nint Sel([MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern nint Send(nint receiver, nint selector);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern nint Send(nint receiver, nint selector, nint arg);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern nint Send(nint receiver, nint selector, nint arg1, nint arg2);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern int SendInt(nint receiver, nint selector);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern long SendLong(nint receiver, nint selector);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern long SendLong(nint receiver, nint selector, nint arg);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern byte SendByte(nint receiver, nint selector);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern byte SendByte(nint receiver, nint selector, nint arg);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint SendUtf8(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);

        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Observe(nint center, nint selector, nint observer, nint action, nint name, nint obj);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Observe(nint center, nint selector, nint observer, nint action, nint name, nint obj, nint behavior);
        [DllImport(Lib)] public static extern nint objc_allocateClassPair(nint superclass, [MarshalAs(UnmanagedType.LPStr)] string name, nint extraBytes);
        [DllImport(Lib)] public static extern void objc_registerClassPair(nint cls);
        [DllImport(Lib)] public static extern byte class_addMethod(nint cls, nint selector, nint implementation, [MarshalAs(UnmanagedType.LPStr)] string types);

        public static bool SendBool(nint receiver, nint selector) => SendByte(receiver, selector) != 0;

        public static bool SendBool(nint receiver, nint selector, nint arg) => SendByte(receiver, selector, arg) != 0;

        public static nint NSString(string s) => SendUtf8(Class("NSString"), Sel("stringWithUTF8String:"), s);

        public static string? ToManaged(nint nsString) =>
            nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));
    }

    private static class Ax
    {
        private const string Lib = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
        private const string Cf = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        [DllImport(Lib)] public static extern byte AXIsProcessTrusted();
        [DllImport(Lib)] private static extern byte AXIsProcessTrustedWithOptions(nint options);
        [DllImport(Lib)] private static extern nint AXUIElementCreateApplication(int pid);
        [DllImport(Lib)] private static extern int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);
        [DllImport(Cf)] public static extern void CFRelease(nint obj);

        public static void PromptForAccess()
        {
            var yes = ObjC.Send(ObjC.Class("NSNumber"), ObjC.Sel("numberWithBool:"), 1);
            var options = ObjC.Send(ObjC.Class("NSDictionary"), ObjC.Sel("dictionaryWithObject:forKey:"), yes, ObjC.NSString("AXTrustedCheckOptionPrompt"));
            AXIsProcessTrustedWithOptions(options);
        }

        [DllImport(Cf)] private static extern byte CFEqual(nint a, nint b);

        // Kept, since the check runs before every keystroke on a thread without an autorelease pool.
        private static readonly nint FocusedWindowAttribute = ObjC.Send(ObjC.NSString("AXFocusedWindow"), ObjC.Sel("retain"));

        /// <returns>The app's focused window, retained, or 0.</returns>
        public static nint FocusedWindow(int pid)
        {
            if (AXIsProcessTrusted() == 0) return 0;
            var app = AXUIElementCreateApplication(pid);
            if (app == 0) return 0;
            try
            {
                return AXUIElementCopyAttributeValue(app, FocusedWindowAttribute, out var window) == 0 ? window : 0;
            }
            finally
            {
                CFRelease(app);
            }
        }

        public static bool IsFocusedWindow(int pid, nint window)
        {
            var now = FocusedWindow(pid);
            if (now == 0) return false;
            try
            {
                return CFEqual(now, window) != 0;
            }
            finally
            {
                CFRelease(now);
            }
        }

        public static string? FocusedWindowTitle(int pid)
        {
            if (AXIsProcessTrusted() == 0) return null;
            var app = AXUIElementCreateApplication(pid);
            if (app == 0) return null;
            try
            {
                if (AXUIElementCopyAttributeValue(app, ObjC.NSString("AXFocusedWindow"), out var window) != 0 || window == 0) return null;
                try
                {
                    if (AXUIElementCopyAttributeValue(window, ObjC.NSString("AXTitle"), out var title) != 0 || title == 0) return null;
                    try
                    {
                        return ObjC.ToManaged(title);
                    }
                    finally
                    {
                        CFRelease(title);
                    }
                }
                finally
                {
                    CFRelease(window);
                }
            }
            finally
            {
                CFRelease(app);
            }
        }
    }

    private static unsafe class Cg
    {
        private const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

        [DllImport(Lib)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort virtualKey, byte keyDown);
        [DllImport(Lib)] private static extern void CGEventKeyboardSetUnicodeString(nint ev, nuint length, char* text);
        [DllImport(Lib)] private static extern void CGEventSetFlags(nint ev, ulong flags);
        [DllImport(Lib)] private static extern void CGEventPost(uint tap, nint ev);
        [DllImport(Lib)] public static extern ulong CGEventSourceFlagsState(int stateId);
        [DllImport(Lib)] public static extern double CGEventSourceSecondsSinceLastEventType(int stateId, uint eventType);

        public const int CombinedSessionState = 0;
        public const uint AnyInputEventType = uint.MaxValue;

        public sealed class Keyboard : IKeyboard
        {
            private const ushort Tab = 48, Return = 36;

            public void Type(System.Text.Rune character)
            {
                Span<char> units = stackalloc char[2];
                var length = character.EncodeToUtf16(units);
                fixed (char* p = units)
                {
                    foreach (byte down in new byte[] { 1, 0 })
                    {
                        var ev = CGEventCreateKeyboardEvent(0, 0, down);
                        CGEventSetFlags(ev, 0);
                        CGEventKeyboardSetUnicodeString(ev, (nuint)length, p);
                        CGEventPost(0, ev);
                        Ax.CFRelease(ev);
                    }
                }
                Thread.Sleep(4);
            }

            public void Press(SpecialKey key)
            {
                foreach (byte down in new byte[] { 1, 0 })
                {
                    var ev = CGEventCreateKeyboardEvent(0, key == SpecialKey.Tab ? Tab : Return, down);
                    CGEventSetFlags(ev, 0);
                    CGEventPost(0, ev);
                    Ax.CFRelease(ev);
                }
                Thread.Sleep(4);
            }
        }
    }
}
