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
1. **Agora:** um clique nas notas abre um editor formatado no lugar da caixa de texto cru; ao sair, volta a visualização de leitura de hoje, que mostra as imagens.
2. **Quando o editor mostrar imagens:** uma visão só, sempre formatada. Fica fora desta entrega.

Protótipo aprovado: `notas/prototipo.html` (Íris; https://claude.ai/artifact/R7Pmi66vpHf7PS48pdNqzs).

## Dependência
O editor é o `MarkdownEditor` do Mavalonia (Apache-2.0), num pacote do nosso fork, guardado em `build/nuget`: a versão 0.28.0 do autor mais as tarefas com caixinha, oferecidas a ele em https://github.com/mlidbom/Mavalonia/pull/2. É uma exceção à regra das duas semanas (decisão do usuário em 2026-12-23). No nuget.org a última é a 0.14.3, sem as tarefas nem os links do aplicativo no editor.

Quando houver versão do autor com tarefas e imagens no editor: trocar o pacote e fazer a etapa 2. Se ele recusar, ou não responder até 2027-01-15, as imagens também saem do fork.

Provado em 2026-12-23, num app de teste em NativeAOT (Windows, Avalonia 12.2.2, Mavalonia 0.14.3): publica sem aviso de trimming; carregar não altera o texto; negrito, lista e desfazer funcionam; apagar ao lado de um negrito não mostra `*`. Custo: cerca de 17 MB. Sem teste no macOS.

## Boundaries
**Always:**
- O que não foi editado fica no arquivo byte a byte como estava. Abrir e sair não grava.
- O que um agente ou uma captura de tela acrescenta durante a edição entra no fim, sem mover o cursor nem perder o desfazer.
- Os botões não tiram o foco nem a seleção das notas.
- As cores vêm dos tokens do app, nos dois temas.

**Never:**
- Mostrar o Markdown cru no painel: saem o olho, o lápis e a caixa de texto. O Markdown sai por "Copiar como Markdown" (item 26). Exceção, só na etapa 1 e só durante a edição: uma imagem aparece como `![](arquivo.png)`.
- Mudar o formato do arquivo, o contrato com o Host ou a ferramenta `add_notes`.
- Carregar imagem da internet ou de fora da pasta da gravação.

## Edge cases
| Scenario | Input/State | Expected | Error handling |
|---|---|---|---|
| Notas vazias | cursor nas notas | texto de exemplo até digitar; a barra funciona | — |
| Painel estreito | 260 a 340 px | o que não cabe vai para "⋯"; a barra não quebra linha | — |
| Seleção com estilos diferentes | título e texto | o estilo mostra "Misto"; aplicar vale para todos | — |
| Título selecionado | botão negrito | desabilitado: o título já é negrito | — |
| Captura de tela | `![](arquivo.png)` | lendo, a imagem, como hoje; editando, o texto como está escrito (etapa 1) | arquivo ausente: o nome, em itálico |
| Sair das notas | foco vai para outra parte da janela | salva e volta à leitura; menus da barra, o link e trocar de janela não contam como sair | — |
| Bloco de um agente | `── Resumo · … ──` | a linha aparece como está escrita | — |
| Hora dentro da duração | `(00:53)` | link que toca dali; vale `NoteTimes.Find` | sem áudio: texto comum |
| Link | `http`, `https`, `mailto` | um clique abre no navegador | outro protocolo não abre |
| Atalhos da janela | foco nas notas, nada a desfazer, Ctrl+Z | nada acontece; não desfaz a conversa | — |
| Arquivo preso | outro programa o segura | como hoje: o que foi digitado fica, "Não salvas" | — |

## Code map
- `src/Witnix.App/Views/MainWindow.axaml`: painel de notas (`NotesToolbar`, `NotesView`, `NotesBox`). `MainWindow.axaml.cs`: `EditNotes`, `OnInsertTime`, `OnNotes*` e `OnKeyDown`, que hoje reconhece "digitando" só por `TextBox`.
- `src/Witnix.App/ViewModels/RecordingViewModel.cs`: `Notes`, `LoadNotes` e `SaveNotesAsync` guardam a regra de não perder o que foi digitado; manter. `EditingNotes`, `ShowNotesView` e `ShowNotesEditor` ficam até a etapa 2.
- `src/Witnix.App/Views/MarkdownView.cs`: fica até a etapa 2; depois sai, e `ImagePath` (imagem só da pasta da gravação) vai para o editor.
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

## Acceptance criteria
- AC1: Given notas com título, negrito, listas e tarefas, when clico nelas e escrevo, then nenhum `#`, `**` ou `[ ]` aparece em momento nenhum (imagens: etapa 2).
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

## Implementation notes
- O bloco de um agente entra pelo fim e fica marcado na pilha do AvaloniaEdit com uma operação própria (`IUndoableOperation`). Ctrl+Z desfaz só o que a pessoa digitou e recoloca o bloco no fim; o refazer se perde nesse caso.
- Trocar de gravação cria um documento novo: desfazer nunca traz as notas de outra reunião. `MainViewModel` salva as notas ao trocar, porque a escolha pode vir de uma tecla, sem o foco sair do painel.
- Listas, tarefas, títulos, citação, linha e link são aplicados por `NotesFormat`, sobre o texto. O Mavalonia lançava exceção ao mudar listas dentro de listas; dele ficam negrito, itálico, riscado e código.
- O estado dos botões vem de `RenderedEditor.Has`, que é interno: lido com `UnsafeAccessor`. Conferir ao trocar o pacote.
- Durante a edição um clique simples no link ou na hora já abre ou toca, como na leitura.
- Ler e editar são dois componentes, e na primeira versão o texto mudava ao clicar: linhas mais juntas, negrito mais grosso, listas mais para a direita e, em notas longas, mais de 100 px de diferença no fim do texto. Agora `MarkdownView` desenha com as medidas do Mavalonia (as constantes no início da classe), que não tem opção de entrelinha. `The_text_stays_where_it_is_when_the_editor_opens` compara a posição de cada palavra nas duas telas: rodar ao trocar o pacote.
- Continuam diferentes, até a etapa 2: imagens (só na leitura), o marcador ao lado da caixinha da tarefa (só na edição) e o título do que um agente acrescentou, que na leitura é menor mas ocupa o mesmo espaço.
- O `Witnix.exe` foi de 39 MB para 54 MB. Sem aviso IL novo.
- Conferido em 2026-12-23 no exe NativeAOT, em perfil isolado: a barra abre o editor, cria a tarefa e o arquivo é salvo ao fechar, com o resto igual byte a byte. A variante de Mac compila.
- Falta conferir à mão: tecla morta, emoji, colar do Word e do Teams, Narrador, e tudo no macOS.

## Decisions log
- 2026-12-23: a edição parecia mudar a fonte. Decisão do usuário: corrigir com a versão disponível do Mavalonia, sem mudar o nosso fork. A leitura passou a ter as medidas da edição, com as linhas mais juntas que antes.
- 2026-12-23: o usuário decidiu não esperar o autor do Mavalonia. Pacote do nosso fork, com tarefas, e a leitura atual mantida até haver imagens no editor.
