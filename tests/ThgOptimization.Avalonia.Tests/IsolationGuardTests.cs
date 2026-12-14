using System.IO;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Avalonia.Tests;

public sealed class IsolationGuardTests
{
    [Fact]
    public void Pasta_real_de_configuracoes_permanece_intacta_na_suite_de_ui()
    {
        string real = TestIsolation.RealSettingsFolder;
        var current = TestIsolation.SnapshotEntries(real, out bool existed, out DateTime dirWrite);

        Assert.Equal(TestIsolation.RealFolderExistedAtStart, existed);
        if (existed)
        {
            Assert.Equal(TestIsolation.RealFolderLastWriteAtStart, dirWrite);
            Assert.Equal(TestIsolation.RealEntriesAtStart, current);
        }

        Assert.False(string.IsNullOrWhiteSpace(AppSettings.TestFolderOverride));
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(AppSettings.TestFolderOverride!), StringComparison.OrdinalIgnoreCase);
        Assert.True(CryptoVault.HasTestDefault);
        Assert.True(AgentIpc.OfflineForTests);
    }
}
