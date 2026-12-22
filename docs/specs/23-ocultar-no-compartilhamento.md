---
title: Ocultar o Witnix no compartilhamento de tela
status: ready
plan: docs/specs/plan.md#23
---

## Intent
Quem compartilha a tela não mostra suas notas e transcrições aos outros.

## Requisitos
1. Opção em **Configurações > Aparência**, junto da bandeja: "Ocultar o Witnix em capturas e compartilhamento de tela". Desligada por padrão.
2. Vale na hora, sem reiniciar, para todas as janelas: principal, configurações, diálogos, avisos e barra flutuante (spec 25).
3. O texto da opção avisa que o app também some dos prints do próprio usuário.

## Boundaries
- Windows 10 2004 ou mais novo, com `SetWindowDisplayAffinity` e `WDA_EXCLUDEFROMCAPTURE`.
- No macOS a opção não aparece: a proteção equivalente não é confiável nas versões recentes.
- Não protege contra foto da tela nem contra quem ignora a marcação do Windows.

## Edge cases
| Caso | Esperado |
|---|---|
| Janela aberta depois de ligar a opção | já nasce oculta |
| Windows sem suporte | opção desabilitada, com o motivo |
| Screenshot da reunião feito pelo Witnix | continua funcionando |
| Menu da bandeja e menus suspensos | conferir; documentar o que continuar visível |

## O que continua visível
Conferido com o backend Win32 real: janelas, menus de contexto e submenus, listas suspensas, dicas e o menu da bandeja ficam ocultos.

Continuam visíveis, por serem desenhados pelo Windows e não pelo Witnix:
- o ícone na bandeja e a sua dica, que durante a gravação mostra o nome da reunião;
- o botão do Witnix na barra de tarefas (ícone e título).

Menus, listas suspensas e dicas ainda podem sair numa captura feita nos primeiros milissegundos depois de abrirem (medido: até 10 ms), porque o Windows avisa o gancho depois de mostrá-los. As janelas já nascem ocultas.

A conferir no teste manual: o seletor de pasta das configurações (janela do sistema no processo do Witnix, coberta pelo mesmo gancho).

## Acceptance
- Ligada, o Witnix não aparece para quem assiste ao compartilhamento no Teams e no Zoom.

## Verification
- Teste manual no app NativeAOT, com um segundo participante na chamada.
