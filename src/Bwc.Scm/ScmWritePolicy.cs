namespace Bwc.Scm;

public interface IScmWritePolicy
{
    void DemandAllowed(ScmWriteRequest request);
}

public sealed class ShippingScmWritePolicy : IScmWritePolicy
{
    public void DemandAllowed(ScmWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
    }
}

public sealed class DenyAllScmWritePolicy : IScmWritePolicy
{
    private const int ErrorAccessDenied = 5;

    public void DemandAllowed(ScmWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw new ScmException(request.Operation.ToString(), ErrorAccessDenied);
    }
}
