---
title: "Copiar notas: formatado, sem formatação ou como Markdown"
type: feature
status: in-progress
risk: low
created: 2026-12-23
baseline: "9a98e6935155fc81e3f3855d4412bb5e37fa2d10"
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
- [x] `tests/Witnix.Core.Tests/NotesExportTests.cs`: um teste para cada linha da tabela acima que trata de texto.
- [x] `src/Witnix.Core/Recordings/NotesExport.cs`: `NotesCopy(Markdown, Html, Text)`, com o texto feito a partir do documento do Markdig, não por expressão regular.
- [x] `src/Witnix.App/Assets/i18n/en.json` e `pt-BR.json`: os três nomes e a dica da seta.
- [x] `src/Witnix.App/Views/MainWindow.axaml`: seta `NotesCopyMore` colada ao botão, com `MenuFlyout` de três itens.
- [x] `src/Witnix.App/Views/MainWindow.axaml.cs`: `OnCopyNotes` recebe qual das três; sem formatação e Markdown põem só texto, sem HTML.
- [x] `tests/Witnix.App.Tests/NotesCopyTests.cs`: o que cada opção deixa na área de transferência.

## Acceptance criteria
- AC1: Given notas com título, negrito e tarefas, when escolho "Copiar sem formatação" e colo no Word, then aparece texto comum, sem `#`, `**` nem `[ ]`.
- AC2: Given as mesmas notas, when escolho "Copiar como Markdown" e colo no Word, then aparece o Markdown escrito, sem virar título nem negrito.
- AC3: Given as mesmas notas, when clico no botão, then a área de transferência recebe o mesmo que recebia antes desta mudança.
- AC4: Given notas vazias, then o botão e a seta estão desabilitados.
- AC5: Given só o teclado, when chego à seta e aperto Enter, then o menu abre e as setas escolhem a opção.

## Verification
- `dotnet test --solution Witnix.slnx -c Release`: tudo verde.
- Colar as três no Word e no Bloco de Notas, com o app em NativeAOT.

## Implementation notes
- O texto puro ficou em `src/Witnix.Core/Recordings/NotesPlainText.cs`, chamado por `NotesExport.Create`: percorre o mesmo documento do Markdig.
- Casos que a tabela não previa: tarefa numerada mantém o número (`1. ☐ a`); link sem palavras mostra o endereço; linha divisória vira linha em branco; citação e bloco de código ficam só com o texto.
- O cabeçalho do texto puro vai em linhas seguidas, sem linha em branco entre título, data e participantes.
- `MeetingNotes.TitleIn` reconhece o título de um bloco de agente; `MarkdownView` passou a usar o mesmo.
- A seta tem 16 px e cortaria o título "NOTAS" na largura padrão (340 px). Abaixo de 384 px, o estado mostra só o sinal (✓ ou ponto) e as palavras ficam na dica. Em 260 px, o botão de expandir, que já ficava para fora, coube no painel; o título "NOTAS" não cabe nessa largura, como antes.
- Revisão (loop 1): `[Ana]: aprovado` é, para o Markdown, o endereço de um link, e sumia do texto puro; agora sai como foi escrito, a menos que seja mesmo o endereço (`://` ou `mailto:`) de um link das notas. Também corrigidos: link com um espaço no lugar do texto, nome do sinal de salvo para leitores de tela e erro ao montar a cópia, que agora vira mensagem.
- Revisão (loop 2): `[Ana][Bia]` saía sem o primeiro `[`; corrigido. Em 1,5 milhão de textos aleatórios sem definição de link, o texto puro tem todos os caracteres que o HTML mostra.
- Adiado: "Copiar formatado" perde essas mesmas linhas, como antes desta mudança. Mexer nela está fora deste item.
- Sem medir: cobertura, porque `Microsoft.Testing.Extensions.CodeCoverage` não está no projeto.
