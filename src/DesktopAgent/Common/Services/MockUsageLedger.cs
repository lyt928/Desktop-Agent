using System;

namespace DesktopAgent.Common.Services;

public sealed class MockUsageLedger(string databasePath) : UsageLedger(databasePath, "mock");
