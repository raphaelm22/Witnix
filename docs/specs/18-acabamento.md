---
title: Acabamento da repaginada
status: review
plan: docs/specs/plan.md#18
---

## Intent
Fechar o que sobrou: recolher a barra (F3.3), horas das notas clicáveis (F4.4), limites anotados no log do plano e as imagens e textos públicos.

## Boundaries
- Sem mexer no arraste (item 20 em paralelo). Nenhuma ação de hoje desaparece. NativeAOT.
- Imagens só pelo `ScreenshotGenerator` (`WITNIX_DOCS_SCREENSHOTS`), com biblioteca fictícia.

## Acceptance
- AC1: `Ctrl+B` e o botão do topo recolhem a barra para um trilho (Linha do tempo, Pastas), como no protótipo; lembrado ao reiniciar.
- AC2: busca global, `Ctrl+Shift+F`, `Ctrl+1/2` e o trilho reabrem a barra. Recolher encerra a seleção em lote.
- AC3: cada hora `mm:ss` ou `h:mm:ss` das notas, dentro da duração e com áudio, vira um botão acima das notas que toca dali. Linhas de título `──` (hora do dia) não contam, nem um valor que, lido como hora do dia, caia no horário de alguma parte da reunião (metadata; 1 min de folga, virando a meia-noite). Sem horário no metadata, vira botão.
- AC4: "Inserir hora" põe o tempo da gravação (na continuada, somado às partes anteriores) ou, parada e com áudio, o ponto do player; sem áudio, a hora atual. O que ele escreve sempre vira botão: se `mm:ss` coincidiria com o horário da reunião, escreve `0:mm:ss`.
- AC5: com 400 pessoas, o painel do filtro cria só as linhas à vista.
- AC6: fechado o painel do filtro, o foco que se perderia volta à lupa.
- AC8: recolhida, o trilho mostra a gravação em andamento (ponto pulsante) e o processamento (anel, com o texto na dica); ambos reabrem a barra.
- AC9: Tab e Shift+Tab percorrem todas as pessoas do filtro, também as sem linha criada.
- AC7: um clique simples nos divisores (painéis, tags) não grava o tamanho limitado pela janela.

## Implementation notes
- "Busca cortada em 960 px": já resolvido no item 13 (`GlobalSearchTests.The_box_shows_its_whole_placeholder`).
