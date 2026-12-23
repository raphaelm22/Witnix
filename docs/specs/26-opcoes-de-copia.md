---
title: "Copiar notas: formatado, sem formatação ou como Markdown"
type: feature
status: ready
risk: low
created: 2026-12-23
baseline: ""
plan: docs/specs/plan.md#26
---

## Intent
**Problem:** "Copiar notas" põe HTML e Markdown juntos na área de transferência, e é o programa de destino que escolhe. Quem quer só o texto, ou o Markdown num editor que aceita HTML, não consegue pedir.
**Approach:** O botão continua copiando formatado. Uma seta ao lado abre três opções: Copiar formatado, Copiar sem formatação e Copiar como Markdown.

Protótipo: `notas/prototipo.html` (Íris).

## Boundaries
**Always:**
- As três levam o cabeçalho do item 22 (título, data, duração, participantes) e deixam as imagens de fora.
- As três copiam as notas inteiras. Ctrl+C na visão formatada continua copiando as palavras selecionadas.
- O aviso "Notas copiadas" e o tratamento de erro da área de transferência valem para as três.

**Never:**
- Mudar o que "Copiar formatado" põe na área de transferência hoje.
- Copiar a seleção com formatação: isso é do item 27.

## Edge cases
| Scenario | Input/State | Expected | Error handling |
|---|---|---|---|
| Notas vazias | sem texto | botão e seta desabilitados | — |
| Título, negrito, itálico, riscado, código | `## Ações`, `**10%**` | só as palavras | — |
| Listas | `- a`, `1. b`, sublista | `• a`, `1. b`, com o recuo da sublista | — |
| Tarefas | `- [ ] a`, `- [x] b` | `☐ a`, `☑ b`, sem marcador antes | — |
| Link | `[painel](https://…)` | `painel` | — |
| Tabela | `\| a \| b \|` | uma linha por linha da tabela, células separadas por tab | — |
| Bloco de um agente | `── Resumo · … ──` | `Resumo · …` numa linha própria | — |
| Quebra simples de linha | duas linhas seguidas | continuam duas linhas | — |
| Área de transferência ocupada | outro programa a segura | a mensagem de erro que já existe | `error.copy_notes` |

## Code map
- `src/Witnix.Core/Recordings/NotesExport.cs`: `Create` já monta o cabeçalho, tira as imagens e lê o Markdown com o `Pipeline`; reutilizar o mesmo documento. `NotesCopy` ganha o texto puro.
- `src/Witnix.App/ViewModels/RecordingViewModel.cs`: `CopyNotes()` monta o cabeçalho; não muda.
- `src/Witnix.App/Views/MainWindow.axaml` (`NotesCopy`, em `NotesToolbar`) e `MainWindow.axaml.cs` (`OnCopyNotes`).
- `src/Witnix.App/Theming/Icons.axaml`: `Icon.chevron-down` já existe.

## Tasks
- [ ] `tests/Witnix.Core.Tests/NotesExportTests.cs`: um teste para cada linha da tabela acima que trata de texto.
- [ ] `src/Witnix.Core/Recordings/NotesExport.cs`: `NotesCopy(Markdown, Html, Text)`, com o texto feito a partir do documento do Markdig, não por expressão regular.
- [ ] `src/Witnix.App/Assets/i18n/en.json` e `pt-BR.json`: os três nomes e a dica da seta.
- [ ] `src/Witnix.App/Views/MainWindow.axaml`: seta `NotesCopyMore` colada ao botão, com `MenuFlyout` de três itens.
- [ ] `src/Witnix.App/Views/MainWindow.axaml.cs`: `OnCopyNotes` recebe qual das três; sem formatação e Markdown põem só texto, sem HTML.
- [ ] `tests/Witnix.App.Tests/NotesCopyTests.cs`: o que cada opção deixa na área de transferência.

## Acceptance criteria
- AC1: Given notas com título, negrito e tarefas, when escolho "Copiar sem formatação" e colo no Word, then aparece texto comum, sem `#`, `**` nem `[ ]`.
- AC2: Given as mesmas notas, when escolho "Copiar como Markdown" e colo no Word, then aparece o Markdown escrito, sem virar título nem negrito.
- AC3: Given as mesmas notas, when clico no botão, then a área de transferência recebe o mesmo que recebia antes desta mudança.
- AC4: Given notas vazias, then o botão e a seta estão desabilitados.
- AC5: Given só o teclado, when chego à seta e aperto Enter, then o menu abre e as setas escolhem a opção.

## Verification
- `dotnet test --solution Witnix.slnx -c Release`: tudo verde.
- Colar as três no Word e no Bloco de Notas, com o app em NativeAOT.
