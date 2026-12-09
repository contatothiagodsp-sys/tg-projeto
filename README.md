<p align="center"><img src="docs/banner.png" alt="tHg Optimization" width="760"></p>

# tHg Optimization

**Desempenho mensurável, segurança amigável e diagnóstico de hardware em tempo real para PC Gamer.**
Desenvolvido para Windows 10/11 em duas camadas: interface **Avalonia 11 + Skia MVVM** (`asInvoker`, sem elevação desnecessária) e daemon residente + overlay Direct2D/DirectComposition nativo em **Rust** (`ThgAgent.exe`).

## ⬇️ Baixar
**[tHgOptimization-Setup.exe](https://github.com/contatothiagodsp-sys/tg-projeto/releases/latest/download/tHgOptimization-Setup.exe)** · sempre a versão mais recente (portátil e instalador com atualização automática em `Configurações`).

> O Windows pode exibir "O Windows protegeu o computador" por ausência de certificado comercial pago:
> clique em **Mais informações → Executar assim mesmo**.

> Compilar manualmente: veja **[INSTALAR.md](INSTALAR.md)** e abaixo em **Como compilar e testar**.
> Históricos de release em **[CHANGELOG.md](CHANGELOG.md)** e **[NOVIDADES.md](NOVIDADES.md)**.
> Baseado originalmente no [RESET EXPLODE](https://github.com/GustavoReset/ResetExplode) (GustavoReset, MIT).
> Avisos de copyright e licenças mantidos em **[LICENSE](LICENSE)**.

---

## Principais recursos (v3.0.0)

### 1. Arquitetura em 2 Processos (Avalonia 11 MVVM + Rust `ThgAgent.exe`)
- **UI sem elevação (`src/ThgOptimization.Avalonia/`):** Avalonia 11 + `CommunityToolkit.Mvvm` + `Microsoft.Extensions.DependencyInjection`, bindings compilados, carregamento preguiçoso das 7 áreas (`Dash`, `Games`, `Optimize`, `Hardware`, `Bench`, `Peripherals`, `Settings`) e temas reativos (`Escuro`, `Obsidian OLED`, `Claro`, `Sistema`) via `DynamicResource`.
- **Daemon & Overlay nativo em Rust (`agent-rs/`):** `ThgAgent.exe` leve (~0,35 MB), sem GC, com overlay click-through em Direct2D/DirectComposition, monitoramento de jogo em primeiro plano e comunicação via Named Pipe `\\.\pipe\tHgOptimization.Agent.v2` com `FirstPipeInstance`, SDDL DACL e validação de leitura.

### 2. Otimização Unificada: Ajustes Permanentes × Sessão GAME BOOST
- **Ajustes Permanentes do PC:** auditoria TURBO, ajustes reversíveis de Windows/energia/latência, limpeza e drivers/BIOS/XMP/Hz/ReBAR com backup transacional protegido em cofre `AES-256-GCM`.
- **Sessão de Jogo (`GAME BOOST`):** ativa ao abrir o jogo e desfaz 100% ao encerrar (EPP=0, `WlanBoost`, ProBalance, perfis de driver e EcoQoS em navegadores sem afetar Discord/Spotify ou softwares RGB/LCD pela lista unificada `ProcessPolicyDb`).
- **Biblioteca Unificada de Jogos (7 lojas):** autodetecção para Steam, Epic Games, GOG, Ubisoft Connect, EA App, Battle.net, Xbox/Game Pass e Riot Client + perfis individuais.

### 3. Hardware, Sensores, Fans & Discos NVMe S.M.A.R.T.
- **Sensores virtualizados (`HardwareViewModel` + `VirtualizingStackPanel`):** zero alocação redundante por frame e filtros instantâneos por tipo/pesquisa.
- **Controle de Ventoinhas (`FanEngine`):** cache único de 800 ms sem double-polling, GPU Core + Hotspot corrigidos, proteção térmica (95 °C CPU / 88 °C GPU), editor visual de curva em Skia (`FanCurveEditorControl`) e restauração de MB PWM Sync em Lian Li TL.
- **Armazenamento & GPU:** leitura direta NVMe S.M.A.R.T. Log Page `0x02` (`IOCTL_STORAGE_QUERY_PROPERTY`), além de inventário detalhado estilo GPU-Z (NVML, DXGI, spec DB para RTX Blackwell, Radeon RDNA, Strix Halo e Intel Arrow Lake).

### 4. Lab A/B PresentMon & Benchmarks
- **Laboratório A/B PresentMon:** estatística consistente (`Avg FPS`, `1% Low`, `P99`, `GPU Busy` e `Display Latency`) com mínimo de 5 execuções (`MinRuns = 5`), buffer de memória/SIMD seguro para processadores X3D (256 MB) e gráficos em Skia (`FrametimeChartControl`, `SessionTimelineControl`).
- **Diagnósticos complementares:** stress térmico com desligamento automático, disco (`FILE_FLAG_NO_BUFFERING`), latência DPC/ISR por ETW (`LatencyTest`) e rede.

### 5. Periféricos (RGB + LCD Studio) & DDU Cirúrgico
- **RGB & LCD Studio (`SkiaSharp`):** efeitos integrados via OpenRGB, Razer Chroma e periféricos suportados + envio de imagens/sensores para displays LCD USB.
- **SHIELD Gamer:** verificação prática de segurança e cofre criptografado `AES-256-GCM` sem bloat.
- **DDU Cirúrgico (`--ddu`):** remoção limpa de drivers NVIDIA/AMD/Intel em Modo de Segurança (renderização por software) preservando CUDA/Broadcast/PhysX/Nsight, monitores e DACs USB, com verificação de PIN do Windows Hello.

---

## Como compilar e testar

### Pré-requisitos
- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Rust toolchain (`cargo`)](https://rustup.rs/) para compilar o daemon `ThgAgent.exe`
- Driver [PawnIO](https://winget.run/pkg/namazso/PawnIO) (`winget install namazso.PawnIO`) para sensores de baixo nível em runtime

### Comandos
```powershell
# 1. Testar e compilar o daemon nativo em Rust
cargo test --manifest-path agent-rs/Cargo.toml
cargo build --release --manifest-path agent-rs/Cargo.toml

# 2. Compilar e rodar todos os testes (.NET Core + Avalonia Headless UI)
dotnet build tHgOptimization.sln -c Release -nologo
dotnet test tHgOptimization.sln -c Release -nologo --no-build

# 3. Publicar versão instalada auto-contida (inclui ThgAgent.exe)
dotnet publish src/ThgOptimization.Avalonia/ThgOptimization.Avalonia.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -o dist-app -nologo
```

Para gerar o executável único e o instalador local (com Inno Setup 6), utilize `publicar.bat` ou `GERAR-INSTALADOR.bat`. A versão única do projeto fica centralizada em [Directory.Build.props](Directory.Build.props).

## Licença

MIT — veja [LICENSE](LICENSE). Utiliza [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL 2.0), [TraceEvent](https://github.com/microsoft/perfview) (MIT), [Avalonia UI](https://avaloniaui.net/) (MIT) e [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT). Atribuição de hardware Lian Li USB baseada em [lian-li-linux](https://github.com/sgtaziz/lian-li-linux) (MIT).
