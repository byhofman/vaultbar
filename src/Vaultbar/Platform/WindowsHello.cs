using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Vaultbar.Vault;

namespace Vaultbar.Platform;

[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsHello : IQuickUnlockProvider
{
    // Before #64 every account shared this key name, so any key under it could stand in for any account's.
    private const string LegacyKeyName = "vaultbar";
    private const string DialogClass = "Credential Dialog Xaml Host";

    private static readonly Guid IidKeyCredentialManagerStatics = new("6aac468b-0ef1-4ce0-8290-4106da6a63b5");
    private static readonly Guid IidCryptographicBufferStatics = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    private Task<bool>? _available;

    public string Name => "Windows Hello";

    public Task<bool> IsAvailableAsync() => _available ??= RunAsync(() =>
    {
        try
        {
            using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", IidKeyCredentialManagerStatics);
            nint op;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(manager, 6))(manager, &op));
            using var operation = new ComPtr(op);
            Wait(operation, foreground: false);
            byte supported;
            Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(operation, 8))(operation, &supported));
            return supported != 0;
        }
        catch (Exception ex)
        {
            Log.Write($"windows hello: {Log.Shape(ex)}");
            return false;
        }
    });

    /// <summary>One Windows Hello key per Bitwarden account (L4).</summary>
    internal static string KeyName(string account) =>
        "vaultbar-" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account)))[..16];

    public Task<(QuickUnlockStatus Status, byte[]? Signature)> SignAsync(string account, byte[] challenge, bool createKey) => RunAsync<(QuickUnlockStatus, byte[]?)>(() =>
    {
        try
        {
            using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", IidKeyCredentialManagerStatics);
            using var name = new HString(KeyName(account));
            nint op;
            ComPtr retrieval;
            if (createKey)
            {
                Delete(manager, LegacyKeyName);
                // FailIfExists, then open: an existing key is reused, never silently replaced by whoever asks first.
                Check(((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Slot(manager, 8))(manager, name, 1, &op));
                retrieval = Result(new ComPtr(op), foreground: true);
                if (RawStatus(retrieval) == CredentialAlreadyExists)
                {
                    retrieval.Dispose();
                    Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(manager, 9))(manager, name, &op));
                    retrieval = Result(new ComPtr(op), foreground: false);
                }
            }
            else
            {
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(manager, 9))(manager, name, &op));
                retrieval = Result(new ComPtr(op), foreground: false);
            }
            using var _ = retrieval;
            var status = Status(retrieval);
            if (status != QuickUnlockStatus.Success) return (status, null);

            nint cred;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(retrieval, 6))(retrieval, &cred));
            using var credential = new ComPtr(cred);
            using var buffers = Factory("Windows.Security.Cryptography.CryptographicBuffer", IidCryptographicBufferStatics);
            nint buf;
            fixed (byte* p = challenge)
                Check(((delegate* unmanaged[Stdcall]<nint, uint, byte*, nint*, int>)Slot(buffers, 9))(buffers, (uint)challenge.Length, p, &buf));
            using var input = new ComPtr(buf);

            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(credential, 9))(credential, input, &op));
            using var signed = Result(new ComPtr(op), foreground: true);
            status = Status(signed);
            if (status != QuickUnlockStatus.Success) return (status, null);

            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(signed, 6))(signed, &buf));
            using var output = new ComPtr(buf);
            uint length;
            byte* data;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, byte**, int>)Slot(buffers, 10))(buffers, output, &length, &data));
            try
            {
                return (QuickUnlockStatus.Success, new ReadOnlySpan<byte>(data, (int)length).ToArray());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(new Span<byte>(data, (int)length));
                Marshal.FreeCoTaskMem((nint)data);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"windows hello: {Log.Shape(ex)}");
            return (QuickUnlockStatus.Failed, null);
        }
    });

    public Task DeleteKeyAsync(string account) => RunAsync(() =>
    {
        try
        {
            using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", IidKeyCredentialManagerStatics);
            Delete(manager, KeyName(account));
        }
        catch (Exception ex)
        {
            Log.Write($"windows hello: {Log.Shape(ex)}");
        }
        return true;
    });

    private static void Delete(ComPtr manager, string keyName)
    {
        try
        {
            using var name = new HString(keyName);
            nint op;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(manager, 10))(manager, name, &op));
            using var action = new ComPtr(op);
            Wait(action, foreground: false);
        }
        catch (Exception ex)
        {
            // Usually no such key, which leaves nothing to delete.
            Log.Write($"windows hello delete: {Log.Shape(ex)}");
        }
    }

    private const int CredentialAlreadyExists = 5;

    private static int RawStatus(ComPtr result)
    {
        int status;
        Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(result, 7))(result, &status));
        return status;
    }

    private static QuickUnlockStatus Status(ComPtr result)
    {
        var status = RawStatus(result);
        return status switch
        {
            0 => QuickUnlockStatus.Success,
            2 => QuickUnlockStatus.Unavailable,
            3 or 4 => QuickUnlockStatus.Canceled,
            _ => QuickUnlockStatus.Failed,
        };
    }

    private static ComPtr Result(ComPtr operation, bool foreground)
    {
        using (operation)
        {
            Wait(operation, foreground);
            nint result;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(operation, 8))(operation, &result));
            return new ComPtr(result);
        }
    }

    private static void Wait(ComPtr operation, bool foreground)
    {
        var iid = IidAsyncInfo;
        Check(Marshal.QueryInterface(operation, in iid, out var raw));
        using var info = new ComPtr(raw);
        var raised = !foreground;
        var deadline = Environment.TickCount64 + 10 * 60 * 1000;
        List<nint>? lowered = null;
        try
        {
            while (true)
            {
                int status;
                Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 7))(info, &status));
                if (status == 1) return;
                if (status == 2) throw new OperationCanceledException();
                if (status == 3)
                {
                    int error;
                    Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 8))(info, &error));
                    Marshal.ThrowExceptionForHR(error);
                }
                if (Environment.TickCount64 > deadline) throw new TimeoutException();

                // The Hello dialog cannot be given an owner window from a desktop app and often opens behind ours. Only the
                // system's own credential UI is raised: any app can make a window with this class name to catch the PIN (L4).
                // The dialog is not topmost, so the bar leaves the topmost band while it is open.
                if (!raised && Native.FindWindowW(DialogClass, null) is var dialog and not 0 && IsSystemCredentialUi(dialog))
                {
                    lowered ??= LowerOwnTopmostWindows();
                    raised = Native.SetForegroundWindow(dialog) != 0;
                }
                Thread.Sleep(30);
            }
        }
        finally
        {
            if (lowered != null) RestoreTopmost(lowered);
        }
    }

    private const int GwlExStyle = -20;
    private const long WsExTopmost = 0x8;
    private const uint SwpNoSizeNoMoveNoActivate = 0x1 | 0x2 | 0x10;
    private static readonly nint HwndTopmost = -1, HwndNoTopmost = -2;

    private static List<nint> LowerOwnTopmostWindows()
    {
        var windows = new List<nint>();
        var handle = GCHandle.Alloc(windows);
        try
        {
            Native.EnumWindows(&CollectOwnTopmost, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        foreach (var window in windows)
            Native.SetWindowPos(window, HwndNoTopmost, 0, 0, 0, 0, SwpNoSizeNoMoveNoActivate);
        return windows;
    }

    private static void RestoreTopmost(List<nint> windows)
    {
        foreach (var window in windows)
            if (Native.IsWindow(window) != 0)
                Native.SetWindowPos(window, HwndTopmost, 0, 0, 0, 0, SwpNoSizeNoMoveNoActivate);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int CollectOwnTopmost(nint window, nint state)
    {
        Native.GetWindowThreadProcessId(window, out var pid);
        if (pid == (uint)Environment.ProcessId
            && Native.IsWindowVisible(window) != 0
            && (Native.GetWindowLongPtrW(window, GwlExStyle) & WsExTopmost) != 0)
            ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(window);
        return 1;
    }

    private static readonly string CredentialUiHost =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "CredentialUIBroker.exe");

    private static bool IsSystemCredentialUi(nint window)
    {
        Native.GetWindowThreadProcessId(window, out var pid);
        var process = Native.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, 0, pid);
        if (process == 0) return false;
        try
        {
            var buffer = stackalloc char[1024];
            var length = 1024u;
            return Native.QueryFullProcessImageNameW(process, 0, buffer, &length) != 0
                   && string.Equals(new string(buffer, 0, (int)length), CredentialUiHost, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Native.CloseHandle(process);
        }
    }

    private static ComPtr Factory(string className, Guid iid)
    {
        using var name = new HString(className);
        nint factory;
        Check(Native.RoGetActivationFactory(name, &iid, &factory));
        return new ComPtr(factory);
    }

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static Task<T> RunAsync<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var hr = Native.RoInitialize(1);
            try
            {
                tcs.SetResult(work());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
            finally
            {
                if (hr >= 0) Native.RoUninitialize();
            }
        })
        { IsBackground = true, Name = "vaultbar-hello" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    private readonly struct ComPtr(nint ptr) : IDisposable
    {
        private readonly nint _ptr = ptr;

        public static implicit operator nint(ComPtr p) => p._ptr;

        public void Dispose()
        {
            if (_ptr != 0) Marshal.Release(_ptr);
        }
    }

    private readonly struct HString : IDisposable
    {
        private readonly nint _handle;

        public HString(string value)
        {
            fixed (char* p = value)
            {
                nint handle;
                Check(Native.WindowsCreateString(p, (uint)value.Length, &handle));
                _handle = handle;
            }
        }

        public static implicit operator nint(HString s) => s._handle;

        public void Dispose() => Native.WindowsDeleteString(_handle);
    }

    private static class Native
    {
        [DllImport("combase.dll")] public static extern int RoInitialize(int type);
        [DllImport("combase.dll")] public static extern void RoUninitialize();
        [DllImport("combase.dll")] public static extern int RoGetActivationFactory(nint classId, Guid* iid, nint* factory);
        [DllImport("combase.dll")] public static extern int WindowsCreateString(char* source, uint length, nint* str);
        [DllImport("combase.dll")] public static extern int WindowsDeleteString(nint str);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowW(string className, string? windowName);
        [DllImport("user32.dll")] public static extern int SetForegroundWindow(nint hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern int EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> callback, nint state);
        [DllImport("user32.dll")] public static extern int IsWindow(nint hWnd);
        [DllImport("user32.dll")] public static extern int IsWindowVisible(nint hWnd);
        [DllImport("user32.dll")] public static extern nint GetWindowLongPtrW(nint hWnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
        [DllImport("kernel32.dll")] public static extern nint OpenProcess(uint access, int inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern int CloseHandle(nint handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int QueryFullProcessImageNameW(nint process, uint flags, char* name, uint* size);
    }
}
