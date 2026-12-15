# Changelog

Histórico completo das versões anteriores em [NOVIDADES.md](NOVIDADES.md).

## [3.3.0] - 2026-12-15
Onda E0 do plano 4.0: correções de confiabilidade, restauração e interface, mais autoteste. Publicada direto na versão estável.

### Novidades

- **Iniciar com o Windows (Configurações › Inicialização), desligado por padrão:** o usuário escolhe se o tHg abre com o Windows. Quando ligado, abre direto na bandeja. Sem administrador, pelo registro do próprio usuário. Instalações antigas que registravam a tarefa agendada "tHg Optimization" são migradas pelo instalador; desligar a opção remove a tarefa antiga e, se o Windows negar, mostra o comando para rodar como administrador. A opção também está no menu da bandeja e é perguntada na primeira abertura.
- **Iniciar o agente com o Windows:** liga ou desliga a tarefa "tHg Optimization Agent" (pede a permissão de administrador do Windows uma vez). Ligado por padrão, como antes.
- **Bandeja de volta:** o ícone da bandeja não aparecia na 3.2.x, e fechar a janela deixava o app rodando sem ícone. Agora o ícone é registrado de verdade, e, se a bandeja não estiver disponível, fechar minimiza a janela em vez de escondê-la. Menu da bandeja com "Sair e parar o agente".
- **Autoteste (Configurações › Autoteste e `tHgOptimization.exe --autoteste`):** confere, só lendo, se cada parte do app responde neste PC (sensores, GPU, agente, ajustes, plano de energia, biblioteca de jogos, PresentMon e o cofre das configurações) e gera um relatório em JSON e texto. O modo ida e volta aplica e desfaz ajustes seguros e confere a releitura.
- **"Desfazer tudo" inclui itens de inicialização:** programas de inicialização desativados pelo tHg voltam ao estado anterior, listados antes de confirmar; o que foi mudado fora do tHg é preservado.

### Restauração e segurança das alterações

- A Central de Restauração só apaga uma cópia quando a releitura confirma o valor original (Windows, SHIELD, NVIDIA, DNS, QoS, energia, mouse e monitores); falhas parciais ficam como pendências em vez de sumirem.
- Valores originais de energia, mouse e DNS são gravados antes de alterar o sistema; gravações concorrentes da configuração não se atropelam mais, e a leitura de um arquivo de configuração danificado não zera os originais.
- Ajustes com leitura indisponível não viram mais candidatos automáticos, e Ajustes, TURBO e GAME BOOST usam o mesmo critério de elegibilidade.
- O GAME BOOST mostra no resumo o que falhou e mantém as pendências na Central; uma alternância de Boost por vez entre botão, bandeja, atalho e Central.
- DDU: as confirmações acontecem antes de preparar o sistema, e uma falha no meio é compensada.
- Entradas permanentes passam por prévia de 15 s, e o modo OLED preserva o tempo exato e o plano de energia.

### Overclock, stress e testes

- Confirmação de overclock independente do ciclo da janela, com prazo armado antes de salvar e releitura na volta; sensor congelado é detectado.
- Testes de stress e de VRAM terminam de forma confiável (sem depender de trocar de página), não contam passada interrompida e liberam a sessão só depois de os workers pararem; a cena de GPU tem prazos e cancelamento.
- Performance Lab A/B recorta uma janela estável de 30 s; o 1% low usa um único percentil em todo o app.

### Overlay, GPU, fans e RGB

- Um único dono do atalho do overlay entre a interface e o agente; o overlay segue a janela em primeiro plano e a escala do monitor e usa a leitura mais recente.
- Seleção única e estável da GPU entre os motores; canais de fan desconectados ficam pendentes até reconectar; sessão RGB anterior é encerrada ao trocar de inventário.

### Interface

- Curva de fan operável pelo teclado e com campos numéricos; verde de texto com contraste 4,5:1; botões da janela com nome para leitores de tela.
- Busca nas listas de inicialização e drivers sem o corte em 40 itens; nome e descrição do ajuste de NVMe corrigidos.
- Fechar a janela durante o carregamento inicial cancela o que ainda estava em andamento; a auditoria tem prazo total e mostra "Auditoria incompleta" em vez de travar.
- O guia (LEIA-ME) e o instalador dizem o que volta e o que não volta ao desfazer (cache apagado, driver removido pelo DDU, app desinstalado).

### Abertura, atualização e consumo

- Consultas WMI de PCI saíram da abertura da janela; o catálogo de ajustes é publicado por troca atômica e invalidado na troca de hardware.
- Trocar o canal de atualização invalida a oferta anterior; a consulta é compartilhada e cancelada ao fechar.
- Consumo medido no CI sem GPU: memória e primeira pintura iguais às da 3.2.1 (cerca de 106 a 109 MB e 1,6 s).

### Robustez interna

- Endurecimento da pasta protegida, do instalador, do teste de disco e da comunicação com o agente.
- 121 blocos `catch` vazios revisados: 27 passaram a registrar no log e os demais ganharam a justificativa.
- Pacote: versões do Inno Setup e do CycloneDX fixadas, somas SHA-256 por canal, conferência do pacote portátil e do índice do ZIP; o build do agente roda o clippy.

### O que não foi testado em uso real

Tudo acima passou pelas suítes automáticas (2282 + 75 testes) e pelo CI, mas **não rodou num PC real**: bandeja e "Iniciar com o Windows" depois de reiniciar, a janela de permissão (UAC) do agente, a migração da tarefa antiga pelo instalador, overlay, fans, RGB, overclock e sensores com hardware de verdade, leitores de tela. O Autoteste (`--autoteste`) é o primeiro passo para conferir no seu PC.

## [3.2.1] - 2026-12-11

### Correções

- **Versão do driver de vídeo:** a detecção agora lê apenas adaptadores conectados (ignorando placas removidas que ficaram no Registro) e não deixa a integrada Intel Arc substituir uma placa dedicada NVIDIA ou Radeon RX.
- **Leitura de memória (interno):** `NativeSystemInfo` e `MemoryDiagnostics` passaram a usar `GlobalMemoryStatusEx` gerada pelo CsWin32 (metadados oficiais do Windows), removendo as declarações escritas à mão.

## [3.2.0] - 2026-12-11
Publicada direto na versão estável; validação em uso real pelo docs/roteiro-validacao-3.2.0.md.

### Modernização (Fase 5)

- **Avalonia 12.2.1** (era 11.2.5), com SkiaSharp 3 e o novo motor de texto HarfBuzz; injeção de dependência 10.0. A janela principal usa a nova decoração só com borda, e a janela maximizada deixa de ganhar 7 px fixos de margem (o Avalonia 12 corrigiu a borda). Telas LCD desenham o texto pela API nova do SkiaSharp. Testes de tela passaram para o xUnit 3.
- **Agente:** crate `windows` 0.62.2 (era 0.58). Antes de rodar qualquer comando, o agente elevado confere o formato de cada parte do pedido: nome do comando e dos argumentos só com letras, números e hífen, no máximo 16 argumentos, valores de até 256 caracteres e sem caracteres de controle.
- **CsWin32:** as declarações nativas passam a ser geradas dos metadados oficiais do Windows (`NativeMethods.txt`). Além do plano de energia, foram migrados infraestrutura (serviços, processos, assinatura e exclusão segura), janelas/monitor/shell/GAME BOOST (`GameIconCache`, `GameMode`, `DisplayExtras`, `DisplayTuner`, `WindowsCleanup`, `Optimizer`, `Unelevated`), dispositivos (HID, USB, discos, sensores e `NativeBuffer`) e Wi-Fi (`WlanBoost`), mantendo o Modern Standby lendo o campo `AoAc` da estrutura oficial. O teste em `NativeInteropTests` baixou o teto de declarações escritas à mão de 216 para 127.
- **JSON gerado na compilação (`ThgJsonContext`):** configurações, backups, sessões, Intelligence, DDU e linha do tempo passam a usar metadados gerados na compilação, com conversor que mantém `byte[]` nulo como nulo (antes um backup ausente do ComDB voltaria como backup vazio).
- **ViewModels em todas as páginas:** Otimizar inteiro (`TweaksViewModel`, `AuditViewModel` em TURBO e SHIELD, `MaintenanceViewModel`, `DduViewModel`, `RecoveryViewModel`), Jogos (`GamesViewModel`), Meu PC (`HardwareInfoViewModel` e filtros de sensores no `HardwareViewModel`), Configurações (`SettingsViewModel`) e Painel (`DashViewModel`), com cartões em `DataTemplate` e code-behind restrito a troca de abas, captura de atalho e controles de desenho.
- **Abertura mais leve:** a biblioteca dos testes de GPU (`ThgOptimization.Bench`) deixou de ser carregada pelo JIT em toda abertura do app.
- **WMI centralizado (`Infrastructure/Wmi.cs`) e dados básicos nativos:** todas as consultas WMI do Core agora passam por um único ponto com tempo limite padrão de 10 s, descarte imediato dos objetos COM e tratamento seguro de propriedades e falhas (sem derrubar o app; conferido por `WmiUsageTests`). Fabricante e modelo do PC, BIOS, placa-mãe, processador (nome, clock e núcleos/threads), memória física e tempo ligado passaram a vir de APIs nativas e Registro (conferido por `NativeSystemInfoTests`).
- **Consumo e abertura (Seção 8 medida no `medir.yml`):** `Program.cs` limita o cache de recursos do Skia a 12 MB em software (`SKGraphics.SetResourceCacheTotalByteLimit`) e 16 MB em GPU (`SkiaOptions.MaxGpuResourceSizeBytes`), e o retrato `[memória]` registra o uso real dos caches (`0.0/12.0 MB` de recursos e `0.1–0.2 MB` de fontes no CI sem GPU). Confirmado que `ThgOptimization.Bench` saiu da abertura (`84` montagens .NET contra `85` antes). Na medição final (run `48724771418`, sem GPU), a 3.2.0 ficou em `109 MB` de memória total (`+1 MB` sobre a 3.1.3 = `108 MB`, igual à `BASE` `94dc4b4` = `109 MB`), `1648 ms` de primeira pintura (vs `1641 ms` na `BASE` e `1445 ms` na 2.4.0) e `1273 ms` de janela (vs `1291 ms` na `BASE`); o cache de GPU do Skia e a primeira pintura com placa de vídeo dedicada ficam para medição no PC real.
- **Medição:** o `medir.yml` soma a memória do agente (ThgAgent.exe) à do app, mede também a 2.4.0 compilada do git como régua fixa e mostra cada versão contra as metas (80 MB parado, primeira pintura abaixo de 1,5 s). O app passa a registrar a primeira pintura, que o script procurava e nunca encontrava. Estudo de Native AOT em `docs/estudo-native-aot.md`.

### Testes completos de volta: stress de GPU, benchmarks e teste por núcleo

- **Stress de GPU de volta:** a carga de pelos da 2.4.0 (estilo FurMark), agora num processo separado. Se o driver de vídeo cair, só ele fecha, o app continua e o teste sai REPROVADO. Corte a 88 °C na GPU; sem leitura de temperatura, no máximo 5 min.
- **Tela de Stress nova:** CPU, RAM e GPU juntos ou separados, fração da RAM, duração, gráfico de temperatura, registro, resumo com veredito e relatório de throttling (térmico, limite de potência ou outro). O botão Validar EXPO/XMP roda só a RAM por 30 min.
- **Teste por núcleo:** carga conferida em um núcleo por vez, no boost máximo, e aponta qual núcleo errou (para ajustar o Curve Optimizer).
- **Benchmarks de volta:** render de CPU multi e single, CPU de jogo (simulação) e cena de jogo na GPU, com histórico, comparação com a nota anterior e a melhor, referência de PCs com a mesma peça e cartão PNG para compartilhar.

### Medir e diagnosticar (Fase 2)

- **Por que meu PC travou? (`Testes › Diagnóstico`):** lê 30 dias do registro do Windows (desligamento inesperado, tela azul, erros WHEA e quedas do driver de vídeo) e os minidumps, junta os eventos de cada queda e explica a causa provável em português, com o que fazer. Se um driver novo ou um ajuste automático veio pouco antes das quedas, o relatório aponta.
- **Depois de atualizar o driver de vídeo:** guarda uma medição de referência com a versão do driver. Quando a versão muda, avisa, mede de novo e compara, junto com o 1% low dos jogos antes e depois da troca.
- **Relatório do sistema (HTML) e pacote para o suporte (ZIP)** de volta, sem números de série e com nome de usuário e do PC trocados por marcadores.
- **Gargalo ao vivo (`Jogos › Medir e comparar`):** uma leitura por segundo do que segura o FPS (GPU, CPU ou um núcleo, memória de vídeo, RAM, temperatura), com a distribuição da sessão e exportação em CSV.
- **Latência do clique à tela** na medição de 30 s do PresentMon: usa os marcadores do jogo (Reflex) quando existem; sem eles, mostra a parte da CPU à tela e diz isso.
- **Performance Lab A/B de volta:** capturas de 30 s alternando A e B no mesmo jogo, teste estatístico (a diferença é real ou ruído?), histórico e relatório HTML.
- **Histórico inteligente:** tendência do 1% low por jogo (melhorando, piorando ou estável) com gráfico, recomendações de cada sessão e relatório HTML da última sessão analisada.
- **Iniciar jogo pela biblioteca (`Jogos › Biblioteca › Jogar…`):** perfil por jogo com modo de janela, resolução, taxa, argumentos, placa de vídeo dedicada, sem otimização de tela cheia e plano de desempenho, desfeito ao fechar o jogo. Na Steam, o app mostra a linha para colar nas Opções de inicialização, que só o próprio Steam grava com segurança.

### Ajustes e rede (Fase 4)

- **Rede (`Hardware › Rede & Latência`):** tempo até datacenters onde ficam servidores de jogos, comparação de servidores DNS com troca e volta ao DNS anterior, e prioridade dos jogos na rede (QoS DSCP 46).
- **Placa de vídeo:** linha de resumo (chip, arquitetura, processo, memória, fabricante da placa) e busca da ficha de outra placa pelo nome (shaders, ROPs, TMUs, clocks, TFLOPS, memória, consumo e recursos da arquitetura).
- **TURBO, além da auditoria:** monitores com a taxa em uso e a máxima, botão para subir à máxima com confirmação (sem resposta, volta), detecção de G-SYNC/FreeSync e liga/desliga do HDR. Guias de X3D, agendamento de GPU (HAGS), RAM dos seus pentes, timer de 0,5 ms por jogo e BIOS.
- **Jogos › Competitivo:** o que o GAME BOOST faz em CS2, Valorant, LoL e nos outros jogos, com "Preparar agora" e "Desfazer tudo"; perfis do driver NVIDIA para os jogos do catálogo instalados, com o estado de cada um e desfazer.
- **Razer Chroma:** "Procurar controladores" em Periféricos › RGB também encontra teclado, mouse, headset e afins da Razer, com o Synapse aberto e o Chroma Connect ativo.
- **Alertas em segundo plano:** com o app na bandeja, aviso quando a CPU passa de 100 °C ou a GPU de 90 °C por mais de um minuto (no máximo um a cada 30 min) e quando a saúde de um disco ou da bateria piora (conferida a cada 6 h). Liga e desliga em Configurações ou no menu da bandeja.
- **Backup das configurações:** exportar e importar as preferências (perfis de jogo, GAME BOOST, overlay, atalhos, tema) num arquivo JSON. Curvas de fan, perfis de overclock e os valores para desfazer ajustes ficam de fora, porque são deste PC.
- **Primeira abertura:** numa instalação nova, perguntas curtas sobre alertas e bandeja e o convite para medir antes de mudar. Quem atualiza não vê.
- **Menu da bandeja:** "Ir para" cada área do app, alertas liga/desliga, e a dica do ícone mostra as temperaturas e se o GAME BOOST está ligado.

### Overclock com travas (Fase 3)
Só o teste de VRAM rodou num PC real (RX 9070 XT, 6,25 GB, 0 erros); nada foi aplicado numa placa NVIDIA.

- **Nova aba `Testes › Overclock`:** limite de energia e teto de clock da placa NVIDIA (NVML oficial), aplicados como tudo ou nada: o que o driver não confirmar na leitura de volta é desfeito na hora. Aviso de risco na primeira vez em cada placa. Depois de aplicar, "Manter este ajuste?" por 20 s: sem resposta, volta ao anterior. Botão para voltar ao padrão de fábrica.
- **Perfis:** 5 posições, e o perfil 1 pode ser aplicado ao abrir o app. Se o PC travou ou o driver de vídeo caiu depois do último ajuste, ele não é aplicado e a opção desliga sozinha.
- **Verificador de estabilidade:** stress de CPU + RAM, GPU ou os três, de 5 a 30 min, com vigia de erros WHEA e quedas do driver. Se falhar com a GPU ajustada pelo tHg, o ajuste volta ao padrão na hora. Cada verificação fica no histórico com a descrição que você deu (ex.: "CO -20").
- **Teste da memória de vídeo (VRAM):** grava e confere até 70% da VRAM em passadas com padrões diferentes, num processo separado (uma queda do driver derruba só o teste). Um erro já reprova: é o jeito de validar overclock de memória da placa.
- **Offset de clock (NVIDIA e AMD) em beta:** travado por padrão. O botão "Ligar o beta do offset" libera só a GPU, depois do aviso de risco e de um aviso próprio, porque ainda não foi testado em placas reais. Com o beta ligado, cada offset fica valendo por 2 min até você confirmar, e erro de hardware, queda do driver ou temperatura no limite desfazem sozinhos. Desligar o beta desfaz o offset antes de travar de novo. O overclock de CPU continua travado.
- **Guia de overclock na BIOS** para a sua placa-mãe e CPU (EXPO/XMP, PBO, Curve Optimizer, Eco Mode; Intel com o aviso de microcódigo), erros de hardware dos últimos 7 dias e o que dá para ajustar neste PC. Overclock de CPU pelo app continua fora.

## [3.1.3] - 2026-12-09

### Atalhos de volta, fans e LCD funcionando, Central de Restauração
Ainda sem conferência em PC real: o roteiro está em [docs/roteiro-validacao-3.1.3.md](docs/roteiro-validacao-3.1.3.md).

- **Atalhos globais de volta (sumiram na troca para o Avalonia):** funcionam dentro do jogo e com o tHg na bandeja. Overlay `Ctrl+Shift+O`, GAME BOOST `Ctrl+Shift+F9`, limpar RAM `Ctrl+Shift+F8`, mostrar/esconder o tHg `Ctrl+Shift+F7` e, novo, medir o jogo aberto por 30 s com PresentMon `Ctrl+Shift+F10` (bipe no início e no fim; o resultado aparece em `Jogos`). Cada um pode ser trocado ou desligado em `Configurações › Atalhos globais`, vale na hora e é recusado se outro programa já usa a tecla. O menu da bandeja mostra o atalho de cada item; dentro da janela, `Ctrl+1` a `Ctrl+7` trocam de área.
- **Curvas de fan aplicadas de verdade:** em `Meu PC › Fans`, curvas prontas ou desenhadas nas saídas da placa-mãe e da Lian Li UNI FAN TL, com teste de 10 s. As curvas seguem valendo com a aba fechada (sem ler a placa-mãe durante o jogo), a proteção vai a 100% sem leitura de temperatura, e tudo volta à BIOS ao fechar o tHg.
- **LCD Studio envia para as telas de novo:** imagem ou GIF, sensores por cima, brilho e rotação, para TURZX, Turing (serial) e Lian Li TL LCD, com prévia, reconexão sem reiniciar e atualização contínua mais espaçada durante o jogo.
- **Central de Restauração (`Otimizar › Restaurar`):** mostra cada grupo que o tHg mudou (ajustes do Windows, competitivos, monitores, SHIELD, perfis NVIDIA, DNS, Limpeza, OLED, GAME BOOST e fans) e desfaz por grupo ou tudo de uma vez. O que não voltar continua guardado para outra tentativa.
- **Aviso de piora depois de atualizar:** se o mesmo jogo passa a rodar mais de 10% pior (ou melhor) depois de trocar o driver de vídeo ou a build do Windows, o tHg avisa com os números e o que fazer.
- **Canal beta:** "Receber versões de teste (beta)" em `Configurações`. O branch `beta` publica uma pre-release `beta`; só quem liga a opção recebe.
- **Textos honestos:** busca, README e página de Testes não citam mais Lab A/B nem Razer, que não têm botão.
- **Segurança:** o pacote reserva do OpenRGB (usado quando a API do Codeberg não responde) só instala com SHA-256 publicado. Os 75 `catch` vazios do núcleo agora deixam uma linha no log de depuração.
- **Testes estáveis:** a sonda de rede e o prazo dos sensores de fan não dependem mais do relógio real.

## [3.1.2] - 2026-12-08

### Correções gerais de interface, rolagem e recorte
- **Rolagem sem corte inferior em todas as 7 páginas (`DashPage`, `GamesPage`, `OptimizePage`, `HardwarePage`, `BenchPage`, `PeripheralsPage`, `SettingsPage`):** o `Padding` foi movido do `<ScrollViewer>` raiz para um `<Border>` interno (evitando o corte no fim da listagem no `ScrollContentPresenter`), a barra de rolagem vertical fica visível quando há conteúdo excedente (`AllowAutoHide="False"`) e a rolagem volta ao topo ao trocar de aba.
- **Switches e hover coerentes com o tema (`App.axaml`):** `ToggleSwitch.Compact` agora usa a cor de destaque do tema ativo e verde (`Good`) nos cartões aplicados, em vez de herdar a cor de destaque do Windows; `Button.Subtle`, `Button.TabChip` e `Button.FilterChip` ganharam estados `:pointerover` próprios.
- **Texto, badges e colunas sem overflow:** correções de `TextWrapping`, `TextTrimming`, alinhamento de pills e substituição de `StackPanel`s horizontais sem limite de largura por `Grid` em `OptimizePage`, `GamesPage`, `HardwarePage`, `DashPage`, `BenchPage`, `PeripheralsPage` e `SettingsPage`; barra de filtros de sensores em 2 linhas e inventário do sistema em duas colunas balanceadas (`SystemColLeft`/`SystemColRight`).
- **Janelas e gráficos:** `MainWindow` usa `OffScreenMargin` ao maximizar e `ClipToBounds="True"` no `PageHost`; `ChartFrametime` ajustado para `Height="110"`; `DialogWindow` ganhou rolagem no corpo para textos longos e `ToastWindow` calcula a altura real antes de posicionar acima da barra de tarefas.

## [3.1.1] - 2026-12-08

### ThgAgent ativo por padrão e visível
- **O app sobe o agente elevado sozinho:** ao abrir, se o ThgAgent não responde, o tHg roda primeiro a tarefa agendada do instalador (agente como administrador, sem UAC) e só então, como última opção, inicia um agente sem administrador. Antes ele ia direto para o agente sem administrador, sem NVMe e sem limpeza de RAM.
- **Estado do agente sem clique:** em Configurações, a linha do agente aparece sozinha e atualiza a cada 10 s, dizendo se ele roda como administrador. O botão "Iniciar ThgAgent" só aparece quando o agente está parado.
- **Agente informa se está elevado** (campo `elevated` no status; agentes antigos continuam aceitos).

## [3.1.0] - 2026-12-08

### Segurança, correções que mudam o resultado e honestidade sobre o que funciona
- **Exclusão segura pelo handle (`SafeDelete`):** limpezas feitas como administrador (DDU, limpeza do Windows) abrem cada item sem seguir links, conferem o caminho final e apagam pelo próprio handle. Trocar uma pasta por uma junction no meio da varredura não leva mais a exclusão para fora da pasta.
- **Agente e interface se conferem:** o `ThgAgent.exe` só atende o `tHgOptimization.exe` da mesma pasta, e a interface só fala com o pipe criado por administrador ou pelo `ThgAgent.exe` dela (conexão em modo `Identification`). O agente atende 4 conexões ao mesmo tempo, então um comando lento não segura os outros.
- **Agente sempre elevado:** a interface não desliga mais o agente ao sair; o instalador cria a tarefa para o grupo Usuários, sem limite de 72 h e rodando na bateria, e fecha o agente antes de atualizar.
- **CI:** actions fixadas por SHA e certificado de assinatura só nos passos que assinam. O OpenRGB só é baixado do repositório oficial e, se a conferência do SHA-256 falhar por rede, a instalação para.
- **DDU:** "sobras" ganhou controle próprio (antes seguia o de caches de shader); se o backup dos drivers ou o ponto de restauração pedidos falharem, nada é removido; a tela só diz "concluída" quando a limpeza termina de fato.
- **Restauração sem perder o valor original:** o mouse volta ao padrão do Windows (1/6/10) quando não havia cópia; a energia USB informa falha e mantém as cópias; o timer da plataforma entende Sim/Ja/Oui… e não grava "não" quando não reconhece a palavra.
- **Cofre:** arquivo ilegível (chave perdida, corrompido) é guardado como `*.ilegivel-<data>` em vez de ser sobrescrito.
- **Interface mais leve:** estados dos ajustes lidos em segundo plano (a busca em Otimizar não trava), varredura de jogos fora da thread da janela e guardada por 5 minutos, tique de 1 s sem sobreposição, lista de sensores com rolagem própria, teste de estresse que continua ao trocar de aba e erro de botão que vira aviso em vez de sumir.
- **Overlay do agente:** a janela agora aparece (antes ficava invisível), recusa o "mostrar" quando não há renderizador (a interface usa o overlay dela), limpa temperatura e jogo que saíram de cena e recria o Direct2D quando o driver reinicia.
- **Correção sobre a 3.0:** o timer de 0,5 ms do agente foi removido (valia só para o próprio agente) e o README agora separa o que a interface oferece do que ainda está em desenvolvimento: controle de fans por curva, Lab A/B com PresentMon, Razer, Corsair e overclock não têm botão ainda.
- **Limpeza:** removidos o instalador silencioso de drivers (sem uso), `ApplyTweakAsync`, `WindowExStyle` e `TimerRegistry`; o servidor de pipe em C# foi para os testes; testes de UI rodam com configurações, cofre e agente isolados.

## [3.0.1] - 2026-12-08

### Auditoria e Blindagem de Segurança (Pentest v3.0.1)
- **Agente elevado Rust (`agent-rs/`):** inicialização blindada (`SetDllDirectoryW`, `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)`, `SetProcessMitigationPolicy`), carregamento estrito de `nvml.dll` via `LOAD_LIBRARY_SEARCH_SYSTEM32`, correção de ciclo `CancelIoEx`/`GetOverlappedResult`, Named Pipe único reutilizado com `PIPE_REJECT_REMOTE_CLIENTS` e SDDL mínima (`0x0012019b`, sem fallback `IU`), prazo contra Slow-Loris, validação `--pipe` e remoção automática de `SeProfileSingleProcessPrivilege` após uso.
- **Criptografia e proteção contra downgrade (`CryptoVault`, `DduCleaner`, `AppSettings`, `SecureFolder`):** rejeição de flags desconhecidas e separadores `|`/`\0`, checagem contra reparse points/symlinks, limpeza segura em `try/finally`, sanitização ampliada na migração legada e bloqueio a downgrade para JSON em texto claro (`allowLegacyPlaintext: false`) em `ddu-job.json`.
- **IPC C#, anti-TOCTOU e carregamentos nativos:** resolução canônica `GetFinalPathNameByHandleW` propagada via `VerifiedLaunch` (`AppUpdater`, `PresentMonTool`, `AmdChipset`, `DriverInstallers`, `CorsairSdk`), assinatura verificada em `ThgAgent.exe`, permissões `ReadWrite` no pipe C# com drenagem antes de `Disconnect()`, `DllImportSearchPath.System32` (`AmdAdlxBridge`, `NvDriverProfiles`, `Nvml`) e bloqueio de fallback elevado (`Unelevated`, `AppInstaller`, `WindowsTweaks`).
- **HTTP, baixadores, protocolos, parsers, instalador e CI/CD:** TLS 1.2/1.3 e bloqueio de downgrade HTTPS→HTTP (`ResilientHttp`), SHA-256 pré-extração e limites anti-Zip-Slip/Zip-Bomb (`OpenRgbInstaller`, `CorsairSdkInstaller`), fail-closed em `SilentDriverInstaller.IsPublisherOf`, anti-SSRF (`RazerChromaBackend`) e limites anti-OOM (`OpenRgbBackend`), proteção contra smart-quote injection no PowerShell 5.1 (`WindowsCleanup`), profundidade máxima em `Vdf.Parse`, neutralização CSV/Markdown/SIDs em diagnósticos, e endurecimento de caminhos no `tHgOptimization.iss`, scripts `.bat`, `graphify.py` e `publicar.yml`.
- **Relatório e testes de regressão:** adicionado relatório completo em `docs/RELATORIO-PENTEST-SEGURANCA-3.0.md` e suíte `SecurityAuditRemediationTests`.

## [3.0.0] - 2026-12-08

### Arquitetura v3.0: Avalonia 11 MVVM, Agente Rust Nativo, Segurança e Motor FPS Real
- **UI Avalonia 11 MVVM sem elevação + Daemon Rust Nativo (`src/ThgOptimization.Avalonia/`, `agent-rs/`):** migração completa para interface Skia + MVVM com bindings compilados (`MainViewModel`, `HardwareViewModel`), `ServiceCollection` DI, `UiGuard` global e `VirtualizingStackPanel` para sensores ao vivo (`HardwarePage`). A UI roda sem privilégios elevados (`asInvoker`) e delega o loop residente e o overlay Direct2D/DirectComposition para `ThgAgent.exe` (Rust nativo, ~0,35 MB em Release) via Named Pipe protegido (`\\.\pipe\tHgOptimization.Agent.v2`, `FirstPipeInstance`, SDDL DACL e limite de leitura).
- **Remoção completa de código legado e pacotes incompatíveis:** removidos WPF, Arduino/Maker (`Drivers/`, drivers seriais), `NistThreatGuardian`, `Vortice.*`, `Tmds.DBus.Protocol` e WinRT (`Microsoft.Windows.SDK.NET.dll`); gráficos migrados para controles Skia nativos (`FanCurveEditorControl`, `FrametimeChartControl`, `SessionTimelineControl`, `LcdStudio`).
- **Ajustes Permanentes × Sessão GAME BOOST 100% reversível e Shield Gamer:** camadas unificadas entre ajustes permanentes do PC e sessão de jogo temporária (EPP=0, `WlanBoost`, EcoQoS fora de Discord/Spotify, ProBalance, perfis de driver). Adicionado Shield Gamer amigável (`SecurityShield`), `ProcessPolicyDb` unificado e suporte a 7 lojas em `GameLibrary` (incluindo Xbox/Game Pass e Riot Client).
- **Sensores, Fans, NVMe SMART direto, Lab A/B PresentMon, RGB/LCD e DDU cirúrgico:** polling centralizado com cache de 800 ms para fans (`FanEngine`), restauração MB PWM Sync no Lian Li TL, leitura direta NVMe S.M.A.R.T. Log Page `0x02` via IOCTL `0x002D1400`, Lab A/B em PresentMon real (`n >= 5` e buffer de 256 MB seguro para chips X3D), suporte aprimorado a GPU Blackwell / RDNA / Strix Halo / Arrow Lake e modo `--ddu` com renderização por software no Modo de Segurança.
- **Cofre `AES-256-GCM` e ciclo de vida:** AAD consistente para backups (`settings.json` / `intelligence.json`), lock cross-process por `Mutex` nomeado, fechamento limpo quando `CloseToTray = false`, atributos DWM do Windows 11 e atualização automática de `WM_DEVICECHANGE` para periféricos/discos.
- **CI/CD, Instalador e Documentação:** versão centralizada em `Directory.Build.props`, workflows GitHub Actions (`build`, `publicar`, `instalador`, `medir`), `publicar.bat`, `GERAR-INSTALADOR.bat` (`/DSourceDir=..\dist-app`) e `installer/tHgOptimization.iss` (Tarefa Agendada elevada `tHg Optimization Agent` sem UAC) atualizados para Rust `agent-rs` + `src/ThgOptimization.Avalonia`.
- **Integração completa UI × Daemon Rust (`MainWindow`, `AgentIpc`, `DiskHealth`):** `--parent-pid` em `ThgAgent.exe`, roteamento direto do overlay Direct2D/DirectComposition via pipe v2 (com fallback Avalonia e atualização autônoma NVML por timer), allowlist ampliada (`power_high_perf`, `power_balanced`, `flush_dns`) e leitura NVMe S.M.A.R.T. via daemon quando a UI roda sem elevação.

## [2.5.1] - 2026-12-08

### Experiência visual limpa, barra Fluent integrada e DDU em destaque
- **Barra de título integrada e ícones (`MainWindow.axaml`, `App.axaml`):** botões de janela personalizados (`Minimizar`, `Maximizar/Restaurar`, `Fechar`) com alinhamento Fluent, ícones vetoriais na barra lateral, subtítulo `PC GAMER SUITE` (removendo referências internas à tecnologia de UI) e indicador clicável `GAME BOOST ATIVO / OFF` sempre visível no topo.
- **GAME BOOST mais visual (`DashPage`, `GamesPage`):** o estado ligado agora muda visualmente o cartão de destaque para verde, altera a pílula de status e troca o botão para `DESLIGAR GAME BOOST` em destaque; opções de Jogo e Sessão reorganizadas em dois cartões com switches modernos e biblioteca em grade dupla.
- **Otimizar e Proteger sem poluição visual (`OptimizePage`):** ajustes do Windows organizados em grade de 2 colunas com switches (`ToggleSwitch`), chips de filtro (`Recomendados` por padrão, `Todos`, `Aplicados`, `Avançados`), descrição enxuta com detalhes completos no tooltip e ações em lote (`Aplicar recomendados` e `Restaurar originais`).
- **DDU fácil de encontrar:** nova aba dedicada **DDU (Drivers)** em `Otimizar`, atalho na página `Início`, botão direto em `Meu PC › Placa de vídeo` e busca rápida por `ddu` no `Ctrl+K`.
- **Demais abas refinadas (`HardwarePage`, `BenchPage`, `PeripheralsPage`, `SettingsPage`):** filtros por categoria nos sensores ao vivo, inventário do sistema em cartões lado a lado, chips de veredito sem colchetes técnicos, destaque do tema ativo e log técnico recolhível em `Expander`.

## [2.5.0] - 2026-12-08

### Nova interface em Avalonia 11 + renderização GPU Skia
- **Migração completa de UI (`AvaloniaApp/ThgOptimization.Avalonia.csproj`, `AvaloniaApp/Views/`):** nova interface desktop construída em **Avalonia 11.2.5** sobre o renderizador **Skia** com bindings compilados (`AvaloniaUseCompiledBindingsByDefault`), fontes `Inter`, suporte a 4 temas ao vivo (`Sistema`, `Escuro`, `Claro` e `Obsidian OLED`) e `SparklineControl` vetorial com zero alocações por frame.
- **Carregamento sob demanda em 7 páginas (`DashPage`, `GamesPage`, `OptimizePage`, `HardwarePage`, `BenchPage`, `PeripheralsPage`, `SettingsPage`):** cada aba é instanciada somente na primeira visita e mantida em cache (`ILazyPage`), reduzindo uso inicial de memória e acelerando a abertura; paleta rápida `Ctrl+K`, janelas dedicadas (`OverlayWindow` click-through Win32, `ToastWindow`, `DialogWindow`) e ícone nativo na bandeja.
- **Suíte headless separada (`tests/ThgOptimization.Avalonia.Tests/`):** testes automáticos validando criação das 7 páginas sob demanda, busca rápida `Ctrl+K`, troca de temas em tempo real e construção das janelas auxiliares.

### Agente leve em 2 processos e instalação sem auto-extração
- **Agente em segundo plano (`Agent/ThgOptimization.Agent.csproj`, `Infrastructure/AgentIpc.cs`, `MainWindow.Agent.cs`):** novo executável headless (`ThgAgent.exe`, sem WPF, trimmado e compatível com NativeAOT) se comunicando com a interface por Named Pipe com ACL restrita (`Administradores`, `SYSTEM` e usuário atual) e JSON via Source Generator (`AgentJsonContext`). Cuida de limpeza de memória em espera pela bandeja sem depender da interface principal e encerra junto com o app.
- **Instalação sem auto-extração (`installer/tHgOptimization.iss`, `.github/workflows/publicar.yml`, `.github/workflows/instalador.yml`, `publicar.bat`):** a versão instalada passa a ir sem `PublishSingleFile` (eliminando extração temporária na abertura), mantendo o `.exe` portátil de arquivo único no pacote portátil.

### Atualização automática corrigida (fim do ciclo vicioso v2.2/v2.3 → v2.5)
- **Instalador (`installer/tHgOptimization.iss`):** removido `AppMutex` que fazia o Inno Setup cancelar calado em modo `/VERYSILENT /SUPPRESSMSGBOXES` quando o app ainda estava fechando; substituído por `WaitAppClosed(45)` no `InitializeSetup` aguardando o app e o `ThgAgent` saírem, com pausa de 500 ms para o Windows soltar o mapeamento do `.exe`.
- **Fluxo de atualização (`AppUpdater.cs`, `MainWindow.Update.cs`):** download priorizando o endereço único da API do GitHub com retentativa anticache caso o SHA-256 não bata, log do instalador gravado ao lado (`instalacao.log`), fechamento mais rápido (`150 ms`) e aviso claro se a versão não trocar.
- **Publicação e teste de instalação (`publicar.yml`, `instalador.yml`):** a release `latest` inclui `tHgOptimization-Setup-<versão>.exe` antes do nome fixo `tHgOptimization-Setup.exe` (evitando cache antigo na CDN do GitHub); `instalador.yml` passa a rodar quando `installer/tHgOptimization.iss` muda e valida também a presença do `ThgAgent.exe`.

### Criptografia ponta a ponta (`AES-256-GCM` + `HKDF-SHA256` + DPAPI)
- **`Infrastructure/CryptoVault.cs`:** HKDF com subchaves em cache por propósito, montagem do AAD em `stackalloc` (`Utf8.TryWrite`) sem alocações em heap e novo diagnóstico `InspectHealth`.
- **Migração imediata e cobertura total (`AppSettings.cs`, `Core/Intelligence/IntelligenceStore.cs`, `DduCleaner.cs`, `SecurityAudit.cs`):** arquivos legados em texto claro (`settings.json` e `intelligence.json`) passam a ser cifrados imediatamente ao carregar; `ddu-job.json` passa a ser cifrado e autenticado com rejeição de adulteração; e o SHIELD ganha a checagem `sec.thgvault`.

### Motor nativo .NET 10, paralelismo e menos WMI
- **Leituras nativas Win32/Registro (`Infrastructure/NativeSystemInfo.cs`):** consulta sistema operacional (normalizando Windows 11), placa-mãe/BIOS (SMBIOS), fabricante/modelo do sistema, CPU, driver de vídeo e RAM/página via Registro e `GlobalMemoryStatusEx` (`[LibraryImport]`), com fallback seguro para WMI.
- **Paralelismo em auditorias (`SystemInfoCollector.cs`, `GamerAudit.cs`, `SecurityAudit.cs`, `DriverManager.cs`, `DiskHealth.cs`, `OcCheck.cs`, `UpdateRegression.cs`, `MainWindow.Rt.cs`):** coletas independentes rodam em paralelo (`Parallel.Invoke`), queries WMI restantes projetam apenas colunas usadas e consultas duplicadas de TPM/DeviceGuard/`schtasks.exe` foram eliminadas.
- **Otimizações .NET 10 (`CompetitiveProfiles.cs`, `GameMode.cs`, `IntelligenceService.cs`, `AppUpdater.cs`, `SystemInfoCollector.cs`, `ReportBuilder.cs`, `MainWindow.xaml.cs`):** `FrozenSet<string>` nas tabelas quentes, `[GeneratedRegex]` em tempo de compilação, cache de `JsonSerializerOptions` e adiamento da enumeração inicial de USB/drives para `ApplicationIdle`.

### Estabilidade dos testes
- **`FanEngineTests` / `Release300Tests` / `PolishTests`:** coleção `FanControlGlobal` para evitar interferência paralela de `EmergencyReleaseAll()` e exclusão de subpastas `obj/`/`bin/` na varredura de código-fonte.

## [2.4.0] - 2026-12-08

### GAME BOOST: um clique liga tudo, desligar (ou fechar o tHg) desfaz tudo
- **Camada do Windows por sessão (`Core/Performance/GameBoostSession.cs`):** o botão GAME BOOST liga de uma vez todos os ajustes do Windows que valem sem reiniciar (plano de energia, Game DVR, Modo de Jogo, USB/PCIe/NVMe acordados, VRR em janela, otimizações de janela, mouse sem aceleração e afins), além do que o Modo Jogo já fazia ao abrir o jogo. Cada ajuste ligado é anotado no disco **antes** de mudar e volta ao valor anterior ao desligar o Boost, ao fechar o tHg ou, se o app caiu, na próxima abertura. O que já estava ligado antes não é tocado.
- **Ajustes que exigem reiniciar ficam fora da sessão** (ligá-los e desligá-los a cada partida nunca deixaria que valessem): o Boost só informa quantos faltam no TURBO. Peso 0, segurança "Avançado", limpeza do Windows e itens que pedem revisão de anti-cheat também ficam de fora.
- **Opção "Manter ligado ao fechar e reabrir o tHg"** (desligada por padrão). Desligada, fechar o app devolve o Windows ao que era e o Boost volta desligado.
- **Modo leve durante o jogo (`MainWindow.Boost.cs`):** com o jogo aberto e o Boost ligado, a janela do tHg vai para a bandeja, as amostras do painel e a vigia de drivers param e a memória do próprio tHg é compactada uma vez. Overlay, telas LCD, fans e RGB continuam. Soma-se ao que o tique principal já fazia em jogo (sensores só de CPU/GPU/memória).
- **PC com duas GPUs:** ao ligar o Boost, os jogos da biblioteca sem preferência definida passam a abrir na GPU dedicada; desligar o Boost tira só essas marcações.

### Medição profunda com Intel PresentMon
- **Jogos › Gargalo › MEDIR 30 s (`Infrastructure/PresentMonTool.cs`, `Core/Benchmark/PresentMonMetrics.cs`, `MainWindow.PresentMon.cs`):** mede o jogo aberto com o Intel PresentMon 2.6.1 (MIT) e mostra o gargalo **medido** pelo GPU Busy (quanto de cada frame a GPU passou trabalhando), FPS exibido na tela, 1% low, latência até a tela, latência do PC quando o jogo informa e erro de animação. Funciona em DirectX, Vulkan e OpenGL. O PresentMon é baixado do release oficial na primeira medição e só roda se o SHA-256 bater com o fixado no código, conferido e executado sob a mesma trava do arquivo.

### Alerta de piora depois de atualizar driver ou Windows
- **`Core/Intelligence/UpdateRegression.cs`:** cada sessão guarda a versão do driver de vídeo e a build do Windows. Depois de duas sessões do mesmo jogo no ambiente novo, o tHg compara com as do ambiente anterior e avisa se o 1% low ou a média caíram 8% ou mais (ou se melhoraram), com os números e o que fazer.

### Interface mais simples
- **Sete áreas em vez de onze (`MainWindow.Areas.cs`):** Início, Jogos, Otimizar, Meu PC, Testes, Periféricos e Configurações. tHg Intelligence entrou em Jogos (Diagnóstico e Perfis), Drivers, DDU, Segurança e Instalar apps entraram em Otimizar, Fans/LCD/RGB e as ferramentas USB/COM viraram Periféricos. No modo simples (padrão) também ficam escondidos FPS estimado e Privacidade e dados, que continuam na busca (Ctrl+K).
- **GAME BOOST no lugar de "Modo Gamer"** no painel, na página Jogos, na bandeja e no Validador.

### Plataforma
- **.NET 10 (LTS):** o suporte do .NET 8 terminou em 10/11/2026. App, testes, CI e scripts de compilação passam para `net10.0-windows10.0.22621.0`; o pacote `System.Security.Cryptography.ProtectedData` saiu porque já vem no framework.
- Teste da janela real (`MainWindowLiveTests`) atualizado para o nome do campo interno do WPF no .NET 10.

## [2.3.0] - 2026-12-07

Reengenharia completa v2.3 focada em Modo Gamer 1-Clique, validação Antes × Depois e ganhos reais de desempenho, 1% low e latência no Windows 10/11:

### Modo Gamer 1-Clique, UX & Validador Antes × Depois
- **Modo Gamer 1-Clique (`Core/Performance/GamerBoostOrchestrator.cs`, `MainWindow.xaml`, `MainWindow.GameMode.cs`, `MainWindow.Dash.cs`, `MainWindow.Tray.cs`):** ativa em um clique todo o pacote seguro para jogos — ajustes recomendados do Windows, perfis competitivos IFEO, Shader Cache NVIDIA ilimitado, Wi-Fi Boost, ProBalance, EcoQoS, plano de energia, Hz máximo e limpeza da Standby List, respeitando notebooks e CPUs Ryzen Dual-CCD X3D — com atalho direto na Visão Geral, Modo Jogo, bandeja e botão `ATIVAR RECOMENDADOS` em Ajustes.
- **Validador Rápido Antes × Depois (`Core/Benchmark/QuickSystemValidator.cs`, `MainWindow.Validator.cs`):** benchmark instantâneo (~6 s) que compara resposta da CPU (1T), jitter do agendador (p99), largura de banda/latência de RAM (SIMD `Vector256<long>`), RAM livre, resolução do timer do Windows e ajustes aplicados com bandas mortas de ruído.

### FPS em Jogos, Modo Jogo & Win32 Nativo
- **Overlay, animações e HID zero-stutter (`UiFeedback.cs`, `OverlayWindow.xaml.cs`, `HidDevice.cs`, `LightBackends.cs`, `TuringSerial.cs`, `SensorMonitor.cs`):** eliminação do vazamento de animação WPF a 60 Hz em segundo plano, detecção real de tela cheia exclusiva (`SHQueryUserNotificationState`) e Z-order via Win32, I/O HID assíncrono nativo sem alocação por frame e bloqueio do bypass de coleta em segundo monitor durante jogos.
- **APIs Win32 nativas em vez de subprocessos (`PowerApi.cs`, `ServiceStatus.cs`, `WlanBoost.cs`, `GameMode.cs`, `Optimizer.cs`):** troca direta de planos e índices de energia via `powrprof.dll`, controle nativo de serviços via `advapi32.dll`, pausa de varredura Wi-Fi em segundo plano (`wlanapi.dll`), `SeProfileSingleProcessPrivilege` na limpeza de Standby List, bloqueio de prioridade/afinidade em anti-cheats (EAC/BattlEye/Ricochet), proteção Dual-CCD X3D e timer 0,5 ms compatível com Windows 11 24H2 (`SetIgnoreTimerResolution`).

### FrameMonitor ETW, Drivers de GPU & Controle Térmico
- **ETW por SwapChain (`FrameMonitor.cs`, `SessionTimeline.cs`, `FrameTimeStatistics.cs`):** filtro de `DXGI_PRESENT_TEST`/`DO_NOT_SEQUENCE`, agrupamento por `SwapChainAddress`, estatística `t` de Welch no comparador A/B e limpeza emergencial de sessões ETW órfãs.
- **Drivers GPU, Display & DDU (`NvDriverProfiles.cs`, `Nvml.cs`, `DisplayTuner.cs`, `DisplayExtras.cs`, `DduCleaner.cs`, `AmdChipset.cs`):** perfil global de cache de shaders ilimitado (`BaseProfile`), correção de leitura NVAPI (`!create`), verificação de fabricante no ADLX, `ApplyTransient` em mudanças de taxa de atualização, proteção de BitLocker por 2 reinícios no Modo de Segurança do DDU e restauração do renderizador da UI.
- **Fans & Overclock (`FanControl.cs`, `FanEngine.cs`, `MainWindow.Fans.cs`, `MainWindow.Oc.cs`, `OcCore.cs`):** histerese renovável, failsafe de 15 s sem disparo súbito a 100%, `EmergencyReleaseAll` em queda inesperada e reversão térmica/WHEA automática durante stress de GPU.

### Tweaks Windows, Intelligence, Segurança & Redes
- **Tweaks & Diagnóstico (`SchedulerTweak.cs`, `SystemSecurityAdvisor.cs`, `MsiSecurityAdvisor.cs`, `X3dGuardian.cs`, `WindowsTweaks.cs`, `StartupManager.cs`):** `Win32PrioritySeparation = 0x26`, suporte Intel 10ª geração mobile e Ryzen AI, placa MSI AM5 mATX/ITX, tweaks de NVMe (`nvmepm`) e Auto HDR (`autohdr`), preservação de flags DirectX no `comp.gta` e leitura correta de `StartupApproved` em HKCU.
- **Intelligence, Criptografia & Rede (`Actions.cs`, `IntelligenceOrchestrator.cs`, `CryptoVault.cs`, `BinaryTrust.cs`, `NistThreatGuardian.cs`, `NetworkUtil.cs`, `NetworkTest.cs`, `LatencyTest.cs`, `MemoryBench.cs`):** remoção de deadlock entre `Store` e `Executor`, autenticação do cabeçalho de 6 bytes no AAD do `CryptoVault` com retrocompatibilidade, classificação offline de CRL como `Unverifiable`, detecção nativa de interface ativa (`GetBestInterface`), bufferbloat bidirecional (download + upload), busca binária kernel ETW em `LatencyTest` e SIMD `Vector256<long>` no `MemoryBench`.
- **Hardening & Responsividade (`NativeHardening.cs`, `AppSettings.cs`, `GameIconCache.cs`, `TrayIcon.cs`, `installer/tHgOptimization.iss`):** `DefaultDllImportSearchPaths(System32)`, salvamento com debounce, cache de ícones limitado, `BinaryFormatter` desabilitado e desinstalação limpa da tarefa agendada.

## [2.2.0] - 2026-12-07

Reestruturação completa de segurança, paridade GPU multi-fabricante, UX acessível e otimização de memória e responsividade:

### Segurança, Criptografia & Guardião NIST
- **Auto-proteção e criptografia local (`Infrastructure/ProcessHardening.cs`, `Infrastructure/CryptoVault.cs`):** proteção contra DLL/PATH hijacking, verificação rigorosa de certificados (`WTD_REVOKE_WHOLECHAIN`), travamento `SecureFolder` com ACL restrita, e criptografia autenticada `AES-256-GCM` + `HKDF-SHA256` + DPAPI em configurações e dados locais.
- **Guardião de Ameaças NIST CSF 2.0 (`Core/Security/NistThreatGuardian.cs`, `MainWindow.Shield.cs`):** scanner sob demanda no SHIELD para exclusões suspeitas do Defender, conexões externas (`Tcp4`/`Tcp6`) de executáveis não assinados em pastas de risco, persistência `Run`/`RunOnce`, `hosts`, drivers BYOVD (`WinRing0` etc.) e guarda contra BitLocker/PIN antes do Modo de Segurança no DDU.

### Paridade GPU (NVIDIA, AMD & Intel) & Base de Softwares
- **Telemetria e capacidades unificadas (`Core/Hardware/GpuCapabilities.cs`, `Core/Hardware/GpuTelemetryBridge.cs`):** suporte completo da GTX 750 Ti até RTX 50, AMD Polaris/Vega/RDNA 1–4/RDNA 3.5 e Intel Arc Alchemist/Battlemage/Xe2-LPG, sem aplicar `DLSS Override` em GTX e com ReBAR via WMI e leitura ao vivo no Dashboard/Overlay para AMD e Intel.
- **Base unificada de softwares (`Core/Software/SoftwareKnowledgeDb.cs`, `Core/Software/SoftwareConflictEngine.cs`):** reconhecimento de drivers, overlays, capturadores, anti-cheats (Vanguard-safe), suítes RGB/OEM, antivírus e conflitos ativos de overlay/GPU OC/Super I/O/WinRing0.
- **Drivers, Jogos & Guia OC (`DriverManager.cs`, `GpuSpecDb.cs`, `GameCatalog.cs`, `MainWindow.GameMode.cs`, `OcSetupAdvisor.cs`):** catálogo ampliado (Laptops, APUs e Intel Arc), escala mobile corrigida, guias dedicados Adrenalin/Intel Arc e limpeza ampliada de shader cache.

### UX, Lojas, Memória & Desempenho
- **Modo Fácil vs. Modo Avançado (`MainWindow.xaml`, `MainWindow.Areas.cs`, `MainWindow.Settings.cs`):** navegação limpa para iniciantes, módulos Maker ocultos quando não há hardware compatível, busca `Ctrl+K` aprimorada e descoberta expandida no `GameLibrary` (Steam, Epic, GOG, Ubisoft, EA App e Battle.net).
- **Memória e UI sem travamentos (`tHgOptimization.csproj`, `Optimizer.cs`, `WindowsTweaks.cs`, `Views/SessionTimelineChart.cs`):** Workstation GC explícito (`ServerGarbageCollection=false`), medição real Standby → Free, espera paralela ao fechar apps, checagem de código de saída em tweaks e operações de DNS/Inicialização/Apps/USB/Discos executadas de forma assíncrona fora da thread da interface.

## [2.1.0] - 2026-11-22

Elevação geral do tHg Optimization: telemetria real de disco e paginação no Intelligence, índice auditável de saúde da sessão, gráficos de tendência e percentis, Overlay 2.1, estatística por bootstrap no Performance Lab, comparador no Histórico, tema Obsidian (OLED) e busca global expandida. Detalhes e escopo validado em [docs/RELATORIO-RELEASE-2.1.md](docs/RELATORIO-RELEASE-2.1.md).

### tHg Intelligence 2.1
- **Telemetria de disco e paginação (`Infrastructure/Intelligence/SessionIoProbe.cs`):** coleta atividade física de disco (MB/s) e hard page faults/s via contadores nativos do Windows (sem serviços externos), gravando colunas opcionais `DiskIoMbPerSec` e `PageFaultsPerSec` em `SessionSample` (100% compatível com arquivos da 1.9 e 2.0).
- **Diagnósticos mais precisos (`DiagnosisEngine.cs`):** correlação de engasgos com picos reais de I/O de disco e page faults, além da nova classe `ShaderStutter` que distingue engasgos concentrados nos primeiros 4 minutos (aquecimento/shaders) de problemas contínuos de *frame pacing*.
- **Índice de Saúde da Sessão (`Core/Intelligence/SessionHealth.cs`):** pontuação de 0 a 100 (graus A–D) dividida em Fluidez, Térmico, Estabilidade e Recursos/Rede, além de eficiência energética (`FpsPerWatt`) em `SessionSummary`.
- **Aprendizado persistente (`Learning.cs`):** direção da mudança de regime (`HeldWorse`) persistida em `GameBaseline` entre reinicializações do aplicativo.
- **Catálogo de ações expandido (`Recommendations.cs`, `IntelligenceService.cs`):** 3 novas ações reversíveis de classe B (`gamemode.timer`, `gamemode.cleanram`, `gamemode.overlay_econ`).
- **Relatório HTML offline e sanitizado (`Core/Intelligence/IntelligenceHtmlReport.cs`):** exporta relatório visual completo sem números de série nem nome do PC.
- **Perfis de jogos (`Infrastructure/GameIconCache.cs`, `Views/SessionTrendChart.cs`):** ícones reais dos executáveis carregados fora da thread da UI e gráfico nativo de tendência entre sessões (FPS médio, 1% low, referência e saúde).
- **Menor consumo em repouso (`MainWindow.Intelligence.cs`):** `SelfTick` reduzido para cada 30 s fora do jogo e atualização de inventário sob demanda.

### Performance Lab & Histórico 2.1
- **Bootstrap IC 95% unificado (`FrameTimeStatistics.cs`, `BenchmarkSession.cs`, `BenchmarkReport.cs`):** `AbComparison` passa a calcular intervalo de confiança de 95% por bootstrap e piso de ruído (MAD), exibidos na tela e no relatório HTML.
- **Gráfico de Distribuição (`Views/FrametimeDistributionChart.cs`):** barras agrupadas comparando P50, P95, P99 e P99,9 (ms) entre A e B.
- **Histórico interativo (`Views/SessionTimelineChart.cs`, `MainWindow.History.cs`):** faixas extras opcionais (Carga CPU/GPU, Memória/Disco I/O, Rede), clique nos piores frames para zoom direto naquele segundo (`FocusAt`) e comparador lado a lado entre duas sessões do mesmo jogo.

### Overlay 2.1, Aparência, Ajustes & UX
- **Overlay 2.1 (`OverlayWindow.xaml`, `OverlayWindow.xaml.cs`, `OverlayMetrics.cs`):** layout em barra compacta horizontal opcional (`OverlayLayout = "bar"`), sparkline de frametime colorido por severidade (ciano/âmbar/vermelho), pill de limitador ao vivo e métricas opcionais `fps_per_watt`, `net_ping` e `disk_io`.
- **Metadados de evidência nos ajustes (`WindowsTweaks.cs`):** badges de impacto (`IMPACTO ALTO` / `MÉDIO` / `SITUACIONAL`) e segurança anti-cheat (`REVERSÍVEL · ANTI-CHEAT OK`).
- **Tema Obsidian (OLED) (`ThemeManager.cs`):** paleta escura de baixo brilho (`obsidian`) em Configurações e no alternador da barra de título.
- **Painel inicial e busca global (`MainWindow.Areas.cs`, `MainWindow.Intelligence.cs`):** pill de saúde da última sessão, botão rápido para ligar o Modo Jogo no painel e busca `Ctrl+K` com comandos rápidos e perfis de jogos.

## [2.0.0] - 2026-11-12

tHg Intelligence: o app passa a diagnosticar cada sessão de jogo, recomendar só o que os dados justificam, medir o resultado e aprender com ele. Tudo local. Nenhuma função da 1.9 saiu e as configurações da 1.8.1 e da 1.9.0 abrem sem migração. O que foi testado, onde, e o que ainda depende de jogo e hardware reais está em [docs/RELATORIO-RELEASE-2.0.md](docs/RELATORIO-RELEASE-2.0.md).

### Novo
- **Diagnóstico de sessão** (`Core/Intelligence/DiagnosisEngine.cs`): 17 classes (GPU, CPU, thread principal, RAM, VRAM, limitação térmica, limite de potência, temperatura de CPU e de GPU, disco, programas de fundo, driver, DPC/ISR, frame pacing, rede, instabilidade, inconclusivo). Cada resultado traz evidências, limitações e uma confiança calculada pela duração da coleta e pela cobertura das medidas usadas. Também lista o que foi verificado e está sem problema.
- **Aprendizado por jogo** (`Learning.cs`): referência (mediana e MAD) por condição de hardware, driver, resolução e alimentação. Sessão anormal fica retida; três seguidas na mesma direção refazem a referência.
- **Ações com transação** (`Actions.cs`): catálogo fechado, classes de risco A a D, estado anterior guardado, confirmação depois da escrita, restauração se a confirmação falhar e detecção de conflito ao desfazer (um valor mudado por fora não é sobrescrito). A classe D (hardware sensível) nunca é aplicada.
- **Medição de cada ação** (`Experiment.cs`): diferença de medianas com intervalo de confiança por bootstrap e piso de ruído. Só melhora comprovada mantém a mudança.
- **Controlador de sessão** (`GameSessionController.cs`): estados Idle, Detecting, Preparing, Gaming, Capturing, Diagnosing, Restoring e Error. A restauração roda mesmo quando o diagnóstico falha ou o jogo some.
- **Área tHg Intelligence** no menu: Diagnóstico (com DIAGNOSTICAR AGORA, recomendações e histórico), Perfis de jogos e Este PC. Cartão no painel inicial e apresentação de primeiro uso em três passos puláveis.
- **Sonda de rede da sessão:** um ICMP a cada 5 s para o roteador. Só mede.
- **Overlay:** linhas opcionais "limitação detectada agora" e "perfil do jogo e estado da sessão".
- **Consumo do próprio tHg:** medido a cada 10 s durante o jogo. Acima do orçamento de forma sustentada, o overlay vai para o perfil econômico e, se continuar, as tarefas não essenciais são pausadas. Um aviso diz o que mudou.
- A gravação de sessão ganhou colunas: núcleo mais ocupado, memória comprometida, latência e perda da sonda.

### Distribuição
- A release passa a incluir `SHA256SUMS.txt` e, quando a ferramenta roda, o SBOM (`tHgOptimization-sbom.json`, CycloneDX).
- O workflow pede uma atestação de proveniência do GitHub para os três artefatos. Ela não é assinatura Authenticode e não muda o aviso do SmartScreen. As releases continuam sem assinatura, por política (ver [docs/POLITICA-ASSINATURA.md](docs/POLITICA-ASSINATURA.md)).

### Testes
- 143 testes novos para a lógica do Intelligence e a ligação com o app, com sessões sintéticas. Nenhum depende de GPU, sensor ou jogo real.
- O pool de threads dos testes passa a ter um mínimo de 64: os dois testes que falharam uma vez cada no CI da 1.9 dependiam de uma thread do pool dentro de um prazo, com outras classes segurando threads em paralelo.

### Limites desta versão
- Sem PC com GPU e jogos no ambiente de desenvolvimento: os limiares das regras e a eficácia das ações não foram validados em jogo real. Por isso o padrão é recomendar, e as ações do Intelligence são só opções do Modo Jogo que já existiam.
- GPU Busy e tempo de CPU por frame não são medidos (exigiriam o serviço do PresentMon, que o tHg não instala).

## [1.9.0] - 2026-11-12

Segurança, confiabilidade e limpeza. Nenhuma função saiu do app e o formato das configurações não mudou. O que foi testado, onde, e o que ainda depende de teste manual em PC real está em [docs/RELATORIO-RELEASE-1.9.md](docs/RELATORIO-RELEASE-1.9.md).

### Segurança
- **Abrir sem administrador de verdade:** se o tHg não conseguir abrir um jogo ou programa auxiliar com o token comum do Explorer, ele não abre mais "do jeito normal" (que dava administrador ao programa): avisa o motivo.
- **Jogos de launcher, links e relatórios:** Steam, Epic e Ubisoft (`steam://`…), páginas da internet e relatórios HTML agora abrem pelo Explorer do usuário, para o launcher ou o navegador não nascerem como administrador.
- **Assinatura digital:** sem assinatura, válida, inválida e "não foi possível verificar" são tratadas como quatro situações. Falha ao conferir a assinatura do próprio tHg recusa a atualização, em vez de valer como build sem assinatura.
- **Atualizador:** recusa antes de baixar sem SHA-256 válido ou fora do GitHub por HTTPS, limita o download ao tamanho publicado, confere o destino do redirecionamento, apaga download incompleto e segura o instalador entre a conferência e a execução.
- **Instantâneo do AMD Software:** limites de tamanho e de quantidade de arquivos no .zip, e nada temporário fica ao lado do arquivo se a geração falhar.

- **Quem assinou é identificado pela chave, não pelo nome:** num tHg assinado, a atualização só é aceita se o instalador foi assinado com a mesma chave pública (ou com uma chave sucessora anunciada por uma versão anterior). Um certificado diferente com o mesmo nome é recusado. A regra completa está em [docs/POLITICA-ASSINATURA.md](docs/POLITICA-ASSINATURA.md).
- **Instaladores de driver travados da conferência até a execução:** o instalador guardado (página Driver e DDU) e o do chipset AMD são conferidos (SHA-256 e assinatura do fabricante) e abertos com o arquivo travado, para que ninguém o troque nesse intervalo. Se a conferência falhar, o arquivo é apagado e a tela diz o motivo.
- **Relatório de falha sem navegador com administrador:** a página do GitHub abre curta, pelo Explorer do usuário, e o texto do erro vai para a área de transferência (Ctrl+V), sem o nome de usuário, a pasta do perfil e o nome do PC.
- O pedido para fechar a Steam e a abertura do registro da DDU também deixaram de herdar o administrador do tHg.

### Confiabilidade
- **Desfazer não perde mais o valor original:** em OTIMIZA, TURBO, SHIELD, Competitivo e Limpeza, a cópia do valor de antes só é apagada quando a restauração deu certo. Se algo não voltar, a tela diz o quê e dá para tentar de novo.
- **Comandos do Windows com prazo de verdade:** o prazo agora vale também para a leitura da saída (um processo filho que segurava a saída travava a chamada para sempre) e a saída guardada tem teto.
- OTIMIZA, SHIELD e a busca de atualização em segundo plano não derrubam mais o app quando uma etapa falha.

- **Botões que não derrubam mais o app:** 30 ações da janela (MAKER, TURBO, jogos, Telas LCD, DDU, unidades USB e outras) que podiam fechar o tHg com um erro inesperado agora mostram um aviso, registram o motivo e liberam o botão de novo.
- **Atualização da janela a cada segundo, etapa por etapa:** se uma parte falhar (uma leitura de sensor, por exemplo), as outras continuam. A falha vai para o registro e, se não parar, aparece um aviso na tela.

### Limpeza
- Código sem nenhuma referência removido, 19 `using` sem uso retirados e os dois executores de processo unificados.
- **Executável menor:** só os textos em português do .NET/WPF vão no .exe (medido: 226,6 → 211,1 MB).

## [1.8.1] - 2026-11-03

### Desempenho
- **Menos memória com o app escondido:** a compactação do heap agora devolve ao Windows a memória livre do coletor, sem tirar da RAM nada que esteja em uso. No mesmo teste, o app escondido caiu de 217 para 173 MB de memória privada (44 MB a menos), com pausa menor.

## [1.8.0] - 2026-11-03

Build e testes verdes. A janela real foi aberta e navegada por um teste em 26 páginas, sem exceções, com o tHg 1.7.7 aberto ao lado e configurações numa pasta temporária. Fans, Telas LCD, Iluminação, Gargalo, Overlay, RESET MAKER e USB não foram abertas, para não disputar hardware com o app instalado, e nenhuma sessão de jogo real foi gravada. Detalhes em [docs/auditoria-sensores.md](docs/auditoria-sensores.md) e [docs/auditoria-consumo.md](docs/auditoria-consumo.md).

### Sensores
- **Página nova:** favoritos com gráfico, filtros por peça, tipo e estado, busca sem acentos e grupos recolhíveis (T1).
- **Abertura registrada:** quanto a detecção levou e o que foi lido ficam em `thg.log`, na área `[sensores]`. Sem sensores, a página diz o motivo e oferece RODAR DIAGNÓSTICO (T0).
- **Unidades corrigidas:** rede em Mbit/s, e não MB/s; disco em B/s, KB/s ou MB/s; Dados em GB separados de Dados em MB; temporização e multiplicador com unidade (T2).
- **Nível (Level):** valor de 0 a 1 agora aparece em porcentagem. Disco e bateria ficam como estão, porque a biblioteca já os entrega de 0 a 100 (T2).

### Consumo
- O painel não redesenha com o jogo em primeiro plano, a dica da bandeja não repete o que a página mostra, e a leitura só da placa-mãe não refaz os valores principais (T3).
- **MEDIR AGORA (10 s)** em Configurações (T3).
- **O QUE O APP ESTÁ FAZENDO:** cada tarefa repetitiva, com ritmo e estado, e PAUSAR TUDO QUE NÃO FOR ESSENCIAL (T19).
- Cartões-fantasma enquanto o hardware carrega, e tempos da abertura no registro (T20).

### Desempenho em jogos
- **Timer de 0,5 ms por jogo:** depois de 3 sessões, o tHg oferece rodar uma sem o timer e compara. Sem ganho medido, desliga para aquele jogo (T17).
- **Integridade de Memória:** impacto estimado pelos testes publicados, conforme o que a CPU tem no hardware, com MEDIR IMPACTO antes e depois do reinício. O tHg nunca desliga a proteção (T12).
- **MSI AM5:** aviso sobre a opção Microsoft Security Level 2, dizendo que a perda de FPS não está comprovada (T13).
- **X3D de dois CCDs:** confere otimizador, plano e Modo de Jogo, com aviso ao abrir o jogo (T14).
- **Agendamento de GPU:** recomendação por VRAM e CPU, com medição. "Corrigir tudo" não liga mais quando a recomendação para a placa é o contrário (T15).
- **Memória:** guia por plataforma e VALIDAR EXPO/XMP (15 min) (T16).
- **Prioridade do agendador e da GPU:** só guia e medição. Aplicar pede confirmação e guarda o valor anterior (T18).

### Novo
- **Histórico:** frametime, temperaturas e clocks de cada sessão no mesmo eixo, com engasgos marcados, os 5 piores frames, zoom, CSV no formato do PresentMon e PNG (T7).
- **Pacote de diagnóstico:** um ZIP para pedir ajuda, sem o seu nome, sem chaves e sem caminhos de programas. Nada é enviado (T8).
- **Editor visual da curva de fan**, com TESTAR 10 s e o texto em Avançado (T9).
- **Overlay por jogo:** layout próprio, sem mexer na escolha geral (T10).
- **Referência no BENCH:** compara sua nota com a medida na mesma peça e copia em Markdown. Por enquanto há só as medições que o projeto documenta (RX 9070, RTX 5070 e Ryzen 7 7700X, cada uma em um PC). Sem medição para a peça, nada aparece (T11).
- DESFAZER no aviso de restaurar a curva de fan, Ctrl+Shift+C copia o cartão em Markdown, e as sessões ganham título com a data (P1 a P3).

### Testes
- Toda página é montada e faz layout a partir do XAML real, a versão não pode ficar escrita no código, e todo registro precisa de área (P4 a P6).
- Teste manual que abre a janela real, com as configurações numa pasta temporária.
- Testes de alocação e de sparkline deixam de depender de outros testes em paralelo.

## [1.7.7] - 2026-11-03

Auditoria da 1.7.6. Build e testes verdes. O app não foi aberto com estas mudanças antes de publicar: detalhes em [docs/auditoria-1.7.6.md](docs/auditoria-1.7.6.md).

### Segurança
- **Limpeza do Windows não atravessa mais atalhos de pasta:** se uma pasta de cache, ou o caminho até ela, for uma junction ou um link simbólico, ela é ignorada, com aviso na tela e no registro. Antes, a limpeza como administrador apagava o que estava do outro lado do atalho.

### Corrigido
- **Botões não ficam mais travados depois de uma falha**, e a falha não derruba o app: limpeza, cache de shaders, teste de engasgos, DDU, Telas LCD, iluminação, benchmark de ray tracing e verificador de OC.
- **Configurações:** ler histórico e listas enquanto o Modo Jogo grava não causa mais erro. Um `settings.json` com uma lista em `null` não trava mais a abertura nem a migração de versões antigas.
- **Diagnósticos não travam mais** quando um programa filho deixa a saída aberta: o prazo agora vale até o fim.
- **Reset de OC:** diz separadamente o resultado de energia e de clock, e o aviso de travamento só é desarmado se os dois voltaram ao padrão.
- **Ao fechar o app:** todos os timers param antes de os subsistemas desligarem.
- **Avisos e diálogos:** o aviso volta ao canto certo mesmo já visível, e o diálogo não escolhe mais o overlay ou uma janela invisível como dona.
- Ícone da bandeja não destrói mais o ícone compartilhado do Windows. Overlay e aviso usam as funções de estilo de janela de 64 bits.

### Desempenho
- **Painel:** o gráfico e os anéis reaproveitam os elementos a cada segundo, em vez de recriá-los.
- **Prévia do LCD:** reaproveita o bitmap, em vez de alocar cerca de 9 MB/s com um GIF de 480×480.
- **Sensores:** overlay e página do processador percorrem a lista uma vez só. Leituras simultâneas não aplicam mais fora de ordem.
- **Performance Lab:** a mediana não copia mais os valores para o heap.
- Verificador de OC lê o registro de eventos fora da janela, e o vigia de OC não prende mais uma thread entre as tentativas de desfazer.

## [1.7.6] - 2026-11-03

### Segurança
- **Pastas protegidas não aceitam mais proteção pela metade:** se o Windows não confirmar a dona e as regras de cada nível, de `%ProgramData%\tHgOptimization` até a pasta pedida, a operação é recusada e o motivo vai para o registro. Antes, o tHg criava a pasta e seguia sem proteção. Sem a pasta das configurações, o app avisa e fecha sem alterar nada.
- Pasta nova já nasce com as regras certas, sem o intervalo em que um programa comum podia escrever nela.

## [1.7.5] - 2026-11-03

Correções de hardware, instalador silencioso de drivers e correções da auditoria. Build e testes verdes. Nada foi conferido em hardware real: hub Lian Li, ordem das cores, RECONECTAR e INSTALAR TUDO ainda dependem de uso de verdade.

### Adicionado
- **INSTALAR TUDO na página Driver:** baixa e instala sem janelas os drivers novos de NVIDIA e AMD, com progresso e cancelamento. Só executa arquivo assinado pelo fabricante daquele driver. Depois de confirmar, cria um ponto de restauração.
- **RECONECTAR na página Telas LCD:** solta as portas COM e reenvia a imagem sem reiniciar o app. Quando outro programa prende a porta, o status e um aviso dizem qual fechar.
- **Hubs Lian Li UNI FAN (0CF2:A102 a A105)** por USB direto, sem o OpenRGB. Experimental: o protocolo não foi medido em um hub real.
- **Reserva nativa de clock e carga da CPU**, para quando a biblioteca de sensores não entrega esses valores.
- **Aviso no topo da aba Sensores** quando o driver PawnIO não está ativo ou quando registradores não respondem.

### Alterado
- **Ordem das cores:** GRB passa a ser o padrão em conector endereçável (placa-mãe, fita e cooler, em qualquer tipo de zona) e em ponte que grava os canais direto. O TESTAR CORES confere, o modo Avançado corrige, e desligar a ordem automática volta a RGB.
- **Página de iluminação:** Controle Global primeiro, depois Dispositivos, e Integrações recolhidas no fim da página.
- Clock e Carga sem leitura válida aparecem como "Indisponível", em vez de um valor vazio.

### Corrigido
- Falha em um sensor ou chip não interrompe mais a leitura dos outros.
- Abrir a porta da tela LCD tenta 3 vezes e nunca deixa o handle aberto depois de uma falha.
- Modo Jogo não mantém handles de programas de fundo durante a partida, e confere o nome do processo antes de restaurar, porque o PID pode ter sido reaproveitado.
- Gravar as configurações não cruza mais com alterações em outra thread: toda alteração de coleção usa a mesma trava do Save.
- Limpar o cache de shaders confere cada subpasta antes de apagar, e nunca atravessa um atalho de pasta (junction).

## [1.7.4] - 2026-11-03

### Alterado
- **Um único número de versão.** O `<Version>` do `.csproj` é o que aparece no app, no instalador, nas propriedades do `.exe`, nos relatórios de falha e na release. O contador do CI e a exibição só de Major.Minor deixaram de existir.
- Push sem mudar a versão só roda os testes, e não gera release. Para publicar, mude a versão e crie a seção dela neste arquivo.

### Transição
- As compilações antigas, numeradas pelo CI até 1.7.37, são numericamente maiores que 1.7.4. O título da release leva um número de transição que só elas leem, e ele sai sozinho a partir da 1.7.38.

## [1.7.1] - 2026-11-03

Performance Lab: benchmark A/B com significância estatística. Build e testes verdes. A captura, o atalho e o teste de ajuste em jogo real ainda não foram conferidos: ver `docs/release-1.7.1-relatorio.md`.

### Adicionado
- **Performance Lab no topo da página Bench:** grave a mesma cena em duas configurações, com repetições, e veja se a diferença é real ou ruído.
- **Veredito estatístico:** Mann-Whitney exato ou t de Student, com o d de Cohen. A amostra é uma medida por captura. Uma captura de cada lado dá "inconclusivo", e 3 de cada lado usam o t de Student, porque o Mann-Whitney não alcança p < 0,05 com tão poucos valores.
- **Gráfico A/B:** frametime das duas configurações no mesmo eixo, com P99 e P99,9 de cada uma.
- **Relatório HTML** em `Documentos/tHgOptimization/BenchLab`, com o gráfico embutido.
- **Testar um ajuste:** mede antes, aplica, mede depois e permite reverter. Ajuste que exige reiniciar, como o HAGS, só é medido depois do reinício.
- **Histórico A/B** com as últimas 10 comparações. Clicar abre o relatório.
- **Atalho global** Ctrl+Shift+F10 para iniciar e parar a captura, com um som de aviso, porque o tHg não mostra aviso visual sobre jogo em tela cheia.

### Alterado
- Os benchmarks de cada peça foram para "Benchmarks individuais (avançado)". O botão da página da CPU continua abrindo direto neles.
- A janela de novidades aparece uma vez para quem já tinha visto a 1.7, para apresentar o Lab.

### Corrigido
- `MinimalCombo` mostrava o nome do tipo em vez do `DisplayMemberPath`.

## [1.7.0] - 2026-11-03

Correções de três auditorias independentes. Build e testes verdes, mas **o app não foi aberto nesta release e nenhuma escrita chegou ao hardware**. `OcGate.RealHardwareEnabled` continua `false`.

### Segurança
- **Overclock fail-closed.** Sem leitura válida e recente de temperatura, Vcore e VSOC (na CPU AMD), nada é aplicado. NaN, infinito e amostra com mais de 5 s são recusados. Os sensores são lidos com o lock do hardware na mão.
- **Energia e clock da GPU são tudo ou nada.** Estado guardado, gravação, leitura de volta e reversão se o driver não obedecer. "Aplicado" só depois da confirmação.
- **Vigia de OC:** o aviso em disco dura 30 min em vez de 2, e Kernel-Power 41 nas últimas 24 h também bloqueia o perfil automático. Fechar o app normalmente apaga o aviso.
- **Aceite de risco por placa:** trocar de GPU pede o aceite de novo, e o perfil automático não aplica sem ele. Quem aceitou antes da 1.7 adota a placa atual.
- **Curve Optimizer por núcleo da BIOS é preservado:** com margens diferentes entre os núcleos, o ajuste é recusado.
- **Fans:** sem leitura de sensor por mais de 15 s, o controle volta à BIOS. Saída que não aceita recebe 100% (CPU e bomba) ou 80% (demais), com aviso na tela.
- Privilégio não concedido pelo Windows agora é um erro claro, e o token do processo não vaza.

### Corrigido
- **Restauração da prioridade do jogo:** ela volta ao fim da sessão, a não ser que o usuário tenha mudado depois.
- **Correções de race condition:** `ReportHardwareError` contra `Stop`, `HardwareMutex.TryEnter` contra `Dispose`, e ADLX recarregando depois de descartado.
- Exceções em `async void` no diagnóstico e na abertura do hub Lian Li não derrubam mais o app. App fechando durante a abertura solta o handle HID.
- `powercfg` tem prazo real de 5 s: ler a saída de forma síncrona fazia o prazo nunca contar.
- `AppSettings.Save` grava uma cópia das listas, feita de uma vez.
- `HasPreferredCores` distingue "buffer insuficiente" de acesso negado.
- Catches vazios do caminho quente classificados em Debug, Warn ou Error.
- Hero card mantém o gradiente no hover, e o chip selecionado usa `OnAccent`.
- Chips de clock mostram o teto em uso, mesmo depois de reabrir o app.
- Falha intermitente no teste de leitura concorrente do `FrameMonitor`.

### Adicionado
- **RGB auto-detection operacional:** `ColorOrderAuto.Regras` em produção, respeitando `LightAutoOrder` e mostrando a origem da decisão. GRB vale só nos conectores endereçáveis de ASUS, Gigabyte e ASRock, com confiança média, e o botão **Testar cores** acende vermelho, verde e azul. Precisa de conferência física: ver o relatório.
- Busca (Ctrl+K) rola até o ajuste e o destaca.
- Item Modo de apresentação do overlay coleta sozinho com o jogo aberto, sem Alt+Tab.
- `AutomationProperties.Name` nos botões da janela.

### Alterado
- Offset de GPU aceita passos pequenos: de 0 a +300 MHz na NVIDIA e de 0 a +250 na AMD (até +300 com confirmação).
- X3D de dois CCDs sempre prefere o CCD com V-Cache, mesmo com "Prender o jogo" desligado. A opção deixa de ter efeito nessas CPUs.
- Filas menores de mouse e teclado não são mais oferecidas. Quem aplicou continua vendo o ajuste, para poder desfazer.
- `clean.bgapps`, `comp.hpet` e `comp.ulps` agora começam com `[EXPERIMENTAL]`.
- Diagnóstico mudou de Configurações para Desempenho · Engasgos. `Get-MMAgent` virou a classe WMI `PS_MMAgent`, com o PowerShell de reserva.
- Página de RGB na ordem Integrações, Dispositivos e Controle Global.

### Desempenho
- Listas longas virtualizadas: em lista sintética de 63 itens, o layout da PageOptimize caiu de 71 para 16,6 ms.
- Sem alocação por IOCTL do PawnIO, sem LINQ nas contagens da topologia, sem `GetSystemCpuSetInformation` a cada aplicação de CPU Sets, sem listar todos os processos a cada Alt+Tab e sem boxing no histórico de frametimes.
- `CpuInfo.Caches` usa `ArrayPool`, e a contagem de frames usa `Interlocked`.

## [1.6.6] - 2026-11-03

### Overclock (`Core/Oc`), ainda sem tela nem chamada no app
- **`OcGate.RealHardwareEnabled` voltou a `false`.** Provedores e transportes conferem a trava, e o simulado continua disponível. O que falta para abrir está em `OcGate.PendingCriteria`.
- `Restore` só diz "restaurado" depois de ler o valor de volta, e sem ajuste anterior não grava nada. Quando desfazer uma tentativa falha, a mensagem diz.
- Vigia: o evento de hardware só marca e enfileira uma restauração, sem trava presa durante a espera pelo driver, com 3 tentativas, reabertura após TDR, resultado em `LastRollback` e encerramento com espera limitada.
- `HardwareMutex`: só a thread dona solta, soltar duas vezes não derruba o app, e `Dispose` e mutex abandonado têm tratamento.
- ADLX: slots conferidos com os headers oficiais, sem erro. Corrigidos o vazamento de referência no `QueryInterface`, a falta de reabertura em leitura após TDR, o estouro na soma do offset e o carregamento sem conferir a assinatura da DLL.
- `HardwareErrorMonitor`: remove a assinatura ao descartar, e um assinante com erro não atrapalha os outros.

**Nenhuma escrita foi executada em hardware.** Os testes usam simulação, e o ADLX é falso, em memória.

### Fans
- `FanControlEngine`, `FanSensorReader`, `FanOutputController` e `FanPageViewModel`: `Start` idempotente, `StopAsync` com espera real, nunca dois laços ao mesmo tempo, e nenhum comando às saídas depois do cancelamento.
- Leitura perdida por um instante mantém a última válida por 15 s. Passado isso, vale a proteção de sempre (100%).

### Consumo do app
- Sessão ETW só com quem usa o resultado: Modo Jogo sem jogo aberto não mantém mais a sessão ligada.
- Na bandeja, sem uso, o timer da janela bate a cada 5 s em vez de 1 s.
- Overlay não consulta o driver de vídeo nem percorre os sensores se nenhum item escolhido depende disso.
- Timer do teclado AULA: uma leitura da lista do kernel a cada 3 s, sem objetos `Process` por nome.
- Modo Jogo libera os handles do processo do jogo e da janela anterior. Uma etapa que falha no fim da sessão não impede as outras.

### Overlay e diagnóstico
- Novos itens opcionais: 0,1% low, P99, P99,9, engasgos por minuto, pressão de memória, modo de apresentação e estado do ETW.
- Perfis ECONOMIA, EQUILIBRADO (o ritmo de antes) e DETALHADO. Mudam a tela, não a coleta.
- Configurações → Diagnóstico, só leitura e sob demanda: topologia, pressão de memória, compressão e Page Combining, DPC e ISR por CPU, adaptadores de rede, latência até o roteador e modo de apresentação do jogo.

### Corrigido
- O evento de frame alocava 32 bytes por frame na 1.6.4: a limpeza de processos capturava uma variável numa lambda. Corrigido na 1.6.5, medido nesta.

## [1.6.5] - 2026-11-03

### Iluminação
- Ordem das cores identificada por aparelho e por zona: contrato da ponte, metadados e regras comprovadas, com confiança e motivo na linha. Fabricante da placa-mãe não implica GRB. Nenhuma regra embutida: as cinco pontes recebem RGB e convertem por conta própria.
- A escolha manual saiu da linha e foi para Avançado. Escolhas antigas continuam valendo (`SettingsVersion` 3).
- `LightPump`: dois buffers fixos por aparelho, sem alocar por quadro. Encerramento espera a thread, `Post` depois do fim é recusado, e um quadro atrasado não retoma as luzes depois de devolvê-las. O pump nunca era descartado.
- Limite de atualização configurável, com teto de 30 por segundo.

### Modo Jogo
- `CpuTopologySnapshot` e `CpuSetPlanner`: plano de CPU pela topologia real (CCDs, L3, SMT, núcleos P e E, grupos), sem olhar nome de CPU nem jogo.
- CCD único: o jogo não recebe restrição, e o processo nem é aberto para isso. O CS2 não perde mais o núcleo 0 à força.
- `GameModeAvoidCpu0` agora é só escolha do usuário. Quem tinha o valor ligado com 12 threads ou mais volta a desligado, porque ele podia ser só o padrão antigo. A opção continua na tela.
- Programas de fundo e clientes da Riot por CPU Sets, sem afinidade rígida como reserva. Se o Windows recusa, o processo fica como está.
- `ITimerResolutionLease`: consulta os limites, respeita o NTSTATUS, um pedido por sessão e uma devolução. Nenhum ganho de FPS é prometido.

### Frames
- O evento de frame não usa mais trava nem aloca: um escritor e leitores sem bloqueio. Limpeza de processos saiu do evento, para uma rotina a cada 30 s.
- Sessão ETW só com as keywords de Present (antes, todas). `PresentMultiplaneOverlay_Start` agora também conta como frame.
- Novas métricas por janela e por gravação: P50, P90, P95, P99, P99,9, FPS instantâneo, histograma e os dois tipos de low, com nomes separados. Percentil pelo posto mais próximo.
- Gravação com buffer fixo, que avisa quando frames ficam de fora, e reserva pelo FPS medido se ele for maior que o esperado.
- `StutterClassifier`: frametime elevado, pico isolado, recorrente, oscilação, queda de FPS e possível pressão de memória, com critérios configuráveis. Sem medida da condição, a resposta é "causa não identificada".
- `IPresentationModeMonitor`: amostra sob demanda do modo de apresentação, com ids e campos do PresentMon. **Só testado com contagens simuladas e numa sessão real sem jogo: falta conferir com um jogo aberto.**

### Testes
- O registro dos testes não vai mais para o `thg.log` real, e `AppLog.UseFile` não sofre corrida com outros testes.

## [1.6.4] - 2026-11-03

### Overclock (`Core/Oc`), ainda sem tela nem chamada no app
- GPU AMD passa a trabalhar em MHz: 0 ou de +100 a +250, de +251 a +300 só com confirmação explícita, nunca acima de +300. Offsets negativos são recusados.
- `AmdAdlxOverdriveTransport` substitui o transporte por ADL. Com o Auto Tuning do Adrenalin ligado, recusa em vez de voltar a placa ao padrão de fábrica.
- `HardwareErrorMonitor`: erro WHEA ou TDR desfaz o ajuste na hora em que o evento chega, mesmo depois da confirmação do usuário.
- Vigia tenta desfazer 3 vezes, porque o driver leva um tempo para voltar de um TDR, e avisa quando não consegue.

**Nenhuma escrita foi executada na GPU.** Só as leituras foram conferidas numa RX 9070 XT.

## [1.6.3] - 2026-11-03

Reúne as correções planejadas para a 1.6.1, a 1.6.2 e a 1.6.3.

### Corrigido
- Engasgos causados pelo próprio app: `MemoryRelease.Trim` só compacta o heap do .NET e não força mais as páginas para o disco.
- O OTIMIZA só limpa a memória em espera. A RAM dos programas abertos não é mais tocada (`EmptyWorkingSet` saiu do app).
- Iluminação: fim da troca dupla de canais. O padrão é sempre RGB, porque o OpenRGB já converte na ponta do driver. Ordens escolhidas à mão continuam valendo.
- Handles: chaves de registro do DirectX fechadas na hora, e os objetos WMI liberados assim que o dado é lido, em todo o app.
- `UpdateRecentErrors` e `BuildOcGuide` registram a falha em vez de derrubar o app.

### Alterado
- Curvas de fan em `FanEngine`: um `PeriodicTimer` fora da janela lê as temperaturas, calcula e aplica. A janela só mostra o resultado, com a página de fans aberta.
- Com a página de fans fechada, a placa-mãe não é lida. O app na bandeja lê os sensores a cada 10 s, mesmo com curvas ativas.
- Página de iluminação: Controle Global e Dispositivos Conectados em cartões, com a ordem das cores sempre visível em cada aparelho.
- Efeitos de RGB: a cor é calculada fora do laço de LEDs e a ordem dos canais é resolvida uma vez.
- Menos alocação por quadro: `GetStats`, `CpuClocks`, `BackgroundCores` e `ClientDemoter`. O gráfico do overlay usa pontos congelados.

### Overclock (`Core/Oc`)
- `OcGate.RealHardwareEnabled = true`. **O app ainda não tem tela nem chamada para esses provedores, então nada muda para o usuário.** Não houve teste de escrita em hardware real.
- Transporte real: `PawnIoTransport` (SMU e MSR) e `HardwareMutex` (`Global\Access_PCI`).
- NVML: `nvmlDeviceSetClockOffsets`/`GetClockOffsets`, com a API antiga para driver sem elas.
- Vigia com `StartBackgroundMonitor` e `StopBackgroundMonitor`.
- Limites: VSOC de até 1,25 V na CPU AMD, 1,35 V na CPU Intel, NVIDIA em 0 ou de +100 a +300 MHz.
- Margem real lida do SMU no Zen 4 e no Zen 5. O Zen 3 recusa o ajuste, porque não tem leitura simples.

### Limitações conhecidas
- O módulo `IntelMSR` da LibreHardwareMonitorLib 0.9.6 só lê: o undervolt Intel falha sem aplicar nada até haver um módulo com escrita.

## [1.6.0] - 2026-11-03

### Adicionado
- Busca global (Ctrl+K) acha cada ajuste pelo nome, com ou sem acento.
- Badge APLICADO nos ajustes e contador de aplicados em Ajustes e Limpeza.
- Página Overclock: análise do setup (só leitura) e aviso de risco e garantia antes do primeiro ajuste manual.
- Iluminação: ordem de cores automática por fabricante em instalações novas, com a escolha manual no modo Avançado.
- Ajustes opcionais, fora do TURBO: `InterruptSteeringDisabled` e filas de mouse e teclado. Efeito não comprovado.
- TURBO: item informativo sobre Advanced Shader Delivery.
- SHIELD: lista de bloqueio de drivers vulneráveis e aviso sobre WinRing0.
- Configurações: painel de memória do app. Registro local com rotação (`thg.log`, nada é enviado).
- Janela "O que há de novo", uma vez por versão Major.Minor.
- Migração de configurações com número de versão no arquivo.

### Experimental (desligado nesta versão)
- `Core/Oc`: provedores de CPU AMD, CPU Intel, GPU NVIDIA e GPU AMD, limites rígidos e vigia de reversão.
  **Testado só com simulação. O app não chama esse código e nenhum build aplica overclock por ele** (`OcGate.RealHardwareEnabled = false`).
  Falta o transporte real do SMU e do MSR, a ligação com o ADLX e o teste em hardware. Fontes em [docs/oc-engenharia-reversa.md](docs/oc-engenharia-reversa.md).

### Alterado
- O app, o instalador e o título da release mostram só a versão `Major.Minor` (1.6). O terceiro número continua subindo por dentro, porque o auto-update depende dele, e aparece nas dicas, nos diagnósticos e nos relatórios de falha.
- Core parking pesa 1 no TURBO (era 3), com texto mais honesto. Textos de MMCSS e HAGS revistos.
- Ajustes de peso 0 desligados aparecem como informação no TURBO, não como problema.
- Memória devolvida ao Windows com a janela escondida há 30 s, fora de jogo e teste, no máximo a cada 10 min.
- Gargalo não coleta com a página fechada. Efeitos de RGB não alocam a cada quadro. Página OC lê registro de eventos e WMI fora da janela.

### Corrigido
- Byte NUL literal em `WindowsTweaks.cs`, que fazia o git e o ripgrep tratarem o arquivo como binário.
- Chips de teto de clock: estouro de `uint` quando o driver informa um clock máximo muito baixo.
- Carga de hardware protegida contra segunda execução, que duplicaria chips e motores de fundo.
- Cópia de ajuste ilegível no arquivo de configurações não derruba mais o ajuste.
- Handle de processo não liberado ao devolver memória.
