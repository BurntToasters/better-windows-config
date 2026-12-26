#if BWC_E2E
namespace Bwc.Scm.Fake;

/// <summary>
/// Lets a logon right grant reach the fake when the seed allows it for that service. The grant must still
/// pass the rules of the given policy for any other write, so the run id and the computer stay checked.
/// Only the constructor that opens the fake uses this policy, so no real account right can be changed.
/// </summary>
internal sealed class FakeScmWritePolicy(IScmWritePolicy inner, FakeScmBackend backend) : IScmWritePolicy
{
    public void DemandAllowed(ScmWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool seeded = request.Operation == ScmWriteOperation.GrantLogonRight
            && backend.HasSeededLogonRightGrant(request.ServiceName);
        inner.DemandAllowed(seeded ? request with { Operation = ScmWriteOperation.ChangeConfiguration } : request);
    }
}
#endif
