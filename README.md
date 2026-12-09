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

## Principais recursos (v3.1.3)

Esta lista traz só o que a interface oferece hoje. O que já tem código no núcleo mas ainda não está ligado a um botão fica em **Em desenvolvimento**, mais abaixo.

### 1. Dois processos: interface Avalonia 11 + agente Rust (`ThgAgent.exe`)
- **Interface (`src/ThgOptimization.Avalonia/`):** Avalonia 11, 7 áreas (`Início`, `Jogos`, `Otimizar`, `Meu PC`, `Testes`, `Periféricos`, `Configurações`) carregadas sob demanda e temas `Escuro`, `Obsidian OLED`, `Claro` e `Igual ao Windows`.
- **Agente residente (`agent-rs/`):** `ThgAgent.exe` elevado pela tarefa agendada do instalador. Desenha o overlay click-through em Direct2D/DirectComposition, limpa a memória em espera e lê a saúde dos NVMe quando a interface roda sem administrador. Conversa só com o `tHgOptimization.exe` da mesma pasta, pelo pipe `\\.\pipe\tHgOptimization.Agent.v2` (somente leitura e escrita para o seu usuário, sem clientes remotos, identidade conferida nos dois lados).

### 2. Ajustes permanentes × sessão GAME BOOST
- **Ajustes permanentes:** auditoria TURBO e ajustes reversíveis de Windows, energia e latência, com cópia do valor de antes guardada no cofre `AES-256-GCM`.
- **GAME BOOST:** liga ao abrir o jogo e desfaz ao fechar (EPP, Wi-Fi sem varredura, ProBalance, perfis de driver e EcoQoS em navegadores, sem mexer em Discord, Spotify ou softwares de RGB/LCD).
- **Biblioteca de jogos:** Steam, Epic Games, GOG, Ubisoft Connect, EA App, Battle.net, Xbox/Game Pass, Riot Client e os jogos adicionados à mão.
- **Medição com PresentMon:** 30 s do jogo aberto, pelo botão em `Jogos` ou pelo atalho global dentro do jogo.
- **Aviso de piora:** depois de trocar o driver de vídeo ou a build do Windows, se o mesmo jogo passar a rodar pior (ou melhor), o tHg avisa com os números.
- **Central de Restauração (`Otimizar › Restaurar`):** mostra tudo o que o tHg mudou (ajustes do Windows, SHIELD, perfis NVIDIA, DNS, monitores, GAME BOOST, fans) e desfaz por grupo ou tudo de uma vez.

### 3. Meu PC: sensores, fans e discos
- **Sensores:** lista virtualizada com filtro por tipo e busca.
- **Fans:** curvas prontas ou personalizadas (arraste os pontos) nas saídas da placa-mãe e da controladora Lian Li UNI FAN TL, com teste de 10 s. Proteção sempre ativa: 100% sem leitura, com a CPU a 95 °C ou a GPU a 88 °C; ao fechar o tHg, tudo volta à BIOS.
- **Discos e bateria:** saúde dos NVMe (S.M.A.R.T., Log Page `0x02`) e inventário de GPU (NVML, DXGI).

### 4. Testes
- **Validador Antes × Depois:** mede CPU, jitter do agendador, banda e latência de RAM e resolução do timer, e compara as duas medições.
- **Também:** RAM (latência e banda), stress de CPU+RAM com corte térmico, disco do sistema e engasgos de drivers (DPC/ISR por ETW).

### 5. Periféricos, SHIELD e DDU
- **RGB via OpenRGB** e hub Lian Li; dispositivos USB fantasmas e portas COM.
- **LCD Studio:** imagem ou GIF, sensores, brilho e rotação por tela, com prévia e atualização contínua, para TURZX, Turing (serial) e Lian Li UNI FAN TL LCD.
- **SHIELD Gamer:** verificação prática de segurança.
- **DDU:** remove drivers NVIDIA/AMD/Intel/Realtek no Windows normal ou em Modo de Segurança, com backup dos pacotes e ponto de restauração. Se a proteção pedida falhar, nada é removido.

### 6. Atalhos e atualizações
- **Atalhos globais** (funcionam dentro do jogo e com o tHg na bandeja, configuráveis em `Configurações`): overlay `Ctrl+Shift+O`, GAME BOOST `Ctrl+Shift+F9`, limpar RAM `Ctrl+Shift+F8`, mostrar/esconder o tHg `Ctrl+Shift+F7` e medir o jogo `Ctrl+Shift+F10`. Dentro da janela, `Ctrl+1` a `Ctrl+7` trocam de área e `Ctrl+K` abre a busca.
- **Canal beta:** com "Receber versões de teste" ligado em `Configurações`, o app instala também a pre-release `beta` (publicada pelo branch `beta`). Quem não liga continua só na estável.

### Em desenvolvimento (ainda sem botão na interface)
- Laboratório A/B com PresentMon (5 ou mais execuções por lado).
- Razer Chroma, Corsair iCUE e overclock.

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
