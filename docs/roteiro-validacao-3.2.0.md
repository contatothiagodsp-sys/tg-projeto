# Roteiro de validação em produção (3.2.0)

Esta versão foi publicada direto no canal estável por decisão do dono (2026-12-11) e reúne as **Fases 1 a 5** e as medições da **Seção 8**. Marque cada caixa `[ ]` depois de ver acontecer no PC real (referência deste PC: AMD RX 9070 XT; os itens exclusivos de NVML estão marcados como **(só com placa NVIDIA)**).

Ordem sugerida: do que só lê e não altera o sistema até o que mexe em hardware e drivers, e por último o que desfaz.

---

## 1. Conferência inicial, abertura e consumo (Seção 8)

- [ ] Abra o **tHg Optimization**, clique em **Configurações** no menu lateral e confira no topo o texto **`Versão instalada: 3.2.0`** (e na barra lateral `v3.2.0`).
- [ ] Com o app aberto há cerca de **60 s**, vá em **Configurações › Log** (ou abra o log em `%ProgramData%\tHgOptimization\thg.log`) e anote os valores reais deste PC para comparar com a medição do CI sem GPU (`1648 ms` / `109 MB`):
  - linha **`Primeira pintura: ... ms`**;
  - linha **`[memória] ... cache Skia=.../12.0 MB, fontes Skia=... MB`** (com GPU real ativa).
- [ ] Olhe para a área de notificação (bandeja do Windows) e confira que o ícone do **tHg Optimization** aparece logo após abrir, com a dica mostrando temperaturas e estado do GAME BOOST, e que os **Alertas em segundo plano** estão ativos (conforme a opção em `Configurações` e no menu da bandeja). *(Nota: o adiamento artificial da bandeja de `800bc04` foi revertido em `443cb1a` após medição no CI.)*

## 2. Fase 0 (base da 3.1.3)

- [ ] Execute também os blocos aplicáveis do roteiro da versão anterior em [roteiro-validacao-3.1.3.md](roteiro-validacao-3.1.3.md) (atalhos globais, busca `Ctrl+K`, fans, LCD Studio, aviso de regressão após driver, OpenRGB e Central de Restauração).

## 3. Fase 5 — Interface em ViewModels, WMI centralizado e leituras nativas

### Páginas e ViewModels (navegação e leitura sem alterar nada)
- [ ] **Início (Painel):** clique em **Início**; deve exibir cartões de CPU, GPU, RAM e FPS ao vivo com gráficos sparkline, estado do cofre, estado do agente (`ThgAgent ativo como administrador`) e estado do GAME BOOST.
- [ ] **Jogos:** clique em **Jogos** e percorra todas as abas (**Biblioteca**, **Medir e comparar**, **Histórico inteligente**, **Competitivo**, **GAME BOOST**); nenhuma aba pode travar ou cortar texto.
- [ ] **Otimizar:** clique em **Otimizar** e abra cada aba (**Ajustes**, **TURBO**, **SHIELD**, **Limpeza**, **Inicialização**, **Apps**, **DDU**, **Restaurar**); todas devem carregar listas/estados sem erro.
- [ ] **Meu PC:** clique em **Meu PC** e abra todas as abas (**Sensores**, **Fans**, **Sistema**, **Processador**, **Memória**, **Placa de vídeo**, **Discos**, **Rede & Latência**); verifique filtros/busca nos sensores ao vivo.
- [ ] **Configurações:** confira troca de tema (`Escuro`, `Obsidian`, `Claro`, `Sistema`), lista de atalhos globais, estado do agente, opções de bandeja/alertas e leitura de memória.

### WMI centralizado (`Infrastructure/Wmi.cs`) e leituras nativas
- [ ] **Meu PC › Sistema e Processador:** clique em **Sistema** e **Processador**; fabricante e modelo do PC, placa-mãe, BIOS, nome/clock/núcleos/threads da CPU e RAM instalada devem aparecer completos e coerentes com o hardware real, sem travar a tela.
- [ ] **Otimizar › TURBO:** clique em **TURBO** e rode a auditoria; deve checar memória, arquivo de paginação, disco do sistema, GPU/Resizable BAR e drivers AMD sem erros WMI.
- [ ] **Otimizar › SHIELD:** clique em **SHIELD** e rode a auditoria; antivírus (SecurityCenter2), Defender, TPM 2.0, Device Guard (VBS/HVCI), BitLocker, pontos de restauração, compartilhamentos e conta Convidado devem aparecer sem erros.
- [ ] **Otimizar › DDU:** clique em **DDU (Drivers)**; deve listar pacotes de driver instalados e prontidão do BitLocker/PIN para Modo de Segurança sem abrir processo externo.
- [ ] **Testes › Diagnóstico:** clique em **Testes › Diagnóstico** e gere um pacote/relatório; o inventário de drivers e sistema deve ser incluído sem falha.

## 4. Fase 4 — Rede, TURBO extras, Razer, alertas, backup, assistente e bandeja

- [ ] **Rede (`Meu PC › Rede & Latência`):** clique para medir ping até os datacenters de jogos e comparar servidores DNS; opcionalmente troque o DNS e use o botão para voltar ao DNS anterior.
- [ ] **TURBO extras (`Otimizar › TURBO`):** confira a detecção de monitores (taxa em uso vs máxima), VRR (FreeSync/G-SYNC), estado do HDR e abra os guias (X3D, BIOS, RAM, HAGS, timer). Se testar subir a taxa do monitor para o máximo, confirme o diálogo ou aguarde a reversão automática.
- [ ] **Menu da bandeja:** clique com o botão direito no ícone do tHg na bandeja e teste **Ir para** (cada área), alternar **Alertas em segundo plano**, **Limpar memória RAM agora**, **Overlay de FPS** e **Abrir tHg Optimization**.
- [ ] **Alertas em segundo plano:** deixe ligado em **Configurações** (ou no menu da bandeja); ao rodar um stress prolongado ou ter alerta de saúde de disco, o aviso toast deve respeitar o intervalo e os limites configurados.
- [ ] **Backup das configurações (`Configurações`):** clique em **Exportar configurações**, salve um `.json` na Área de Trabalho e teste **Importar configurações** (ou valide a prévia) para confirmar que preferências e perfis são restaurados sem sobrescrever backups locais de hardware.
- [ ] **Razer Chroma (`Periféricos › RGB`):** se tiver periférico Razer com o Synapse e Chroma Connect abertos, clique em **Procurar controladores** e confirme se o dispositivo Razer é detectado e responde às cores.
- [ ] **Assistente da primeira abertura (opcional em VM/pasta limpa):** numa instalação nova (sem configuração prévia), ao abrir a janela principal pela primeira vez o assistente deve fazer as 3 perguntas (boas-vindas/alertas, bandeja, medir antes de mudar) e navegar para `Testes` ou `Otimizar › TURBO`.

## 5. Fase 1 — Testes completos, GPU stress, benchmarks e cartão

- [ ] **Stress com GPU (`Testes › Stress`):** marque **CPU + RAM + GPU** (ou só **GPU**), escolha duração curta (ex.: 10 min ou pare antes) e clique em **Iniciar**; o worker de GPU (`--bench-worker`) deve abrir separado, manter a interface fluida, desenhar o gráfico de temperatura CPU/GPU e parar limpo ao clicar em **Parar**.
- [ ] **Teste por núcleo (`Testes › Stress`):** inicie o **Teste por núcleo**; a carga deve percorrer núcleo a núcleo conferindo os cálculos e exibir o resultado por núcleo sem erros.
- [ ] **Cena de jogo na GPU (`Testes › Benchmarks`):** rode a **Cena de GPU** (1080p e/ou 1440p); deve concluir com pontuação/FPS, salvar no histórico e comparar com a referência de PCs iguais.
- [ ] **Cartão PNG (`Testes › Benchmarks`):** após um benchmark, clique em **Compartilhar / Cartão**; deve gerar e abrir o PNG na pasta `Imagens\tHg Optimization` com a nota e o resumo do hardware.

## 6. Fase 2 — Jogos, PresentMon, Lab A/B, gargalo, Jogar… e travamentos

- [ ] **Gargalo ao vivo (`Jogos › Medir e comparar`):** inicie a leitura ao vivo durante um jogo ou janela 3D; deve atualizar a cada segundo indicando o limitador (GPU/CPU/VRAM/RAM), a distribuição e permitir **Exportar CSV**.
- [ ] **Medição e Performance Lab A/B (`Jogos › Medir e comparar`):** com um jogo aberto, faça capturas A e B de 30 s pelo PresentMon; o Lab deve calcular Avg FPS, 1% low, P99, latência do clique à tela e dizer se a diferença é estatisticamente real ou ruído.
- [ ] **Jogar… por loja fora da Steam (`Jogos › Biblioteca`):** selecione um jogo da **Epic**, **Xbox**, **GOG** ou **Riot**, clique em **Jogar…** e configure opção de janela/plano/GPU dedicada; o jogo deve abrir **sem elevação de administrador** (CsWin32 `Unelevated`) e reverter os ajustes temporários ao fechar.
- [ ] **Analisar travamentos (`Testes › Diagnóstico`):** clique em **Analisar travamentos ("Por que meu PC travou?")**; deve ler os últimos 30 dias de eventos (41, 6008, 1001, WHEA, TDR) e minidumps e apresentar o diagnóstico em português (idealmente em um PC que já teve queda recente).

## 7. Fase 3 — Teste de VRAM, verificador e Overclock com travas

- [ ] **Teste de VRAM (`Testes › Overclock`):** selecione a RX 9070 XT e clique em **Testar VRAM**; o worker separado (`vram`) deve testar blocos de 128 MB sem travar a interface e reportar passadas e 0 erros.
- [ ] **Verificador de estabilidade (`Testes › Overclock`):** rode uma verificação curta (5 min) em CPU+RAM ou GPU; deve monitorar erros WHEA e TDR e registrar o resultado com sua descrição no histórico.
- [ ] **(Só com placa NVIDIA) Energia e teto (NVML):** aplique um limite de energia ou teto de clock e observe o diálogo **"Manter este ajuste?" (20 s)**:
  - na primeira vez, deixe o contador de **20 s expirar sem responder** → o ajuste deve voltar automaticamente ao original;
  - na segunda vez, confirme **"Manter"**, salve no **Perfil 1**, marque aplicar ao abrir, feche e reabra o app → o Perfil 1 deve ser reaplicado na abertura.

## 8. CsWin32 — Recursos nativos e ações em sessão/periféricos

- [ ] **Atualização / assinatura (`Configurações`):** clique em **Verificar atualização**; deve informar que você já está na versão mais nova (`3.2.0`) sem erros de rede/certificado.
- [ ] **Barra de tarefas que se esconde (`Otimizar › Ajustes` / `TURBO`):** verifique se o ajuste/comportamento de ocultar a barra de tarefas responde corretamente pelo `SHAppBarMessage` sem travar o Explorer.
- [ ] **Troca de taxa de atualização (Hz) (`Otimizar › TURBO` ou `GAME BOOST`):** se tiver monitor com múltiplas taxas, aplique a taxa máxima (ou entre no jogo com GAME BOOST); a tela deve trocar para a taxa configurada e restaurar ao reverter.
- [ ] **RGB / Fans / LCD (`Periféricos` e `Meu PC › Fans`):** verifique detecção HID/USB (Lian Li / AULA / TURZX), ajuste uma curva ou cor de teste e confirme comunicação sem erro.
- [ ] **Limpeza de USB (`Periféricos › USB`):** consulte a lista de dispositivos fantasma/portas COM; se testar remover um dispositivo fantasma inativo, deve concluir sem erros de `SetupDi*`.
- [ ] **GAME BOOST (`Início` ou `Jogos`):** ligue o **GAME BOOST**, abra um jogo e confira que os ajustes em sessão aplicam (núcleos preferidos/X3D, energia, pausa de varredura Wi-Fi via `WlanBoost`) e são revertidos ao fechar o jogo ou desligar o Boost.
- [ ] **Jogos › Competitivo (`Jogos › Competitivo`):** confira os itens reversíveis (e perfis NVIDIA se aplicável); se clicar em **Preparar agora**, teste em seguida **Desfazer tudo**.

---

## 9. Desfazer no fim e conferência de restauração

- [ ] Abra **Otimizar › Restaurar**, confira todos os grupos marcados como alterados pelo teste (GAME BOOST, Ajustes, Competitivo, DNS, Monitores, Fans) e clique em **Desfazer** por grupo ou **Desfazer tudo**; todos devem voltar a **`Original`** e permanecer originais após reiniciar o PC.

---

## Como relatar uma falha

1. Abra **Configurações › Log** e ative o **Modo de depuração** (equivalente a `THG_DEBUG_LOG=1`).
2. Repita exatamente a ação que falhou.
3. Clique para abrir/copiar o arquivo `thg.log` (ou gere um pacote em **Testes › Diagnóstico**, que já mascara nome de usuário e nome do PC) e anexe o trecho com data/hora ao relato no GitHub.

## Como voltar para a 3.1.3

> [!NOTE]
> **Não existe uma release fixa separada para a `3.1.3` no GitHub**: a versão `3.1.3` existia apenas na tag flutuante `latest`, que foi substituída ao publicar a `3.2.0`. As únicas releases fixas antigas mantidas no GitHub são `v3.0.1` e `v3.0.0`.

Se precisar voltar exatamente para a `3.1.3`, existem duas opções:
1. **Recompilar localmente** a partir do commit `4fe1289` (`git checkout 4fe1289`) e publicar/instalar; ou
2. **Baixar uma release fixa anterior** (`v3.0.1` ou `v3.0.0`) na página de Releases do repositório caso queira apenas um instalador pronto antigo (lembrando de desfazer os ajustes antes na Central de Restauração).
