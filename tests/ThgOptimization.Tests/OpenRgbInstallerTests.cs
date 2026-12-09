namespace ThgOptimization.Tests;

/// <summary>De onde o OpenRGB (sem assinatura digital) pode ser baixado: só do repositório oficial no Codeberg.</summary>
public sealed class OpenRgbInstallerTests
{
    [Theory]
    [InlineData("https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip")]
    [InlineData("https://codeberg.org/attachments/7f1c2a9e-0000-4000-8000-000000000000")]
    public void Repositorio_oficial_e_anexos_do_codeberg_sao_aceitos(string url) =>
        Assert.True(OpenRgbInstaller.IsTrustedHost(url));

    [Theory]
    [InlineData("https://github.com/qualquer/OpenRGB/releases/download/v1/OpenRGB_Windows_64.zip")]
    [InlineData("https://gitlab.com/qualquer/OpenRGB/-/releases/OpenRGB_Windows_64.zip")]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/x")]
    [InlineData("https://codeberg.org/outra-pessoa/OpenRGB/releases/download/v1/OpenRGB_Windows_64.zip")]
    [InlineData("http://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/x.zip")]
    [InlineData("https://codeberg.org:8443/OpenRGB/OpenRGB/releases/download/release_1.1/x.zip")]
    [InlineData("https://user:pw@codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/x.zip")]
    [InlineData("https://codeberg.org.evil.example/OpenRGB/OpenRGB/releases/download/release_1.1/x.zip")]
    public void Qualquer_outra_origem_e_recusada(string url) =>
        Assert.False(OpenRgbInstaller.IsTrustedHost(url));
}
