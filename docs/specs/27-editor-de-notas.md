---
title: "Escrever e formatar as notas sem ver Markdown"
type: feature
status: review
risk: high
created: 2026-12-23
baseline: "1c5436c"
plan: docs/specs/plan.md#27
---

## Intent
**Problem:** As notas aparecem formatadas, mas para formatar é preciso saber Markdown: um clique mostra o texto com `#`, `**` e `- [ ]`, e não há botões.
**Approach:** Em duas etapas, com uma barra fixa acima do texto nas duas. O arquivo continua `notes.txt`, em Markdown.
1. **Feita (PR #88):** um clique nas notas abre um editor formatado no lugar da caixa de texto cru; ao sair, volta a visualização de leitura, que mostra as imagens.
2. **Feita em 2026-12-29:** uma visão só, `NotesEditor`, sempre formatada, onde se lê e se escreve. `MarkdownView` saiu.

Protótipo aprovado: `notas/prototipo.html` (Íris; https://claude.ai/artifact/R7Pmi66vpHf7PS48pdNqzs).

## Dependência
O editor é o `MarkdownEditor` do Mavalonia (Apache-2.0), no pacote do autor, versão 0.43.0, guardado em `build/nuget`: as versões com tarefas (0.42.0, com o nosso PR https://github.com/mlidbom/Mavalonia/pull/2) e imagens (0.41.0) no editor só estão no feed dele, e o nuget.org para na 0.14.3. É uma exceção à regra das duas semanas (decisão do usuário em 2026-12-28).

Uma imagem é mostrada quando o aplicativo define `MarkdownEditor.LoadImage`: é o que permitiu a etapa 2.

Provado em 2026-12-23, num app de teste em NativeAOT (Windows, Avalonia 12.2.2, Mavalonia 0.14.3): publica sem aviso de trimming; carregar não altera o texto; negrito, lista e desfazer funcionam; apagar ao lado de um negrito não mostra `*`. Custo: cerca de 17 MB. Sem teste no macOS.

## Boundaries
**Always:**
- O que não foi editado fica no arquivo byte a byte como estava. Abrir e sair não grava.
- O que um agente ou uma captura de tela acrescenta durante a edição entra no fim, sem mover o cursor nem perder o desfazer.
- Os botões não tiram o foco nem a seleção das notas.
- As cores vêm dos tokens do app, nos dois temas.

**Never:**
- Mostrar o Markdown cru no painel: saem o olho, o lápis e a caixa de texto. O Markdown sai por "Copiar como Markdown" (item 26). Vale também para as imagens.
- Mudar o formato do arquivo, o contrato com o Host ou a ferramenta `add_notes`.
- Carregar imagem da internet ou de fora da pasta da gravação.

## Edge cases
| Scenario | Input/State | Expected | Error handling |
|---|---|---|---|
| Notas vazias | cursor nas notas | texto de exemplo até digitar; a barra funciona | — |
| Painel estreito | 260 a 340 px | o que não cabe vai para "⋯"; a barra não quebra linha | — |
| Seleção com estilos diferentes | título e texto | o estilo mostra "Misto"; aplicar vale para todos | — |
| Título selecionado | botão negrito | desabilitado: o título já é negrito | — |
| Captura de tela | `![](arquivo.png)` | a imagem, com até 520 px de altura; um clique abre no programa de imagens | arquivo ausente ou fora da pasta da gravação: o nome, em itálico, que não abre nada |
| Sair das notas | foco vai para outra parte da janela | salva; menus da barra, o link e trocar de janela não contam como sair | — |
| Bloco de um agente | `── Resumo · … ──` | um título pequeno sob uma linha; com o cursor nela, a linha como está escrita | — |
| Colar uma imagem | imagem copiada, ou arquivos de imagem copiados | vai para `screenshots/` da gravação e aparece no cursor; num bloco de código, depois dele. Com texto junto (células do Excel), cola o texto | não deu para salvar: o motivo, no aviso de erro da janela |
| Tarefa feita | `- [x] texto` | riscada e esmaecida; com o cursor nela, só riscada | — |
| Clique em hora, link ou imagem | ninguém escrevendo | abre ou toca, e o foco fica onde estava | — |
| Barra | ninguém escrevendo | não mostra estado; um botão age onde o cursor ficou ou, se ninguém clicou, no fim | — |
| Hora dentro da duração | `(00:53)` | link que toca dali; vale `NoteTimes.Find` | sem áudio: texto comum |
| Link | `http`, `https`, `mailto` | um clique abre no navegador | outro protocolo não abre |
| Atalhos da janela | foco nas notas, nada a desfazer, Ctrl+Z | nada acontece; não desfaz a conversa | — |
| Arquivo preso | outro programa o segura | como hoje: o que foi digitado fica, "Não salvas" | — |

## Code map
- `src/Witnix.App/Views/MainWindow.axaml`: painel de notas (`NotesFormat`, `NotesEditor`). `MainWindow.axaml.cs`: `OnInsertTime`, `OnNotesLostFocus`, `ShowNoteTime`, `ShowLastAddedNotesAsync` e `Typing`, que diz se as teclas são do texto.
- `src/Witnix.App/ViewModels/RecordingViewModel.cs`: `Notes`, `LoadNotes` e `SaveNotesAsync` guardam a regra de não perder o que foi digitado; manter.
- `src/Witnix.App/Views/NotesEditor.axaml.cs`: o texto, as marcas (horas, links, títulos, tarefas feitas), os cliques e a rolagem. `NotesEditor.Ink.cs`: o que é desenhado por cima do texto e os acessos ao que o editor não expõe. `NotesPictures.cs`: as imagens, só da pasta da gravação.
- `src/Witnix.Core/Recordings/NotesFormat.cs`: `TitlesAndTasks` acha os títulos do que foi acrescentado e as tarefas.
- `src/Witnix.Core/Recordings/NoteTimes.cs`: `Find` já devolve a posição no texto, que é o que `MarkdownEditor.Links` pede.
- Não tocar: `HostCore.SaveNotes`, `AddedNotes`, `MeetingNotes`.

## Tasks
- [x] `build/nuget`, `nuget.config`, `Directory.Packages.props`, `THIRD-PARTY-NOTICES.md`: Markdig 1.6.0, o pacote do fork e as dependências dele, com as licenças.
- [x] `src/Witnix.Core/Recordings/NotesFormat.cs` e testes: sobre o texto e a seleção, dizer o estado (estilo, negrito, lista, tarefa) e aplicar título, subtítulo, tarefa, citação, linha e link. O Mavalonia já aplica negrito, itálico, riscado, código e listas.
- [x] `src/Witnix.App/Views/NotesEditor.axaml(.cs)`: o `MarkdownEditor` ligado a `Notes`; texto acrescentado no fim entra como inserção, não como troca do documento; imagens, horas e links.
- [x] `src/Witnix.App/Views/NotesFormatBar.axaml(.cs)`: a barra, o "⋯" conforme a largura, estados, dicas com atalho, navegação por setas.
- [x] `src/Witnix.App/Theming/Icons.axaml`: ícones novos do protótipo, em 16 px na barra.
- [x] `src/Witnix.App/Views/MainWindow.axaml(.cs)`: troca o painel; inserir hora vai para a barra; Ctrl+B é negrito com o foco nas notas; `OnKeyDown` trata o editor como caixa de texto.
- [x] `src/Witnix.App/Assets/i18n/en.json` e `pt-BR.json`: textos novos; tirar os que ficarem sem uso.
- [x] `tests/Witnix.App.Tests/MainWindowTests.cs` e `FinishingTests.cs`: refazer os testes que usam `NotesBox` e os botões que saem.
- [x] `README.md`, `docs/screenshots`: a frase sobre as notas e as capturas.
- [x] Etapa 2: `NotesEditor`, `NotesEditor.Ink.cs`, `NotesPictures.cs` e `NotesFormat.TitlesAndTasks`; sai `MarkdownView.cs`, com `EditingNotes`, `ShowNotesView` e `ShowNotesEditor`.
- [x] Etapa 2: testes da leitura refeitos sobre o editor (`NotesPanel.cs`), e novos para imagens, títulos, riscado, foco e rolagem.

## Acceptance criteria
- AC1: Given notas com título, negrito, listas e tarefas, when clico nelas e escrevo, then nenhum `#`, `**`, `[ ]` ou `![]()` aparece em momento nenhum.
- AC2: Given um arquivo de notas antigo, when abro, clico e saio sem digitar, then o arquivo não muda.
- AC3: Given uma palavra selecionada, when clico em Negrito duas vezes, then ela fica e deixa de ficar em negrito, continua selecionada, e o botão mostra o estado.
- AC4: Given uma tarefa, when clico na caixinha, then ela marca, o texto fica igual e um Ctrl+Z desmarca.
- AC5: Given o cursor no meio de uma frase com texto não salvo, when um agente acrescenta notas, then o bloco aparece no fim, o cursor não sai do lugar e Ctrl+Z ainda desfaz o que digitei.
- AC6: Given o foco nas notas, when aperto Ctrl+B, then formata; given o foco fora delas, then recolhe a barra lateral.
- AC7: Given o painel a 340 px, then cabem estilo, negrito, itálico, lista, numerada, tarefas, link, hora e "⋯", numa linha, nos dois idiomas.
- AC8: Given texto selecionado, when uso uma das opções de cópia, then vai só a seleção, sem o cabeçalho.
- AC9: Given só o teclado, then chego à barra com Tab, ando com as setas e volto ao texto com Esc.
- AC10: Given uma captura de tela nas notas, when leio ou escrevo, then vejo a imagem, e um clique nela a abre.
- AC11: Given as notas só sendo lidas, when clico numa hora, num link ou numa imagem, then não começo a escrever; when clico no texto, then o cursor fica ali e nada rola.
- AC12: Given notas longas, when vou a uma hora ou ao último bloco acrescentado, then ele fica à vista e o cursor não muda de lugar.
- AC13: Given uma imagem na área de transferência, when colo nas notas com o teclado ou pelo menu, then ela aparece onde está o cursor, e Ctrl+Z a tira.

## Verification
- `dotnet test --solution Witnix.slnx -c Release`: tudo verde.
- `pwsh build/pack.ps1 -Step publish`: sem aviso IL novo; abrir o exe e conferir AC1 a AC9.
- À mão: acento por tecla morta (´ ~ ^), emoji do Windows, colar do Word e do Teams, Narrador lendo a barra e a caixinha.
- macOS: abrir, digitar com acento e formatar, antes de publicar versão para Mac.

## Implementation notes
- O bloco de um agente entra pelo fim e fica marcado na pilha do AvaloniaEdit com uma operação própria (`IUndoableOperation`). Ctrl+Z desfaz só o que a pessoa digitou e recoloca o bloco no fim; o refazer se perde nesse caso.
- Trocar de gravação cria um documento novo: desfazer nunca traz as notas de outra reunião. `MainViewModel` salva as notas ao trocar, porque a escolha pode vir de uma tecla, sem o foco sair do painel.
- Listas, tarefas, títulos, citação, linha e link são aplicados por `NotesFormat`, sobre o texto. O Mavalonia lançava exceção ao mudar listas dentro de listas; dele ficam negrito, itálico, riscado e código.
- O estado dos botões vem de `RenderedEditor.Has`, que é interno: lido com `UnsafeAccessor`. Conferir ao trocar o pacote.
- Um clique simples no link, na hora ou na imagem já abre ou toca. O editor põe o foco no texto em qualquer clique; se ninguém escrevia, `NotesEditor` o devolve a quem o tinha.
- O editor só sabe marcar o texto com fundo (`Highlights`) e com link (`Links`). O risco das tarefas feitas é um fundo em degradê, uma faixa fina no meio de cada linha. O título do que foi acrescentado é um link sem cor sobre a linha escrita, com o título desenhado por cima, numa camada que não recebe cliques (`Ink`); saem dela também a caixinha das tarefas, por cima da do editor e do marcador de lista, e o esmaecido das feitas. Nada disso ocupa espaço: o texto não se mexe quando o cursor entra ou sai.
- Além de `Has`, são lidos com `UnsafeAccessor` `Caret`, `CaretRectangleAt` (onde uma posição do Markdown está desenhada) e `TargetAt` (o que há sob o ponteiro). Conferir ao trocar o pacote: se um deles mudar, os testes de `NotesEditorTests` falham. O lugar da caixinha e do marcador é calculado como o editor calcula; `A_task_shows_the_box_of_the_app_and_no_bullet` compara os pixels.
- `LoadImage` é outro a cada gravação: o editor guarda as imagens pelo endereço, que se repete entre gravações.
- Limites do editor: as horas ficam sublinhadas, a entrelinha não muda, e a caixa da linguagem de um bloco de código e o "Edit" dos diagramas são em inglês.
- O `Witnix.exe` foi de 39 MB para 54 MB. Sem aviso IL novo.
- Com o Mavalonia 0.43.0, em 2026-12-28, foi de 55,5 MB para 70,9 MB: ele passou a desenhar diagramas Mermaid. O `Svg.Model`, que os desenha, dá dois avisos de trimming (IL2026, `TypeConverter`). O `Witnix.App.csproj` silencia só esses, juntos num IL2104; os dos outros assemblies saem um a um e continuam sendo erro. Num app de teste, seis tipos de diagrama, tarefas e imagens saíram iguais, byte a byte, em JIT e em NativeAOT.
- Conferido em 2026-12-29: um app de teste em NativeAOT, sem janela na tela, com o `NotesEditor` do app: imagens, título, riscado, dica, cliques, foco e digitação funcionam. O `Witnix.exe` publica sem aviso IL novo, com 70,9 MB.
- Conferido em 2026-12-23 no exe NativeAOT, em perfil isolado: a barra abre o editor, cria a tarefa e o arquivo é salvo ao fechar, com o resto igual byte a byte. A variante de Mac compila.
- O `Paste` do Mavalonia só conhece texto, HTML e Markdown: com uma imagem copiada, não fazia nada. `NotesEditor.PasteAsync` trata a imagem antes de passar o resto a ele. Desfazer tira a imagem do texto, e o arquivo fica na pasta, para o refazer. A leitura pelo Avalonia foi conferida em 2026-12-29 com a área de transferência do Windows, num app de teste: DIB de 24 e 32 bits, com e sem transparência, bitmap (PrintScreen), PNG, imagem de navegador e arquivos.
- Falta conferir à mão: tecla morta, emoji, colar do Word e do Teams, Narrador, e tudo no macOS.

## Decisions log
- 2026-12-29: decisão do usuário: aceitar os 15,4 MB a mais e fazer a etapa 2, mantendo da leitura o título do que um agente acrescentou, o risco nas tarefas feitas, o clique que abre a imagem e a rolagem até uma hora ou até o último bloco.
- 2026-12-28: o autor do Mavalonia aceitou as tarefas e fez as imagens. Decisão do usuário: usar a versão mais nova dele (0.43.0), no lugar do pacote do nosso fork.
- 2026-12-23: a edição parecia mudar a fonte. Decisão do usuário: corrigir com a versão disponível do Mavalonia, sem mudar o nosso fork. A leitura passou a ter as medidas da edição, com as linhas mais juntas que antes.
- 2026-12-23: o usuário decidiu não esperar o autor do Mavalonia. Pacote do nosso fork, com tarefas, e a leitura atual mantida até haver imagens no editor.
