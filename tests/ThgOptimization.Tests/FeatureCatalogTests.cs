using System.Text.RegularExpressions;

namespace ThgOptimization.Tests;

/// <summary>
/// Contrato de funções × telas. Na 2.5.0 o app trocou de interface e dezenas de funções sumiram da tela sem nenhum teste
/// quebrar, porque o Core continuou inteiro. Aqui cada função que o usuário usa aponta para a classe do Core que a faz:
/// se a interface Avalonia deixar de usar essa classe, a função saiu da tela, e o teste reprova.
///
/// "Pendentes" são funções com o Core pronto e sem tela (docs/PLANO-RESTAURACAO-E-MODERNIZACAO.md). Quando uma ganhar
/// tela, o teste pede para movê-la para "Na tela", e daí em diante ela também fica protegida.
/// </summary>
public class FeatureCatalogTests
{
    /// <summary>Função → classe do Core que a interface tem de usar.</summary>
    public static readonly (string Feature, string CoreType)[] OnScreen =
    {
        ("Testes · Validador antes × depois", "QuickSystemValidator"),
        ("Testes · RAM latência e banda", "MemoryBench"),
        ("Testes · Disco", "DiskBench"),
        ("Testes · Latência DPC/ISR", "LatencyTest"),
        ("Testes · Stress CPU e RAM", "StressTester"),
        ("Testes · Erros de hardware (WHEA) no stress", "HardwareErrorMonitor"),
        ("Testes · Stress de GPU e cena de jogo (processo separado)", "GpuWorkerClient"),
        ("Testes · Teste por núcleo", "PerCoreTest"),
        ("Testes · Relatório de throttling", "ThrottleAnalyzer"),
        ("Testes · Validar EXPO/XMP", "RamTuningGuide"),
        ("Benchmarks · Render de CPU", "BenchRenderer"),
        ("Benchmarks · CPU de jogo", "GameSimBench"),
        ("Benchmarks · Comparar com PCs iguais", "ReferenceBenchmarks"),
        ("Benchmarks · Histórico", "BenchHistory"),
        ("Benchmarks · Cartão para compartilhar", "ShareCard"),
        ("Jogos · Biblioteca", "GameLibrary"),
        ("Jogos · GAME BOOST", "GamerBoostOrchestrator"),
        ("Jogos · Modo Jogo automático", "GameModeEngine"),
        ("Jogos · Medição com PresentMon", "PresentMonTool"),
        ("Jogos · FPS e overlay", "FrameMonitor"),
        ("Jogos · Histórico inteligente", "IntelligenceService"),
        ("Jogos · Gargalo ao vivo e CSV", "BottleneckAnalyzer"),
        ("Jogos · Latência do clique à tela", "GameLab"),
        ("Jogos · Performance Lab A/B", "BenchLabFlow"),
        ("Jogos · Relatório do Lab A/B", "BenchmarkReport"),
        ("Jogos · Relatório HTML do Intelligence", "IntelligenceHtmlReport"),
        ("Jogos · Tendência por jogo", "GameTrend"),
        ("Jogos · Iniciar jogo e opções da Steam", "GameLauncher"),
        ("Testes · Por que meu PC travou?", "CrashDoctor"),
        ("Testes · Verificação depois de atualizar o driver", "DriverCheck"),
        ("Testes · Overclock de GPU com volta automática", "GpuOcTransaction"),
        ("Testes · Overclock: o que dá para ajustar neste PC", "OcSetupAdvisor"),
        ("Testes · Guia de overclock na BIOS", "OcBiosGuide"),
        ("Hardware · Rede: servidores de jogos, DNS e QoS", "NetExtra"),
        ("Hardware · Placa de vídeo: comparar com outra placa", "GpuSpecDb"),
        ("Otimizar · TURBO: monitores abaixo da taxa máxima", "DisplayTuner"),
        ("Otimizar · TURBO: VRR", "VrrDetector"),
        ("Otimizar · TURBO: guia X3D", "X3dGuardian"),
        ("Otimizar · TURBO: guia do HAGS", "HagsAdvisor"),
        ("Jogos · Competitivo: perfis do driver NVIDIA", "NvDriverProfiles"),
        ("Jogos · Competitivo: perfis do GAME BOOST", "CompetitiveProfiles"),
        ("Periféricos · RGB: Razer Chroma pelo Synapse", "RazerChromaBackend"),
        ("Testes · Relatório do sistema", "ReportBuilder"),
        ("Testes · Pacote de diagnóstico", "DiagnosticBundle"),
        ("Otimizar · TURBO", "GamerAudit"),
        ("Otimizar · SHIELD", "SecurityAudit"),
        ("Otimizar · Ajustes do Windows", "WindowsTweaks"),
        ("Otimizar · Limpeza", "WindowsCleanup"),
        ("Otimizar · Inicialização", "StartupManager"),
        ("Otimizar · Instalar apps", "AppInstaller"),
        ("Otimizar · Drivers", "DriverManager"),
        ("Otimizar · DDU", "DduCleaner"),
        ("Otimizar · Restaurar", "RecoveryCenter"),
        ("Otimizar · Limpar RAM em espera", "Optimizer"),
        ("Meu PC · Sensores", "SensorMonitor"),
        ("Meu PC · Sistema", "SystemInfoCollector"),
        ("Meu PC · Placa de vídeo", "GpuInfoCollector"),
        ("Meu PC · S.M.A.R.T.", "DiskHealth"),
        ("Meu PC · Bateria", "BatteryInfo"),
        ("Meu PC · Rede", "NetworkTest"),
        ("Meu PC · Fans", "FanControlEngine"),
        ("Periféricos · RGB", "RgbEngine"),
        ("Periféricos · LCD Studio", "LcdStudio"),
        ("Periféricos · USB", "UsbInventory"),
        ("Periféricos · Portas COM fantasmas", "UsbCleaner"),
        ("Configurações · Atualização", "AppUpdater"),
        ("Configurações · Atalhos globais", "GlobalHotkeys"),
        ("Configurações · Cofre", "CryptoVault"),
    };

    /// <summary>Core pronto, sem tela. Cada uma tem fase no plano de restauração.</summary>
    public static readonly (string Feature, string CoreType)[] Pending =
    {


    };

    private static readonly Lazy<string> UiSource = new(() =>
        string.Join("\n", Directory.EnumerateFiles(RepoText.AvaloniaRoot, "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".cs") || p.EndsWith(".axaml"))
                        && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText)));

    private static readonly Lazy<string> CoreSource = new(() =>
        string.Join("\n", Directory.EnumerateFiles(RepoText.CoreRoot, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText)));

    private static bool UiUses(string type) => Regex.IsMatch(UiSource.Value, $@"\b{type}\b");

    public static IEnumerable<object[]> OnScreenData => OnScreen.Select(f => new object[] { f.Feature, f.CoreType });

    [Theory]
    [MemberData(nameof(OnScreenData))]
    public void Funcao_continua_na_tela(string feature, string coreType)
    {
        Assert.True(UiUses(coreType), $"\"{feature}\" saiu da tela: a interface não usa mais {coreType}. Se foi de propósito, tire-a do catálogo e registre no plano.");
    }

    /// <summary>Um Fact que percorre a lista: com a lista vazia (tudo já tem tela), um Theory sem dados falharia.</summary>
    [Fact]
    public void Funcoes_pendentes_ainda_existem_no_core_e_estao_listadas_certo()
    {
        foreach (var (feature, coreType) in Pending)
        {
            Assert.Matches($@"(class|record|struct)\s+{coreType}\b", CoreSource.Value);
            Assert.False(UiUses(coreType), $"\"{feature}\" ganhou tela: mova {coreType} de Pending para OnScreen em FeatureCatalogTests.");
        }
    }

    [Fact]
    public void Catalogo_sem_repeticao()
    {
        var all = OnScreen.Concat(Pending).Select(f => f.CoreType).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }
}
