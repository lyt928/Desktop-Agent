using System;

namespace DesktopAgent.Common.Services;

public sealed class MockAiService : AiRequestService
{
    public MockAiService(MockUsageLedger ledger, IMockAiProvider provider,
        MockPolicy? policy = null, Func<DateTimeOffset>? clock = null) : base(ledger, provider, policy, clock) { }
}
