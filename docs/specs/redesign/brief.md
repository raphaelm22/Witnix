# Witnix: repaginada do layout (brief de produto, Atena, 2026-12-12)

## 0. Problema, usuário, sucesso

**Problema.** O Witnix já grava e transcreve bem, mas organiza as reuniões só por data e não parece um produto maduro na hora de achar, organizar e ler o que foi gravado.
**Usuário-alvo.** Profissional com várias reuniões por semana (clientes, 1:1, dailies) que volta dias ou semanas depois para achar uma decisão. Ao fim de alguns meses tem centenas de gravações.
**Hipótese a validar (ainda sem evidência de uso).** Pastas ajudam a achar mais que as tags que já existem, porque dão um lugar único e navegável. O protótipo precisa testar isso.

**Critérios de sucesso (verificáveis no protótipo e no app)**
1. Alternar Linha do tempo / Pastas: 1 clique ou 1 atalho, sem abrir Configurações, mantendo a gravação aberta.
2. A escolha do modo, as pastas abertas e a largura da barra voltam iguais após reiniciar.
3. Achar uma reunião pelo título em até 2 ações (hoje não dá: a busca só lê as falas).
4. Mover 10 gravações para uma pasta em até 3 ações.
5. A primeira fala aparece acima de 35% da altura da janela em 1240x800 (hoje, cerca de 48% no screenshot de 900 px).
6. Com 500 gravações, alternar o modo responde em menos de 200 ms.
7. Nenhum arquivo de áudio ou pasta de gravação é movido ou renomeado ao organizar.

**Nota:** o pedido fala em lista "do lado direito". No app a lista está à **esquerda**; à direita ficam as Notas. Assumi que é a lista da esquerda (ver Perguntas).

## 1. Diagnóstico do layout atual

Base: `docs/screenshots/*.png`, `MainWindow.axaml`, `MainViewModel.cs`, `TranscriptSearch.cs`. Os screenshots estão um pouco atrás do código (botões do cabeçalho e barra de notas diferem).

| # | O que não parece maduro | Evidência |
|---|---|---|
| D1 | Linha da lista pobre: título cortado, sem hora, pessoas ou tags; o resto só em tooltip | main-dark-pt-BR.png ("Planejamento da sprint ..."); `Subtitle` usado só como `ToolTip.Tip` |
| D2 | Ponto verde em todas as linhas: ruído sem legenda, estado só por cor | idem; `Ellipse.state.done` |
| D3 | Cabeçalho empilha selo, título, meta, tags, vozes, player e filtro antes do conteúdo | 1a fala em y~430 de 900; mínimo da janela 960x600 piora |
| D4 | Organização só por data; meses antigos viram uma lista longa sem recolher | `RebuildEntries`, `RecordingGroup.TitleFor` |
| D5 | Busca não olha título, notas nem tags; não destaca o termo; não agrupa por reunião; sem filtro de data ou pessoa | `TranscriptSearch.Text` lê só segmentos; search.png |
| D6 | Menu de contexto da linha oferece Localizar/Desfazer/Refazer e não oferece Renomear | `MainWindow.axaml` 692-702 |
| D7 | Seleção múltipla existe, mas é invisível e só serve para excluir | `SelectionMode="Multiple"`, `DeleteSelectedAsync` |
| D8 | Exclusão é definitiva ("Não dá para desfazer"), áudio incluso | `delete.one`, `Directory.Delete` |
| D9 | "Todas as gravações" + rótulo "GRAVAÇÕES" repetem a mesma coisa; tags ocupam um bloco fixo no rodapé (máx. 120 px) que não escala | screenshots; `MaxHeight="120"` |

**O que já é bom e não se mexe:** tema Dracula/Hero, conversa por turnos com avatares, player com waveform, esqueleto de carregamento, divisores arrastáveis, busca Ctrl+K no topo.

**Possível bug achado de passagem (só leitura de código, não reproduzido; Argos confirmar).** `RecordingSession` guarda o metadata em memória e o regrava no Stop (`StopAsync`); `Rename` e `SetTags` do Host escrevem direto no disco. Nome ou tag postos durante a gravação podem se perder no Stop. A pasta teria o mesmo problema.

## 2. Pastas + Linha do tempo

### 2.1 Decisão recomendada: pasta virtual, não pasta em disco

Cada gravação continua sendo `recording_AAAAMMDD_HHMMSS` direto na raiz. Entra uma chave `"folder": "Clientes/Acme"` no `metadata.json`. Um `folders.json` na raiz das gravações guarda pastas vazias e ordem. A árvore é a união dos dois (se o `folders.json` sumir ou corromper, as pastas com conteúdo continuam existindo).

| Critério | Virtual (recomendado) | Pasta real |
|---|---|---|
| Código que enumera só a raiz (UI, Host busca e recuperação, MCP) | não muda | 4 pontos viram recursivos |
| TalkTrack (mesma pasta) | continua vendo tudo; chave desconhecida é preservada, como as tags (confirmar no código dele) | gravações em subpasta somem para ele |
| Mover | grava 1 arquivo pequeno | falha com áudio aberto no player, job na fila ou gravação em andamento; `metadata.json` guarda caminhos absolutos; fila guarda o caminho |
| Sincronização (OneDrive etc.) | sobe só o metadata | renomear pasta pode reenviar o áudio ou duplicar em conflito |
| Perfis de voz | identificados pelo nome da pasta, não mudam | idem, se o nome não mudar |
| Desvantagem | o Explorer não mostra a hierarquia | o usuário vê a estrutura fora do app |

Se o usuário quiser ver a estrutura no Explorer, a resposta futura é "Exportar pasta", não mover os originais.

**Pasta x tag:** pasta é "onde mora" (uma só por gravação, hierárquica); tag é "do que trata" (várias). Nada de gravação em duas pastas.

### 2.2 Requisitos

**Must (v1)**
- R1. Controle segmentado no topo da barra lateral, "Linha do tempo | Pastas", sempre visível. Atalhos `Ctrl+1` e `Ctrl+2`.
- R2. O modo fica salvo (junto de `SidebarWidth` em `UiSettings`), assim como pastas expandidas. Padrão: Linha do tempo (quem atualiza não estranha).
- R3. Alternar mantém a gravação selecionada, visível e rolada até ela (no modo Pastas, expande os ancestrais), e mantém o filtro de tag.
- R4. Árvore com "Sem pasta" no topo (com contagem), pastas em ordem alfabética, gravações dentro por data (mais nova primeiro). Contagem inclui subpastas. Profundidade máxima: 3.
- R5. Criar: botão "Nova pasta", menu da pasta ("Nova subpasta") e "Mover para > Nova pasta...".
- R6. Renomear: F2 ou menu, edição na própria linha.
- R7. Mover: arrastar e soltar e também menu "Mover para..." com busca de pasta (todo arraste tem equivalente por teclado). Vale para seleção múltipla e para mover pastas.
- R8. Apagar pasta nunca apaga gravação: o conteúdo sobe para a pasta mãe (ou "Sem pasta"). A confirmação diz quantas gravações sobem. Não há "apagar pasta com as gravações" na v1.
- R9. Gravação nova (manual ou automática) cai em "Sem pasta", independentemente da pasta aberta. "Continuar gravação" fica onde está.
- R10. O cabeçalho da gravação mostra o caminho da pasta, clicável para mover. Funciona nos dois modos (na Linha do tempo a linha pode mostrar o nome curto da pasta).
- R11. Toda escrita passa pelo Host e é leitura-modificação-escrita: pasta, nome e tags postos durante gravação ou processamento sobrevivem ao Stop e ao fim do job.
- R12. MCP: `list_recordings` e detalhes mostram a pasta; `list_recordings` aceita filtro `folder` (inclui subpastas). A IA não cria nem move pastas.

**Should**
- R13. Busca mostra a pasta de cada resultado e permite "buscar só nesta pasta".
- R14. Desfazer (aviso com botão) após mover, renomear ou apagar pasta.

### 2.3 Casos de borda
- Nome: sem vazio, sem `/` ou `\`, até 60 caracteres, único entre irmãs ignorando maiúsculas (acento diferencia). Colisão ao mover ou renomear pasta: oferecer mesclar ou cancelar.
- Mover pasta para dentro dela mesma ou de descendente: bloqueado, com indicação no arraste. Estouro da profundidade 3: idem.
- Renomear pasta com N gravações reescreve N arquivos; se parar no meio (arquivo preso pela sincronização), a operação é repetível e o app avisa o que ficou para trás.
- Gravação em andamento, na fila ou processando: pode ser movida (R11).
- `metadata.json` somente leitura ou preso: erro visível, a linha volta ao lugar.
- Valor `folder` inválido (editado à mão, profundidade maior): normalizar na leitura, nunca esconder a gravação.
- Trocar a pasta raiz nas configurações: a árvore é a da nova raiz (o `folders.json` viaja com ela).
- Filtro de tag ativo no modo Pastas: ocultar pastas sem resultado e expandir as que têm.
- Modo busca: resultados substituem a árvore ou a lista; ao limpar, volta o modo e a posição anteriores.
- Estados vazios: nenhuma pasta (explicar e oferecer criar), pasta vazia, nenhuma gravação.
- Barra em 220 px com 3 níveis: recuo pequeno (12 px por nível), título continua legível, tooltip completo.
- "Gravando agora" permanece fixo no topo nos dois modos.

### 2.4 Fora de escopo
Pastas reais em disco; gravação em várias pastas; pastas compartilhadas; ícone ou emoji por pasta; ordenação manual de gravações.

## 3. Ideias novas

Esforço: P = até 2 dias, M = até 1 semana, G = mais (estimativa sobre o código atual, sem medição).

### Entra na repaginada (em ordem de prioridade)

| # | Ideia | Valor | Esforço | Base no código |
|---|---|---|---|---|
| I1 | Pastas + alternância de modo (seção 2) | organizar e navegar | M/G (árvore nova em Avalonia, arraste) | `Entries`, chave extra no metadata |
| I2 | Linha da lista em 2 níveis: título; hora, duração, avatares e tags. Ponto só para exceção (gravando, na fila, sem texto) | lista escaneável, visual limpo | P/M (avatares exigem ler falantes: cache) | `RecordingItem`, cores de falante |
| I3 | Cabeçalho compacto: meta, pasta, tags e vozes em uma faixa; player fixo e fino ao rolar | mais conversa na tela, cara de produto maduro | M | header atual do XAML |
| I4 | Busca que acha títulos, notas e tags, destaca o termo e agrupa por reunião | achar em segundos | P/M | `TranscriptSearch`, `Fold` |
| I5 | Barra de ações na seleção múltipla (mover, tag, excluir) e menu da linha refeito (Renomear, Mover; sem Desfazer/Refazer) | organizar em lote, descobrível | P | `SelectionMode` já é múltiplo |
| I6 | Excluir manda para a Lixeira do Windows | confiança: nada some por um clique | P/M | `DiscardFolder`/`Delete` |
| I7 | Tempo de fala por pessoa: barra fina junto das vozes | "brilha os olhos" e informa | P | `Speakers` já calculado no MCP |
| I8 | Recolher a barra lateral (`Ctrl+B`) e grupos de data recolhíveis | foco na leitura | P | `SidebarColumn`, `RebuildEntries` |

### Logo depois

| # | Ideia | Valor | Esforço | Base |
|---|---|---|---|---|
| I9 | Arquivar por série: "Reuniões com este nome vão sempre para Clientes/Acme?" (pergunta após a 1a movida; regra visível e removível) | pastas que se mantêm sozinhas | M | `MeetingTitle` já nomeia pela reunião |
| I10 | Ctrl+K como paleta: pular para reunião, pasta, pessoa ou ação | rapidez, sensação profissional | M | caixa de busca no topo |
| I11 | Filtros por pessoa e período; visão "reuniões com Fulano" | pergunta comum que hoje não tem resposta | M | `speaker_names.json` |
| I12 | "Perguntar à IA": copia um pedido pronto com o id da reunião (ata, ações) | mostra o diferencial MCP a quem não sabe usar | P | servidor MCP |
| I13 | Exportar/copiar como Markdown (ata com falantes e notas) | levar para Teams, e-mail, wiki | P | export TXT, `MarkdownView` |
| I14 | Waveform colorida por falante | navegar o áudio por pessoa; muito visual | M | `WaveformBar`, segmentos |
| I15 | Fixar gravações e pastas | acesso ao que está em curso | P | metadata |

### Mais tarde, só com demanda
- Tela "Início" (hoje, na fila, recentes): M. O app já abre na última gravação; não provou problema.
- Mini janela flutuante durante a gravação: M. Bom, mas é outro assunto, não o layout principal.
- Pastas inteligentes (filtro salvo): M. Depende de I11.

### Não fazer
- Chat ou resumo com LLM embutido: G, pesa a instalação e duplica o MCP.
- Nuvem, contas, compartilhamento: contraria a promessa de privacidade.
- Integração com calendário: exige conta e rede; o nome já vem da janela do Teams.
- Terceiro modo (calendário, kanban): mais chrome sem pergunta respondida.
- Temas ou layout customizáveis: custo de manutenção, pouco valor.

### Fatiamento sugerido
1. Refresh visual: I2, I3, I5, I7, I8 (valor visível, sem mudar dados).
2. Pastas: I1 + MCP (R12) + correção do R11, e I6.
3. Busca: I4. Depois I9 e I10.

Se for preciso cortar: I7 e I8 saem primeiro.

## 4. Orientações para a Íris (protótipo)

Fidelidade: tokens e ícones atuais (`App.axaml`, `docs/design/icons`), temas Dracula e Hero, 1240x800 e 960x600, textos em pt-BR, dados com volume realista (60+ gravações, títulos longos, 3 níveis, reuniões sem título).

**Telas e estados**
1. Linha do tempo nova (I2), com grupos recolhíveis.
2. Pastas: árvore expandida, "Sem pasta", pasta vazia, primeiro uso sem nenhuma pasta.
3. Leitura com cabeçalho compacto, rolada (player fixo) e não rolada; notas ao lado e como aba.
4. Gravando agora, nos dois modos.
5. Busca com termo destacado, agrupada, com pasta.
6. Seleção múltipla com barra de ações.
7. "Mover para..." (seletor com busca e criar pasta).
8. Menus de contexto de gravação e de pasta; confirmação de apagar pasta; aviso com Desfazer.
9. Barra lateral recolhida e na largura mínima (220 px).

**Interações que precisam funcionar**
- Trocar de modo (clique e `Ctrl+1/2`) com a mesma gravação selecionada.
- Criar, renomear (F2) e mover por arraste, com destino realçado e destino inválido.
- Expandir e recolher; filtro de tag nos dois modos.

**Roteiro de validação com o usuário**
(a) "Ache a reunião da Acme da semana passada"; (b) "Crie Clientes/Acme e mova três reuniões"; (c) "Volte para a linha do tempo"; (d) "Onde você procuraria a gravação que acabou de fazer?". Perguntar no fim: usaria pasta, tag ou busca?

**Vale mostrar lado a lado:** linha da lista em 1 e em 2 níveis (densidade); controle de modo como segmentado com texto ou só ícones (recomendo texto).

## 5. Perguntas que só o usuário decide

1. **Pasta virtual ou real no disco?** Recomendo virtual (2.1). Real só se ver a estrutura no Explorer for indispensável, ao custo de compatibilidade com o TalkTrack e de sincronização.
2. **A lista que você citou é a da esquerda?** Assumi que sim. Se a ideia é levá-la para a direita, recomendo manter à esquerda (as Notas já ocupam a direita).
3. **Gravação nova: sempre "Sem pasta" ou na pasta aberta?** Recomendo "Sem pasta" (previsível, inclusive na gravação automática), com I9 em seguida.
4. **Até onde vai a repaginada?** Recomendo barra lateral e cabeçalho da leitura (fatias 1 e 2), mantendo cores e identidade atuais.
5. **Excluir pela Lixeira?** Recomendo sim. Contrapartida: o áudio continua no disco até esvaziar a Lixeira, o que importa para quem apaga por privacidade.

## Riscos em aberto
- TalkTrack preservar a chave `folder` ao regravar o metadata: não verificado (código não está nesta máquina em `D:\Projetos\dotnet\Pessoal`).
- Árvore com arraste e virtualização em Avalonia NativeAOT: Dédalo avaliar antes de estimar fechado.
- `ReloadRecordings` lê todos os metadata na thread da UI: medir com 500 gravações.
