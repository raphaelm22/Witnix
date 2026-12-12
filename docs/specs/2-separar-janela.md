---
title: Separar a janela em SidebarView e RecordingHeaderView
status: review
plan: docs/specs/plan.md#2
baseline: 0bfb81f4627fd536492ddf2ffacefedb80705a68
---

## Intent
`MainWindow.axaml` concentra tudo e os itens 3, 7, 8, 9 e 11 mexeriam nele ao mesmo tempo. Extrair a barra lateral e o
cabeçalho da gravação para controles próprios, **sem nenhuma mudança visual ou de comportamento**.

## Code map
- `src/Witnix.App/Views/MainWindow.axaml` e `.axaml.cs`
- `tests/Witnix.App.Tests/MainWindowTests.cs` (capturas com `WITNIX_SCREENSHOTS`)
- `docs/specs/redesign/tecnico.md`, item 03

## Boundaries
- Só mover: sem renomear textos, estilos, estados, atalhos ou bindings, sem "melhorias" de passagem.
- Compatível com NativeAOT (bindings compilados).

## Edge cases
| Caso | Esperado |
|---|---|
| Atalhos de teclado da janela, com o foco na barra ou no cabeçalho | iguais |
| Menus, tooltips, foco após renomear/excluir, seleção e rolagem da lista | iguais |
| Largura da barra ajustada e lembrada | igual |
| Barra de título personalizada (arrastar a janela, botões) | igual |

## Acceptance
- Capturas antes e depois idênticas nos temas e idiomas cobertos.
- Suíte verde sem afrouxar nenhum teste.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Comparar capturas (`WITNIX_SCREENSHOTS`) do baseline e do resultado.

## Implementation notes
- `SidebarView` = o `Border` da barra lateral; colunas, `GridSplitter` e lógica de largura ficam na janela. `RecordingHeaderView` = o bloco
  estado/nome/quando/tags/quem falou; o player fica na janela. XAML movido literalmente; estilos continuam em `MainWindow.axaml`.
- Ações usadas pelos dois menus (excluir, exportar, copiar caminho, abrir pasta, reprocessar) ficam na janela como `internal`; as views só
  encaminham. A view guarda a janela ao ser exibida, porque uma caixa pode perder o foco depois de sair da árvore.
- `MainWindowPartsTests` (atalhos, foco, menus, caixas, resultado de busca) passou antes da movimentação e depois dela. A largura já era
  coberta por `Panel_widths_are_kept_and_never_squeeze_the_conversation`.
- Surpresa: Desfazer/Refazer do menu da linha ficam sempre habilitados (os comandos não têm `CanExecute`), apesar do comentário em
  `OnRecordMenuOpening`. Comportamento mantido.
- Pixels: 51 capturas (`WITNIX_SCREENSHOTS` e `WITNIX_DOCS_SCREENSHOTS`), com animações congeladas por um ajuste temporário nos testes, já
  removido; sem ele as capturas diferem entre si no mesmo código. Divergências restantes: horários de relógio, `real-screen.png` (a tela
  real) e 1 pixel com delta 1 que alterna entre execuções do mesmo código.
- Sem captura: menus de contexto e "...", flyouts, tooltips, faixas de erro/aviso, cartão de processamento, barra de localizar, estado sem
  gravações, janela maximizada, largura da barra alterada, diálogos de confirmação.
- Verification: build Release sem avisos; 435 testes, 414 aprovados, 21 ignorados, 0 falhas. Não houve publish NativeAOT nem teste manual da
  janela real (arrastar pela barra de título, que não foi tocada).
