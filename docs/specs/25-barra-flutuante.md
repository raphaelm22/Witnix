---
title: Barra flutuante de gravação
status: ready
plan: docs/specs/plan.md#25
---

## Intent
Com o Witnix minimizado durante uma gravação, a barra flutuante mostra que está gravando e dá os controles, como a miniatura do Teams.

## Requisitos
1. Aparece durante uma gravação quando a janela principal está minimizada ou na bandeja, inclusive na gravação automática. Some ao restaurar ou ao parar.
2. Versão compacta e fixa do aviso de gravação automática: tempo gravado, indicador de microfone e sistema, **pausar/retomar**, **screenshot**, **abrir o Witnix** e, separados, **parar** e **ocultar**.
3. Sempre no topo, arrastável, lembra a posição e não rouba o foco.
4. **Ocultar** (ícone de olho riscado, nunca um X; dica "Ocultar (a gravação continua)") esconde a barra só nesta gravação. O menu da bandeja ganha **Mostrar barra flutuante**.
5. Opção em **Configurações > Gravações**, em bloco próprio: "Mostrar a barra flutuante ao gravar com o app minimizado". Ligada por padrão.
6. Pausada mostra o texto "Pausada", não só outra cor. Sem som no microfone ou no sistema, o indicador alerta.
7. O screenshot é confirmado com um ✓, e a barra não sai na imagem.
8. Todo botão só com ícone tem dica e nome para leitor de tela.

## Boundaries
- Só durante a gravação.
- Sem mutar microfone, texto ao vivo ou notas.
- Segue o tema e o idioma. Com a spec 23 ligada, fica fora do compartilhamento.

## Edge cases
| Caso | Esperado |
|---|---|
| Posição salva num monitor desconectado | volta para um canto visível |
| Gravação pausada | estado claro; botão vira "retomar" |
| Parada automática ao fim da reunião | a barra some; o aviso atual continua |
| Aviso de gravação automática na tela | a barra só aparece depois que ele fecha |

## Acceptance
- Dá para pausar, retomar e parar sem abrir a janela principal.
- Clicar num botão da barra não tira o foco do app da reunião ("abrir o Witnix" é a exceção).

## Verification
- Testes do estado (quando aparece e quando some).
- Teste manual no app NativeAOT, com dois monitores e escalas diferentes.
