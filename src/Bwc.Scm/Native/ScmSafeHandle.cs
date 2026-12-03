using Microsoft.Win32.SafeHandles;

namespace Bwc.Scm.Native;

internal sealed class ScmSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private ScmSafeHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => ScmNativeMethods.CloseServiceHandle(handle);
}
