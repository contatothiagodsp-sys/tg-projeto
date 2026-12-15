<p align="center"><img src="docs/banner.png" alt="tHg Optimization" width="760"></p>

# tHg Optimization

**Desempenho mensurável, segurança amigável e diagnóstico de hardware em tempo real para PC Gamer.**
Desenvolvido para Windows 10/11 em duas camadas: interface **Avalonia 12 + Skia MVVM** (`asInvoker`, sem elevação desnecessária) e daemon residente + overlay Direct2D/DirectComposition nativo em **Rust** (`ThgAgent.exe`).

## ⬇️ Baixar
**[tHgOptimization-Setup.exe](https://github.com/contatothiagodsp-sys/tg-projeto/releases/latest/download/tHgOptimization-Setup.exe)** · sempre a versão mais recente (portátil e instalador com atualização automática em `Configurações`).

> O Windows pode exibir "O Windows protegeu o computador" por ausência de certificado comercial pago:
> clique em **Mais informações → Executar assim mesmo**.

> Compilar manualmente: veja **[INSTALAR.md](INSTALAR.md)** e abaixo em **Como compilar e testar**.
> Históricos de release em **[CHANGELOG.md](CHANGELOG.md)** e **[NOVIDADES.md](NOVIDADES.md)**.
> Baseado originalmente no [RESET EXPLODE](https://github.com/GustavoReset/ResetExplode) (GustavoReset, MIT).
> Avisos de copyright e licenças mantidos em **[LICENSE](LICENSE)**.

---

## Principais recursos (v3.3.0)

Esta lista traz só o que a interface oferece hoje. O que já tem código no núcleo mas ainda não está ligado a um botão fica em **Em desenvolvimento**, mais abaixo.

### 1. Dois processos: interface Avalonia 12 + agente Rust (`ThgAgent.exe`)
- **Interface (`src/ThgOptimization.Avalonia/`):** Avalonia 12, 7 áreas (`Início`, `Jogos`, `Otimizar`, `Meu PC`, `Testes`, `Periféricos`, `Configurações`) carregadas sob demanda e temas `Escuro`, `Obsidian OLED`, `Claro` e `Igual ao Windows`.
- **Agente residente (`agent-rs/`):** `ThgAgent.exe` elevado pela tarefa agendada do instalador. Desenha o overlay click-through em Direct2D/DirectComposition, limpa a memória em espera e lê a saúde dos NVMe quando a interface roda sem administrador. Conversa só com o `tHgOptimization.exe` da mesma pasta, pelo pipe `\\.\pipe\tHgOptimization.Agent.v2` (somente leitura e escrita para o seu usuário, sem clientes remotos, identidade conferida nos dois lados).

### 2. Otimizar e Proteger
- **TURBO:** auditoria com nota e filtro `Pendências primeiro` / `Ver tudo`, correções reversíveis de energia, BIOS, GPU, agendador e latência. Inclui monitores (taxa de atualização, VRR e HDR) e guias de processador X3D, HAGS, RAM, timer de 0,5 ms e BIOS. Os valores anteriores ficam guardados no cofre `AES-256-GCM`.
- **Ajustes do Windows:** filtros `Recomendados`, `Todos`, `Aplicados` e `Avançados`, busca por nome ou efeito, aplicar recomendados e restaurar originais.
- **DDU:** remove drivers NVIDIA, AMD, Intel (vídeo/todos) e áudio Realtek no Windows normal ou em Modo de Segurança, com ponto de restauração, backup dos pacotes, limpeza de caches de shaders e opção de bloquear o driver automático do Windows Update. Se a proteção pedida falhar, nada é removido.
- **SHIELD Gamer:** auditoria de anti-cheat, antivírus, exclusões do Defender, firewall, UAC e drivers.
- **Limpeza e Inicialização:** limpeza segura (temporários, caches de shaders e relatórios) e programas de inicialização com busca. Itens desativados entram no desfazer tudo da Central de Restauração.
- **Drivers & Apps:** lista apps essenciais para instalar pelo winget e drivers instalados, com busca.
- **Central de Restauração (`Otimizar › Restaurar`):** mostra tudo o que o tHg mudou (ajustes do Windows, SHIELD, perfis NVIDIA, DNS, monitores, GAME BOOST, fans e inicialização) e desfaz por grupo ou tudo de uma vez; pendências podem ser arquivadas.

### 3. Jogos: GAME BOOST, biblioteca e medições
- **GAME BOOST:** por padrão liga ao abrir o jogo e desfaz ao fechar (a opção `Manter GAME BOOST após fechar` preserva os ajustes ao encerrar o tHg). Opções na aba: plano de energia Alto Desempenho, limpar RAM ao abrir, ProBalance, EcoQoS em apps de fundo, taxa máxima do monitor, timer de 0,5 ms, silenciar notificações, modo leve, manter após fechar e overlay em barra compacta.
- **Biblioteca e iniciar jogo:** Steam, Epic Games, GOG, Ubisoft Connect, EA App, Battle.net, Xbox/Game Pass, Riot Client e jogos adicionados à mão. O botão `Jogar…` permite escolher modo de janela, resolução, taxa de atualização, argumentos por engine, placa de vídeo dedicada, sem otimização de tela cheia e plano de desempenho enquanto joga.
- **Medir e comparar:** gargalo ao vivo por segundo (GPU, CPU, núcleo mais ocupado, VRAM, RAM e temperaturas) com exportação em CSV; medição com PresentMon 2.6.1 por 30 s (GPU Busy, 1% low, engasgos e latência do clique à tela); Performance Lab A/B com capturas alternadas e relatório HTML.
- **Histórico inteligente:** linha do tempo das últimas sessões, tendência de 1% low por jogo, diagnósticos automáticos, recomendações e relatório HTML da última sessão.
- **Competitivo:** perfis competitivos do GAME BOOST (`Preparar agora` / `Desfazer tudo`) e perfis do driver NVIDIA por jogo (`Aplicar nos jogos encontrados` / `Desfazer`).

### 4. Meu PC: sensores, fans, sistema, GPU, discos e rede
- **Sensores:** lista virtualizada com filtro por tipo (temperatura, clock, uso, energia, ventoinha) e busca.
- **Fans:** curvas prontas (`Silencioso`, `Equilibrado`, `Turbo`) ou personalizadas (arraste os pontos, setas do teclado ou campos numéricos de temperatura e percentual) nas saídas da placa-mãe e da controladora Lian Li UNI FAN TL, com teste de 10 s. Proteção sempre ativa: 100% sem leitura, com a CPU a 95 °C ou a GPU a 88 °C; ao fechar o tHg, tudo volta à BIOS.
- **Sistema e placa de vídeo:** inventário do sistema (SMBIOS, Registro e Win32), adaptadores gráficos e drivers, atalho para o DDU e comparação com outra placa pelo nome.
- **Discos e energia:** saúde dos NVMe (S.M.A.R.T., Log Page `0x02`) e bateria.
- **Rede e latência:** teste de conexão, medição de servidores de jogos e DNS, troca de DNS com retorno ao anterior e prioridade dos jogos na rede (QoS).

### 5. Testes e Overclock
- **Stress:** CPU, RAM e GPU (esta em processo separado), com parada no primeiro erro, em erro de hardware (WHEA), queda do driver de vídeo, 95 °C na CPU ou 88 °C na GPU; validação de EXPO/XMP (só RAM, 30 min) e teste por núcleo.
- **Benchmarks:** render de CPU multi-core e single-core, CPU de jogo (simulação), cena de GPU em janela ou tela cheia, histórico e cartão para compartilhar.
- **Ferramentas:** validador Antes × Depois (CPU, jitter do agendador, banda e latência de RAM e resolução do timer), RAM (latência e banda com SIMD AVX2), disco do sistema e engasgos de drivers (DPC/ISR por ETW).
- **Diagnóstico:** `Por que meu PC travou?` (últimos 30 dias de eventos e minidumps), verificação e comparação depois de atualizar o driver de vídeo, relatório do sistema em HTML e pacote de diagnóstico em ZIP para o suporte.
- **Overclock:** limite de energia e teto de clock em placas NVIDIA (NVML, com confirmação para manter e volta automática), 5 perfis, opção de aplicar o perfil 1 ao abrir, verificador de estabilidade com reversão automática em falha, teste de VRAM, offset de clock experimental travado por padrão, erros de hardware recentes e guia do que dá para ajustar neste PC/BIOS.

### 6. Periféricos
- **RGB:** efeitos fixo, respiração, arco-íris e reativo à temperatura da CPU via OpenRGB, hub Lian Li e Razer Chroma (com o Razer Synapse aberto), com devolução do controle.
- **LCD Studio:** imagem ou GIF, sensores (CPU/GPU °C e %, relógio), brilho, rotação por tela, prévia e atualização contínua, para TURZX, Turing (serial) e Lian Li UNI FAN TL LCD.
- **USB e portas COM:** inventário com atualização automática por hotplug e limpeza de dispositivos fantasmas.

### 7. Configurações, atalhos, bandeja e atualizações
- **Configurações:** temas, fechar no X para a bandeja, atualização automática com verificação de assinatura e SHA-256, canal beta, alertas em segundo plano (temperatura alta e saúde de disco/bateria), exportar/importar preferências, status do cofre, agente e memória, compactar memória, autoteste (modo leitura e ida e volta) e registro técnico local.
- **Assistente da primeira abertura:** em instalação nova, pergunta sobre alertas, bandeja e se o usuário quer medir o PC antes de aplicar ajustes.
- **Atalhos globais** (funcionam dentro do jogo e com o tHg na bandeja, configuráveis em `Configurações › Atalhos`, com opção de restaurar padrão ou desligar): overlay `Ctrl+Shift+O`, GAME BOOST `Ctrl+Shift+F9`, limpar RAM `Ctrl+Shift+F8`, mostrar/esconder o tHg `Ctrl+Shift+F7` e medir o jogo `Ctrl+Shift+F10`. Dentro da janela, `Ctrl+1` a `Ctrl+7` trocam de área e `Ctrl+K` abre a busca.
- **Menu da bandeja:** abrir o tHg, overlay de FPS, GAME BOOST, limpar memória RAM, procurar atualização, medir jogo aberto, ir para as áreas, alternar alertas em segundo plano e sair.
- **Canal beta:** com "Receber versões de teste" ligado em `Configurações`, o app instala também a pre-release `beta` (publicada pelo branch `beta`). Quem não liga continua só na estável.

### Em desenvolvimento (ainda sem botão na interface)
- Corsair iCUE no RGB: a ponte existe no núcleo, mas a interface ainda não a procura nem oferece botão.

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
