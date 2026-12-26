using System.Globalization;
using System.Runtime.InteropServices;
using Bwc.Core;
using Bwc.Registry;

namespace Bwc.Regedit.Dialogs;

/// <summary>The write half: applies a change on a worker thread, with progress, and reports what failed.</summary>
internal sealed unsafe partial class RegistryKeySecurityInformation
{
    // A change that takes longer than this shows a progress window.
    private const int ProgressDelayMilliseconds = 400;

    // The names of subkeys that fit in a message box. The others are counted.
    private const int MaxNamedSubkeys = 10;

    // user32.h values for the pump that runs while the write is on the worker thread. The PM_QS_* flags let everything
    // through but mouse and keyboard input.
    private const uint PmRemove = 0x0001;
    private const uint PmQsSendMessage = 0x0040 << 16;
    private const uint PmQsPaint = 0x0020 << 16;
    private const uint PmQsPostMessage = 0x0098 << 16;
    private const uint WmQuit = 0x0012;

    // user32.h message box flags and results.
    private const uint MbOk = 0x00000000;
    private const uint MbYesNo = 0x00000004;
    private const uint MbIconError = 0x00000010;
    private const uint MbIconQuestion = 0x00000020;
    private const uint MbIconInformation = 0x00000040;
    private const uint MbDefButton2 = 0x00000100;
    private const int IdYes = 6;

    public int SetSecurity(uint securityInformation, nint pSecurityDescriptor)
    {
        try
        {
            if (pSecurityDescriptor == 0)
            {
                return E_INVALIDARG;
            }

            // aclui passes its own SI_* bits in the same value. Only the SECURITY_INFORMATION bits go to the engine.
            var information = (RegistrySecurityInformation)(securityInformation & SecurityInformationMask);
            bool propagate = (securityInformation & SI_RESET_DACL_TREE) != 0;
            bool ownerRecurse = (securityInformation & SI_OWNER_RECURSE) != 0 &&
                (information & RegistrySecurityInformation.Owner) != 0;
            Log.Info(
                $"Registry permissions SetSecurity information=0x{(uint)information:X8} propagate={propagate} ownerRecurse={ownerRecurse}.");
            if (information == RegistrySecurityInformation.None && !propagate)
            {
                return S_OK;
            }

            if (Interlocked.Exchange(ref _writeInProgress, 1) != 0)
            {
                return E_PENDING;
            }

            try
            {
                nint owner = EditorWindow();
                if (propagate && !ConfirmReplaceSubkeys(owner))
                {
                    return S_FALSE;
                }

                byte[] descriptor = RegistrySecurityDescriptor.CopyFromNative(pSecurityDescriptor);
                return Apply(owner, information, descriptor, propagate, ownerRecurse) ? S_OK : S_FALSE;
            }
            finally
            {
                _ = Interlocked.Exchange(ref _writeInProgress, 0);
            }
        }
        catch (ArgumentException ex)
        {
            Log.Warn("Registry permissions rejected an argument: " + ex.Message);
            return E_INVALIDARG;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException)
        {
            Log.Exception("Registry permissions could not write the security descriptor.", ex);
            return E_FAIL;
        }
    }

    /// <summary>
    /// Applies the change to the key and its subkeys, and tells the user when that failed or was stopped. True when
    /// everything was applied.
    /// </summary>
    private bool Apply(
        nint owner,
        RegistrySecurityInformation information,
        byte[] descriptor,
        bool propagate,
        bool ownerRecurse)
    {
        RegistrySecurityApplyOptions options =
            (propagate ? RegistrySecurityApplyOptions.ReplaceSubkeyPermissions : RegistrySecurityApplyOptions.None) |
            (ownerRecurse ? RegistrySecurityApplyOptions.ReplaceSubkeyOwner : RegistrySecurityApplyOptions.None);
        bool ownerChange = (information & RegistrySecurityInformation.Owner) != 0;
        var progress = new SecurityProgress();
        SecurityWriteFailure failure;
        try
        {
            RunOnWorker(
                owner,
                progress,
                cancel => _writer.ApplyKeySecurity(_path, information, descriptor, options, progress, cancel));
            return true;
        }
        catch (OperationCanceledException)
        {
            Log.Info($"Registry permissions: the change was cancelled after {progress.KeysChanged} keys.");
            ShowMessage(
                owner,
                string.Format(CultureInfo.CurrentCulture, RegeditStrings.Get("SecurityApplyStopped"), progress.KeysChanged),
                MbOk | MbIconInformation);
            return false;
        }
        catch (RegistrySecurityWalkException walk)
        {
            failure = new SecurityWriteFailure(0, ownerChange, walk.Failures);
        }
        catch (RegistryOperationException ex)
        {
            failure = new SecurityWriteFailure(ex.Win32Error, ownerChange, []);
        }

        Log.Warn(
            $"Registry permissions could not save the change (Win32 error {failure.Win32Error}, " +
            $"{failure.Subkeys.Count} subkeys not changed).");
        ShowMessage(owner, FailureText(failure), MbOk | MbIconError);
        return false;
    }

    /// <summary>The classic text for the failure, and the subkeys it is about.</summary>
    private static string FailureText(SecurityWriteFailure failure)
    {
        string text = RegeditStrings.Get(RegistryPermissionsDialog.SaveMessageKey(failure));
        if (failure.Subkeys.Count == 0)
        {
            return text;
        }

        var lines = new List<string> { text.TrimEnd(), string.Empty, RegeditStrings.Get("SecurityApplyRefused") };
        lines.AddRange(failure.Subkeys.Take(MaxNamedSubkeys).Select(refused => refused.Path.ToDisplayString()));
        if (failure.Subkeys.Count > MaxNamedSubkeys)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                RegeditStrings.Get("SecurityApplyRefusedMore"),
                failure.Subkeys.Count - MaxNamedSubkeys));
        }

        return string.Join('\n', lines);
    }

    /// <summary>Asks the classic MSG-178 question before the entries of the subkeys are replaced. No is the default.</summary>
    private bool ConfirmReplaceSubkeys(nint owner)
    {
        string text = string.Format(
            CultureInfo.CurrentCulture,
            RegeditStrings.Get("MsgReplaceSubkeysConfirm"),
            _objectName);
        return ShowMessage(owner, text, MbYesNo | MbIconQuestion | MbDefButton2) == IdYes;
    }

    /// <summary>
    /// The aclui window that asked for the write, so that a message opens over it and not behind it. aclui calls on the
    /// UI thread and waits for the answer, so the messages are native boxes.
    /// </summary>
    private nint EditorWindow()
    {
        nint active = GetActiveWindow();
        return active != 0 ? active : GetLastActivePopup(_ownerHwnd);
    }

    private static int ShowMessage(nint owner, string text, uint type) =>
        MessageBoxW(owner, text, RegeditStrings.Get("MsgCaptionRegistryEditor"), type);

    /// <summary>
    /// Runs <paramref name="work"/> on a thread-pool thread. The UI thread keeps pumping window messages while it waits,
    /// so the security editor keeps repainting. Work that takes long gets a progress window, which can cancel it.
    /// Exceptions from <paramref name="work"/> are rethrown on this thread.
    /// </summary>
    private void RunOnWorker(nint owner, SecurityProgress progress, Action<CancellationToken> work)
    {
        using var cancel = new CancellationTokenSource();
        long started = Environment.TickCount64;
        Task task = Task.Run(() => work(cancel.Token));
        SecurityProgressDialog? window = null;
        bool windowTried = false;
        try
        {
            while (!task.IsCompleted)
            {
                if (!windowTried && Environment.TickCount64 - started >= ProgressDelayMilliseconds)
                {
                    windowTried = true;
                    window = SecurityProgressDialog.TryShow(owner, _objectName, cancel.Cancel);
                }

                window?.Update(progress.LastPath, progress.KeysChanged);
                PumpMessages(window);
                Thread.Sleep(10);
            }
        }
        finally
        {
            window?.Dispose();
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Without a progress window the input stays in the queue, because the security editor is still enabled and must not
    /// close or start another write under this call.
    /// </summary>
    private static void PumpMessages(SecurityProgressDialog? window)
    {
        uint flags = window is null ? PmRemove | PmQsSendMessage | PmQsPaint | PmQsPostMessage : PmRemove;
        while (PeekMessageW(out NativeMessage message, 0, 0, 0, flags) != 0)
        {
            if (message.message == WmQuit)
            {
                // Leave the quit request for the message loop that owns it, and stop pumping.
                PostQuitMessage((int)message.wParam);
                return;
            }

            if (window is not null && IsDialogMessageW(window.Handle, in message) != 0)
            {
                continue;
            }

            _ = TranslateMessage(in message);
            _ = DispatchMessageW(in message);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int PeekMessageW(out NativeMessage message, nint hWnd, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(in NativeMessage message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in NativeMessage message);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll")]
    private static partial int IsDialogMessageW(nint dialog, in NativeMessage message);

    [LibraryImport("user32.dll")]
    private static partial nint GetActiveWindow();

    [LibraryImport("user32.dll")]
    private static partial nint GetLastActivePopup(nint hWnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hWnd, string text, string caption, uint type);
}
