## tHg Optimization 3.2.1

**Correção na detecção da versão do driver de vídeo após trocar de placa ou atualizar (3.2.1)**
- **Verificação após atualizar o driver compara a placa certa:** o tHg agora ignora registros antigos de placas de vídeo que já foram removidas do PC e mantém a placa dedicada (NVIDIA ou Radeon RX) como referência mesmo quando há vídeo integrado Intel Arc.

## tHg Optimization 3.2.0

**Testes completos de GPU e CPU, diagnóstico de travamentos, overclock com travas, rede e modernização completa (3.2.0)**
- **Testes completos de volta (`Testes`):** stress separado de CPU, RAM e GPU (em processo isolado para proteger o app), validador de EXPO/XMP, teste por núcleo para ajuste de Curve Optimizer, benchmarks de CPU e GPU com histórico, comparação com PCs parecidos e cartão PNG para compartilhar.
- **Medir e comparar jogos (`Jogos`):** Performance Lab A/B com teste estatístico, gargalo ao vivo segundo a segundo com exportação em CSV, latência do clique à tela no PresentMon, tendência de 1% low com gráfico, relatório HTML de sessão e opção **Jogar…** por loja com perfil restaurado ao fechar.
- **Por que meu PC travou? e suporte (`Testes › Diagnóstico`):** cruza 30 dias de eventos de queda, telas azuis, WHEA, reinícios de driver e minidumps em português, acompanha variações após trocar o driver de vídeo e gera relatório do sistema e pacote de diagnóstico sem dados pessoais.
- **Overclock com travas e teste de VRAM (`Testes › Overclock`):** limite de energia e teto de clock para placas NVIDIA com confirmação em 20 s, 5 perfis com proteção após falha e verificador de estabilidade; teste dedicado de VRAM (validado em RX 9070 XT com 6,25 GB e 0 erros), guia de BIOS e ajuste experimental de clock de GPU travado por padrão.
- **Rede, TURBO, GPU e Razer (`Meu PC`, `Otimizar`, `Periféricos`):** medição de ping para datacenters de jogos, comparador e troca de DNS com retorno ao anterior, QoS de rede, ajuste de taxa de atualização/VRR/HDR e guias (X3D, HAGS, RAM, timer e BIOS) no TURBO, ficha técnica de placas de vídeo, aba Competitivo com perfis NVIDIA e suporte a Razer Chroma no RGB.
- **Dia a dia e bandeja:** alertas em segundo plano para temperatura alta e saúde de disco/bateria, assistente na primeira instalação, exportação/importação de preferências e menu completo no ícone da bandeja.
- **Interface modernizada e base nativa mais robusta:** migração para Avalonia 12 e SkiaSharp 3 com separação completa em modelos de tela, leitura de sistema e hardware sem depender do WMI para dados básicos, WMI centralizado com tempo limite, carregamento de GPU isolado fora da abertura e limite de cache gráfico do Skia para manter o consumo controlado mesmo com todas as novas funções.

## tHg Optimization 3.1.2

**Interface corrigida, sem cortes no fim das listas e visual uniforme (3.1.2)**
- **Listas sem corte embaixo:** o final dos cartões em Ajustes do Windows, Biblioteca, Meu PC, Testes, Periféricos e Configurações agora aparece inteiro ao rolar até o fim, com a barra de rolagem sempre visível quando a página passa da tela.
- **Botões e switches no estilo do app:** os interruptores dos ajustes seguem a cor do tema (e ficam verdes nos cartões aplicados) sem puxar a cor do Windows, e passar o mouse nas abas e filtros não apaga mais o destaque.
- **Textos, filtros e janelas ajustados:** filtros de sensores e inventário do sistema reorganizados para não esmagar a busca nem deixar espaços vazios, textos longos quebram linha em telas menores, diálogos longos têm rolagem própria e avisos (toasts) não são cortados pela barra de tarefas.

## tHg Optimization 3.1.1

**ThgAgent ligado por padrão (3.1.1)**
- **O agente sobe sozinho como administrador:** ao abrir o app, o tHg aciona a tarefa do instalador, sem janela de UAC. NVMe, limpeza de RAM e overlay do agente funcionam sem você clicar em nada.
- **Você vê o estado na hora:** em Configurações aparece se o agente está ativo e se está como administrador. O botão "Iniciar" só aparece quando ele está parado.

## tHg Optimization 3.1.0

**Mais seguro, mais honesto e sem travar a tela (3.1.0)**
- **Limpezas seguras:** o DDU e a limpeza do Windows apagam item por item sem seguir atalhos de pasta, e o DDU não remove nada se o backup ou o ponto de restauração que você pediu falharem.
- **Agente protegido:** o `ThgAgent.exe` só obedece ao tHg da mesma pasta, continua elevado depois que você fecha o app e atende várias chamadas ao mesmo tempo.
- **Restaurar volta ao que era:** mouse, energia USB e timer da plataforma voltam ao valor de antes (ou ao padrão do Windows), e as configurações ilegíveis são guardadas em vez de apagadas.
- **Tela fluida:** a busca em Otimizar e a ativação do GAME BOOST não travam mais a janela; a lista de sensores rola inteira.
- **Overlay do agente aparece de verdade** e cede lugar ao overlay do app quando não pode desenhar.
- **Sem promessa a mais:** controle de fans por curva, Lab A/B com PresentMon, Razer, Corsair e overclock estão marcados como "em desenvolvimento".

## tHg Optimization 3.0.1

**Blindagem de segurança após auditoria e pentest completo (3.0.1)**
- **Agente elevado Rust (`ThgAgent.exe`) endurecido:** mitigação anti-DLL hijacking na inicialização (`SetDllDirectoryW("")`, `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)`, `SetProcessMitigationPolicy`), `nvml.dll` restrita a `System32`, resolução segura de diretórios do sistema (`GetSystemDirectoryW`), correção de ciclo `CancelIoEx`/`GetOverlappedResult`, Named Pipe reutilizado com `PIPE_REJECT_REMOTE_CLIENTS` e SDDL mínima (`0x0012019b` sem fallback `IU`), prazo contra Slow-Loris e revogação automática de `SeProfileSingleProcessPrivilege` após uso.
- **Criptografia e integridade:** rejeição de flags desconhecidas e separadores inválidos em `CryptoVault`, proteção contra reparse points/symlinks em arquivos sensíveis (`CryptoVault`, `SecureFolder`, `DduCleaner`, `StartupManager`), bloqueio contra downgrade em texto claro (`allowLegacyPlaintext: false`) em `ddu-job.json` e sanitização ampliada de `LegacySettingsMigration`.
- **IPC, TOCTOU e carregamentos nativos:** resolução canônica via `GetFinalPathNameByHandleW` propagada em `VerifiedLaunch` (`AppUpdater`, `PresentMonTool`, `AmdChipset`, `DriverInstallers`, `CorsairSdk`), assinatura verificada em `ThgAgent.exe`, permissão reduzida a `ReadWrite` no Named Pipe C#, carregamento restrito a `System32` (`AmdAdlxBridge`, `NvDriverProfiles`, `Nvml`) e proteção contra fallback elevado indevido em `Unelevated`/`AppInstaller`/`WindowsTweaks`.
- **Protocolos, rede, parsers e instalador:** TLS 1.2/1.3 e bloqueio de downgrade HTTPS→HTTP em `ResilientHttp`, verificação SHA-256 antes da extração com proteção anti-Zip-Slip/Zip-Bomb no `OpenRgbInstaller`/`CorsairSdkInstaller`, validação estrita de fabricante (*fail-closed*) em `SilentDriverInstaller`, anti-SSRF no Razer Chroma e limites de protocolo no OpenRGB, proteção contra smart-quote injection no PowerShell 5.1, profundidade máxima em `Vdf.Parse`, neutralização de CSV/Markdown/SIDs em diagnósticos, e endurecimento de caminhos no instalador Inno Setup (`{sys}`, `runasoriginaluser`), scripts `.bat` e workflow CI/CD.

## tHg Optimization 3.0.0

**Avalonia 11 MVVM, Agente Nativo em Rust (`ThgAgent.exe`), Lab A/B em PresentMon e Segurança Shield Gamer (3.0.0)**
- **Separado em dois processos reais:** a interface gráfica (`tHgOptimization.exe` em Avalonia 11 + Skia MVVM) roda sem elevação de administrador (`asInvoker`), enquanto o residente em segundo plano e o overlay Direct2D/DirectComposition rodam no binário nativo em Rust `ThgAgent.exe` com Named Pipe autenticado por ACL (`\\.\pipe\tHgOptimization.Agent.v2`).
- **Mais FPS de verdade, sem gambiarras:** camadas unificadas entre **Ajustes Permanentes do PC** e **GAME BOOST** 100% reversível ao fechar o jogo (EPP=0, `WlanBoost`, ProBalance, perfis de driver e EcoQoS seletivo mantendo Discord/Spotify/RGB ilesos).
- **Lab A/B em PresentMon + Engine de Inteligência:** comparação real de Avg FPS, 1% Low, P99, GPU Busy e Display Latency com mínimo de 5 amostras e testes de memória/SIMD seguros para caches 3D V-Cache (256 MB).
- **Sensores, Fans, NVMe S.M.A.R.T., RGB/LCD e DDU evoluídos:** leitura direta NVMe Log Page `0x02`, editor visual de curva de fan em Skia, sincronia PWM no Lian Li TL, estúdio LCD totalmente em SkiaSharp, integração RGB com OpenRGB/Razer/Aula e modo cirúrgico `--ddu` com renderização por software no Modo de Segurança.
- **Código enxuto:** remoção do legado WPF, Maker/Arduino, dependências DirectX/D-Bus extras (`Vortice.*`, `Tmds.DBus.Protocol`) e `NistThreatGuardian`, substituído pelo **SHIELD Gamer** amigável com ganho real e cofre `AES-256-GCM`.

## tHg Optimization 2.5.1

**Interface visual renovada, barra superior Fluent, estado visual do GAME BOOST e DDU fácil de encontrar (2.5.1)**
- **Barra superior integrada e visual limpo:** botões de minimizar, maximizar e fechar redesenhados no estilo Fluent moderno, ícones na navegação lateral e remoção de textos internos técnicos da interface.
- **GAME BOOST visual no topo, Início e Jogos:** cartão em verde quando ligado, indicador fixo no cabeçalho (`GAME BOOST ATIVO / OFF`) e alternância clara entre `ATIVAR` e `DESLIGAR GAME BOOST`, com opções em switches modernos.
- **Ajustes do Windows organizados e sem excesso de texto:** grade em 2 colunas com switches, filtro padrão em `Recomendados` (com abas `Todos`, `Aplicados` e `Avançados`) e detalhes completos ao passar o mouse.
- **DDU (Limpeza de Drivers) em destaque:** aba própria em `Otimizar › DDU (Drivers)`, atalho em `Início`, botão em `Meu PC › Placa de vídeo` e busca no `Ctrl+K`.

## tHg Optimization 2.5

**Nova interface Avalonia 11 + Skia GPU, agente em 2 processos, criptografia ponta a ponta, motor nativo .NET 10 e atualização corrigida (2.5.0)**
- **Interface Avalonia 11 + Skia GPU (`AvaloniaApp`):** nova UI moderna com bindings compilados, carregamento lazy nas 7 páginas, sparklines vetoriais sem alocações por frame, paleta rápida `Ctrl+K`, 4 temas em tempo real (incluindo Obsidian OLED) e overlay click-through em hardware.
- **Atualização automática destravada:** corrigido o ciclo vicioso de atualização da 2.2/2.3, com espera coordenada do app e do agente, log de instalação e instalador versionado na release.
- **Agente leve (`ThgAgent.exe`) e instalação sem auto-extração:** novo processo auxiliar headless (sem WPF) com IPC por Named Pipe protegido por ACL e instalação em pasta direta para abertura mais rápida (mantendo o pacote portátil em arquivo único).
- **Criptografia `AES-256-GCM` ponta a ponta:** cofre otimizado sem alocação em heap para AAD/HKDF, migração automática imediata de arquivos legados (`settings.json` e `intelligence.json`), proteção cifrada da fila da DDU (`ddu-job.json`) e verificação no SHIELD (`sec.thgvault`).
- **Abertura e diagnósticos muito mais rápidos:** leitura nativa Win32/Registro (SO, BIOS/placa-mãe, CPU, GPU e RAM), paralelização em `SystemInfoCollector`, TURBO (`GamerAudit`) e SHIELD (`SecurityAudit`), `FrozenSet`, `[GeneratedRegex]` e remoção de subprocessos extras na abertura.

## tHg Optimization 2.4

**GAME BOOST, gargalo medido de verdade e interface mais simples (2.4.0)**
- **GAME BOOST: um clique liga tudo.** O novo botão liga de uma vez todos os ajustes do Windows que valem sem reiniciar (energia, Game DVR, Modo de Jogo, USB/PCIe/NVMe acordados, VRR em janela, mouse sem aceleração e outros) e, quando o jogo abre, prioridade e núcleos do jogo, programas de fundo, notificações, Wi-Fi e monitor em Hz máximo. **Desligar o Boost ou fechar o tHg devolve o Windows ao que era**; se o app cair, a próxima abertura desfaz. Quer deixar ligado? Marque "Manter ligado ao fechar e reabrir o tHg".
- **tHg em modo leve durante o jogo:** com o jogo aberto, a janela vai para a bandeja e o painel e a vigia de drivers param até o jogo fechar. Overlay, telas LCD, fans e RGB continuam.
- **Notebook com duas GPUs:** com o Boost ligado, os jogos da biblioteca abrem na placa dedicada.
- **Gargalo medido, não estimado (Jogos › Gargalo › MEDIR 30 s):** com o Intel PresentMon, o tHg mostra quanto de cada frame a GPU passou trabalhando, o FPS que chegou à tela, 1% low, latência e engasgos de animação. Funciona em DirectX, Vulkan e OpenGL. Na primeira medição o PresentMon oficial é baixado e conferido.
- **Aviso de piora depois de atualizar:** trocou o driver de vídeo ou o Windows e o jogo ficou mais pesado? Depois de duas partidas o tHg compara com as anteriores e avisa, com os números (e também avisa quando melhorou).
- **Menu mais simples:** 7 áreas em vez de 11 (Início, Jogos, Otimizar, Meu PC, Testes, Periféricos e Configurações). Tudo continua na busca `Ctrl+K`.
- **.NET 10:** o app passou para a versão atual e com suporte do .NET, e o arquivo ficou cerca de 12 MB menor.
- Atenção: quem deixava o Modo Jogo automático sempre ligado vai encontrá-lo desligado na primeira abertura. Para manter, ligue o GAME BOOST e marque "Manter ligado".

## tHg Optimization 2.3

**Modo Gamer 1-Clique, Validador Antes × Depois e Motor Win32 Nativo (2.3.0)**
- **Modo Gamer 1-Clique (Visão Geral, Modo Jogo e Bandeja):** com um único clique em **ATIVAR MODO GAMER**, o tHg aplica automaticamente todos os ajustes seguros do Windows recomendados para o seu PC (respeitando notebooks e Ryzen X3D de 2 CCDs), prepara perfis competitivos (CS2/Valorant), ativa Shader Cache NVIDIA ilimitado, detecta G-SYNC/VRR, habilita Wi-Fi Boost, ProBalance, EcoQoS, silencia notificações e limpa a memória em espera. Em Ajustes do Windows, o botão **ATIVAR RECOMENDADOS** também aplica tudo de uma vez.
- **Novo Validador Rápido (Antes × Depois em `Desempenho › Benchmark`):** mede em ~6 segundos resposta single-thread da CPU, jitter do agendador (p99), banda e latência de RAM (acelerado via AVX2 SIMD), RAM livre, timer do Windows e total de ajustes aplicados para comprovar ganhos reais no seu PC.
- **APIs Win32 nativas em vez de subprocessos:** `powrprof.dll` (planos e índices de energia), `advapi32.dll` (serviços), `wlanapi.dll` (pausa de varredura Wi-Fi em segundo plano durante jogos), `SeProfileSingleProcessPrivilege` na limpeza real de RAM, `SetIgnoreTimerResolution` (Windows 11 24H2) e I/O HID overlapped sem alocações.
- **Overlay, ETW FrameMonitor, Drivers GPU & Failsafe:** zero vazamentos de animação a 60 Hz, detecção de tela cheia exclusiva (`SHQueryUserNotificationState`), filtragem por `SwapChainAddress` e teste t de Welch, `Win32PrioritySeparation = 0x26`, proteções de ventoinhas/OC e hardening nativo (`DefaultDllImportSearchPaths(System32)`).

## tHg Optimization 2.2

**Segurança avançada, paridade total NVIDIA/AMD/Intel, Modo Fácil e mais fluidez (2.2.0)**
- **Segurança reforçada e Guardião NIST:** configurações e histórico criptografados localmente (`AES-256-GCM` + DPAPI), proteção contra DLL/PATH hijacking, verificação prévia de BitLocker no DDU e Guardião sob demanda no SHIELD para identificar processos suspeitos, conexões, alterações no `hosts` e drivers vulneráveis.
- **Suporte completo a placas antigas e recentes (NVIDIA, AMD e Intel):** leitura unificada de sensores e clocks/VRAM para GPUs AMD e Intel Arc no Painel e Overlay, banco ampliado de placas/notebooks, recomendações dedicadas para Adrenalin e Intel Arc, e detecção automática de conflitos de overlays, suites RGB/OEM e antivírus.
- **Experiência mais limpa e compatível:** Modo Fácil por padrão com Modo Avançado opcional em 1 clique, biblioteca de jogos ampliada com EA App e Battle.net, e descoberta automática de módulos Maker apenas quando há hardware conectado.
- **Mais leve e sem engasgos na interface:** Garbage Collector ajustado para menor uso de RAM em desktop, correções em vazamentos de registro/handles e carregamento assíncrono em DNS, Inicialização, Apps, USB e Discos.

## tHg Optimization 2.1

**Salto geral de inteligência, gráficos, overlay e UX (2.1.0)**
- **tHg Intelligence 2.1:** agora mede atividade real de disco (MB/s) e page faults/s durante a partida, reconhece engasgos típicos de compilação inicial de shaders sem alarme falso, calcula o **Índice de Saúde da Sessão (0–100)** e a eficiência **FPS/W**, e exporta um **relatório HTML visual offline** (sem dados identificáveis do PC).
- **Perfis de jogos mais completos:** ícones reais dos jogos na lista, gráfico de tendência multi-sessão (FPS médio, 1% low e referência) e detecção de mudança de regime que sobrevive ao fechamento do app.
- **Novas ações seguras do Modo Jogo:** timer de 0,5 ms, limpeza de memória em espera ao abrir e overlay em modo econômico automático quando a CPU está disputada — todas reversíveis e medidas.
- **Performance Lab e Histórico evoluídos:** o Lab agora traz intervalo de confiança de 95% por bootstrap e gráfico de barras P50/P95/P99/P99,9; o Histórico ganhou faixas extras (Carga, RAM/VRAM/Disco, Rede), zoom ao clicar nos piores frames e comparador lado a lado entre sessões.
- **Overlay 2.1:** novo formato em **barra horizontal compacta**, gráfico de frametime colorido por severidade, etiqueta colorida do limitador ao vivo e novas métricas (FPS/W, ping da sonda e I/O de disco).
- **Tema Obsidian (OLED) e Busca `Ctrl+K` turbinada:** novo tema escuro de baixo brilho, badges de impacto e compatibilidade anti-cheat nos ajustes, e busca global com jogos e comandos rápidos.

## tHg Optimization 2.0

**tHg Intelligence (2.0.0)**
- **Diagnóstico de cada sessão de jogo.** Ao fechar o jogo, o tHg diz o que limitou o desempenho (GPU, CPU, uma thread, memória, VRAM, temperatura, limite de potência, programas de fundo, rede, instabilidade) com as evidências e a confiança de cada conclusão. Quando os dados não bastam, ele diz que não foi possível concluir.
- **Recomendações explicadas.** Cada uma traz o problema, a proposta, o benefício possível (sem promessa), o risco, como desfazer e como o resultado é medido. Sem evidência de problema, nenhuma recomendação.
- **Medir depois de mudar.** Uma ação aplicada pelo Intelligence é comparada nas 3 sessões seguintes do mesmo jogo, nas mesmas condições. Melhora além da variação normal: fica. Piora ou nenhum ganho: é desfeita, e o histórico mostra por quê.
- **Aprendizado local.** O tHg guarda o comportamento habitual de cada jogo neste PC. Uma sessão anormal não muda a referência; trocar driver, resolução ou hardware começa uma referência nova.
- **Perfis de jogos** (Competitivo, Performance, Equilibrado, Silencioso, Personalizado) e uma página com o que foi aprendido de cada jogo.
- **Este PC:** o inventário do computador com o que dá para medir aqui e o que fica de fora. Campo sem leitura aparece como indisponível, nunca como zero.
- **Você escolhe o nível de automação:** só diagnóstico, recomendar (padrão) ou automático seguro, que aplica só as ações de baixo risco que você marcar.
- **Rede durante o jogo:** latência, variação e perda medidas a cada 5 s, em diagnóstico separado do FPS.
- O tHg mede o próprio consumo durante o jogo e reduz a própria coleta se passar do orçamento.
- Tudo roda neste PC: sem nuvem, sem chave de API, sem envio de dados. Dá para exportar, importar e apagar.

O Intelligence não altera clock, tensão nem limites de potência, não fecha programas, não mexe em DNS ou TCP/IP e não lê a memória dos jogos. As ações dele são opções do Modo Jogo, que valem só enquanto o jogo está aberto. Os limiares do diagnóstico ainda não foram calibrados em jogos reais: leia a confiança e as limitações de cada resultado.

## tHg Optimization 1.9

**Segurança e confiabilidade (1.9.0)**
- Jogos, launchers (Steam, Epic, Ubisoft), links e relatórios abrem sem herdar o administrador do tHg. Se não der para abrir assim, o tHg avisa em vez de abrir como administrador.
- Desfazer não perde mais o valor original: em OTIMIZA, TURBO, SHIELD, Competitivo e Limpeza, se algo não voltar, a tela diz o quê e dá para tentar de novo.
- Atualização: SHA-256 obrigatório, download limitado ao tamanho publicado e instalador travado da conferência até a execução. Num tHg assinado, só vale instalador assinado com a mesma chave.
- Instaladores de driver são conferidos e abertos sem intervalo entre as duas coisas.
- Relatório de falha: a página abre sem administrador e o texto do erro é copiado para você colar, sem seu nome de usuário, a pasta do perfil e o nome do PC.
- Mais estável: 30 ações que podiam fechar o app com um erro inesperado agora mostram um aviso, e a atualização da janela continua mesmo se uma leitura falhar.
- Instalador e executável menores (226,6 → 211,1 MB no executável): só os textos em português do .NET são incluídos.

## tHg Optimization 1.8



**Menos memória (1.8.1)**
- Com o app escondido, a memória livre do coletor volta para o Windows: 44 MB de memória privada a menos no mesmo teste, sem tirar da RAM nada que esteja em uso.

**Sensores, histórico e medição (1.8.0)**

- Sensores: favoritos com gráfico, filtros e grupos recolhíveis, com as unidades de rede e disco corrigidas.

- Histórico: frametime, temperaturas e clocks de cada sessão no mesmo gráfico, para ver o que aconteceu quando travou.

- TURBO mede antes e depois: Integridade de Memória, agendamento de GPU e timer de 0,5 ms por jogo, sempre com o resultado deste PC.

- Editor visual da curva de fan e overlay próprio por jogo.

- Configurações mostra o que o app está fazendo, mede o consumo e gera um pacote de diagnóstico.



## tHg Optimization 1.7

**Segurança e estabilidade (1.7.7)**
- Limpeza do Windows: pastas com atalho são ignoradas, em vez de apagar o que está do outro lado dele.
- Uma falha em limpeza, teste ou Telas LCD vira um aviso, sem fechar o app nem deixar botões travados.
- Reset de overclock diz separadamente o resultado de energia e de clock.
- Painel e prévia das Telas LCD mais leves.

**Segurança (1.7.6)**
- Pastas protegidas: se o Windows não confirmar a proteção, o tHg recusa a pasta em vez de usá-la aberta. Sem a pasta das configurações, ele avisa e fecha sem alterar nada.

**Hardware e drivers (1.7.5)**
- INSTALAR TUDO na página Driver: instala sem janelas os drivers novos de NVIDIA e AMD, só com a assinatura do fabricante.
- RECONECTAR nas Telas LCD: quando outro programa prende a porta, o tHg diz qual fechar e tenta de novo sem reiniciar.
- Cores RGB: GRB é o padrão em conectores endereçáveis e coolers. Se as cores saírem trocadas, use TESTAR CORES e corrija em Avançado.
- Hubs Lian Li UNI FAN por USB direto (experimental).
- Sensores sem leitura aparecem como Indisponível, e a aba avisa quando o driver PawnIO não está ativo.
- Página de iluminação: Controle Global primeiro, Integrações no fim.

**Versão (1.7.4)**
- A versão mostrada agora é o número real do app, em todos os lugares.

**Performance Lab (novo na 1.7.1)**
- Grave a mesma cena antes e depois de uma mudança, e o Lab diz se a diferença é real ou está dentro do ruído.
- Teste um ajuste de cada vez: mede, aplica, mede de novo e permite reverter.
- Gráfico das duas configurações, histórico e relatório em HTML.
- Ctrl+Shift+F10 inicia e para a captura de dentro do jogo.

**Segurança do overclock**
- Sem leitura válida e recente de temperatura e tensão, nada é aplicado.
- Energia e clock são conferidos depois de gravar, e voltam sozinhos se o driver não obedecer.
- Trocar de placa de vídeo pede o aceite do aviso de novo.

**Iluminação RGB**
- Conectores endereçáveis de ASUS, Gigabyte e ASRock usam GRB automaticamente. O botão TESTAR CORES confere com os olhos, e o modo Avançado corrige.

**Modo Jogo e fans**
- A prioridade do jogo volta ao que era no fim da sessão.
- Em CPUs X3D de dois CCDs, o jogo sempre prefere o CCD com V-Cache.
- Fans sem leitura de sensor voltam para a BIOS, em vez de ficar na última rotação.

**Uso do app**
- Ctrl+K rola até o ajuste e o destaca.
- Diagnóstico mudou para Desempenho · Engasgos.
- Páginas com listas longas abrem mais rápido.

## tHg Optimization 1.6

**Busca e organização**
- Ctrl+K agora acha cada ajuste pelo nome, com ou sem acento.
- Ajustes mostram APLICADO e a página conta quantos estão ligados.

**Iluminação RGB**
- Ordem das cores automática por fabricante em instalações novas. Quem atualizou continua como estava e pode ligar na página de RGB. A escolha manual fica em Avançado e sempre vence.

**Overclock**
- Análise do seu setup e aviso de risco e garantia antes do primeiro ajuste.
- O ajuste automático de CPU e o offset de GPU são experimentais e estão desligados nesta versão.

**Ajustes e diagnóstico**
- Dois ajustes opcionais e experimentais, fora do TURBO: interrupções e filas de mouse e teclado.
- SHIELD confere a lista de bloqueio de drivers vulneráveis e avisa sobre o WinRing0.
- TURBO informa se o PC está pronto para shaders pré-compilados.

**Desempenho**
- Menos memória com a janela escondida e menos trabalho em segundo plano. Veja o consumo em Configurações.

## tHg Optimization 1.5.2

**Iluminação RGB**
- OpenRGB: se a conexão cair (OpenRGB reiniciado ou nova detecção de aparelhos), o tHg reconecta sozinho e acha cada
  aparelho pelo nome. A mensagem de falha agora diz o motivo real.

**Ajustes mais seguros**
- A cópia dos valores originais vai para o disco antes de cada alteração, e o arquivo de configurações é gravado sem
  risco de ficar pela metade (com cópia .bak). "Restaurar originais" funciona mesmo depois de um travamento.
- O TURBO não aplica mais sozinho ajustes avançados (MPO, modo MSI de rede/USB, MMCSS, limite de rede multimídia).
- Desligar o ajuste do DiagTrack devolve o serviço como estava (desativado continua desativado).
- Valores do registro voltam com o tipo original.
- Core parking não é sugerido em CPUs Intel com núcleos P e E.
- Nagle: grava só o TcpAckFrequency (o TCPNoDelay é ignorado pelo Windows atual).

**Modo Jogo**
- Lê o caminho do jogo sem abrir a memória do processo (mais amigável com EAC e BattlEye).
- Sem afinidade rígida quando o Windows recusa os núcleos preferidos.
- O plano de energia de antes volta mesmo se o tHg fechar no meio do jogo.

## tHg Optimization 1.5.1

**Nova página Competitivo (Jogos → Competitivo)**
- Latência e frametimes: timer de 0,5 ms só enquanto o jogo roda (devolvido ao fechar), MPO e prioridade multimídia (MMCSS).
- Rede e input: Nagle desligado nas placas conectadas (TcpAckFrequency/TCPNoDelay), afinidade de interrupções da placa de
  vídeo e de rede num núcleo escolhido, e medidor da taxa de polling do mouse.
- Perfis por jogo: Valorant com prioridade Alta, CS2 sem otimizações de tela cheia e limpeza do cache de shaders,
  GTA V / FiveM na placa de vídeo dedicada com Modo de Jogo e HAGS, League of Legends sem Game DVR.
- Baixo nível: HPET/tick dinâmico (bcdedit), núcleo do Windows sempre na RAM e modo MSI da placa de vídeo.
- Cada ajuste explica o que faz e o impacto esperado, guarda o valor original e tem "Desfazer tudo".

## tHg Optimization 1.5.0

**Visual no padrão do Windows 11**
- Janela com cantos arredondados, sombra suave e borda fina na cor do tema; barra de título escura/clara nativa no Alt+Tab.
- Tema "Igual ao Windows" (novo padrão), Escuro ou Claro: no primeiro, o tHg troca sozinho quando você muda o tema do
  Windows. Quem tinha escolhido o claro continua no claro.
- Tipografia e espaçamentos padronizados (escala de tamanhos única e margens em múltiplos de 4).

**Nova área Configurações**
- Tema, iniciar com o Windows, fechar no X para a bandeja, procurar atualizações automaticamente e "Procurar agora",
  versão instalada, pasta de dados e "Relatar um problema" — antes parte disso só existia no menu da bandeja.

**Retorno visual e acessibilidade**
- Ações demoradas (analisar, limpar, baixar driver, benchmarks, DDU…) mostram um indicador girando no próprio botão.
- Avisos que só informavam viraram notificação no canto da tela em vez de janela.
- Todos os botões têm dica explicando o que fazem; botões só de ícone têm nome para leitor de tela; anel de foco azul
  ao navegar com Tab; setas ↑↓ percorrem o menu lateral.

**Mais leve e mais fluido**
- A leitura dos sensores saiu da thread da janela: janela, overlay e telas LCD não dão mais um "soquinho" a cada segundo.
  Leitura e comando das fans passam por uma trava única (o chip das fans nunca recebe duas conversas ao mesmo tempo).
- Modo Jogo: a preparação ao abrir o jogo (plano de energia, serviços) roda em segundo plano, sem travar a janela;
  em notebooks com Modern Standby vai direto ao modo "Melhor desempenho" e devolve o modo anterior ao fechar o jogo;
  o próprio tHg entra em modo de eficiência (EcoQoS) enquanto o jogo roda.
- Menu da bandeja abre na hora (o estado de "Iniciar com o Windows" é lido em segundo plano).

**Correções**
- Benchmarks de GPU, ray tracing e simulação: se a cena falhasse (driver de vídeo reiniciado), os sensores ficavam
  pausados até fechar o app. Agora tudo volta ao normal e o motivo aparece na tela.
- Mensagens de erro em português claro, dizendo o que fazer (acesso negado/antivírus, arquivo em uso, disco cheio, sem
  internet, site fora do ar, tempo esgotado, placa de vídeo parou de responder…), no lugar do texto técnico em inglês.

## tHg Optimization 1.4.0

**Nova aba Meu PC → Processador (só leituras reais)**
- Ficha lida do Windows: nome, soquete, núcleos físicos, threads, virtualização na BIOS, família/modelo/stepping e
  revisão do microcódigo (registro `CentralProcessor\0`), e caches L1 (dados e instruções), L2 e L3 com a quantidade e
  o tamanho de cada uma (GetLogicalProcessorInformationEx). A página Sistema também passou a mostrar L1 e o microcódigo.
- Ao vivo, pelos sensores: temperatura do pacote/Tctl e de cada CCD, consumo do pacote (W), Core VID, Vcore, carga total
  e, por núcleo, clock, temperatura (quando a CPU tem sensor por núcleo) e uso de cada thread. Sensor sem leitura aparece
  como "—"; nada é estimado.
- Plano de energia ativo, core parking como está no plano e quantos processadores lógicos estão estacionados agora
  (contador do Windows). Botões para o benchmark, o stress test e os ajustes de núcleos.

**Iluminação RGB: OpenRGB abre sozinho**
- Se ninguém responde na porta 6742, o tHg procura o OpenRGB.exe (Arquivos de Programas, `%LocalAppData%\Programs`,
  pasta do app, Downloads e Área de Trabalho), abre em modo servidor (`--server --server-port 6742`) sem administrador
  e espera ele terminar de detectar os aparelhos antes de montar a lista. Se o OpenRGB já estiver aberto sem o
  servidor, a página diz onde ligar.
- Aviso de conflito quando o SignalRGB ou o L-Connect 3 estão abertos (eles seguram os controladores USB HID), com o
  botão "Fechar SignalRGB para liberar os dispositivos", que fecha o programa e reconecta tudo.

**Telas LCD sempre ativas durante o jogo, sem engasgo de GC**
- A atualização contínua das fans Lian Li TL LCD e da TURZX 2,8" continua durante o jogo.
- O quadro é desenhado sempre no mesmo bitmap e convertido em buffers reaproveitados de cada tela (JPEG, BGRA, RGB565);
  os pacotes HID de 512 bytes e os buffers da porta serial também são reaproveitados. Antes, cada segundo alocava
  ~1 MB por tela no heap de objetos grandes.
- Falha temporária de envio (porta COM ocupada, USB reiniciando) não tira mais a tela da atualização contínua: ela
  reconecta na rodada seguinte (depois de 3 falhas seguidas, tenta a cada 5 s). Vale para TURZX, Turing por COM e TL LCD.

**Modo Jogo: EcoQoS nos programas de fundo**
- Enquanto o jogo roda, navegadores (Chrome, Edge, Firefox, Opera, Brave, Vivaldi), launchers (Steam, Epic, Battle.net,
  EA, Ubisoft, GOG) e o Discord entram no modo de eficiência do Windows (EcoQoS); quem abrir depois também entra. Ao
  fechar o jogo, todos voltam ao controle normal. Opção na página do Modo Jogo (ligada por padrão).
- O jogo fica explicitamente fora do EcoQoS (HighQoS) durante a sessão; a prioridade alta de disco continua.

**Segurança, estabilidade e nitidez**
- Interface nítida em monitores com escala de 125%, 150% ou 200% e ao arrastar entre monitores diferentes (DPI por monitor).
- Atualização do app: além do SHA-256 publicado pelo GitHub, a assinatura digital do instalador novo tem de ser do mesmo
  emissor do tHg instalado.
- O instalador de driver baixado é conferido de novo (SHA-256 e assinatura da NVIDIA/AMD) logo antes de abrir, inclusive
  no fim da DDU.
- Downloads de drivers, da atualização e do SDK da Corsair tentam de novo sozinhos em falhas passageiras de rede e
  param de insistir num servidor fora do ar.
- Conectar o Razer Chroma e o OpenRGB não trava mais a janela.
- Se o tHg fechar com erro, na abertura seguinte ele oferece abrir um relatório no GitHub já preenchido (você revisa
  antes de enviar; seu nome de usuário do Windows é removido).

## tHg Optimization 1.3.0

**Organização nova: tarefas em vez de 30 itens soltos**
- A barra lateral agora tem **9 áreas**: Início, Meu PC, Fans/telas/RGB, Jogos, Desempenho, Otimizar, Drivers e apps,
  Segurança e Avançado. As páginas de cada área viram **abas no topo** (ex.: Otimizar → TURBO · Ajustes e memória ·
  Limpeza · Inicialização). Cada área lembra a última aba aberta.
- **Busca de funções (Ctrl+K)**: digite "xmp", "fps", "ch340", "widgets", "turzx"… e vá direto para a página. Enter abre
  o primeiro resultado, Esc limpa.
- As notas do TURBO e do SHIELD aparecem nas áreas **Otimizar** e **Segurança**.
- **Início virou central de ações**: o cartão "O que resolver" junta as pendências mais graves do TURBO e do SHIELD,
  sensores da CPU sem leitura, erros de hardware (WHEA/driver de vídeo) dos últimos 7 dias e portas COM presas. Cada
  item abre a página onde se resolve; o botão principal vira "Resolver no TURBO" ou "Resolver no SHIELD". Sem pendências,
  mostra "Nada pendente".
- **Diagnóstico USB** saiu da página das telas e foi para **Avançado** (é ferramenta de diagnóstico, não de uso diário).

**Telas LCD: cada tela com o seu conteúdo**
- Cada tela reconhecida vira um **cartão** com nome, resolução e estado real (conectada, em espera, imagem aplicada às
  HH:MM, erro com o motivo).
- As fans **UNI FAN TL LCD** são identificadas pela posição que a própria fan informa (porta da controladora e posição
  na corrente): "Fan 1 · porta 2", "Fan 2 · porta 2"… O nome não muda se o Windows reordenar os aparelhos.
- Selecione a tela e configure **imagem/GIF, encaixe, sensores, brilho e rotação só dela**; a prévia usa a resolução
  dessa tela (400×400 nas TL, 480×480 redonda na TURZX).
- **Aplicar nesta tela** envia só para a escolhida; **Aplicar em todas** envia o conteúdo de cada uma para a própria tela.
  A atualização contínua também respeita o conteúdo de cada tela.
- A configuração de cada tela fica salva; na primeira vez, cada tela herda a imagem usada na versão anterior.
- Receptor do UNI FAN **SL Wireless** (1CBE:0005) é reconhecido e avisado como ainda não suportado para imagem (o
  protocolo é outro e não foi validado).

## tHg Optimization 1.2.2

- **Tela TURZX redonda 2,1"/2,8" (do cooler)**: envio de verdade pelo protocolo "revisão C" (o mesmo das Turing 5" e 8,8"
  novas). A tela fica "dormindo" como 1A86:CA21 e acorda como outra porta COM (1D6B:0121): o tHg acorda sozinha, se
  identifica com ela, ajusta o brilho e envia a imagem em 480×480 (BGRA), com opção de girar 0/90/180/270°.
  Funciona também na atualização contínua (sensores ao vivo).

## tHg Optimization 1.2.1

- **Configuração do AMD Software para qualquer Radeon**: o gerador não depende mais do formato de uma versão do driver.
  Ele procura as opções de jogo em todos os arquivos do instantâneo exportado (RX 5000, 6000, 7000, 9000 e versões antigas
  e novas do Adrenalin), mantém o tipo de cada valor e a marca UTF-8 dos arquivos, e explica o que fazer quando o
  instantâneo vem sem as opções de jogo ou foi compactado de novo em .rar.

## tHg Optimization 1.2.0

**Telas: envio de verdade**
- **Fans Lian Li UNI FAN TL LCD** (04FC:7393): imagem, GIF e sensores direto nas telas das fans, todas de uma vez, com brilho.
  Protocolo HID da própria Lian Li (o mesmo do L-Connect), com confirmação de cada pacote e tempo limite de 2 s.
- **Telas Turing / TURZX por porta COM** (3,5"/5" em 1A86:5722 e 1A86:7523): protocolo serial "revisão A" (RGB565).
  Na TURZX redonda CT21INCH (1A86:CA21) o mesmo protocolo fica como **teste**: o fabricante não documenta o dela.
- **Atualização contínua**: 1 quadro por segundo em segundo plano (sensores ao vivo), também com o tHg na bandeja.

**Fans**: as portas da **controladora Lian Li UNI FAN TL** (0416:7372) entram na página Fans, com as mesmas curvas e
histerese da placa-mãe (o L-Connect 3 precisa estar fechado). Ao fechar o tHg, as portas ficam em 60%.

**Modo Jogo**
- Disco do jogo com prioridade alta; programas de fundo rebaixados pelo ProBalance também perdem prioridade de disco e de memória.
- Opção de pausar o SysMain e o Windows Search durante o jogo (religados ao fechar, inclusive se o tHg fechar no meio).

**OTIMIZA**: opção de desligar o MPO (Multiplane Overlay), para quem tem tela piscando ou engasgos em janela sem borda.

**OC (NVIDIA)**: 5 perfis de energia/teto de clock, aplicar o perfil 1 ao abrir o tHg e proteção: se o PC travar logo depois de
um ajuste ou o driver de vídeo cair (TDR), o perfil não é reaplicado e o tHg avisa.

## tHg Optimization 1.1.0

**Fans** (HARDWARE) · nova
- Curvas Silencioso, Equilibrado, Turbo ou Personalizada em cada saída de fan da placa-mãe, pela temperatura da CPU, da GPU ou da mais quente.
- **Histerese**: temperatura suavizada, subida rápida e descida só depois de a temperatura cair alguns graus abaixo do último pico
  por alguns segundos (tudo ajustável). Picos de 1 s não fazem mais as fans acelerarem e pararem.
- Segurança: sem leitura de temperatura ou CPU acima de 90 °C, 100%; ao fechar o tHg, as fans voltam ao controle da BIOS.

**Telas LCD e USB** (HARDWARE) · nova
- Diagnóstico USB: lista tudo com VID/PID, interface, driver e porta COM e reconhece telas TURZX/Turing e mais de 50 produtos
  Lian Li (fans UNI FAN, coolers Galahad/HydroShift, controladoras, dongles). "Salvar relatório" gera o arquivo para identificar
  o modelo e o protocolo.
- Estúdio da tela: imagem ou GIF animado, recorte automático para a resolução exata (redonda 480×480, 400×400, 320×480,
  800×480, 480×1920), sensores por cima (temperatura e uso da CPU e GPU, hora) e **prévia ao vivo**. Exporta JPEG e RGB565.
  O envio direto para a tela depende do protocolo de cada modelo (ver relatório de QA).

**Modo Jogo**
- Pausar programas pesados durante o jogo (ex.: SignalRGB, L-Connect, Overwolf): ficam congelados e voltam ao fechar o jogo.
- Monitor na taxa máxima (Hz) quando o jogo abre.
- Notificações do Windows silenciadas durante o jogo.
- Não trata mais o cliente do LoL (e outros launchers) como o jogo; não enxuga a memória dos processos nem esvazia o cache na
  abertura do jogo; memória em espera só esvaziada com a RAM realmente cheia.

**Tela**: HDR liga/desliga em um clique; proteção OLED (barra de tarefas escondida, tela desligando após 5 min), com desfazer.

**OTIMIZA**: modo MSI também para placas de rede e controladoras USB (com desfazer).

**RGB**: cores enviadas numa thread própria de baixa prioridade (a janela e o jogo nunca esperam um dispositivo lento).

**Desempenho e segurança**
- Stress test e benchmark de RAM com memória fora do .NET: liberada na hora ao parar (antes ficava retida, até 17 GB).
- Medidor de FPS sem gerar lixo de memória a cada leitura.
- Configurações, downloads e a DLL do iCUE em pasta que só administradores alteram; valores restaurados validados antes de
  virar comando; assinatura do fabricante comparada por inteiro; atualização só com SHA-256; jogos abertos sem administrador.
  Detalhes em docs/RELATORIO-QA-SEGURANCA.md.

**AMD**: chipset AMD instalado/atualizado sozinho; configuração pronta para importar no AMD Software; guias alinhados.

**Correções**: plano de energia (Desempenho Máximo criado e reconhecido pelo GUID real), Widgets em Windows 11 recente,
menu da bandeja na área de ícones ocultos, erros de compilação no WPF.

## tHg Optimization 1.0

O RESET EXPLODE agora é o **tHg Optimization**: nova marca, novo ícone e três frentes, **desempenho, segurança e diagnóstico**.
As configurações de quem já usava o RESET EXPLODE são copiadas na primeira abertura (inclusive os valores originais dos ajustes do Windows).

**TURBO** · nota gamer de 0 a 100
- Hardware: monitor abaixo da taxa máxima (**corrige com um clique**), cabo na placa-mãe em vez da placa de vídeo, single channel, pouca RAM,
  placa de vídeo em x8/x4, Windows em HD, pouco espaço, notebook na bateria.
- BIOS: **XMP/EXPO desligado** (lê a velocidade da etiqueta pelo código do pente) e **Resizable BAR**, com guia para ASUS, MSI, Gigabyte e ASRock,
  aviso de CSM/MBR e botão **Reiniciar na BIOS**.
- Windows e rede: ajustes do OTIMIZA, driver de vídeo antigo, perfis do driver, Modo Jogo, paginação, inicialização, Wi-Fi e cabo em 100 Mbps.
- **Corrigir tudo** com ponto de restauração e **Desfazer tudo**.

**SHIELD** · nota de segurança (novo)
- Antivírus e assinaturas, proteção contra adulteração, bloqueio de apps indesejados (mineradores escondidos em cheats), SmartScreen.
- Firewall, UAC, Windows Update, Secure Boot e TPM 2.0 (exigidos por anti-cheats como Vanguard e Javelin), Integridade de Memória,
  proteção do LSA, criptografia do disco, pontos de restauração, AutoRun de pendrive.
- SMBv1, Área de Trabalho Remota, Assistência Remota (golpe do falso suporte), Wi-Fi aberto ou WEP, pastas compartilhadas, conta Convidado.
- Feito para gamers: procura cheats, cracks e "geradores" em Downloads (e verifica com o Defender) e programas iniciando da pasta Temp
  ou por PowerShell disfarçado, o caminho típico dos ladrões de conta de Steam e Discord.
- **Blindar** liga o que é seguro ligar sozinho; nada é desligado e tudo tem desfazer.

**Modo Jogo** (GAME) · novo
- Automático: quando um jogo da biblioteca vai para a tela, sobe a prioridade, limpa a memória em espera, ativa alto desempenho e, se você quiser,
  fecha apps de fundo e prende o jogo nos núcleos com 3D V-Cache (Ryzen X3D) ou nos núcleos P (Intel híbrido). Ao fechar o jogo, tudo volta.
- **Perfis pro no driver NVIDIA**, por jogo, gravados pela NVAPI oficial: baixa latência, desempenho máximo, filtragem em alto desempenho e
  V-Sync/G-SYNC com a trava de FPS certa para o seu monitor. Jogos instalados são detectados (Steam, Epic, GOG, Ubisoft e Riot).
  Para AMD, a receita completa do Adrenalin.
- **Antes e depois**: cada sessão grava FPS médio e 1% low; depois do TURBO, a página compara jogo a jogo.
- **Cache de shaders**: limpa os caches do DirectX, NVIDIA, AMD e Intel e avisa quando o driver de vídeo foi atualizado.

**OTIMIZA** · 8 ajustes novos (13 no total), com cuidado para Ryzen X3D de dois CCDs e notebooks.

**DDU** (FERRAMENTAS) · nova
- Remove por completo o driver de vídeo NVIDIA, AMD ou Intel, como o Display Driver Uninstaller: dispositivos, pacotes do Windows, serviços,
  pastas do painel e cache de shaders, com backup antes.
- Modo de Segurança automático: o app reinicia nele, limpa e volta ao Windows normal sozinho.
- Impede o Windows Update de instalar um driver por conta própria até você instalar o novo ("Liberar Windows Update" desfaz).

**Visual** · avisos no tema do app, cores de estado (verde, amarelo, vermelho) nas notas, itens e variações, menu sem repetir "tHg".

**Bandeja do sistema** · nova
- Fechar a janela deixa o tHg rodando ao lado do relógio: Modo Jogo, overlay, atalho e avisos continuam funcionando.
- Clique no ícone abre; botão direito: Overlay, Modo Jogo, "Fechar o X para a bandeja", "Iniciar com o Windows" e Sair.
- A dica do ícone mostra a temperatura da CPU e da GPU. Abrir o tHg de novo traz a janela da bandeja.

**Overlay** · atalho configurável: clique no atalho na página Overlay e pressione o novo (padrão Ctrl + Shift + O).

**Drivers e DDU**
- Placas reconhecidas pelo ID mesmo sem driver: RX 5000 a 9000, RX 500, Vega, RTX 20 a 50, GTX 10 e 16.
- O driver baixado fica guardado: depois da DDU, o tHg oferece "Instalar agora" ao abrir.
- Depois que o driver é instalado, o tHg apaga sozinho o instalador e as pastas extraídas (C:\AMD, C:\NVIDIA), que somam de 1 a 3 GB.
  Botão "Apagar instaladores" na DDU para fazer na hora.

**Mais FPS e menos engasgos**
- Plano **Desempenho Máximo** (Ultimate Performance) em desktops; Alto desempenho em notebooks.
- **Placa de vídeo em modo MSI** (interrupções por mensagem), como o MSI Utility.
- **VRR em janela**: G-SYNC / FreeSync em jogos DirectX 11 em janela ou sem bordas.
- **Windows Update sem enviar para outros PCs**: sem picos de upload que aumentam o ping.
- Modo Jogo: **timer em 0,5 ms** enquanto joga (como o TimerResolution) e **memória em espera esvaziada** quando falta RAM livre
  (como o ISLC), sem tirar memória do jogo. A limpeza de RAM ao abrir o jogo não mexe mais no próprio jogo.
- Perfis NVIDIA: **cache de shaders ilimitado** em cada jogo.

**Nova marca** · logo do robô tHg e o letreiro THG OPTIMIZATION no app, no ícone, na bandeja e no instalador.

**Teste de engasgos** (DESEMPENHO) · novo
- Mede por 60 s quanto tempo cada driver segura o processador (DPC e interrupções), como o LatencyMon, e aponta o culpado:
  rede, Wi-Fi, vídeo, áudio, USB, disco, BIOS ou anti-cheat, cada um com a correção mais comum.
- O resultado entra no TURBO.

**Medição de FPS profissional**
- Botão **Gravar 60 s** (também no menu da bandeja): conta regressiva, grava todos os frames do jogo em foco e mostra FPS médio,
  **1% low, 0,1% low**, P99 e **engasgos** (frames acima de 2,5× a mediana), comparando com a gravação anterior do mesmo jogo.
- Cada gravação vira um CSV em Documentos\tHgOptimization\Gravacoes; as sessões do Modo Jogo também exportam para CSV.
- As sessões do Modo Jogo passam a medir 0,1% low e engasgos de todos os frames, não só de amostras.

**Modo Jogo**
- **Prioridade do perfil do jogo** respeitada, **CPU Sets** (o jogo fica nos núcleos certos sem travar a afinidade) e
  **ProBalance**: programas de fundo que monopolizam a CPU durante o jogo descem de prioridade e voltam ao fechar (OBS, Discord,
  anti-cheats e o Steam nunca são tocados).
- **DLSS mais novo forçado** pelo driver NVIDIA (placas RTX) nos jogos com DLSS, como o "DLSS Override" do app da NVIDIA.

**Mais leve em segundo plano** · com a janela fechada ou minimizada, ou durante o jogo, só CPU, GPU e memória são lidos, e com metade
da frequência. O medidor de FPS só liga quando algo precisa dele (overlay, Modo Jogo, Gargalo ou gravação).

**Rede para jogos**
- Ping (com variação) até AWS São Paulo, Google, Cloudflare, EUA e Europa, pela conexão TCP que passa por firewalls.
- **Comparador de DNS** com consultas reais aos domínios de Steam, Riot, Epic, Discord e outros; troca o DNS do adaptador com
  um clique e **volta ao anterior** (automático ou fixo) quando quiser.

**Limpeza do Windows** (FERRAMENTAS) · nova, tudo com desfazer
- Desliga Copilot, **Recall**, Widgets e notícias, telemetria (e o serviço DiagTrack), anúncios e apps instalados sozinhos, ID de
  publicidade, resultados do Bing na busca do Iniciar, Edge rodando escondido e apps da Store em segundo plano.
- Limpa temporários do usuário e do Windows, relatórios de erro, cache de entrega de atualizações, cache de shaders e a lixeira,
  mostrando o tamanho de cada um antes.
- Remove apps que vieram de brinde (Notícias, Dicas, Solitaire, Clipchamp, Candy Crush, TikTok, Disney+…) só da sua conta,
  com **Reinstalar removidos**. Xbox, Game Bar, Loja, Fotos e Calculadora nunca aparecem.

**Ryzen X3D e AMD**
- TURBO confere o **driver de chipset da AMD** contra a versão mais nova do site da AMD e **instala ou atualiza sozinho**
  (baixa de drivers.amd.com, confere a assinatura da AMD, instala em silêncio e apaga o instalador) e, nos X3D de dois CCDs (7900X3D, 7950X3D, 9900X3D, 9950X3D),
  o **AMD 3D V-Cache Performance Optimizer** e o plano Equilibrado que ele exige (corrige com um clique).
- **Guia de BIOS para X3D**: EXPO 6000 CL30 com FCLK 2000 (1:1), Curve Optimizer passo a passo, PBO nos 9000X3D e o "X3D Turbo Mode".
- **Resizable BAR / Smart Access Memory** agora detectado também em placas AMD e Intel.
- Placas Radeon: **configuração pronta para importar no AMD Software**: o tHg lê o instantâneo exportado pelo Adrenalin e devolve
  uma cópia com Anti-Lag, filtragem em Desempenho, Chill/Boost/Enhanced Sync/Fluid Motion Frames desligados e sem anúncios, sem mexer
  em CPU, BIOS, telas ou perfis; avisa quais jogos têm perfil próprio que ignora o global.
- Placas Radeon: **guia do AMD Software (Adrenalin)** para jogos (Anti-Lag, Chill, Boost, Enhanced Sync, FreeSync com trava de FPS,
  SAM) e, nas RX 9000, o **FSR 4**.

**Notebooks** · TURBO avisa quando a tela passa pelo vídeo integrado e mostra como ligar o **MUX** (modo dedicado) no app da
ASUS, Lenovo, MSI, Acer, Dell/Alienware, HP e Gigabyte.

**Atualização automática** · o tHg procura versão nova no GitHub (a cada 12 horas), avisa e atualiza com um clique: baixa, confere o
SHA-256 publicado pelo GitHub, instala em silêncio e abre de novo, mantendo as configurações. Também pelo menu da bandeja ou clicando na
versão no canto do menu.

**Instalador**: `tHgOptimization-Setup.exe` com atalhos, desinstalador e opção de instalar o PawnIO.

## Histórico · v0.16 (ainda como RESET EXPLODE)

**Nova página · FERRAMENTAS › Inicialização**
- Lista os programas que abrem junto com o Windows: chaves Run do registro (usuário, todos os usuários, 32 e 64 bits)
  e pastas Inicializar, com descrição, fabricante e aviso quando o arquivo do programa não existe mais.
- Interruptor para ativar/desativar, igual ao Gerenciador de Tarefas: a entrada continua lá e pode ser religada.
- Botão **REMOVER** com confirmação; o programa continua instalado e tudo pode ser desfeito em **Restaurar removidos**.

**Nova página · FERRAMENTAS › Instalar apps**
- Os essenciais depois de formatar o PC: Steam, Google Chrome, Discord, Lightshot, 7-Zip, WinRAR e VLC.
- Instala pelo winget (instalador de pacotes da Microsoft que já vem no Windows): versão oficial mais recente,
  sem janelas, um app de cada vez, com o resultado de cada um na lista.
- Mostra o que já está instalado; se o winget ainda não existir (PC recém-formatado), um botão abre a Microsoft Store
  para atualizar o "Instalador de Aplicativo".

**Nova categoria · MAKER** (Arduino, ESP32 e conversores USB-serial)
- **Portas COM**: a limpeza de dispositivos fantasmas e de números COM presos saiu de Otimização e ganhou página própria.
- **Drivers seriais**: diagnóstico das placas com CH340/CH341, CP2102/CP210x, FTDI, Prolific PL2303 e Arduino
  (sem driver, código 10, código 43, FTDI falsificado travado em PID 0000), com a orientação de cada caso.
- **REINSTALAR** remove o dispositivo e faz o Windows detectar de novo com o melhor driver.
- Lista as versões de driver guardadas no Windows para cada chip, com **REMOVER** (backup antes): volta para uma versão
  anterior quando a nova não funciona com clones, ou desinstala de vez. **Restaurar removidos** desfaz.
- **Drivers incluídos no app**: CH340 4.0, CP210x 11.6, FTDI 2.12.36.20 e Arduino, oficiais e assinados, instalam sem internet
  (ideal logo depois de formatar), com a placa conectada ou não. Também abre a página oficial de cada fabricante.
- **Arduino IDE**: instalar/atualizar pelo winget, fechar programas que prendem a porta COM e limpar o cache de índices
  quando a IDE trava em "Downloading index".

**Novo benchmark · Ray tracing (GPU)**
- Teste em Direct3D 12 com DXR 1.1 que usa os núcleos de ray tracing (RTX 20+, Radeon RX 6000+, Intel Arc): 4 mil objetos,
  reflexos de reflexos, sombras suaves, oclusão de ambiente e iluminação indireta, com a cena refeita a cada frame.
- Feito para comparar com confiança: aquecimento sem medir, 3 passadas iguais, nota pela mediana e variação entre passadas
  (selo de "resultado confiável" abaixo de 3%); tempo de frame medido pelo relógio da própria GPU.
- Presets Normal, Alta e Extrema em 1080p, 1440p e 4K; histórico comparando só resultados do mesmo preset e resolução.
- Referência: RX 9070, Alta 1440p = 878 pts (87,8 FPS), variação 0,5%.

**Overlay personalizável**
- Na aba Overlay, escolha o que aparece: FPS, frametime, 1% low, gráfico; GPU (uso, temperatura, hotspot, clock do núcleo,
  clock da memória, consumo, tensão, ventoinha, limitador NVIDIA); VRAM (usada, %, temperatura); CPU (uso, núcleo mais
  ocupado, temperatura, clock médio, clock máximo, consumo); RAM (GB, %); nome do jogo e hora. Atalhos SÓ FPS, PADRÃO e TUDO.
- Cada componente vira uma linha só com os itens escolhidos; a escolha fica salva e vale na hora.

**GAME**
- Novo atalho em Extras: **-allow_third_party_software** (CS2), que libera captura de jogo do OBS, ReShade e overlays
  bloqueados pelo modo confiável; o aviso sobre o Fator de Confiança aparece ao passar o mouse.

**Abertura mais rápida**
- A janela aparece em ~0,5 s (antes ~4,6 s). Informações do sistema, sensores e placa de vídeo carregam em paralelo,
  em segundo plano, e cada página é preenchida quando a sua parte fica pronta.
- O aviso "sem sensor da CPU" não aparece mais por engano enquanto o hardware ainda está sendo detectado.

**Correção · Overlay de jogos**
- O overlay agora fica por cima de jogos em janela sem borda que também se marcam como "sempre no topo"
  (ex.: GTA V e Cyberpunk 2077), inclusive depois de Alt+Tab.
- Aparece no monitor onde o jogo está, não só no monitor principal.
