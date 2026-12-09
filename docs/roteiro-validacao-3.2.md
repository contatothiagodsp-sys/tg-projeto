# Roteiro de validação no PC real (3.2, ainda sem número de versão)

Tudo o que está aqui compila e passa nos testes automáticos. **Nada disso foi aberto num PC de verdade.** Marque cada item depois de ver acontecer. Se algo falhar, abra `Configurações › Log`, ligue o modo de depuração e repita: os `catch` que antes ficavam mudos agora deixam uma linha `DEBUG` com o nome do arquivo.

Ordem sugerida: do que não mexe em nada (atalhos, busca) até o que mexe no hardware (fans, LCD) e por último o que desfaz (Central de Restauração).

---

## 1. Atalhos globais (o que tinha sumido na migração para o Avalonia)

- [ ] Abra o tHg. Em `Configurações › Atalhos globais` aparecem os cinco: overlay `Ctrl+Shift+O`, GAME BOOST `Ctrl+Shift+F9`, limpar RAM `Ctrl+Shift+F8`, mostrar/esconder `Ctrl+Shift+F7`, medir jogo `Ctrl+Shift+F10`.
- [ ] Nenhum aparece como "em uso por outro programa". Se algum aparecer, anote qual programa (Discord, GeForce Experience, MSI Afterburner são os suspeitos de sempre).
- [ ] Com o tHg minimizado na bandeja: `Ctrl+Shift+F7` traz a janela; de novo, esconde.
- [ ] `Ctrl+Shift+O` liga e desliga o overlay (precisa do agente instalado).
- [ ] `Ctrl+Shift+F8` limpa a RAM e mostra o aviso com quanto liberou.
- [ ] `Ctrl+Shift+F9` liga o GAME BOOST; de novo, desliga. O ícone e o menu da bandeja acompanham.
- [ ] **Dentro de um jogo em tela cheia**, `Ctrl+Shift+F10`: um bipe no início, outro 30 s depois. Em `Jogos` aparece "Última medição" com FPS médio, 1% low e o nome do jogo. Se não houver jogo detectado, ele mede a janela em primeiro plano.
- [ ] O menu da bandeja mostra o atalho ao lado de cada item.
- [ ] Trocar um atalho: clique na tecla, aperte `Ctrl+Alt+P`. Ele passa a valer na hora, sem reiniciar. `Padrão` volta ao original; `Desligar` tira.
- [ ] Tente gravar `F12`, `Alt+F4` ou só uma letra: o tHg recusa e explica.
- [ ] Feche e abra o tHg: os atalhos trocados continuam.
- [ ] Dentro da janela: `Ctrl+1` a `Ctrl+7` trocam de área; `Ctrl+K` abre a busca.

## 2. Busca e textos

- [ ] Busque "atalho", "beta", "restaurar", "lcd", "turzx": cada um leva à área certa.
- [ ] Busque "razer" ou "lab a/b": não aparece nada (não existe na interface).

## 3. Canal beta

Só dá para conferir depois de publicar algo pelo branch `beta`.
- [ ] Com "Receber versões de teste (beta)" **desligado**, `Verificar atualização` só oferece a estável.
- [ ] Com ele **ligado** e uma pre-release `beta` mais nova que a instalada, o tHg oferece a beta e instala.
- [ ] Desligar de novo não rebaixa a versão (a próxima estável mais nova é que chega).

## 4. Fans (Meu PC › Fans)

**Antes:** deixe o HWiNFO ou o software da placa aberto para ver a rotação por outra fonte.
- [ ] A aba lista as saídas da placa-mãe (precisa do PawnIO) e, se houver, as da controladora Lian Li UNI FAN TL.
- [ ] Escolha "Silencioso" numa saída: a rotação muda em poucos segundos e acompanha a temperatura.
- [ ] Arraste um ponto da curva: a saída segue a curva nova.
- [ ] `Testar 10 s`: vai a 100% e volta sozinha.
- [ ] Feche a aba e jogue um pouco: as curvas continuam valendo, e o jogo não engasga (a placa-mãe só é lida com a aba aberta).
- [ ] **Feche o tHg:** todas as fans voltam ao controle da BIOS ou do hub.
- [ ] Reabra o tHg: as curvas salvas voltam a valer sem abrir a aba.
- [ ] (Opcional, com cuidado) Sem leitura de temperatura por 15 s, as saídas vão a 100% e aparece o aviso.

## 5. LCD Studio (Periféricos)

- [ ] `Procurar telas` encontra cada tela conectada (TURZX, Turing serial, Lian Li TL LCD) e diz qual é.
- [ ] Escolha uma imagem: a prévia aparece; `Aplicar nesta tela` mostra na tela física.
- [ ] Um GIF anima na tela.
- [ ] Marque CPU e GPU: os números aparecem por cima e, com "Atualização contínua", mudam sozinhos.
- [ ] Brilho e rotação mudam a tela de verdade.
- [ ] Desplugue e replugue a tela: `Reconectar` volta sem reiniciar o tHg.
- [ ] Com o GAME BOOST ligado, a atualização fica mais espaçada (para não pesar no jogo).
- [ ] Feche o tHg: a porta COM fica livre (o software do fabricante consegue abrir).

## 6. Aviso de piora depois de atualizar

- [ ] Jogue um jogo por ao menos 10 min com o GAME BOOST (ou só com o tHg aberto). Atualize o driver de vídeo. Jogue o mesmo jogo de novo por 10 min.
- [ ] Se o FPS caiu mais de 10% (ou subiu), chega um aviso dizendo de quanto para quanto e o que fazer. Com diferença pequena, não chega nada.

## 7. Central de Restauração (Otimizar › Restaurar) — por último

**Antes:** crie um ponto de restauração do Windows.
- [ ] A aba lista cada grupo com "Original" ou com quantos valores estão guardados. Bate com o que você aplicou (TURBO, SHIELD, DNS, perfis NVIDIA…).
- [ ] Com o GAME BOOST ligado, ele aparece como alterado; `Desfazer` desliga o Boost.
- [ ] Com uma fan em curva, `Desfazer` em "Curvas de fan" devolve à BIOS na hora.
- [ ] `Desfazer` num grupo só (ex.: DNS): o grupo vira "Original" e os outros ficam como estavam.
- [ ] `Desfazer tudo` pede confirmação, desfaz e diz se algo não voltou. Rode de novo: tudo "Original".
- [ ] Depois de reiniciar o PC, os ajustes desfeitos continuam desfeitos.
- [ ] Rodando sem administrador, o que precisa de administrador aparece como "não voltou" (e continua guardado), sem travar.

## 8. OpenRGB (segurança)

- [ ] Com internet normal, `Instalar OpenRGB` funciona como antes.
- [ ] (Opcional) Com o Codeberg bloqueado no firewall só para a API, a instalação recusa com a mensagem do SHA-256 em vez de instalar o pacote reserva sem conferir.

---

Quando um bloco inteiro passar, avise: aí o README e o CHANGELOG podem dizer que ele foi conferido em uso real.
