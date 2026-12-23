---
title: "Escrever e formatar as notas sem ver Markdown"
type: feature
status: ready
risk: high
created: 2026-12-23
baseline: ""
plan: docs/specs/plan.md#27
---

## Intent
**Problem:** As notas aparecem formatadas, mas para formatar é preciso saber Markdown: um clique mostra o texto com `#`, `**` e `- [ ]`, e não há botões.
**Approach:** Uma visão só, sempre formatada, em que se lê, escreve e formata, com uma barra fixa acima do texto. O arquivo continua `notes.txt`, em Markdown.

Protótipo aprovado: `notas/prototipo.html` (Íris; https://claude.ai/artifact/R7Pmi66vpHf7PS48pdNqzs).

## Dependência
O editor é o `MarkdownEditor` do Mavalonia (Apache-2.0). Este item só começa com uma versão que mostre tarefas e imagens na visão formatada: pedido em https://github.com/mlidbom/Mavalonia/issues/1. Se o autor recusar, ou não responder até 2027-01-15, essa versão sai de um fork nosso com só essas duas mudanças.

Provado em 2026-12-23, num app de teste em NativeAOT (Windows, Avalonia 12.2.2, Mavalonia 0.14.3): publica sem aviso de trimming; carregar não altera o texto; negrito, lista e desfazer funcionam; apagar ao lado de um negrito não mostra `*`. Custo: cerca de 17 MB. Sem teste no macOS.

## Boundaries
**Always:**
- O que não foi editado fica no arquivo byte a byte como estava. Abrir e sair não grava.
- O que um agente ou uma captura de tela acrescenta durante a edição entra no fim, sem mover o cursor nem perder o desfazer.
- Os botões não tiram o foco nem a seleção das notas.
- As cores vêm dos tokens do app, nos dois temas.

**Never:**
- Mostrar o Markdown cru no painel: saem o olho, o lápis e a caixa de texto. O Markdown sai por "Copiar como Markdown" (item 26).
- Mudar o formato do arquivo, o contrato com o Host ou a ferramenta `add_notes`.
- Carregar imagem da internet ou de fora da pasta da gravação.

## Edge cases
| Scenario | Input/State | Expected | Error handling |
|---|---|---|---|
| Notas vazias | cursor nas notas | texto de exemplo até digitar; a barra funciona | — |
| Painel estreito | 260 a 340 px | o que não cabe vai para "⋯"; a barra não quebra linha | — |
| Seleção com estilos diferentes | título e texto | o estilo mostra "Misto"; aplicar vale para todos | — |
| Título selecionado | botão negrito | desabilitado: o título já é negrito | — |
| Captura de tela | `![](arquivo.png)` | a imagem, na largura do painel; apaga-se como um caractere | arquivo ausente: o nome, em itálico |
| Bloco de um agente | `── Resumo · … ──` | a linha aparece como está escrita | — |
| Hora dentro da duração | `(00:53)` | link que toca dali; vale `NoteTimes.Find` | sem áudio: texto comum |
| Link | `http`, `https`, `mailto` | um clique abre no navegador | outro protocolo não abre |
| Atalhos da janela | foco nas notas, nada a desfazer, Ctrl+Z | nada acontece; não desfaz a conversa | — |
| Arquivo preso | outro programa o segura | como hoje: o que foi digitado fica, "Não salvas" | — |

## Code map
- `src/Witnix.App/Views/MainWindow.axaml`: painel de notas (`NotesToolbar`, `NotesView`, `NotesBox`). `MainWindow.axaml.cs`: `EditNotes`, `OnInsertTime`, `OnNotes*` e `OnKeyDown`, que hoje reconhece "digitando" só por `TextBox`.
- `src/Witnix.App/ViewModels/RecordingViewModel.cs`: `Notes`, `LoadNotes` e `SaveNotesAsync` guardam a regra de não perder o que foi digitado; manter. `EditingNotes`, `ShowNotesView` e `ShowNotesEditor` saem.
- `src/Witnix.App/Views/MarkdownView.cs`: sai no fim, se nada mais o usar. `ImagePath` (imagem só da pasta da gravação) vai para o editor novo.
- `src/Witnix.Core/Recordings/NoteTimes.cs`: `Find` já devolve a posição no texto, que é o que `MarkdownEditor.Links` pede.
- Não tocar: `HostCore.SaveNotes`, `AddedNotes`, `MeetingNotes`.

## Tasks
- [ ] `Directory.Packages.props`, `THIRD-PARTY-NOTICES.md`: Markdig 1.6.0, Mavalonia e as dependências dele, com as licenças.
- [ ] `src/Witnix.Core/Recordings/NotesFormat.cs` e testes: sobre o texto e a seleção, dizer o estado (estilo, negrito, lista, tarefa) e aplicar título, subtítulo, tarefa, citação, linha e link. O Mavalonia já aplica negrito, itálico, riscado, código e listas.
- [ ] `src/Witnix.App/Views/NotesEditor.axaml(.cs)`: o `MarkdownEditor` ligado a `Notes`; texto acrescentado no fim entra como inserção, não como troca do documento; imagens, horas e links.
- [ ] `src/Witnix.App/Views/NotesFormatBar.axaml(.cs)`: a barra, o "⋯" conforme a largura, estados, dicas com atalho, navegação por setas.
- [ ] `src/Witnix.App/Theming/Icons.axaml`: ícones novos do protótipo, em 16 px na barra.
- [ ] `src/Witnix.App/Views/MainWindow.axaml(.cs)`: troca o painel; inserir hora vai para a barra; Ctrl+B é negrito com o foco nas notas; `OnKeyDown` trata o editor como caixa de texto.
- [ ] `src/Witnix.App/Assets/i18n/en.json` e `pt-BR.json`: textos novos; tirar os que ficarem sem uso.
- [ ] `tests/Witnix.App.Tests/MainWindowTests.cs` e `FinishingTests.cs`: refazer os testes de `NotesView`, `NotesBox` e `EditingNotes` para a visão única.
- [ ] `README.md`, `docs/screenshots`: a frase sobre as notas e as capturas.

## Acceptance criteria
- AC1: Given notas com título, negrito, listas e tarefas, when clico nelas e escrevo, then nenhum `#`, `**` ou `[ ]` aparece em momento nenhum.
- AC2: Given um arquivo de notas antigo, when abro, clico e saio sem digitar, then o arquivo não muda.
- AC3: Given uma palavra selecionada, when clico em Negrito duas vezes, then ela fica e deixa de ficar em negrito, continua selecionada, e o botão mostra o estado.
- AC4: Given uma tarefa, when clico na caixinha, then ela marca, o texto fica igual e um Ctrl+Z desmarca.
- AC5: Given o cursor no meio de uma frase com texto não salvo, when um agente acrescenta notas, then o bloco aparece no fim, o cursor não sai do lugar e Ctrl+Z ainda desfaz o que digitei.
- AC6: Given o foco nas notas, when aperto Ctrl+B, then formata; given o foco fora delas, then recolhe a barra lateral.
- AC7: Given o painel a 340 px, then cabem estilo, negrito, itálico, lista, numerada, tarefas, link, hora e "⋯", numa linha, nos dois idiomas.
- AC8: Given texto selecionado, when uso uma das opções de cópia, then vai só a seleção, sem o cabeçalho.
- AC9: Given só o teclado, then chego à barra com Tab, ando com as setas e volto ao texto com Esc.

## Verification
- `dotnet test --solution Witnix.slnx -c Release`: tudo verde.
- `pwsh build/pack.ps1 -Step publish`: sem aviso IL novo; abrir o exe e conferir AC1 a AC9.
- À mão: acento por tecla morta (´ ~ ^), emoji do Windows, colar do Word e do Teams, Narrador lendo a barra e a caixinha.
- macOS: abrir, digitar com acento e formatar, antes de publicar versão para Mac.
