using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Issue 42 release gate guards: the cycle-integration matrix
/// harness and the commercial release gate must stay in the tree
/// with every scenario and evidence tier named, so the gate cannot
/// silently shrink back to a claim. Execution evidence lives in
/// the harness run itself (tools/CycMx) and docs/SALE_READINESS.md.
/// </summary>
public sealed class CycMxT
{
    [Fact]
    public void CycleMatrixCoversEveryGateScenario()
    {
        var harness = Read("tools", "CycMx", "Program.cs");
        foreach (var scenario in new[]
        {
            "stock entry/exit create NO journal voucher",
            "purchase payable credit 500",
            "service line moves nothing",
            "sales return stock",
            "purchase return stock",
            "receipt cash debit 400",
            "payment cash 400-250",
            "POS cash 150+250 (cash, not receivable)",
            "offline POS queues nothing without sync endpoint",
            "transfer total unchanged",
            "manufacturing finished stock",
            "reversal creates a compensating document",
            "cheque receipt: receivable 325-125",
            "cheque bounce after clear reinstates receivable 200+125+5 fee",
            "inventory GL ties to stock value",
            "company B has no journal entries",
            "sync outbox dedupes by idempotency key",
            "trial starts active with 15 days",
            "migration re-run (upgrade) succeeds",
            "year close refused while periods open",
            "fiscal year closed",
            "CYCLE MATRIX:"
        })
            Assert.Contains(scenario, harness, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseGateSeparatesEvidenceTiersAndFailsClosed()
    {
        var gate = Read("docs", "SALE_READINESS.md");
        Assert.Contains("## Commercial release gate (issue 42)", gate, StringComparison.Ordinal);
        Assert.Contains("### Proven here (headless, this tree)", gate, StringComparison.Ordinal);
        Assert.Contains("### Proven by CI only", gate, StringComparison.Ordinal);
        Assert.Contains("### Owed: Man's Windows run", gate, StringComparison.Ordinal);
        Assert.Contains("### Owed: external / owner", gate, StringComparison.Ordinal);
        Assert.Contains("FAIL", gate, StringComparison.Ordinal);
        Assert.Contains("not sale-ready", gate, StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }
}
