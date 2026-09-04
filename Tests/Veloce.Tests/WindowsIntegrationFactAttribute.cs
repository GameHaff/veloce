using Xunit;

namespace Veloce.Tests;

// Existing 14 live tests remain excluded by default. Only an explicit invocation
// in a disposable Windows VM may opt in; never set this in developer/CI profiles.
public sealed class WindowsIntegrationFactAttribute : FactAttribute
{
    public const string OptInVariable = "VELOCE_WINDOWS_INTEGRATION";
    public const string Acknowledgement = "I_ACCEPT_DISPOSABLE_VM_MUTATIONS";

    public WindowsIntegrationFactAttribute(string existingSkipReason)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(OptInVariable), Acknowledgement,
                StringComparison.Ordinal))
            Skip = existingSkipReason;
    }
}
